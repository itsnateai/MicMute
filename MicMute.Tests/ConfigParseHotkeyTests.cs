namespace MicMute.Tests;

[TestClass]
public class ConfigParseHotkeyTests
{
    // ── Modifier prefix decoding ─────────────────────────────────────────

    [TestMethod]
    public void EmptyOrNull_Rejected()
    {
        Assert.IsFalse(Config.ParseHotkey("", out _, out _));
        Assert.IsFalse(Config.ParseHotkey(null!, out _, out _));
    }

    [TestMethod]
    public void ModifierPlusLetter_Parses()
    {
        Assert.IsTrue(Config.ParseHotkey("#^+a", out uint mods, out uint vk));
        // Win | Ctrl | Shift bits should all be set; NOREPEAT also set.
        Assert.AreEqual((uint)'A', vk);
        Assert.IsTrue((mods & NativeMethods.MOD_WIN) != 0);
        Assert.IsTrue((mods & NativeMethods.MOD_CONTROL) != 0);
        Assert.IsTrue((mods & NativeMethods.MOD_SHIFT) != 0);
        Assert.IsTrue((mods & NativeMethods.MOD_NOREPEAT) != 0);
    }

    [TestMethod]
    public void AltOnlyModifier_Parses()
    {
        Assert.IsTrue(Config.ParseHotkey("!a", out uint mods, out uint vk));
        Assert.AreEqual((uint)'A', vk);
        Assert.IsTrue((mods & NativeMethods.MOD_ALT) != 0);
        Assert.IsTrue((mods & NativeMethods.MOD_WIN) == 0);
    }

    // ── Bare-key gate (the v2.1.6 tightening) ────────────────────────────

    [TestMethod]
    public void BareLetter_RejectedWhenAllowBareFalse()
    {
        // Without a modifier and without allowBare, plain letters must fail —
        // they would silently hijack a generic key globally otherwise.
        Assert.IsFalse(Config.ParseHotkey("a", out _, out _));
    }

    [TestMethod]
    public void BareLetter_AcceptedWhenAllowBareTrue()
    {
        Assert.IsTrue(Config.ParseHotkey("a", out _, out uint vk, allowBare: true));
        Assert.AreEqual((uint)'A', vk);
    }

    [TestMethod]
    public void BareFunctionKey_AcceptedEvenWhenAllowBareFalse()
    {
        // F1-F24 are allowed bare per the polling-path comment.
        Assert.IsTrue(Config.ParseHotkey("F1", out _, out uint vk));
        Assert.AreEqual(0x70u, vk); // VK_F1
    }

    [TestMethod]
    public void ModifierPrefixOnly_NoKey_Rejected()
    {
        // "#" or "^" alone — no key name follows, KeyNameToVk returns 0.
        Assert.IsFalse(Config.ParseHotkey("#", out _, out _));
        Assert.IsFalse(Config.ParseHotkey("^!+", out _, out _));
    }

    [TestMethod]
    public void UnknownKey_Rejected()
    {
        Assert.IsFalse(Config.ParseHotkey("#^totally-not-a-key", out _, out _));
    }

    // ── Mouse-button PTT bindings (XButton1/XButton2/MButton) ────────────
    // Mouse buttons work only on the polling PTT path: GetAsyncKeyState
    // reports their live state, but RegisterHotKey never posts WM_HOTKEY
    // for them. So they parse when allowBare is set (PTT) and are rejected
    // otherwise (Toggle/Deafen), even with a modifier prefix.

    [TestMethod]
    public void MouseXButton1_AcceptedOnPttPath()
    {
        Assert.IsTrue(Config.ParseHotkey("XButton1", out _, out uint vk, allowBare: true));
        Assert.AreEqual(0x05u, vk); // VK_XBUTTON1
    }

    [TestMethod]
    public void MouseXButton2_Maps()
    {
        Assert.IsTrue(Config.ParseHotkey("XButton2", out _, out uint vk, allowBare: true));
        Assert.AreEqual(0x06u, vk); // VK_XBUTTON2
    }

    [TestMethod]
    public void MouseMiddleButton_Maps()
    {
        Assert.IsTrue(Config.ParseHotkey("MButton", out _, out uint vk, allowBare: true));
        Assert.AreEqual(0x04u, vk); // VK_MBUTTON
    }

    [TestMethod]
    public void MouseButton_RejectedOnRegisterHotkeyPath()
    {
        // allowBare == false is the RegisterHotKey route (Toggle main hotkey,
        // Deafen). RegisterHotKey silently never fires for mouse VKs, so the
        // bind must fail loudly here instead.
        Assert.IsFalse(Config.ParseHotkey("XButton1", out _, out _));
    }

    [TestMethod]
    public void MouseButtonWithModifier_RejectedOnRegisterHotkeyPath()
    {
        // A modifier doesn't rescue a mouse button on the RegisterHotKey path —
        // RegisterHotKey still won't fire, so reject regardless of modifiers.
        Assert.IsFalse(Config.ParseHotkey("^XButton1", out _, out _));
    }

    [TestMethod]
    public void IsMouseHotkey_TrueForMouseBindings_FalseOtherwise()
    {
        Assert.IsTrue(Config.IsMouseHotkey("XButton1"));
        Assert.IsTrue(Config.IsMouseHotkey("^XButton2"));
        Assert.IsTrue(Config.IsMouseHotkey("MButton"));
        Assert.IsFalse(Config.IsMouseHotkey("^+a"));
        Assert.IsFalse(Config.IsMouseHotkey("F1"));
        Assert.IsFalse(Config.IsMouseHotkey(""));
    }

    [TestMethod]
    public void HotkeyToReadable_RendersMouseButtons()
    {
        Assert.AreEqual("Mouse X1 (Back)", Config.HotkeyToReadable("XButton1"));
        Assert.AreEqual("Mouse X2 (Forward)", Config.HotkeyToReadable("XButton2"));
        Assert.AreEqual("Middle Click", Config.HotkeyToReadable("MButton"));
    }
}
