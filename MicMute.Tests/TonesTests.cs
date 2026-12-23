namespace MicMute.Tests;

[TestClass]
public class TonesTests
{
    private static int Peak16(byte[] wav)
    {
        int peak = 0;
        for (int i = 44; i + 1 < wav.Length; i += 2)
            peak = Math.Max(peak, Math.Abs((int)BitConverter.ToInt16(wav, i)));
        return peak;
    }

    private static byte[] Wav(int bits, int format, params byte[] data)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write("RIFF"u8); w.Write(36 + data.Length); w.Write("WAVE"u8);
        w.Write("fmt "u8); w.Write(16);
        w.Write((short)format); w.Write((short)1); w.Write(44100);
        w.Write(44100 * bits / 8); w.Write((short)(bits / 8)); w.Write((short)bits);
        w.Write("data"u8); w.Write(data.Length); w.Write(data);
        w.Flush();
        return ms.ToArray();
    }

    [TestMethod]
    public void LowerVolumeIsQuieter()
    {
        int full = Peak16(Tones.BuildTone(880, 80, 100));
        int half = Peak16(Tones.BuildTone(880, 80, 50));
        Assert.IsTrue(full > 15000, "full volume should be audible, was " + full);
        Assert.AreEqual(full / 4.0, half, 10);
        Assert.AreEqual(0, Peak16(Tones.BuildTone(880, 80, 0)));
    }

    [TestMethod]
    [DataRow(16, new byte[] { 0x40, 0x1F, 0xC0, 0xE0 }, new byte[] { 0xD0, 0x07, 0x30, 0xF8 })] // ±8000 -> ±2000
    [DataRow(24, new byte[] { 0x00, 0x00, 0x40, 0x00, 0x00, 0xC0 }, new byte[] { 0x00, 0x00, 0x10, 0x00, 0x00, 0xF0 })]
    [DataRow(8, new byte[] { 228, 28, 128 }, new byte[] { 153, 103, 128 })]
    public void ScalesSamplesAndKeepsTheHeader(int bits, byte[] input, byte[] expected)
    {
        byte[] source = Wav(bits, 1, input);
        byte[] scaled = Tones.ScaleWav(source, 50)!;
        CollectionAssert.AreEqual(source[..44], scaled[..44]);
        CollectionAssert.AreEqual(expected, scaled[44..]);
    }

    [TestMethod]
    public void Scales32BitSounds()
    {
        byte[] f = Tones.ScaleWav(Wav(32, 3, BitConverter.GetBytes(-0.8f)), 50)!;
        Assert.AreEqual(-0.2f, BitConverter.ToSingle(f, 44), 0.0001f);
        byte[] i = Tones.ScaleWav(Wav(32, 1, BitConverter.GetBytes(int.MinValue)), 50)!;
        Assert.AreEqual(int.MinValue / 4, BitConverter.ToInt32(i, 44));
    }

    [TestMethod]
    public void OverstatedSizesAreCutToTheRealLength()
    {
        byte[] wav = Wav(16, 1, new byte[8]);
        BitConverter.TryWriteBytes(wav.AsSpan(4), 0x7FFFFFFFu);
        BitConverter.TryWriteBytes(wav.AsSpan(40), 0x7FFFFFFFu);
        byte[] scaled = Tones.ScaleWav(wav, 50)!;
        Assert.AreEqual(scaled.Length - 8, BitConverter.ToInt32(scaled, 4));
        Assert.AreEqual(8, BitConverter.ToInt32(scaled, 40));
    }

    [TestMethod]
    public void RefusesWhatItCannotScale()
    {
        Assert.IsNull(Tones.ScaleWav(Wav(4, 2, new byte[8]), 50), "compressed");
        Assert.IsNull(Tones.ScaleWav(Wav(64, 3, new byte[8]), 50), "64-bit float");
        Assert.IsNull(Tones.ScaleWav(Array.Empty<byte>(), 50));
        Assert.IsNull(Tones.ScaleWav(new byte[64], 50));
        Assert.IsNull(Tones.ScaleWav(Wav(16, 1, new byte[4])[..40], 50), "truncated");
    }
}
