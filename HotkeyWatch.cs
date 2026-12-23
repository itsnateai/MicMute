namespace MicMute;

/// <summary>
/// Makes sure one press of a hotkey acts once when both the registered hotkey
/// and the full-screen key poll can see it. Whichever sees a press first claims it.
/// </summary>
internal sealed class HotkeyWatch(uint vk, uint mods)
{
    public readonly uint Vk = vk;
    public readonly uint Mods = mods;

    private bool _down;
    private bool _claimed;
    private bool _hotkeySeen;

    /// <summary>The poll is starting. A key that is already held isn't a new press.</summary>
    public void StartPolling(bool keyDown) => _down = _claimed = _hotkeySeen = keyDown;

    /// <summary>One poll sample. True if this is a press nobody has acted on.</summary>
    public bool Poll(bool keyDown, Func<bool> modifiersMatch)
    {
        bool wasDown = _down;
        _down = keyDown;
        if (!keyDown)
        {
            _claimed = _hotkeySeen = false;
            return false;
        }
        if (wasDown || _claimed || !modifiersMatch())
            return false;
        _claimed = true;
        return true;
    }

    /// <summary>The registered hotkey fired. True if the poll hasn't acted on this press.</summary>
    public bool Hotkey()
    {
        // Windows sends one of these per press (MOD_NOREPEAT). So a second one is a
        // new press, even if the poll was too slow to see the key come up between.
        bool handledByPoll = _claimed && !_hotkeySeen;
        _claimed = _hotkeySeen = true;
        return !handledByPoll;
    }
}
