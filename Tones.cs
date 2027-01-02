using System.Runtime.InteropServices;

namespace MicMute;

/// <summary>
/// Feedback sounds with a volume. Windows' Beep() and PlaySound() have no volume
/// of their own, so the samples are scaled before they are played from memory.
/// </summary>
internal static class Tones
{
    private const int SampleRate = 44100;
    private const long MaxScaledFileBytes = 20 * 1024 * 1024;

    // PlaySound reads the buffer while it plays, so it stays pinned until replaced.
    private static GCHandle _playing;

    public static void PlayTone(uint frequency, int durationMs, int volumePercent) =>
        PlayFromMemory(BuildTone(frequency, durationMs, volumePercent));

    /// <summary>Play a prebuilt 16-bit PCM WAV buffer (used by AutoMuteSounds).</summary>
    internal static bool PlayBuffer(byte[] wav) => PlayFromMemory(wav);

    /// <summary>Play a .wav at the given volume. False if Windows couldn't play it.</summary>
    public static bool PlayFile(string path, int volumePercent)
    {
        if (volumePercent < 100 && new FileInfo(path).Length <= MaxScaledFileBytes)
        {
            byte[] scaled = ScaleWav(File.ReadAllBytes(path), volumePercent);
            if (scaled != null)
                return PlayFromMemory(scaled);
            Log.Warn($"Sound volume can't be applied to '{path}' (compressed); playing it as is");
        }
        return NativeMethods.PlaySound(path, 0,
            NativeMethods.SND_FILENAME | NativeMethods.SND_ASYNC | NativeMethods.SND_NODEFAULT);
    }

    private static bool PlayFromMemory(byte[] wav)
    {
        NativeMethods.PlaySound(0, 0, 0); // stop the current sound before freeing its buffer
        if (_playing.IsAllocated) _playing.Free();
        _playing = GCHandle.Alloc(wav, GCHandleType.Pinned);
        return NativeMethods.PlaySound(_playing.AddrOfPinnedObject(), 0,
            NativeMethods.SND_MEMORY | NativeMethods.SND_ASYNC | NativeMethods.SND_NODEFAULT);
    }

    // Hearing is roughly logarithmic; squaring makes 50% sound about half as loud.
    internal static double Gain(int volumePercent)
    {
        double v = Math.Clamp(volumePercent, 0, 100) / 100.0;
        return v * v;
    }

    internal static byte[] BuildTone(uint frequency, int durationMs, int volumePercent)
    {
        int count = SampleRate * durationMs / 1000;
        int fade = SampleRate * 5 / 1000; // 5 ms ramps, so it doesn't click
        double peak = 0.5 * short.MaxValue * Gain(volumePercent);

        using var ms = new MemoryStream(44 + count * 2);
        using var w = new BinaryWriter(ms);
        w.Write("RIFF"u8); w.Write(36 + count * 2); w.Write("WAVE"u8);
        w.Write("fmt "u8); w.Write(16);
        w.Write((short)1); w.Write((short)1);           // PCM, mono
        w.Write(SampleRate); w.Write(SampleRate * 2);
        w.Write((short)2); w.Write((short)16);
        w.Write("data"u8); w.Write(count * 2);
        for (int i = 0; i < count; i++)
        {
            double envelope = Math.Min(1.0, Math.Min(i, count - 1 - i) / (double)fade);
            w.Write((short)(peak * envelope * Math.Sin(2 * Math.PI * frequency * i / SampleRate)));
        }
        w.Flush();
        return ms.ToArray();
    }

    /// <summary>
    /// Copy of a PCM .wav with its samples scaled. Null if it is
    /// compressed or malformed.
    /// </summary>
    internal static byte[] ScaleWav(byte[] wav, int volumePercent)
    {
        if (wav.Length < 12 || !wav.AsSpan(0, 4).SequenceEqual("RIFF"u8) || !wav.AsSpan(8, 4).SequenceEqual("WAVE"u8))
            return null;

        int bits = 0;
        bool isFloat = false;
        long pos = 12;
        while (pos + 8 <= wav.Length)
        {
            var id = wav.AsSpan((int)pos, 4);
            uint size = BitConverter.ToUInt32(wav, (int)pos + 4);
            int body = (int)pos + 8;

            if (id.SequenceEqual("fmt "u8))
            {
                if (size < 16 || body + 16 > wav.Length) return null;
                int format = BitConverter.ToUInt16(wav, body);
                // WAVE_FORMAT_EXTENSIBLE keeps the real format in its sub-format GUID.
                if (format == 0xFFFE && size >= 26 && body + 26 <= wav.Length)
                    format = BitConverter.ToUInt16(wav, body + 24);
                if (format is not (1 or 3)) return null; // PCM or float
                isFloat = format == 3;
                bits = BitConverter.ToUInt16(wav, body + 14);
            }
            else if (id.SequenceEqual("data"u8))
            {
                if (isFloat ? bits != 32 : bits is not (8 or 16 or 24 or 32)) return null;
                var result = (byte[])wav.Clone();
                int end = (int)Math.Min(wav.Length, body + (long)size);
                Scale(result, body, end, bits, isFloat, Gain(volumePercent));
                // PlaySound trusts these sizes when playing from memory, so a file
                // that overstates them would make it read past the buffer.
                BitConverter.TryWriteBytes(result.AsSpan(4), (uint)(result.Length - 8));
                BitConverter.TryWriteBytes(result.AsSpan(body - 4), (uint)(end - body));
                return result;
            }
            pos = body + (long)size + (size & 1); // chunks are padded to even sizes
        }
        return null;
    }

    private static void Scale(byte[] b, int start, int end, int bits, bool isFloat, double gain)
    {
        int step = bits / 8;
        for (int i = start; i + step <= end; i += step)
        {
            if (isFloat)
            {
                BitConverter.TryWriteBytes(b.AsSpan(i), (float)(BitConverter.ToSingle(b, i) * gain));
            }
            else if (bits == 32)
            {
                BitConverter.TryWriteBytes(b.AsSpan(i), (int)(BitConverter.ToInt32(b, i) * gain));
            }
            else if (bits == 8)
            {
                b[i] = (byte)(128 + (int)((b[i] - 128) * gain)); // 8-bit WAV is unsigned
            }
            else if (bits == 16)
            {
                short v = (short)(BitConverter.ToInt16(b, i) * gain);
                b[i] = (byte)v; b[i + 1] = (byte)(v >> 8);
            }
            else
            {
                int v = (int)((b[i] | b[i + 1] << 8 | (sbyte)b[i + 2] << 16) * gain);
                b[i] = (byte)v; b[i + 1] = (byte)(v >> 8); b[i + 2] = (byte)(v >> 16);
            }
        }
    }
}
