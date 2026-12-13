using System.Windows.Input;

namespace SasSelector.Mobile.Controls;

/// <summary>
/// One rack lamp tile: lamp artwork (lamp_on / lamp_off) + slot code + label, with tap and optional
/// long-press commands. Fixed row heights (lamp / slot / title) keep the tile independent of image
/// loading and font scaling, which used to clip the labels inside the group panel.
/// </summary>
/// <remarks>
/// Input is owned by <see cref="LampTouchInput"/> on Android (tap + long press from the platform touch
/// stream); elsewhere the MAUI tap recognizer is used and the platform adds a long press.
/// </remarks>
public partial class LampTile : ContentView
{
private bool _longPressHandled;
private bool _inputAttached;
private bool _applyQueued;
private string? _appliedSource;

public LampTile()
{
InitializeComponent();
Apply();
}

public static readonly BindableProperty TitleProperty = BindableProperty.Create(
nameof(Title), typeof(string), typeof(LampTile), string.Empty,
propertyChanged: (b, _, _) => ((LampTile)b).ScheduleApply());

public static readonly BindableProperty SlotCodeProperty = BindableProperty.Create(
nameof(SlotCode), typeof(string), typeof(LampTile), string.Empty,
propertyChanged: (b, _, _) => ((LampTile)b).ScheduleApply());

public static readonly BindableProperty IsSelectedProperty = BindableProperty.Create(
nameof(IsSelected), typeof(bool), typeof(LampTile), false,
propertyChanged: (b, _, _) => ((LampTile)b).ScheduleApply());

public static readonly BindableProperty IsTileEnabledProperty = BindableProperty.Create(
nameof(IsTileEnabled), typeof(bool), typeof(LampTile), true,
propertyChanged: (b, _, _) => ((LampTile)b).ScheduleApply());

public static readonly BindableProperty AccentColorProperty = BindableProperty.Create(
nameof(AccentColor), typeof(Color), typeof(LampTile), Colors.Orange,
propertyChanged: (b, _, _) => ((LampTile)b).ScheduleApply());

public static readonly BindableProperty LampSizeProperty = BindableProperty.Create(
nameof(LampSize), typeof(double), typeof(LampTile), 56d,
propertyChanged: (b, _, _) => ((LampTile)b).ScheduleApply());

public static readonly BindableProperty SlotFontProperty = BindableProperty.Create(
nameof(SlotFont), typeof(double), typeof(LampTile), 9.5d,
propertyChanged: (b, _, _) => ((LampTile)b).ScheduleApply());

public static readonly BindableProperty TitleFontProperty = BindableProperty.Create(
nameof(TitleFont), typeof(double), typeof(LampTile), 11d,
propertyChanged: (b, _, _) => ((LampTile)b).ScheduleApply());

public static readonly BindableProperty CommandProperty = BindableProperty.Create(
nameof(Command), typeof(ICommand), typeof(LampTile));

public static readonly BindableProperty CommandParameterProperty = BindableProperty.Create(
nameof(CommandParameter), typeof(object), typeof(LampTile));

public static readonly BindableProperty LongPressCommandProperty = BindableProperty.Create(
nameof(LongPressCommand), typeof(ICommand), typeof(LampTile));

public static readonly BindableProperty OnImageSourceProperty = BindableProperty.Create(
nameof(OnImageSource), typeof(string), typeof(LampTile), "lamp_on.png",
propertyChanged: (b, _, _) => ((LampTile)b).ScheduleApply());

/// <summary>Artwork shown while selected (chain favourites use the green glowing button).</summary>
public string OnImageSource
{
get => (string)GetValue(OnImageSourceProperty);
set => SetValue(OnImageSourceProperty, value);
}

public static readonly BindableProperty LongPressCommandParameterProperty = BindableProperty.Create(
nameof(LongPressCommandParameter), typeof(object), typeof(LampTile));
/// <summary>Main label (alias / chain name).</summary>
public string Title
{
get => (string)GetValue(TitleProperty);
set => SetValue(TitleProperty, value);
}

/// <summary>Hardware slot tag drawn above the label (IN 1 / AMP 2 / SPK A / CHAIN 1).</summary>
public string SlotCode
{
get => (string)GetValue(SlotCodeProperty);
set => SetValue(SlotCodeProperty, value);
}

public bool IsSelected
{
get => (bool)GetValue(IsSelectedProperty);
set => SetValue(IsSelectedProperty, value);
}

public bool IsTileEnabled
{
get => (bool)GetValue(IsTileEnabledProperty);
set => SetValue(IsTileEnabledProperty, value);
}

/// <summary>Lit-lamp accent (amber for ports, green for chain favourites).</summary>
public Color AccentColor
{
get => (Color)GetValue(AccentColorProperty);
set => SetValue(AccentColorProperty, value);
}

/// <summary>Square lamp artwork size in DIP (from <see cref="DeckMetrics"/>).</summary>
public double LampSize
{
get => (double)GetValue(LampSizeProperty);
set => SetValue(LampSizeProperty, value);
}

public double SlotFont
{
get => (double)GetValue(SlotFontProperty);
set => SetValue(SlotFontProperty, value);
}

public double TitleFont
{
get => (double)GetValue(TitleFontProperty);
set => SetValue(TitleFontProperty, value);
}

public ICommand? Command
{
get => (ICommand?)GetValue(CommandProperty);
set => SetValue(CommandProperty, value);
}

public object? CommandParameter
{
get => GetValue(CommandParameterProperty);
set => SetValue(CommandParameterProperty, value);
}

public ICommand? LongPressCommand
{
get => (ICommand?)GetValue(LongPressCommandProperty);
set => SetValue(LongPressCommandProperty, value);
}

public object? LongPressCommandParameter
{
get => GetValue(LongPressCommandParameterProperty);
set => SetValue(LongPressCommandParameterProperty, value);
}
protected override void OnHandlerChanged()
{
base.OnHandlerChanged();
AttachInput();
}

private void AttachInput()
{
if (_inputAttached)
return;

// Android: the platform touch stream owns tap + long press (pointer gestures do not see touches).
bool platformOwnsTap = LampTouchInput.Attach(this, OnTap, OnLongPress);
if (!platformOwnsTap)
{
var tap = new TapGestureRecognizer();
tap.Tapped += (_, _) => OnTap();
GestureRecognizers.Add(tap);
}

_inputAttached = true;
}

private void OnTap()
{
if (_longPressHandled)
{
_longPressHandled = false;
return;
}

try
{
HapticFeedback.Default.Perform(HapticFeedbackType.Click);
}
catch
{
}

Execute(Command, CommandParameter);
}

private void OnLongPress()
{
if (LongPressCommand is null)
return;

_longPressHandled = true;
Execute(LongPressCommand, LongPressCommandParameter);
}

private void Execute(ICommand? command, object? parameter)
{
if (command is null || !IsTileEnabled)
return;

if (command.CanExecute(parameter))
command.Execute(parameter);
}


/// <summary>
/// Coalesces the many property-changed callbacks fired during XAML inflation into ONE apply on the
/// next dispatcher tick. Applying per property invalidated the whole page measure hundreds of times,
/// which is what made the first layout take tens of seconds on Android.
/// </summary>
private void ScheduleApply()
{
if (_applyQueued)
return;

_applyQueued = true;

var dispatcher = Dispatcher;
if (dispatcher is null)
{
_applyQueued = false;
Apply();
return;
}

dispatcher.Dispatch(() =>
{
_applyQueued = false;
Apply();
});
}
private void Apply()
{
if (LampImage is null || RootGrid is null)
return;

// DIAG: only the image is sized. Setting WidthRequest/HeightRequest on the tile itself while the
// parent grid was measuring re-entered layout and pinned the UI thread at 100% CPU for ~23s.
double lamp = Math.Clamp(LampSize <= 0 ? 56 : LampSize, 32, 96);
LampImage.WidthRequest = lamp;
LampImage.HeightRequest = lamp;

// One image: swap the artwork instead of stacking two Image views.
string source = IsSelected
? (string.IsNullOrWhiteSpace(OnImageSource) ? "lamp_on.png" : OnImageSource)
: "lamp_off.png";

if (!string.Equals(source, _appliedSource, StringComparison.Ordinal))
{
_appliedSource = source;
LampImage.Source = ImageSource.FromFile(source);
}

// Slot code and alias go to accessibility only (Windows rack parity).
var description = string.IsNullOrWhiteSpace(Title) ? SlotCode : SlotCode + ' ' + Title;
SemanticProperties.SetDescription(this, description);

Opacity = IsTileEnabled ? 1 : 0.32;
}

private static Color TryResource(string key, Color fallback) =>
Application.Current?.Resources.TryGetValue(key, out var value) == true && value is Color color
? color
: fallback;
}
