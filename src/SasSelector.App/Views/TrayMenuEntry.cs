namespace SasSelector.App.Views;

public enum TrayMenuEntryKind
{
    Item,
    Separator,
    Header
}

/// <summary>
/// Plain description of one tray menu row. The tray menus used to be WPF <c>MenuItem</c> trees, but a
/// tray-owned <c>ContextMenu</c> relies on popup focus/capture juggling (sub menu popups, P/Invoke
/// dismissal watchdogs), which kept closing the menu while the user picked "Amp/Source/Speaker 전환".
/// The menu is now rendered by <see cref="TrayMenuWindow"/> and this type only carries the content.
/// </summary>
public sealed class TrayMenuEntry
{
    public required TrayMenuEntryKind Kind { get; init; }

    /// <summary>Row label. Also used as the expansion key of a sub menu.</summary>
    public string Text { get; init; } = string.Empty;

    public string? ToolTip { get; init; }

    public bool IsChecked { get; init; }

    public bool IsEnabled { get; init; } = true;

    public bool IsBold { get; init; }

    /// <summary>Action executed on click (never called for headers, separators or disabled rows).</summary>
    public Action? Invoke { get; init; }

    /// <summary>
    /// False keeps the menu open after the click so several ports can be switched in a row
    /// (this was impossible with the old popup sub menus).
    /// </summary>
    public bool CloseOnClick { get; init; } = true;

    /// <summary>Sub menu rows; rendered as an expandable panel inside the same window.</summary>
    public IReadOnlyList<TrayMenuEntry> Children { get; init; } = [];

    public bool HasChildren => Kind == TrayMenuEntryKind.Item && Children.Count > 0;

    public static TrayMenuEntry SeparatorEntry() => new() { Kind = TrayMenuEntryKind.Separator };

    public static TrayMenuEntry HeaderEntry(string text) => new()
    {
        Kind = TrayMenuEntryKind.Header,
        Text = text,
        IsEnabled = false
    };

    public static TrayMenuEntry Action(
        string text,
        Action? invoke,
        bool isChecked = false,
        bool isEnabled = true,
        bool isBold = false,
        string? toolTip = null,
        bool closeOnClick = true) => new()
    {
        Kind = TrayMenuEntryKind.Item,
        Text = text,
        Invoke = invoke,
        IsChecked = isChecked,
        IsEnabled = isEnabled,
        IsBold = isBold,
        ToolTip = toolTip,
        CloseOnClick = closeOnClick
    };

    public static TrayMenuEntry Submenu(
        string text,
        IReadOnlyList<TrayMenuEntry> children,
        bool isEnabled = true,
        string? toolTip = null) => new()
    {
        Kind = TrayMenuEntryKind.Item,
        Text = text,
        Children = children,
        IsEnabled = isEnabled,
        ToolTip = toolTip,
        // Clicking the header only expands/collapses the panel - the window stays open.
        CloseOnClick = false
    };
}
