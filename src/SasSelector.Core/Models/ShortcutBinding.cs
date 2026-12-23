namespace SasSelector.Core.Models;

public enum ShortcutAction
{
    PowerToggle,
    PowerOn,
    PowerOff,
    Source1,
    Source2,
    Source3,
    SourceNext,
    Amp1,
    Amp2,
    Amp3,
    AmpNext,
    SpeakerA,
    SpeakerB,
    SpeakerC,
    SpeakerNext,
    SubwooferToggle,
    ShowCurrentChain,
    ShowHideWindow,
    ApplyProfile,
    RadioPanelToggle,
    RadioPlayToggle,
    RadioPreset1,
    RadioPreset2,
    RadioPreset3,
    RadioPreset4,
    RadioPreset5,
    RadioPreset6
}

[Flags]
public enum KeyModifiers
{
    None = 0,
    Alt = 1,
    Control = 2,
    Shift = 4,
    Win = 8
}

public sealed class ShortcutBinding
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public ShortcutAction Action { get; set; }
    public Guid? ProfileId { get; set; }
    public KeyModifiers Modifiers { get; set; }
    public int VirtualKey { get; set; }
    public bool Enabled { get; set; } = true;

    public bool IsAssigned => Enabled && VirtualKey != 0;

    public ShortcutBinding Clone() => new()
    {
        Id = Id,
        Action = Action,
        ProfileId = ProfileId,
        Modifiers = Modifiers,
        VirtualKey = VirtualKey,
        Enabled = Enabled
    };

    public string FormatKeyCombo()
    {
        if (VirtualKey == 0)
            return "설정 안 됨";

        var parts = new List<string>(5);
        if (Modifiers.HasFlag(KeyModifiers.Control)) parts.Add("Ctrl");
        if (Modifiers.HasFlag(KeyModifiers.Alt)) parts.Add("Alt");
        if (Modifiers.HasFlag(KeyModifiers.Shift)) parts.Add("Shift");
        if (Modifiers.HasFlag(KeyModifiers.Win)) parts.Add("Win");
        parts.Add(FormatVirtualKey(VirtualKey));
        return string.Join(" + ", parts);
    }

    public static string FormatVirtualKey(int vk) => vk switch
    {
        >= 0x30 and <= 0x39 => ((char)vk).ToString(),
        >= 0x41 and <= 0x5A => ((char)vk).ToString(),
        >= 0x70 and <= 0x87 => $"F{vk - 0x6F}",
        >= 0x60 and <= 0x69 => $"Num{vk - 0x60}",
        0x20 => "Space",
        0x09 => "Tab",
        0x0D => "Enter",
        0x1B => "Esc",
        0x25 => "Left",
        0x26 => "Up",
        0x27 => "Right",
        0x28 => "Down",
        0x2D => "Insert",
        0x2E => "Delete",
        0x24 => "Home",
        0x23 => "End",
        0x21 => "PageUp",
        0x22 => "PageDown",
        0xC0 => "`",
        0xBD => "-",
        0xBB => "=",
        0xDB => "[",
        0xDD => "]",
        0xDC => "\\",
        0xBA => ";",
        0xDE => "'",
        0xBC => ",",
        0xBE => ".",
        0xBF => "/",
        _ => $"VK(0x{vk:X2})"
    };
}
