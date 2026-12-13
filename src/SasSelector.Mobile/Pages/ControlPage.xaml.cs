using System.ComponentModel;
using SasSelector.Mobile.ViewModels;

namespace SasSelector.Mobile.Pages;

public partial class ControlPage : ContentPage
{
    private readonly MobileAppViewModel _vm;

    public ControlPage(MobileAppViewModel vm)
    {
        SasSelector.Mobile.Services.PerfTrace.Mark("ControlPage ctor: begin");
        InitializeComponent();
        SasSelector.Mobile.Services.PerfTrace.Mark("ControlPage ctor: InitializeComponent done");
        _vm = vm;
        BindingContext = vm;
        SasSelector.Mobile.Services.PerfTrace.Mark("ControlPage ctor: BindingContext set");

        // The GraphicsView draws the needle with the artwork geometry; repaint when the angle moves.
        vm.PropertyChanged += OnViewModelPropertyChanged;

        // Deck sizing rules are derived from the width (see DeckMetrics) so every device/DPI gets the
        // same proportions without clipping.
        SizeChanged += OnPageSizeChanged;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        SasSelector.Mobile.Services.PerfTrace.Mark("ControlPage.OnAppearing: begin");
        await _vm.InitializeAsync();
        SasSelector.Mobile.Services.PerfTrace.Mark("ControlPage.OnAppearing: InitializeAsync done");

        if (Width > 0)
            _vm.ApplyDeckMetrics(Width);

        _vm.StartVu();
        VuGraphics.Invalidate();
        SasSelector.Mobile.Services.PerfTrace.Mark("ControlPage.OnAppearing: VU started");

        // Breadcrumb for the first free UI-thread tick (= first frame actually drawn).
        Dispatcher.Dispatch(() => SasSelector.Mobile.Services.PerfTrace.Mark("first idle tick (frame drawn)"));
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        _vm.StopVu();
    }

    private void OnPageSizeChanged(object? sender, EventArgs e)
    {
        // Only width matters for the deck rules; reacting to height changes caused a layout re-entry loop.
        if (Width > 0)
            _vm.ApplyDeckMetrics(Width);

        _lastLayoutChange = DateTimeOffset.UtcNow;

        // Rotation / split-screen while the panel is open: keep it open and re-anchor to the VU meter.
        if (_vm.ShowMediaSheet)
        {
            UpdateSheetHeight();
            MediaSheetPanel.TranslationY = 0;
            MediaSheetScrim.Opacity = 1;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MobileAppViewModel.VuAngle))
            VuGraphics.Invalidate();
    }

    // Sliders only fire once the finger lifts - seeking on every intermediate value would hammer
    // the player. The poll is paused in between so it cannot fight the thumb.
    private void OnMediaSeekDragStarted(object? sender, EventArgs e) => _vm.BeginMediaSeek();

    private void OnMediaSeekDragCompleted(object? sender, EventArgs e)
    {
        _vm.EndMediaSeek();

        if (sender is Slider slider)
            _vm.MediaSeekCommand.Execute(slider.Value);
    }

    // ----- Media panel (slide-up) -----

    private const int SheetAnimationMs = 260;

    /// <summary>Rotation / split-screen also re-lays out the panel; a close request within this window
    /// is treated as a side effect of the layout change, not a user gesture.</summary>
    private static readonly TimeSpan LayoutSettleWindow = TimeSpan.FromMilliseconds(500);

    private DateTimeOffset _lastLayoutChange = DateTimeOffset.MinValue;

    private async void OnMediaBarTapped(object? sender, TappedEventArgs e) => await OpenMediaSheetAsync();

    private async void OnMediaSheetScrimTapped(object? sender, TappedEventArgs e) => await CloseMediaSheetAsync();

    private async void OnMediaSheetSwipeDown(object? sender, SwipedEventArgs e) => await CloseMediaSheetAsync();

    private async Task OpenMediaSheetAsync()
    {
        if (_vm.ShowMediaSheet)
            return;

        // The panel's top edge must sit just under the VU meter, so measure from the unscrolled deck.
        if (DeckScroll is not null)
            await DeckScroll.ScrollToAsync(0, 0, false);

        UpdateSheetHeight();

        // Start below the screen edge, then slide in (no layout pass needed for the start position).
        MediaSheetPanel.TranslationY = _vm.SheetHeight + 40;
        MediaSheetScrim.Opacity = 0;
        _vm.SetMediaSheetOpen(true);

        await Task.WhenAll(
            MediaSheetPanel.TranslateToAsync(0, 0, SheetAnimationMs, Easing.CubicOut),
            MediaSheetScrim.FadeToAsync(1, 200));
    }

    private async Task CloseMediaSheetAsync()
    {
        if (!_vm.ShowMediaSheet)
            return;

        // Ignore closes that are just a side effect of a layout change (rotation, split screen).
        if (DateTimeOffset.UtcNow - _lastLayoutChange < LayoutSettleWindow)
            return;

        double distance = MediaSheetPanel.Height > 0 ? MediaSheetPanel.Height : _vm.SheetHeight + 40;

        await Task.WhenAll(
            MediaSheetPanel.TranslateToAsync(0, distance, SheetAnimationMs, Easing.CubicIn),
            MediaSheetScrim.FadeToAsync(0, 180));

        _vm.SetMediaSheetOpen(false);
    }

    /// <summary>Panel height = page height − VU bottom, so the sheet's top edge lands under the meter.</summary>
    private void UpdateSheetHeight()
    {
        if (Height <= 0)
            return;

        double vuBottom = MeasureVuBottom();
        double height = Height - vuBottom;
        _vm.SheetHeight = Math.Clamp(height, 320, Math.Max(340, Height - 120));
    }

    /// <summary>VU bezel bottom in page coordinates (walks up the visual tree, honours the scroll offset).</summary>
    private double MeasureVuBottom()
    {
        double contentY = 0;
        VisualElement? element = VuGraphics;
        while (element is not null && element != DeckScroll)
        {
            contentY += element.Y;
            element = element.Parent as VisualElement;
        }

        double scrollTop = DeckScroll?.Y ?? 0;
        double scrollOffset = DeckScroll?.ScrollY ?? 0;
        double vuHeight = VuGraphics.Height > 0 ? VuGraphics.Height : 0;

        return scrollTop + contentY - scrollOffset + vuHeight + 8;
    }
}
