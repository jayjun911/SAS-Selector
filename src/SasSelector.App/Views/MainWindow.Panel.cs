using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using SasSelector.App.ViewModels;

namespace SasSelector.App.Views;

/// <summary>
/// Panel-layout skins (radio.json "layout":"panel"): the whole face is one panel
/// image (radio-panel.jpg/png, 2220x448) and the controls are placed absolutely
/// over it in a 1110x224 coordinate space, following the Dan D'Agostino PLAN
/// artwork. The rack layout (existing XAML tree) is swapped out wholesale; the
/// preset list and the three popups are reparented so their bindings/handlers
/// keep working, and restored when a rack skin is selected again.
/// </summary>
public partial class MainWindow
{
    private Grid? _rackRoot;
    private Grid? _panelRoot;
    private bool _panelMode;

    private Canvas? _panelDialCanvas;
    private Grid? _panelDialHost;
    private Image? _panelDialImage;
    private Image? _panelNeedle;
    private RotateTransform? _knobHighlightRotate;
    private double _knobAngle;
    private bool _knobDragging;
    private double _knobLastAngle;

    private readonly List<(Popup Popup, Panel Parent, UIElement Target)> _movedPopups = [];

    // Live layout editing: %APPDATA%\SAS-Selector\panel-layout.json is watched;
    // saving it repositions/resizes the named panel elements immediately.
    private readonly Dictionary<string, FrameworkElement> _panelElements = [];
    private FileSystemWatcher? _layoutWatcher;
    private DispatcherTimer? _layoutDebounce;

    private void Register(string name, FrameworkElement el, double x, double y)
    {
        _panelElements[name] = el;
        Place(el, x, y);
    }

    private string PanelLayoutPath
    {
        get
        {
            var skin = ((DataContext as MainViewModel)?.SelectedRackSkin?.Id ?? "Dan Dagostino").Trim();
            foreach (var c in System.IO.Path.GetInvalidFileNameChars())
                skin = skin.Replace(c, '-');
            return System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "SAS-Selector", $"panel-layout.{skin}.json");
        }
    }

    private void StartPanelLayoutWatch()
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(PanelLayoutPath)!);
            // Migrate the old single layout file to this skin's file once.
            var legacy = System.IO.Path.Combine(
                System.IO.Path.GetDirectoryName(PanelLayoutPath)!, "panel-layout.json");
            if (!File.Exists(PanelLayoutPath) && File.Exists(legacy))
                File.Copy(legacy, PanelLayoutPath);
            if (!File.Exists(PanelLayoutPath))
                File.WriteAllText(PanelLayoutPath, DefaultPanelLayoutJson);
            else
            {
                var text = File.ReadAllText(PanelLayoutPath);
                if (!text.Contains("\"topVu\""))
                {
                    using var doc = JsonDocument.Parse(text);
                    var elements = new Dictionary<string, JsonElement>();
                    if (doc.RootElement.TryGetProperty("elements", out var els))
                        foreach (var prop in els.EnumerateObject())
                            elements[prop.Name] = prop.Value.Clone();
                    elements["topVu"] = JsonDocument.Parse("{\"x\":0,\"y\":0,\"width\":185,\"height\":150,\"scale\":1}").RootElement.Clone();
                    elements["topLogo"] = JsonDocument.Parse("{\"x\":0,\"y\":0,\"width\":100,\"height\":46,\"scale\":1}").RootElement.Clone();
                    File.WriteAllText(PanelLayoutPath,
                        JsonSerializer.Serialize(new { elements }, new JsonSerializerOptions { WriteIndented = true }));
                }
            }
        }
        catch { }
        ApplyPanelLayoutFile();
        if (_layoutWatcher is not null)
            return;
        _layoutDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _layoutDebounce.Tick += (_, _) => { _layoutDebounce.Stop(); ApplyPanelLayoutFile(); };
        try
        {
            _layoutWatcher = new FileSystemWatcher(System.IO.Path.GetDirectoryName(PanelLayoutPath)!, "panel-layout.*.json")
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName,
                EnableRaisingEvents = true,
            };
            _layoutWatcher.Changed += (_, _) => Dispatcher.BeginInvoke(() => { _layoutDebounce.Stop(); _layoutDebounce.Start(); });
            _layoutWatcher.Created += (_, _) => Dispatcher.BeginInvoke(() => { _layoutDebounce.Stop(); _layoutDebounce.Start(); });
            _layoutWatcher.Renamed += (_, _) => Dispatcher.BeginInvoke(() => { _layoutDebounce.Stop(); _layoutDebounce.Start(); });
        }
        catch { }
    }

    private void ApplyPanelLayoutFile()
    {
        try
        {
            if (!File.Exists(PanelLayoutPath))
                return;
            using var doc = JsonDocument.Parse(File.ReadAllText(PanelLayoutPath));
            if (!doc.RootElement.TryGetProperty("elements", out var elements))
                return;
            foreach (var prop in elements.EnumerateObject())
            {
                if (!_panelElements.TryGetValue(prop.Name, out var el))
                    continue;
                var v = prop.Value;
                if (v.TryGetProperty("x", out var x)) Canvas.SetLeft(el, x.GetDouble());
                if (v.TryGetProperty("y", out var y)) Canvas.SetTop(el, y.GetDouble());
                if (v.TryGetProperty("width", out var w)) el.Width = w.GetDouble();
                if (v.TryGetProperty("height", out var h)) el.Height = h.GetDouble();
                if (prop.Name == "power")
                {
                    if (v.TryGetProperty("offX", out var ox)) _powerOffX = ox.GetDouble();
                    if (v.TryGetProperty("offY", out var oy)) _powerOffY = oy.GetDouble();
                    if (_panelPowerImage is not null && DataContext is MainViewModel vm2 && !vm2.RadioPowerOn)
                        _panelPowerImage.Margin = new Thickness(_powerOffX, _powerOffY, -_powerOffX, -_powerOffY);
                }
                if (prop.Name == "dial")
                {
                    if (v.TryGetProperty("needleSize", out var nsz)) _dialNeedleSize = nsz.GetDouble();
                    if (v.TryGetProperty("needleY", out var ny)) _dialNeedleYOffset = ny.GetDouble();
                    if (v.TryGetProperty("needleGlow", out var ng) && _panelNeedle is not null)
                    {
                        double g = ng.GetDouble();
                        _panelNeedle.Effect = g > 0
                            ? new System.Windows.Media.Effects.DropShadowEffect
                            {
                                BlurRadius = g,
                                ShadowDepth = 0,
                                Opacity = 0.95,
                                Color = Color.FromRgb(0xFF, 0x3B, 0x1E),
                            }
                            : null;
                    }
                    if (_panelDialHost is not null) FitDialNeedle(_panelDialHost);
                }
                if (prop.Name == "vu")
                {
                    if (v.TryGetProperty("pivotX", out var px)) _vuPivotOffsetX = px.GetDouble();
                    if (v.TryGetProperty("pivotY", out var py)) _vuPivotOffsetY = py.GetDouble();
                    _fitVuNeedle?.Invoke();
                }
                if (v.TryGetProperty("scale", out var sc))
                    el.LayoutTransform = new ScaleTransform(sc.GetDouble(), sc.GetDouble());
                var textBlocks = new List<TextBlock>();
                if (el is TextBlock single) textBlocks.Add(single);
                else if (((el as Button)?.Content as Border)?.Child is TextBlock btnText) textBlocks.Add(btnText);
                else CollectTextBlocks(el, textBlocks);
                foreach (var tb in textBlocks)
                {
                    if ((prop.Name == "presets" || prop.Name == "dlna" || prop.Name == "country")
                        && Application.Current.Resources["SkinPresetFontFamily"] is FontFamily presetFont)
                        tb.FontFamily = presetFont;
                    if (v.TryGetProperty("fontSize", out var fs))
                        tb.FontSize = fs.GetDouble();
                    if (v.TryGetProperty("color", out var col)
                        && ColorConverter.ConvertFromString(col.GetString()) is Color color)
                        tb.Foreground = new SolidColorBrush(color);
                    if (v.TryGetProperty("glow", out var glow))
                    {
                        double g = glow.GetDouble();
                        tb.Effect = g > 0
                            ? new System.Windows.Media.Effects.DropShadowEffect
                            {
                                BlurRadius = g,
                                ShadowDepth = 0,
                                Opacity = 0.9,
                                Color = tb.Foreground is SolidColorBrush fb ? fb.Color : Colors.White,
                            }
                            : null;
                    }
                    if (v.TryGetProperty("align", out var al))
                        tb.TextAlignment = al.GetString()?.ToLowerInvariant() switch
                        {
                            "center" => TextAlignment.Center,
                            "right" => TextAlignment.Right,
                            _ => TextAlignment.Left,
                        };
                }
            }
            if (elements.TryGetProperty("topFrame", out var topFrame))
            {
                double fx = topFrame.TryGetProperty("x", out var fxe) ? fxe.GetDouble() : 0;
                double fy = topFrame.TryGetProperty("y", out var fye) ? fye.GetDouble() : 0;
                double xs = topFrame.TryGetProperty("xStretch", out var xse) ? xse.GetDouble() : 1.0;
                double col = topFrame.TryGetProperty("column", out var cole) ? cole.GetDouble() : 58;
                RootGrid.ColumnDefinitions[0].Width = new GridLength(col);
                RootGrid.ColumnDefinitions[2].Width = new GridLength(col);
                PanelFrameLeft.Width = PanelFrameRight.Width = 58 * xs;
                Panel.SetZIndex(PanelFrameLeft, 100);
                Panel.SetZIndex(PanelFrameRight, 100);
                PanelFrameLeft.RenderTransform = new TranslateTransform(fx, fy);
                PanelFrameRight.RenderTransform = new TranslateTransform(-fx, fy);
            }
            if (elements.TryGetProperty("moreFrame", out var moreFrame))
            {
                double mfx = moreFrame.TryGetProperty("x", out var mfxe) ? mfxe.GetDouble() : 0;
                double mfy = moreFrame.TryGetProperty("y", out var mfye) ? mfye.GetDouble() : 0;
                double mxs = moreFrame.TryGetProperty("xStretch", out var mxse) ? mxse.GetDouble() : 1.0;
                MoreFrameLeft.Width = MoreFrameRight.Width = 58 * mxs;
                MoreFrameLeft.RenderTransform = new TranslateTransform(mfx, mfy);
                MoreFrameRight.RenderTransform = new TranslateTransform(-mfx, mfy);
            }
            if (elements.TryGetProperty("moreText", out var moreText))
            {
                if (moreText.TryGetProperty("y", out var my)) _moreTextY = my.GetDouble();
                if (moreText.TryGetProperty("fontSize", out var mf)) _moreTextSize = mf.GetDouble();
                if (moreText.TryGetProperty("bold", out var mb)) _moreTextBold = mb.GetBoolean();
                if (moreText.TryGetProperty("glow", out var mg)) _moreTextGlow = mg.GetDouble();
                if (moreText.TryGetProperty("glowColor", out var mgc) &&
                    ColorConverter.ConvertFromString(mgc.GetString()) is Color gc)
                    _moreTextGlowColor = gc;
                SetMoreFont(Application.Current.Resources["SkinLabelFont"] as FontFamily);
            MoreStack.LayoutUpdated -= OnMoreLayoutUpdated;
            MoreStack.LayoutUpdated += OnMoreLayoutUpdated;
            }
            if (elements.TryGetProperty("topVu", out var topVu))
            {
                if (topVu.TryGetProperty("width", out var tw)) VuLeftHost.Width = VuRightHost.Width = tw.GetDouble();
                if (topVu.TryGetProperty("height", out var th)) VuLeftHost.Height = VuRightHost.Height = th.GetDouble();
                double tx = topVu.TryGetProperty("x", out var txx) ? txx.GetDouble() : 0;
                double ty = topVu.TryGetProperty("y", out var tyy) ? tyy.GetDouble() : 0;
                VuLeftHost.Margin = VuRightHost.Margin = new Thickness(tx, ty, -tx, -ty);
                double ts = topVu.TryGetProperty("scale", out var tsc) ? tsc.GetDouble() : 1;
                VuLeftHost.RenderTransformOrigin = VuRightHost.RenderTransformOrigin = new Point(0.5, 0.5);
                VuLeftHost.RenderTransform = VuRightHost.RenderTransform = new ScaleTransform(ts, ts);
                double nx = topVu.TryGetProperty("needleX", out var nxx) ? nxx.GetDouble() : 92.5;
                double ny = topVu.TryGetProperty("needleY", out var nyy) ? nyy.GetDouble() : 105.5;
                double nl = topVu.TryGetProperty("needleLength", out var nll) ? nll.GetDouble() : 62;
                double nw = topVu.TryGetProperty("needleWidth", out var nww) ? nww.GetDouble() : 1.6;
                double cap = topVu.TryGetProperty("capSize", out var cpp) ? cpp.GetDouble() : 6;
                foreach (var needle in new[] { TopNeedleLeft, TopNeedleRight })
                {
                    needle.Width = nw;
                    needle.Height = nl;
                    Canvas.SetLeft(needle, nx - nw / 2);
                    Canvas.SetTop(needle, ny - nl);
                }
                foreach (var capEl in new[] { TopCapLeft, TopCapRight })
                {
                    capEl.Width = capEl.Height = cap;
                    Canvas.SetLeft(capEl, nx - cap / 2);
                    Canvas.SetTop(capEl, ny - cap / 2);
                }
                // Needle artwork pivot (brass weight centre) at 511.5,798.5 of
                // 1024, tip 668.5px above pivot (same as Lily radio panel).
                double ns = nl / 668.5;
                double nMin = topVu.TryGetProperty("needleMinAngle", out var nmn) ? nmn.GetDouble() : -48;
                double nMax = topVu.TryGetProperty("needleMaxAngle", out var nmx) ? nmx.GetDouble() : 48;
                foreach (var (needleImg, angleProp) in new[]
                {
                    (TopNeedleImageLeft, nameof(MainViewModel.VuLeftAngle)),
                    (TopNeedleImageRight, nameof(MainViewModel.VuRightAngle)),
                })
                {
                    if (needleImg.RenderTransform is RotateTransform rotate)
                        BindingOperations.SetBinding(rotate, RotateTransform.AngleProperty,
                            new Binding(angleProp)
                            {
                                Converter = new ClampAngleConverter { Min = nMin, Max = nMax },
                            });
                    needleImg.Width = 1024 * ns;
                    needleImg.Height = 1024 * ns;
                    Canvas.SetLeft(needleImg, nx - 511.5 * ns);
                    Canvas.SetTop(needleImg, ny - 798.5 * ns);
                }
            }
            if (elements.TryGetProperty("topLogo", out var topLogo))
            {
                if (topLogo.TryGetProperty("width", out var lw)) RackLogoImage.Width = lw.GetDouble();
                if (topLogo.TryGetProperty("height", out var lh))
                {
                    RackLogoImage.Height = lh.GetDouble();
                    TopLogoHost.RowDefinitions[0].Height = new GridLength(Math.Min(lh.GetDouble(), 90));
                }
                double lx = topLogo.TryGetProperty("x", out var lxx) ? lxx.GetDouble() : 0;
                double ly = topLogo.TryGetProperty("y", out var lyy) ? lyy.GetDouble() : 0;
                RackLogoImage.Margin = new Thickness(lx, ly, -lx, -ly);
                double ls = topLogo.TryGetProperty("scale", out var lsc) ? lsc.GetDouble() : 1;
                RackLogoImage.RenderTransformOrigin = new Point(0.5, 0.5);
                RackLogoImage.RenderTransform = new ScaleTransform(ls, ls);
            }
            PositionPanelNeedle();
        }
        catch { /* mid-save or invalid JSON: keep current layout */ }
    }

    private const string DefaultPanelLayoutJson = """
        {
          "_comment": "Panel skin live layout. Edit numbers and save: the app applies them immediately. Coordinates are in the 1110x224 panel space. x/y = top-left, width/height = size, scale = uniform scale for any element (1 = 100%, 0.5 = half, 1.1 = +10%), fontSize/color/glow = text.",
          "elements": {
            "logo":        { "x": 930, "y": -38, "width": 118, "height": 200, "scale": 1.04 },
            "vu":          { "x": 90, "y": -12, "width": 144, "height": 144, "scale": 1.7, "pivotX": 0.5, "pivotY": 1.8 },
            "dial":        { "x": 370, "y": 38, "width": 800, "height": 90, "scale": 1.22, "needleSize": 0.81, "needleY": -12, "needleGlow": 0 },
            "display":     { "x": 365, "y": 99, "width": 478, "height": 50, "scale": 0.915 },
            "displayText": { "x": 411, "y": 116, "width": 252, "height": 36, "fontSize": 17, "color": "#e3b399" },
            "dlna":        { "x": 634, "y": 108, "width": 54, "height": 26, "fontSize": 9, "color": "#808570", "glow": 0 },
            "country":     { "x": 693, "y": 108, "width": 54, "height": 26, "fontSize": 10, "color": "#808570", "glow": 0 },
            "gear":        { "x": 765, "y": 111, "width": 20, "height": 20 },
            "knobLabel":   { "x": 8300, "y": 100, "width": 95, "height": 100, "scale": 1.2 },
            "knob":        { "x": 825, "y": 123, "width": 66, "height": 66, "scale": 1.25 },
            "stepLabel":   { "x": 833, "y": 100, "width": 98, "height": 30, "scale": 0.7 },
            "stepLeft":    { "x": 805, "y": 153, "width": 33, "height": 66, "scale": 0.4 },
            "stepRight":   { "x": 914, "y": 153, "width": 33, "height": 66, "scale": 0.4 },
            "power":       { "x": 970, "y": 145, "width": 46, "height": 46, "offX": 0, "offY": 1.7 },
            "powerLamp":   { "x": 990, "y": 142, "width": 7, "height": 7 },
            "presets":     { "x": 364, "y": 150, "scale": 0.74, "fontSize": 13, "color": "#808570", "glow": 0 },
            "topVu":       { "x": 0, "y": 0, "width": 185, "height": 150, "scale": 1, "needleX": 92.5, "needleY": 105.5, "needleLength": 62, "needleWidth": 1.6, "capSize": 6 },
            "topLogo":     { "x": 0, "y": 0, "width": 100, "height": 46, "scale": 1 }
          }
        }
        """;


    private void AddPressEffect(Button button)
    {
        button.RenderTransformOrigin = new Point(0.5, 0.5);
        var scale = new ScaleTransform(1, 1);
        button.RenderTransform = scale;
        button.PreviewMouseLeftButtonDown += (_, _) =>
        {
            PlayRadioSound("dim-up.wav");
            scale.ScaleX = scale.ScaleY = 0.94;
            button.Opacity = 0.85;
        };
        button.PreviewMouseLeftButtonUp += (_, _) =>
        {
            scale.ScaleX = scale.ScaleY = 1;
            button.Opacity = 1;
        };
        button.MouseLeave += (_, _) =>
        {
            scale.ScaleX = scale.ScaleY = 1;
            button.Opacity = 1;
        };
    }

    private static void CollectTextBlocks(DependencyObject parent, List<TextBlock> into)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is TextBlock tb) into.Add(tb);
            else CollectTextBlocks(child, into);
        }
    }

    private static void MakeTransparent(Button button)
    {
        button.Background = Brushes.Transparent;
        button.BorderThickness = new Thickness(0);
        if (button.Content is Border border)
        {
            border.Background = Brushes.Transparent;
            border.BorderThickness = new Thickness(0);
        }
    }

    private sealed class ClampAngleConverter : IValueConverter
    {
        public double Min { get; set; } = -48;
        public double Max { get; set; } = 48;
        public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
            => value is double angle ? Math.Clamp(angle, Min, Max) : 0.0;
        public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture)
            => throw new NotSupportedException();
    }

    private bool IsPanelSkin =>
        Application.Current.Resources["SkinLayoutPanel"] is true;

    private double _moreTextY = 6;
    private double _moreTextSize = 11;
    private bool _moreTextBold;
    private double _moreTextGlow;
    private Color _moreTextGlowColor = Colors.Black;

    private bool _applyingMoreFont;

    private void OnMoreLayoutUpdated(object? sender, EventArgs e)
    {
        if (_applyingMoreFont || !IsPanelSkin) return;
        _applyingMoreFont = true;
        try { SetMoreFont(Application.Current.Resources["SkinLabelFont"] as FontFamily); }
        finally { _applyingMoreFont = false; }
    }

    private void SetMoreFont(FontFamily? font)
    {
        void Walk(DependencyObject node)
        {
            if (node is TextBlock tb)
            {
                if (font is null) tb.ClearValue(TextBlock.FontFamilyProperty);
                else tb.FontFamily = font;
                if (font is not null && tb.Tag as string == "moreText")
                {
                    tb.Margin = new Thickness(6, _moreTextY, 0, 0);
                    tb.FontSize = _moreTextSize;
                    tb.FontWeight = _moreTextBold ? FontWeights.Bold : FontWeights.Normal;
                    tb.Effect = _moreTextGlow > 0
                        ? new System.Windows.Media.Effects.DropShadowEffect
                        {
                            Color = _moreTextGlowColor,
                            BlurRadius = _moreTextGlow * 2,
                            ShadowDepth = 0,
                            Opacity = 0.55,
                        }
                        : null;
                }
            }
            else if (node is Control ctl)
            {
                if (font is null) ctl.ClearValue(Control.FontFamilyProperty);
                else ctl.FontFamily = font;
            }
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
                Walk(VisualTreeHelper.GetChild(node, i));
        }
        Walk(MorePanelBorder);
    }

    private void ApplySkinLayout()
    {
        bool panel = IsPanelSkin;
        if (panel == _panelMode && (panel ? _panelRoot is not null : _rackRoot is not null))
        {
            if (panel) PositionPanelNeedle();
            return;
        }

        if (panel)
        {
            _rackRoot ??= RadioDrawer.Child as Grid;
            _panelRoot ??= BuildPanelRoot();
            MovePopupsToPanel();
            if (RadioPresetList.Parent is Panel presetParent)
                presetParent.Children.Remove(RadioPresetList);
            RadioPresetList.Margin = new Thickness(0);
            RadioPresetList.HorizontalAlignment = HorizontalAlignment.Left;
            RadioPresetList.VerticalAlignment = VerticalAlignment.Top;
            RadioPresetList.LayoutTransform = new ScaleTransform(0.74, 0.74);
            _panelElements["presets"] = RadioPresetList;
            RadioPresetList.FontFamily = Application.Current.Resources["SkinPresetFontFamily"] as FontFamily
                ?? RadioPresetList.FontFamily;
            RadioPresetList.Loaded += (_, _) => ApplyPanelLayoutFile();
            RadioPresetList.ItemContainerGenerator.StatusChanged += (_, _) =>
            {
                if (RadioPresetList.ItemContainerGenerator.Status
                    == System.Windows.Controls.Primitives.GeneratorStatus.ContainersGenerated)
                    ApplyPanelLayoutFile();
            };
            Dispatcher.BeginInvoke(new Action(ApplyPanelLayoutFile),
                System.Windows.Threading.DispatcherPriority.Loaded);
            Canvas.SetLeft(RadioPresetList, 344);
            Canvas.SetTop(RadioPresetList, 168);
            StartPanelLayoutWatch();
            PanelCanvas.Children.Add(RadioPresetList);
            RadioDrawer.Child = _panelRoot;
            _panelMode = true;
            // Shrink the rack/MORE rows to the 1110 panel width (frames 58+58, radio pillar width).
            double s = (1110 - 116) / 1394.0;
            TopPanelBorder.LayoutTransform = new ScaleTransform(s, s);
            MorePanelBorder.LayoutTransform = new ScaleTransform(s, s);
            RootGrid.RowDefinitions[0].Height = new GridLength(180 * s);
            VuLeftHost.Height = VuRightHost.Height = 150;
            // Frame widening shrinks the centre scale; keep VU/media size as-is.
            VuLeftHost.Width = VuRightHost.Width = 185 * 1006.0 / 994.0;
            RackLogoImage.Width = 100;
            RackLogoImage.Height = 46;
            MoreFrameLeft.Height = MoreFrameRight.Height = 84;
            RootGrid.ColumnDefinitions[0].Width = new GridLength(58);
            RootGrid.ColumnDefinitions[2].Width = new GridLength(58);
            PanelFrameLeft.HorizontalAlignment = HorizontalAlignment.Left;
            PanelFrameRight.HorizontalAlignment = HorizontalAlignment.Right;
            Panel.SetZIndex(PanelFrameLeft, 100);
            Panel.SetZIndex(PanelFrameRight, 100);
            RootGrid.Children.Remove(PanelFrameLeft);
            RootGrid.Children.Remove(PanelFrameRight);
            TopFrameOverlay.Children.Add(PanelFrameLeft);
            TopFrameOverlay.Children.Add(PanelFrameRight);
            Panel.SetZIndex(TopFrameOverlay, 100);
            RootGrid.Children.Remove(MoreFrameLeft);
            RootGrid.Children.Remove(MoreFrameRight);
            MoreFrameOverlay.Children.Add(MoreFrameLeft);
            MoreFrameOverlay.Children.Add(MoreFrameRight);
            Panel.SetZIndex(MoreFrameOverlay, 100);
            MoreFrameLeft.HorizontalAlignment = HorizontalAlignment.Left;
            MoreFrameRight.HorizontalAlignment = HorizontalAlignment.Right;
            PanelFrameBgLeft.Visibility = PanelFrameBgRight.Visibility = Visibility.Collapsed;
            Background = Brushes.Transparent;
            CenterHost.Height = 220;
            CenterHost.ClipToBounds = false;
            CenterOuter.ClipToBounds = false;
            Panel.SetZIndex(VuLeftHost, 0);
            Panel.SetZIndex(VuRightHost, 0);
            Panel.SetZIndex(TopLogoHost, 10);
            VuView.Children.Remove(TopLogoHost);
            CenterHost.Children.Add(TopLogoHost);
            Panel.SetZIndex(TopLogoHost, 10);
            TopLogoHost.Width = 340;
            TopLogoHost.HorizontalAlignment = HorizontalAlignment.Center;
            TopLogoHost.VerticalAlignment = VerticalAlignment.Center;
            MoreStack.VerticalAlignment = VerticalAlignment.Bottom;
            MoreStack.Margin = new Thickness(12, 10, 12, 6);
            SetMoreFont(Application.Current.Resources["SkinLabelFont"] as FontFamily);
            bool hasNeedleImage = Application.Current.Resources["SkinVuNeedleImage"] is not null;
            TopNeedleImageLeft.Visibility = TopNeedleImageRight.Visibility =
                hasNeedleImage ? Visibility.Visible : Visibility.Collapsed;
            TopNeedleLeft.Visibility = TopNeedleRight.Visibility =
                hasNeedleImage ? Visibility.Collapsed : Visibility.Visible;
            TopCapLeft.Visibility = TopCapRight.Visibility =
                hasNeedleImage ? Visibility.Collapsed : Visibility.Visible;
        }
        else if (_panelMode && _rackRoot is not null)
        {
            RestorePopups();
            PanelCanvas.Children.Remove(RadioPresetList);
            RadioPresetList.LayoutTransform = Transform.Identity;
            RadioPresetList.Margin = new Thickness(260, 0, 320, 0);
            RadioPresetList.HorizontalAlignment = HorizontalAlignment.Center;
            RadioPresetList.VerticalAlignment = VerticalAlignment.Center;
            if (RadioVuHost.Parent is Grid bottomRow)
                bottomRow.Children.Add(RadioPresetList);
            RadioDrawer.Child = _rackRoot;
            _panelMode = false;
            TopPanelBorder.LayoutTransform = Transform.Identity;
            MorePanelBorder.LayoutTransform = Transform.Identity;
            RootGrid.RowDefinitions[0].Height = new GridLength(180);
            VuLeftHost.Height = VuRightHost.Height = 92;
            RackLogoImage.Width = 90;
            RackLogoImage.Height = 30;
            MoreFrameLeft.Height = MoreFrameRight.Height = double.NaN;
            RootGrid.ColumnDefinitions[0].Width = GridLength.Auto;
            RootGrid.ColumnDefinitions[2].Width = GridLength.Auto;
            PanelFrameLeft.HorizontalAlignment = HorizontalAlignment.Stretch;
            PanelFrameRight.HorizontalAlignment = HorizontalAlignment.Stretch;
            PanelFrameLeft.RenderTransform = PanelFrameRight.RenderTransform = Transform.Identity;
            Panel.SetZIndex(PanelFrameLeft, 0);
            Panel.SetZIndex(PanelFrameRight, 0);
            TopFrameOverlay.Children.Remove(PanelFrameLeft);
            TopFrameOverlay.Children.Remove(PanelFrameRight);
            Grid.SetRow(PanelFrameLeft, 0); Grid.SetColumn(PanelFrameLeft, 0);
            Grid.SetRow(PanelFrameRight, 0); Grid.SetColumn(PanelFrameRight, 2);
            RootGrid.Children.Add(PanelFrameLeft);
            RootGrid.Children.Add(PanelFrameRight);
            MoreFrameOverlay.Children.Remove(MoreFrameLeft);
            MoreFrameOverlay.Children.Remove(MoreFrameRight);
            Grid.SetRow(MoreFrameLeft, 1); Grid.SetColumn(MoreFrameLeft, 0);
            Grid.SetRow(MoreFrameRight, 1); Grid.SetColumn(MoreFrameRight, 2);
            RootGrid.Children.Add(MoreFrameLeft);
            RootGrid.Children.Add(MoreFrameRight);
            MoreFrameLeft.HorizontalAlignment = HorizontalAlignment.Stretch;
            MoreFrameRight.HorizontalAlignment = HorizontalAlignment.Stretch;
            MoreFrameLeft.RenderTransform = MoreFrameRight.RenderTransform = Transform.Identity;
            MoreFrameLeft.SetResourceReference(FrameworkElement.WidthProperty, "SkinFrameWidth");
            MoreFrameRight.SetResourceReference(FrameworkElement.WidthProperty, "SkinFrameWidth");
            PanelFrameBgLeft.Visibility = PanelFrameBgRight.Visibility = Visibility.Collapsed;
            SetResourceReference(BackgroundProperty, "SkinBaseBrush");
            PanelFrameLeft.SetResourceReference(FrameworkElement.WidthProperty, "SkinFrameWidth");
            PanelFrameRight.SetResourceReference(FrameworkElement.WidthProperty, "SkinFrameWidth");
            CenterHost.Height = 156;
            CenterHost.ClipToBounds = true;
            CenterOuter.ClipToBounds = true;
            TopLogoHost.Width = 100;
            MoreStack.VerticalAlignment = VerticalAlignment.Top;
            MoreStack.Margin = new Thickness(12, 10, 12, 10);
            SetMoreFont(null);
            CenterHost.Children.Remove(TopLogoHost);
            Grid.SetColumn(TopLogoHost, 2);
            VuView.Children.Add(TopLogoHost);
            // Restore rack top VU/logo geometry (panel layout must not leak).
            VuLeftHost.Width = VuRightHost.Width = 185;
            VuLeftHost.Height = VuRightHost.Height = 92;
            VuLeftHost.Margin = VuRightHost.Margin = new Thickness(0);
            VuLeftHost.RenderTransform = VuRightHost.RenderTransform = Transform.Identity;
            RackLogoImage.Width = 90;
            RackLogoImage.Height = 30;
            RackLogoImage.Margin = new Thickness(0);
            RackLogoImage.RenderTransform = Transform.Identity;
            TopLogoHost.Margin = new Thickness(0, 14, 0, 0);
            TopLogoHost.RowDefinitions[0].Height = new GridLength(30);
            TopNeedleImageLeft.Visibility = TopNeedleImageRight.Visibility = Visibility.Collapsed;
            TopNeedleLeft.Visibility = TopNeedleRight.Visibility = Visibility.Visible;
            TopCapLeft.Visibility = TopCapRight.Visibility = Visibility.Visible;
            var res = Application.Current.Resources;
            foreach (var needle in new[] { TopNeedleLeft, TopNeedleRight })
            {
                needle.Width = (double)res["SkinNeedleWidth"];
                needle.Height = (double)res["SkinNeedleLength"];
                Canvas.SetLeft(needle, (double)res["SkinNeedleLeft"]);
                Canvas.SetTop(needle, (double)res["SkinNeedleTop"]);
            }
            foreach (var capEl in new[] { TopCapLeft, TopCapRight })
            {
                capEl.Width = capEl.Height = (double)res["SkinCapSize"];
                Canvas.SetLeft(capEl, (double)res["SkinCapLeft"]);
                Canvas.SetTop(capEl, (double)res["SkinCapTop"]);
            }
        }
        Dispatcher.BeginInvoke(PositionRadioNeedle);
    }

    private Canvas PanelCanvas => (Canvas)_panelRoot!.Children[0];

    private void MovePopupsToPanel()
    {
        _movedPopups.Clear();
        foreach (var (popup, target) in new (Popup, UIElement)[]
                 {
                     
                     (RadioDlnaPopup, _panelDlnaButton!),
                     (RadioCountryPopup, _panelCountryButton!),
                 })
        {
            if (popup.Parent is Panel parent)
            {
                _movedPopups.Add((popup, parent, popup.PlacementTarget));
                parent.Children.Remove(popup);
                popup.PlacementTarget = target;
                PanelCanvas.Children.Add(popup);
            }
        }
    }

    private void RestorePopups()
    {
        foreach (var (popup, parent, target) in _movedPopups)
        {
            PanelCanvas.Children.Remove(popup);
            popup.PlacementTarget = target;
            parent.Children.Add(popup);
        }
        _movedPopups.Clear();
    }

    private Button? _panelPowerButton;
    private Button? _panelDlnaButton;
    private Button? _panelCountryButton;

    private static Binding Bind(string path) => new(path);

    /// <summary>Flat template with no hover/pressed chrome (the default Button
    /// template paints a light background on hover, inverting the artwork).</summary>
    private static ControlTemplate FlatTemplate()
    {
        var border = new FrameworkElementFactory(typeof(Border));
        border.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        presenter.SetValue(ContentPresenter.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenter.SetValue(ContentPresenter.VerticalAlignmentProperty, VerticalAlignment.Center);
        border.AppendChild(presenter);
        return new ControlTemplate(typeof(Button)) { VisualTree = border };
    }

    private static Image ResImage(string key, double w, double h)
    {
        var img = new Image { Width = w, Height = h, Stretch = Stretch.Fill };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        img.SetResourceReference(Image.SourceProperty, key);
        return img;
    }

    private static void Place(UIElement el, double x, double y)
    {
        Canvas.SetLeft(el, x);
        Canvas.SetTop(el, y);
    }

    private Grid BuildPanelRoot()
    {
        var canvas = new Canvas { Width = 1110, Height = 224, Background = Brushes.Transparent };

        // Panel face.
        var panel = ResImage("SkinRadioPanel", 1110, 224);
        Place(panel, 0, 0);
        canvas.Children.Add(panel);

        // Everything except POWER dims/disables with OFF, like the rack layout.
        var controls = new Canvas { Width = 1110, Height = 224 };
        controls.SetBinding(UIElement.IsEnabledProperty, Bind(nameof(MainViewModel.RadioControlsEnabled)));
        canvas.Children.Add(controls);

        // Brand logo overlay (radio-logo.png), position via panel-layout.json.
        var logo = ResImage("SkinRadioLogo", 118, 40);
        logo.Stretch = Stretch.Uniform;
        logo.IsHitTestVisible = false;
        Register("logo", logo, 92, 38);
        Panel.SetZIndex(logo, 50);
        controls.Children.Add(logo);

        // VU meter (round, top-left of the dial).
        var vu = new Grid { Width = 118, Height = 118 };
        var vuImage = ResImage("SkinRadioVu", 118, 118);

        vu.Children.Add(vuImage);
        var vuOffImage = ResImage("SkinRadioVuOff", 118, 118);
        vuOffImage.Opacity = 0;
        vuOffImage.IsHitTestVisible = false;
        _panelVuOffImage = vuOffImage;
        vu.Children.Add(vuOffImage);
        var vuCanvas = new Canvas();
        // Needle artwork (spade tip, brass pivot at 511.5,798.5 of 1024, tip
        // 668px above pivot): scale so the tip reaches the scale arc, rotate
        // about the pivot, clamp to +-48deg so parking stays inside the frame.
        double pivotX = 118 * 0.504, pivotY = 118 * 0.703;
        double needleScale = (118 * 0.43) / 668.5;
        var vuNeedle = ResImage("SkinRadioVuNeedleImage", 1024 * needleScale, 1024 * needleScale);
        Canvas.SetLeft(vuNeedle, pivotX - 511.5 * needleScale);
        Canvas.SetTop(vuNeedle, pivotY - 798.5 * needleScale);
        var vuRotate = new RotateTransform(0, 511.5 * needleScale, 798.5 * needleScale);
        _panelVuRotate = vuRotate;
        BindingOperations.SetBinding(vuRotate, RotateTransform.AngleProperty,
            new Binding(nameof(MainViewModel.VuLeftAngle)) { Converter = new ClampAngleConverter() });
        vuNeedle.RenderTransform = vuRotate;
        vuCanvas.Children.Add(vuNeedle);
        void FitVuNeedle()
        {
            double w = vu.Width, h = vu.Height;
            double ns = (w * 0.36) / 668.5;
            vuNeedle.Width = 1024 * ns;
            vuNeedle.Height = 1024 * ns;
            Canvas.SetLeft(vuNeedle, w * 0.504 + _vuPivotOffsetX - 511.5 * ns);
            Canvas.SetTop(vuNeedle, h * 0.665 + _vuPivotOffsetY - 798.5 * ns);
            vuRotate.CenterX = 511.5 * ns;
            vuRotate.CenterY = 798.5 * ns;
        }
        _fitVuNeedle = FitVuNeedle;
        vu.SizeChanged += (_, _) => FitVuNeedle();
        FitVuNeedle();
        vu.Children.Add(vuCanvas);
        Register("vu", vu, 215, 2);
        controls.Children.Add(vu);

        // FM dial + orange needle with triangular base.
        var dial = new Grid { Width = 462, Height = 62, ClipToBounds = true };
        _panelDialHost = dial;
        // Dial artwork keeps its own aspect ratio (Stretch.Uniform): replacing
        // radio-dial.png with a longer/shorter asset changes its displayed
        // width instead of being squeezed into a hardcoded ratio. The needle
        // mapping follows the displayed image width.
        var dialImage = ResImage("SkinRadioDial", 462, 62);
        dialImage.Stretch = Stretch.Uniform;
        dialImage.HorizontalAlignment = HorizontalAlignment.Left;
        dialImage.VerticalAlignment = VerticalAlignment.Top;
        _panelDialImage = dialImage;

        dial.Children.Add(dialImage);
        var dialOffImage = ResImage("SkinRadioDialOff", 462, 62);
        dialOffImage.Stretch = Stretch.Uniform;
        dialOffImage.HorizontalAlignment = HorizontalAlignment.Left;
        dialOffImage.VerticalAlignment = VerticalAlignment.Top;
        dialOffImage.Opacity = 0;
        dialOffImage.IsHitTestVisible = false;
        _panelDialOffImage = dialOffImage;
        dial.Children.Add(dialOffImage);
        _panelDialCanvas = new Canvas { Background = Brushes.Transparent };
        // Dial needle artwork as-is (576x1728, needle centre x287.5, tip/base
        // y166-1727): scale so it spans the dial height, centre on frequency.
        _panelNeedle = ResImage("SkinRadioDialNeedleImage", 576 * 0.0295, 1728 * 0.0295);
        _panelNeedle.SetBinding(UIElement.VisibilityProperty,
            new Binding(nameof(MainViewModel.RadioDialNeedleVisible))
            {
                Converter = (IValueConverter)FindResource("BoolToVis"),
            });
        _panelDialCanvas.Children.Add(_panelNeedle);
        dial.SizeChanged += (_, _) => FitDialNeedle(dial);
        dial.Children.Add(_panelDialCanvas);
        dial.IsHitTestVisible = false;
        Register("dial", dial, 346, 22);
        controls.Children.Add(dial);

        // Display bar artwork (2761x352, bar bbox x78-2724 y45-337) used
        // as-is via scale/offset; text and transparent buttons sit on top.
        var displayHost = new Grid { Width = 472, Height = 52 };
        var displayImage = ResImage("SkinRadioDisplay", 2761 * 0.1784, 352 * 0.1784);
        displayImage.HorizontalAlignment = HorizontalAlignment.Left;
        displayImage.VerticalAlignment = VerticalAlignment.Top;
        // Fit the bar (bbox x77-2724 y45-337 of 2761x352) inside the host
        // whenever the layout editor resizes it, so edges never clip.
        void FitDisplay()
        {
            double imgW = displayImage.Source is System.Windows.Media.Imaging.BitmapSource bmp ? bmp.PixelWidth : 2761;
            double imgH = displayImage.Source is System.Windows.Media.Imaging.BitmapSource bmp2 ? bmp2.PixelHeight : 352;
            double barW = imgW - 114;
            double scale = Math.Min(displayHost.Width / barW, displayHost.Height / 292.0);
            displayImage.Width = imgW * scale;
            displayImage.Height = imgH * scale;
            displayImage.Margin = new Thickness(
                (displayHost.Width - barW * scale) / 2 - 77 * scale,
                (displayHost.Height - 292 * scale) / 2 - 45 * scale, 0, 0);
        }
        displayHost.SizeChanged += (_, _) => FitDisplay();
        FitDisplay();
        displayHost.Children.Add(displayImage);
        displayHost.IsHitTestVisible = false;
        Register("display", displayHost, 340, 108);
        controls.Children.Add(displayHost);

        var displayText = new TextBlock
        {
            Width = 252, Height = 36,
            FontSize = 16,
            Foreground = new SolidColorBrush(Color.FromRgb(0x3F, 0xE8, 0x8A)),
            VerticalAlignment = VerticalAlignment.Center,
        };
        displayText.SetResourceReference(TextBlock.FontFamilyProperty, "SkinDisplayFontFamily");
        _panelDisplayText = displayText;
        displayText.SetBinding(TextBlock.TextProperty, Bind(nameof(MainViewModel.RadioDisplayText)));
        Register("displayText", displayText, 358, 116);
        controls.Children.Add(displayText);

        // Transparent buttons over the buttons drawn in the display artwork.
        _panelDlnaButton = PanelButton("DLNA", 54, 26);
        MakeTransparent(_panelDlnaButton);
        _panelDlnaButton.Click += RadioDlna_Click;
        if (DataContext is MainViewModel dlnaVm
            && ((Border)_panelDlnaButton.Content).Child is TextBlock dlnaText)
        {
            void UpdateDlnaGlow()
            {
                if (dlnaVm.IsDlnaCasting)
                {
                    var glow = new System.Windows.Media.Effects.DropShadowEffect
                    {
                        BlurRadius = 8,
                        ShadowDepth = 0,
                        Opacity = 0.9,
                        Color = Color.FromRgb(0x3F, 0xE8, 0x8A),
                    };
                    dlnaText.Effect = glow;
                    glow.BeginAnimation(
                        System.Windows.Media.Effects.DropShadowEffect.OpacityProperty,
                        new System.Windows.Media.Animation.DoubleAnimation(0.35, 1.0, TimeSpan.FromSeconds(1.0))
                        {
                            AutoReverse = true,
                            RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever,
                        });
                    glow.BeginAnimation(
                        System.Windows.Media.Effects.DropShadowEffect.BlurRadiusProperty,
                        new System.Windows.Media.Animation.DoubleAnimation(5, 18, TimeSpan.FromSeconds(1.0))
                        {
                            AutoReverse = true,
                            RepeatBehavior = System.Windows.Media.Animation.RepeatBehavior.Forever,
                        });
                }
                else
                {
                    dlnaText.Effect = null;
                }
            }
            dlnaVm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(MainViewModel.IsDlnaCasting))
                    UpdateDlnaGlow();
            };
            UpdateDlnaGlow();
        }
        AddPressEffect(_panelDlnaButton);
        Register("dlna", _panelDlnaButton, 650, 121);
        controls.Children.Add(_panelDlnaButton);

        _panelCountryButton = PanelButton("", 54, 26);
        MakeTransparent(_panelCountryButton);
        ((TextBlock)((Border)_panelCountryButton.Content).Child)
            .SetBinding(TextBlock.TextProperty, Bind(nameof(MainViewModel.RadioCountryName)));
        _panelCountryButton.Click += RadioCountry_Click;
        AddPressEffect(_panelCountryButton);
        Register("country", _panelCountryButton, 712, 121);
        controls.Children.Add(_panelCountryButton);

        var gear = PanelButton("", 28, 26);
        MakeTransparent(gear);
        gear.Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
        if (gear.Content is Border gearBorder)
        {
            gearBorder.Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
            gearBorder.CornerRadius = new CornerRadius(4);
            gear.PreviewMouseLeftButtonDown += (_, _) =>
                gearBorder.Background = new SolidColorBrush(Color.FromArgb(70, 0, 0, 0));
            gear.PreviewMouseLeftButtonUp += (_, _) =>
                gearBorder.Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
            gear.MouseLeave += (_, _) =>
                gearBorder.Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
        }
        gear.Click += RadioSettings_Click;
        AddPressEffect(gear);
        Panel.SetZIndex(gear, 60);
        Register("gear", gear, 759, 107);
        controls.Children.Add(gear);

        // TUNE knob: static label layer + knob + rotating highlight overlay.
        var knobLabel = ResImage("SkinRadioKnobLabel", 100, 100);
        Register("knobLabel", knobLabel, 223, 124);
        controls.Children.Add(knobLabel);

        var knobHost = new Grid { Width = 66, Height = 66, Cursor = Cursors.Hand, Background = Brushes.Transparent, Name = "RadioRollerHost" };
        knobHost.Children.Add(ResImage("SkinRadioKnob", 66, 66));
        var highlight = new Ellipse { Width = 66, Height = 66, IsHitTestVisible = false };
        highlight.Fill = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 1),
            GradientStops =
            [
                new GradientStop(Color.FromArgb(0, 255, 255, 255), 0.25),
                new GradientStop(Color.FromArgb(70, 255, 255, 255), 0.48),
                new GradientStop(Color.FromArgb(0, 255, 255, 255), 0.72),
            ],
        };
        _knobHighlightRotate = new RotateTransform(0, 33, 33);
        highlight.RenderTransform = _knobHighlightRotate;
        knobHost.Children.Add(highlight);
        knobHost.MouseLeftButtonDown += Knob_MouseLeftButtonDown;
        knobHost.MouseMove += Knob_MouseMove;
        knobHost.MouseLeftButtonUp += Knob_MouseLeftButtonUp;
        knobHost.MouseWheel += RadioRoller_MouseWheel;
        Register("knob", knobHost, 240, 146);
        controls.Children.Add(knobHost);

        // STEP / SEEK split button.
        var stepLabel = ResImage("SkinRadioStepLabel", 100, 100);
        Register("stepLabel", stepLabel, 827, 124);
        controls.Children.Add(stepLabel);
        controls.Children.Add(StepHalf("stepLeft", "SkinRadioStepLeft", "SkinRadioStepDownLeft", -1, 844));
        controls.Children.Add(StepHalf("stepRight", "SkinRadioStepRight", "SkinRadioStepDownRight", 1, 877));

        // POWER toggle (not dimmed) + sleep-timer lamp + labels from the panel art.
        _panelPowerButton = new Button
        {
            Width = 46, Height = 46,
            Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            Focusable = false, FocusVisualStyle = null,
            Template = FlatTemplate(),
            ToolTip = "OFF: 라디오 전원",
        };
        _panelPowerButton.SetBinding(Button.CommandProperty, Bind(nameof(MainViewModel.ToggleRadioPowerCommand)));
        // switch sound is centralized in the VM (SetRadioPowerAsync)
        if (DataContext is MainViewModel powerVm)
            powerVm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName != nameof(MainViewModel.RadioPowerOn))
                    return;
                if (_panelPowerImage is not null)
                    _panelPowerImage.Margin = !powerVm.RadioPowerOn
                        ? new Thickness(_powerOffX, _powerOffY, -_powerOffX, -_powerOffY)
                        : new Thickness(0);
                // Crossfade backlight off/on over 1.5s.
                foreach (var overlay in new[] { _panelDialOffImage, _panelVuOffImage })
                {
                    if (overlay is null) continue;
                    overlay.BeginAnimation(UIElement.OpacityProperty,
                        new System.Windows.Media.Animation.DoubleAnimation(
                            !powerVm.RadioPowerOn ? 1 : 0, TimeSpan.FromSeconds(1.5)));
                }
                if (_panelVuRotate is not null)
                {
                    if (!powerVm.RadioPowerOn)
                    {
                        double from = _panelVuRotate.Angle;
                        BindingOperations.ClearBinding(_panelVuRotate, RotateTransform.AngleProperty);
                        _panelVuRotate.BeginAnimation(RotateTransform.AngleProperty,
                            new System.Windows.Media.Animation.DoubleAnimation(
                                from, -48, TimeSpan.FromSeconds(1.5))
                            {
                                EasingFunction = new System.Windows.Media.Animation.QuadraticEase
                                { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut },
                            });
                    }
                    else
                    {
                        _panelVuRotate.BeginAnimation(RotateTransform.AngleProperty, null);
                        BindingOperations.SetBinding(_panelVuRotate, RotateTransform.AngleProperty,
                            new Binding(nameof(MainViewModel.VuLeftAngle))
                            {
                                Converter = new ClampAngleConverter(),
                            });
                    }
                }
                if (_panelDisplayText is not null)
                {
                    if (!powerVm.RadioPowerOn)
                    {
                        BindingOperations.ClearBinding(_panelDisplayText, TextBlock.TextProperty);
                        _panelDisplayText.Text = "OFF";
                        _panelDisplayText.BeginAnimation(UIElement.OpacityProperty,
                            new System.Windows.Media.Animation.DoubleAnimation(
                                1, 0, TimeSpan.FromSeconds(2)));
                    }
                    else
                    {
                        _panelDisplayText.BeginAnimation(UIElement.OpacityProperty, null);
                        _panelDisplayText.Opacity = 1;
                        _panelDisplayText.SetBinding(TextBlock.TextProperty,
                            Bind(nameof(MainViewModel.RadioDisplayText)));
                    }
                }
            };
        
        var powerImage = new Image { Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(powerImage, BitmapScalingMode.HighQuality);
        _panelPowerImage = powerImage;
        var powerStyle = new Style(typeof(Image));
        powerStyle.Setters.Add(new Setter(Image.SourceProperty, new DynamicResourceExtension("SkinRadioDimOn")));
        var offTrigger = new DataTrigger { Binding = Bind(nameof(MainViewModel.RadioPowerOn)), Value = false };
        offTrigger.Setters.Add(new Setter(Image.SourceProperty, new DynamicResourceExtension("SkinRadioDimOff")));
        // OFF artwork's toggle head sits higher by its protrusion; lower the
        // image so the base stays put when toggling.
        // offX/offY margin applied in ApplyLayout / dim change.
        powerStyle.Triggers.Add(offTrigger);
        powerImage.Style = powerStyle;
        _panelPowerButton.Content = powerImage;
        Register("power", _panelPowerButton, 958, 148);
        canvas.Children.Add(_panelPowerButton);

        // Power lamp above the toggle: lit when ON, dark when OFF,
        // breathing while the sleep timer runs.
        var powerLamp = new Ellipse
        {
            Width = 7, Height = 7,
            Fill = new SolidColorBrush(Color.FromRgb(0x3F, 0xE8, 0x8A)),
            Stroke = new SolidColorBrush(Color.FromRgb(0x55, 0x5A, 0x60)),
            StrokeThickness = 0.7,
            IsHitTestVisible = false,
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                BlurRadius = 8, ShadowDepth = 0, Opacity = 0.9,
                Color = Color.FromRgb(0x3F, 0xE8, 0x8A),
            },
        };
        _panelPowerLamp = powerLamp;
        Register("powerLamp", powerLamp, 977, 132);
        canvas.Children.Add(powerLamp);
        if (DataContext is MainViewModel lampVm)
        {
            void UpdateLamp()
            {
                powerLamp.BeginAnimation(UIElement.OpacityProperty, null);
                if (powerLamp.Fill is SolidColorBrush oldFill)
                    oldFill.BeginAnimation(SolidColorBrush.ColorProperty, null);
                if (!lampVm.RadioPowerOn)
                {
                    powerLamp.Fill = new SolidColorBrush(Color.FromRgb(0x3A, 0x3D, 0x40));
                    powerLamp.Opacity = 1;
                    powerLamp.Effect = null;
                }
                else
                {
                    powerLamp.Fill = new SolidColorBrush(Color.FromRgb(0x3F, 0xE8, 0x8A));
                    powerLamp.Effect = new System.Windows.Media.Effects.DropShadowEffect
                    {
                        BlurRadius = 8, ShadowDepth = 0, Opacity = 0.9,
                        Color = Color.FromRgb(0x3F, 0xE8, 0x8A),
                    };
                    powerLamp.Opacity = 1;
                }
            }
            lampVm.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(MainViewModel.RadioPowerOn))
                    UpdateLamp();
            };
            UpdateLamp();
        }

        // Sync initial OFF state (app restarted while OFF).
        if (DataContext is MainViewModel initVm && !initVm.RadioPowerOn)
        {
            if (_panelDialOffImage is not null) _panelDialOffImage.Opacity = 1;
            if (_panelVuOffImage is not null) _panelVuOffImage.Opacity = 1;
            if (_panelVuRotate is not null)
            {
                BindingOperations.ClearBinding(_panelVuRotate, RotateTransform.AngleProperty);
                _panelVuRotate.Angle = -48;
            }
            if (_panelDisplayText is not null)
            {
                BindingOperations.ClearBinding(_panelDisplayText, TextBlock.TextProperty);
                _panelDisplayText.Text = "OFF";
                _panelDisplayText.Opacity = 0;
            }
            if (_panelPowerImage is not null)
                _panelPowerImage.Margin = new Thickness(_powerOffX, _powerOffY, -_powerOffX, -_powerOffY);
        }

        var root = new Grid { Width = 1110, Height = 224, HorizontalAlignment = HorizontalAlignment.Center };
        root.Children.Add(canvas);
        return root;
    }

    private Button PanelButton(string text, double w, double h)
    {
        var border = new Border
        {
            Width = w, Height = h,
            Background = new SolidColorBrush(Color.FromRgb(0x15, 0x17, 0x1B)),
            BorderBrush = new SolidColorBrush(Color.FromRgb(0x2A, 0x2D, 0x33)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Child = new TextBlock
            {
                Text = text,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(0xE8, 0xE6, 0xE3)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        return new Button
        {
            Width = w, Height = h,
            Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            Focusable = false, FocusVisualStyle = null,
            Template = FlatTemplate(),
            Content = border,
        };
    }

    private Button StepHalf(string name, string normalKey, string downKey, int direction, double x)
    {
        var img = new Image { Width = 33, Height = 66, Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        var style = new Style(typeof(Image));
        style.Setters.Add(new Setter(Image.SourceProperty, new DynamicResourceExtension(normalKey)));
        var pressed = new DataTrigger
        {
            Binding = new Binding(nameof(Button.IsPressed))
            {
                RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(Button), 1),
            },
            Value = true,
        };
        pressed.Setters.Add(new Setter(Image.SourceProperty, new DynamicResourceExtension(downKey)));
        style.Triggers.Add(pressed);
        img.Style = style;

        var button = new Button
        {
            Width = 33, Height = 66,
            Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            Focusable = false, FocusVisualStyle = null,
            Tag = direction.ToString(),
            Template = FlatTemplate(),
            ToolTip = direction < 0 ? "아래로 튜닝 (길게 누르면 이전 방송국)" : "위로 튜닝 (길게 누르면 다음 방송국)",
            Content = img,
        };
        button.PreviewMouseLeftButtonDown += RadioArrow_PreviewMouseLeftButtonDown;
        button.PreviewMouseLeftButtonUp += RadioArrow_PreviewMouseLeftButtonUp;
        Register(name, button, x, 146);
        return button;
    }

    // ----- Knob drag: circular angle delta tunes, highlight follows. -----

    private double KnobPointerAngle(MouseEventArgs e, UIElement host)
    {
        var p = e.GetPosition(host);
        return Math.Atan2(p.Y - 35, p.X - 35) * 180.0 / Math.PI;
    }

    private void Knob_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is not MainViewModel { RadioPowerOn: true })
            return;
        _knobDragging = true;
        _knobLastAngle = KnobPointerAngle(e, (UIElement)sender);
        ((UIElement)sender).CaptureMouse();
        e.Handled = true;
    }

    private void Knob_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_knobDragging || DataContext is not MainViewModel vm)
            return;
        double angle = KnobPointerAngle(e, (UIElement)sender);
        double delta = angle - _knobLastAngle;
        if (delta > 180) delta -= 360;
        if (delta < -180) delta += 360;
        _knobLastAngle = angle;
        _knobAngle += delta;
        if (_knobHighlightRotate is not null)
            _knobHighlightRotate.Angle = _knobAngle;
        vm.TuneRadioTo(vm.RadioFrequency + delta * 0.005);
    }

    private void Knob_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _knobDragging = false;
        ((UIElement)sender).ReleaseMouseCapture();
    }

    private void RotateKnobHighlight(int direction)
    {
        if (_knobHighlightRotate is null)
            return;
        double start = _knobAngle;
        _knobAngle += direction * 18;
        var anim = new DoubleAnimation(start, _knobAngle, TimeSpan.FromMilliseconds(180))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop,
        };
        _knobHighlightRotate.Angle = _knobAngle;
        _knobHighlightRotate.BeginAnimation(RotateTransform.AngleProperty, anim);
    }

    // ----- Panel dial needle (same smoothing state as the rack needle). -----

    private double _dialNeedleScale = 0.0295;
    private double _vuPivotOffsetX = 2;
    private double _vuPivotOffsetY;
    private Action? _fitVuNeedle;
    private double _panelNeedleX = -1;
    private double _panelNeedleTargetX;
    private bool _panelNeedleAnimating;
    private double _dialNeedleSize = 0.68;
    private double _dialNeedleYOffset;
    private double _powerOffX;
    private double _powerOffY = 1.5;
    private Image? _panelPowerImage;
    private RotateTransform? _panelVuRotate;
    private TextBlock? _panelDisplayText;
    private Image? _panelDialOffImage;
    private Image? _panelVuOffImage;
    private Ellipse? _panelPowerLamp;

    private void FitDialNeedle(Grid dial)
    {
        if (_panelNeedle is null)
            return;
        // Needle fills the green area of the *displayed* dial image
        // (Uniform fit inside the host box), not the host height.
        double dispH = dial.Height;
        if (_panelDialImage?.Source is System.Windows.Media.Imaging.BitmapSource bmp && bmp.PixelHeight > 0)
        {
            double aspect = (double)bmp.PixelWidth / bmp.PixelHeight;
            double boxW = _panelDialImage?.Width ?? dial.Width;
            double boxH = _panelDialImage?.Height ?? dial.Height;
            dispH = Math.Min(boxH, boxW / aspect);
        }
        _dialNeedleScale = dispH * _dialNeedleSize / 1561.0;
        _panelNeedle.Width = 576 * _dialNeedleScale;
        _panelNeedle.Height = 1728 * _dialNeedleScale;
        PositionPanelNeedle();
    }

    private void PositionPanelNeedle()
    {
        if (DataContext is not MainViewModel vm || _panelDialCanvas is null)
            return;
        double frac = RadioDialX88 + (vm.RadioFrequency - 88.0) / 20.0 * (RadioDialX108 - RadioDialX88);
        double dialWidth = 462;
        if (_panelDialHost is not null && _panelDialImage?.Source is System.Windows.Media.Imaging.BitmapSource bmp
            && bmp.PixelWidth > 0 && bmp.PixelHeight > 0)
        {
            double hostW = _panelDialImage.Width;
            double hostH = _panelDialImage.Height;
            double fit = Math.Min(hostW / bmp.PixelWidth, hostH / bmp.PixelHeight);
            dialWidth = bmp.PixelWidth * fit;
        }
        _panelNeedleTargetX = Math.Clamp(frac, RadioDialX88, RadioDialX108) * dialWidth;
        if (_panelNeedleX < 0)
        {
            _panelNeedleX = _panelNeedleTargetX;
            ApplyPanelNeedleX();
            return;
        }
        if (!_panelNeedleAnimating)
        {
            _panelNeedleAnimating = true;
            CompositionTarget.Rendering += PanelNeedleAnimationStep;
        }
    }

    private void PanelNeedleAnimationStep(object? sender, EventArgs e)
    {
        _panelNeedleX += (_panelNeedleTargetX - _panelNeedleX) * 0.25;
        if (Math.Abs(_panelNeedleTargetX - _panelNeedleX) < 0.3)
        {
            _panelNeedleX = _panelNeedleTargetX;
            _panelNeedleAnimating = false;
            CompositionTarget.Rendering -= PanelNeedleAnimationStep;
        }
        ApplyPanelNeedleX();
    }

    private void ApplyPanelNeedleX()
    {
        if (_panelNeedle is null)
            return;
        Canvas.SetLeft(_panelNeedle, _panelNeedleX - 287.5 * _dialNeedleScale);
        Canvas.SetTop(_panelNeedle, ((_panelDialImage?.Height ?? 62) - 1561 * _dialNeedleScale / _dialNeedleSize) / 2 + 1561 * _dialNeedleScale / _dialNeedleSize * 0.16 - 166 * _dialNeedleScale + _dialNeedleYOffset);
    }
}
