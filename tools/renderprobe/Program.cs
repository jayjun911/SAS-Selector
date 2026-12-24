using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace RenderProbe
{
    /// <summary>
    /// Off-screen render probe: builds the real MainWindow from the app's DI container, forces ALBUM
    /// view with a colourful test artwork and reports the measured geometry (album backdrop vs the
    /// two vertical divider lines, album art size), then writes a PNG for a visual check.
    /// </summary>
    internal static class Program
    {
        [STAThread]
        private static int Main()
        {
            try
            {
                return Run();
            }
            catch (Exception ex)
            {
                Console.WriteLine("FAIL: " + ex);
                return 1;
            }
        }

        private static int Run()
        {
            // relative pack URIs (e.g. "/Assets/Skin/panel-bg.png" in MainWindow.xaml) must resolve against
            // the app assembly instead of this probe executable
            var appAssembly = typeof(SasSelector.App.App).Assembly;
            try
            {
                Application.ResourceAssembly = appAssembly;
            }
            catch (Exception ex)
            {
                Console.WriteLine("warn: ResourceAssembly -> " + ex.Message);
            }

            var appType = typeof(SasSelector.App.App);
            var app = (Application)Activator.CreateInstance(appType);
            appType.GetMethod("InitializeComponent").Invoke(app, null);

            // The probe toggles AlbumView / skin selection, which persist: run against a throwaway
            // config so the live %APPDATA%\SAS-Selector\config.json is never modified.
            var probeConfig = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(), $"sas-renderprobe-{Guid.NewGuid():N}.json");

            var provider = (IServiceProvider)appType
                .GetMethod("ConfigureServices", BindingFlags.NonPublic | BindingFlags.Static)
                .Invoke(null, new object[] { probeConfig });

            var win = (Window)provider.GetService(typeof(SasSelector.App.Views.MainWindow));
            var vm = win.DataContext ?? provider.GetService(typeof(SasSelector.App.ViewModels.MainViewModel));
            var vmType = vm.GetType();

            var art = MakeArt();

            // The real media poll (GSMTC) would clear the synthetic artwork when this PC has no media
            // session; its continuation runs on the thread pool because this probe has no dispatcher
            // loop, so it can land between the property set and the measurement. Mark a poll in flight
            // so PollMediaAsync returns immediately and the injected art stays in place.
            vmType.GetField("_mediaPollInFlight", BindingFlags.NonPublic | BindingFlags.Instance)!
                .SetValue(vm, true);

            vmType.GetProperty("AlbumView").SetValue(vm, true);
            vmType.GetProperty("AlbumArtSource").SetValue(vm, art);
            // The backdrop image uses its own (tiny, stretched) copy of the artwork.
            vmType.GetProperty("AlbumArtBackdropSource").SetValue(vm, art);

            // Panel visibility is driven by the code-behind transition now (the window is never shown
            // in this probe, so Loaded/PropertyChanged never runs) - apply the end state explicitly.
            var initAlbum = win.GetType().GetMethod(
                "InitAlbumView",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            initAlbum.Invoke(win, new object[] { true });

            var root = (FrameworkElement)win.Content;
            root.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var size = root.DesiredSize;
            root.Arrange(new Rect(0, 0, size.Width, size.Height));
            root.UpdateLayout();

            Console.WriteLine(FormattableString.Invariant($"root size          : {size.Width:0.#} x {size.Height:0.#}"));

            var elements = new List<(FrameworkElement Element, Rect Bounds)>();
            Collect(root, root, elements);

            // vertical divider lines (RackSeparatorStyle => 1 px wide, full height)
            var lines = elements
                .Where(e => e.Element is Border && e.Bounds.Width > 0.4 && e.Bounds.Width < 1.6 && e.Bounds.Height > 100)
                .Select(e => e.Bounds)
                .OrderBy(r => r.X)
                .ToList();
            Console.WriteLine("divider lines (x)  : " + string.Join("  ", lines.Select(r => FormattableString.Invariant($"{r.X:0.#}"))));

            // blurred backdrop = the Grid that hosts the bound album artwork Image
            var artImage = elements.FirstOrDefault(e => e.Element is Image img && ReferenceEquals(img.Source, art));
            if (artImage.Element is null)
            {
                Console.WriteLine("FAIL: album artwork Image not found in the visual tree");
                return 2;
            }

            var container = (FrameworkElement)VisualTreeHelper.GetParent(artImage.Element);
            var box = Bounds(container, root);
            Console.WriteLine(FormattableString.Invariant(
                $"album backdrop rect: x {box.X:0.#} .. {box.Right:0.#}  (w {box.Width:0.#} x h {box.Height:0.#})"));

            var leftLine = lines.OrderBy(r => Math.Abs(r.X - box.X)).First();
            var rightLine = lines.OrderBy(r => Math.Abs(r.Right - box.Right)).First();
            Console.WriteLine(FormattableString.Invariant(
                $"edges              : left line {leftLine.X:0.#} (gap {box.X - leftLine.X:0.#}) | right line {rightLine.Right:0.#} (gap {rightLine.Right - box.Right:0.#})"));

            // album artwork tile (156 x 156)
            var tile = elements
                .Where(e => e.Element is Grid g && Math.Abs(g.ActualWidth - 156) < 0.6 && Math.Abs(g.ActualHeight - 156) < 0.6)
                .Select(e => e.Bounds)
                .FirstOrDefault();
            Console.WriteLine(FormattableString.Invariant(
                $"album art tile     : x {tile.X:0.#} y {tile.Y:0.#} w {tile.Width:0.#} h {tile.Height:0.#}"));

            var png = new RenderTargetBitmap((int)Math.Ceiling(size.Width), (int)Math.Ceiling(size.Height), 96, 96, PixelFormats.Pbgra32);
            png.Render(root);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(png));
            var path = System.IO.Path.Combine(AppContext.BaseDirectory, "album-render.png");
            using (var fs = System.IO.File.Create(path))
                encoder.Save(fs);
            Console.WriteLine("png                : " + path);

            // --- SeekBar: the fill must actually have a width (Width starts as NaN "Auto"; comparing
            //     it with "> 0.5" alone left the bar empty). Progress rides the ScaleTransform. ---
            var bar = new SasSelector.App.Views.Controls.SeekBar { Width = 314, Percent = 55, CanSeek = true };
            bar.Measure(new Size(314, 14));
            bar.Arrange(new Rect(0, 0, 314, 14));
            bar.UpdateLayout();
            var fill = bar.FindName("Fill") as Border;
            var fillScale = bar.FindName("FillScale") as ScaleTransform;
            if (fill is null || fillScale is null)
            {
                Console.WriteLine("FAIL: SeekBar Fill / FillScale not found");
                return 5;
            }
            Console.WriteLine(FormattableString.Invariant(
                $"seekbar fill       : width {fill.Width:0.#} actual {fill.ActualWidth:0.#} scaleX {fillScale.ScaleX:0.00} (expected 314 / 314 / 0.55)"));

            // --- VU view: logo baseline must not move, the media badge sits right below it ---
            vmType.GetProperty("AlbumView").SetValue(vm, false);
            initAlbum.Invoke(win, new object[] { false });
            vmType.GetProperty("IsPoweredOn").SetValue(vm, true);
            vmType.GetProperty("IsVuActive").SetValue(vm, false);
            vmType.GetProperty("ShowMediaExclusiveLabel").SetValue(vm, true);
            vmType.GetProperty("MediaExclusiveLabelText").SetValue(vm, "ROON");

            root.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var vuSize = root.DesiredSize;
            root.Arrange(new Rect(0, 0, vuSize.Width, vuSize.Height));
            root.UpdateLayout();

            var logo = win.FindName("RackLogoImage") as FrameworkElement;
            var badge = win.FindName("MediaBadgeText") as FrameworkElement;
            if (logo is not null && badge is not null)
            {
                var logoBox = Bounds(logo, root);
                var badgeBox = Bounds(badge, root);
                Console.WriteLine(FormattableString.Invariant($"vu root size       : {vuSize.Width:0.#} x {vuSize.Height:0.#}"));
                Console.WriteLine(FormattableString.Invariant(
                    $"vu logo            : x {logoBox.X:0.#} y {logoBox.Y:0.#} w {logoBox.Width:0.#} h {logoBox.Height:0.#} (center y {logoBox.Y + (logoBox.Height / 2):0.#})"));
                Console.WriteLine(FormattableString.Invariant(
                    $"media badge        : x {badgeBox.X:0.#} y {badgeBox.Y:0.#} w {badgeBox.Width:0.#} h {badgeBox.Height:0.#} (under logo: {badgeBox.Y >= logoBox.Bottom - 0.6})"));
            }
            else
            {
                Console.WriteLine("FAIL: RackLogoImage / MediaBadgeText not found");
                return 3;
            }

            // Pixel-verify the unlit face swap: the same plate rectangle must be darker with IsVuActive=false.
            var tree = new List<(FrameworkElement Element, Rect Bounds)>();
            Collect(root, root, tree);
            var vuFaces = tree
                .Select(e => e.Element)
                .OfType<Image>()
                .Where(img => Math.Abs(img.ActualWidth - 185) < 1 && Math.Abs(img.ActualHeight - 92) < 1)
                .ToList();

            if (vuFaces.Count < 2)
            {
                // The VU face artwork is a runtime skin resource (SkinService is not initialized in this
                // offscreen probe), so the Images have no source/size here. Not a layout failure.
                Console.WriteLine("vu face check      : skipped (skin resources are runtime-loaded)");
            }
            else
            {

            double FaceBrightness()
            {
                root.UpdateLayout();
                var snap = new RenderTargetBitmap(
                    (int)Math.Ceiling(root.ActualWidth), (int)Math.Ceiling(root.ActualHeight),
                    96, 96, PixelFormats.Pbgra32);
                snap.Render(root);

                var box = Bounds(vuFaces[0], root);
                int px = (int)Math.Round(box.X + (box.Width * 0.12));
                int py = (int)Math.Round(box.Y + (box.Height * 0.78));
                int pw = Math.Max(1, (int)Math.Round(box.Width * 0.18));
                int ph = Math.Max(1, (int)Math.Round(box.Height * 0.12));

                var pixels = new byte[pw * ph * 4];
                snap.CopyPixels(new Int32Rect(px, py, pw, ph), pixels, pw * 4, 0);

                double sum = 0;
                for (int i = 0; i < pixels.Length; i += 4)
                    sum += (pixels[i] + pixels[i + 1] + pixels[i + 2]) / 3.0;
                return sum / (pw * ph);
            }

            double unlitBrightness = FaceBrightness();
            vmType.GetProperty("IsVuActive").SetValue(vm, true);
            root.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            root.Arrange(new Rect(0, 0, root.DesiredSize.Width, root.DesiredSize.Height));
            root.UpdateLayout();
            double litBrightness = FaceBrightness();
            vmType.GetProperty("IsVuActive").SetValue(vm, false);
            root.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            root.Arrange(new Rect(0, 0, root.DesiredSize.Width, root.DesiredSize.Height));
            root.UpdateLayout();

            Console.WriteLine(FormattableString.Invariant(
                $"vu face brightness : unlit {unlitBrightness:0.0} vs lit {litBrightness:0.0} (swap works: {Math.Abs(unlitBrightness - litBrightness) > 2.0})"));

            var vuPng = new RenderTargetBitmap((int)Math.Ceiling(vuSize.Width), (int)Math.Ceiling(vuSize.Height), 96, 96, PixelFormats.Pbgra32);
            vuPng.Render(root);
            var vuEncoder = new PngBitmapEncoder();
            vuEncoder.Frames.Add(BitmapFrame.Create(vuPng));
            var vuPath = System.IO.Path.Combine(AppContext.BaseDirectory, "rack-vu-media-badge.png");
            using (var fs = System.IO.File.Create(vuPath))
                vuEncoder.Save(fs);
            Console.WriteLine("png (vu view)      : " + vuPath);
            }

            // --- MORE drawer: [항상 위] (Always on Top) button is wired and flips the persisted flag.
            vmType.GetProperty("IsChainDrawerOpen")!.SetValue(vm, true);
            root.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            root.Arrange(new Rect(0, 0, root.DesiredSize.Width, root.DesiredSize.Height));
            root.UpdateLayout();

            var alwaysOnTopButton = win.FindName("AlwaysOnTopButton") as Button;
            var alwaysOnTopCommand = vmType.GetProperty("ToggleAlwaysOnTopCommand")!.GetValue(vm) as ICommand;
            bool alwaysOnTopToggled = false;
            if (alwaysOnTopCommand is not null)
            {
                alwaysOnTopCommand.Execute(null);
                alwaysOnTopToggled = (bool)vmType.GetProperty("AlwaysOnTop")!.GetValue(vm)!;
                alwaysOnTopCommand.Execute(null);   // back to OFF for the rest of the probe
            }

            Console.WriteLine(FormattableString.Invariant(
                $"always on top      : button {(alwaysOnTopButton is null ? "MISSING" : "ok")} | bound command {(alwaysOnTopButton?.Command is null ? "MISSING" : "ok")} | toggle works {alwaysOnTopToggled} | drawer width {root.DesiredSize.Width:0.#}"));

            if (alwaysOnTopButton is null || alwaysOnTopButton.Command is null || !alwaysOnTopToggled)
            {
                Console.WriteLine("FAIL: always-on-top toggle is not wired");
                return 7;
            }

            // --- UI scale vs window height: a closed MORE drawer must not leave a strip of window
            //     background under the rack. The window is (closed rack height x scale) + chrome, so a
            //     fixed MinHeight clamped it below ~80% and the closed drawer looked half-open
            //     (handoff measurement: 0.7 -> 992 x 180 instead of ~163).
            var rackScale = win.FindName("RackScale") as ScaleTransform;
            if (rackScale is null)
            {
                Console.WriteLine("FAIL: RackScale not found");
                return 6;
            }

            vmType.GetProperty("IsChainDrawerOpen")!.SetValue(vm, false);

            double naturalHeight;
            rackScale.ScaleX = rackScale.ScaleY = 1;
            root.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            naturalHeight = root.DesiredSize.Height;
            Console.WriteLine(FormattableString.Invariant(
                $"window min height  : {win.MinHeight:0.#} (0 = SizeToContent can hug the rack) | closed rack {naturalHeight:0.#}"));

            foreach (var scale in new[] { 0.6, 0.8, 1.0, 1.5 })
            {
                Console.WriteLine(FormattableString.Invariant(
                    $"ui scale {scale:0.00}     : closed window content {naturalHeight * scale:0.#} tall (expected {180 * scale:0.#})"));
            }

            // Any fixed minimum at/above the 60% rack height re-introduces the clamp.
            bool minHeightClamps = win.MinHeight > 0 && win.MinHeight >= naturalHeight * 0.6;
            Console.WriteLine(FormattableString.Invariant(
                $"MinHeight clamp    : {(minHeightClamps ? "ACTIVE (drawer strip will reappear)" : "none")}"));

            rackScale.ScaleX = rackScale.ScaleY = 1;
            root.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            root.Arrange(new Rect(0, 0, root.DesiredSize.Width, root.DesiredSize.Height));
            root.UpdateLayout();

            if (minHeightClamps)
            {
                Console.WriteLine("FAIL: MainWindow.MinHeight clamps the closed rack at low UI scales");
                return 6;
            }

            // --- FM radio drawer: the dial and VU lit faces must start at the same x (left aligned) ---
            var skinService = provider.GetService(typeof(SasSelector.App.Services.ISkinService))
                as SasSelector.App.Services.ISkinService;
            skinService?.Initialize();
            var positionRadio = win.GetType().GetMethod("PositionRadioNeedle", BindingFlags.NonPublic | BindingFlags.Instance);
            vmType.GetProperty("IsRadioOpen")!.SetValue(vm, true);

            var dialCanvas = win.FindName("RadioDialCanvas") as FrameworkElement;
            var vuHost = win.FindName("RadioVuHost") as FrameworkElement;

            void RadioLayout()
            {
                for (int pass = 0; pass < 2; pass++)
                {
                    root.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    root.Arrange(new Rect(0, 0, root.DesiredSize.Width, root.DesiredSize.Height));
                    root.UpdateLayout();
                    positionRadio?.Invoke(win, null);
                }
                root.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                root.Arrange(new Rect(0, 0, root.DesiredSize.Width, root.DesiredSize.Height));
                root.UpdateLayout();
            }

            RenderTargetBitmap RadioSnap()
            {
                var snap = new RenderTargetBitmap(
                    Math.Max(1, (int)Math.Ceiling(root.ActualWidth)),
                    Math.Max(1, (int)Math.Ceiling(root.ActualHeight)),
                    96, 96, PixelFormats.Pbgra32);
                snap.Render(root);
                return snap;
            }

            double FirstBlueColumn(RenderTargetBitmap snap, Rect box)
            {
                if (box.IsEmpty || box.Width < 4 || box.Height < 4)
                    return -1;
                int w = snap.PixelWidth, h = snap.PixelHeight;
                var pixels = new byte[w * h * 4];
                snap.CopyPixels(pixels, w * 4, 0);
                int x0 = Math.Max(0, (int)Math.Floor(box.X));
                int x1 = Math.Min(w, (int)Math.Ceiling(box.Right));
                int y0 = Math.Max(0, (int)Math.Floor(box.Y + (box.Height * 0.2)));
                int y1 = Math.Min(h, (int)Math.Ceiling(box.Y + (box.Height * 0.8)));
                int rows = Math.Max(1, (y1 - y0 + 1) / 2);
                int need = Math.Max(2, rows / 3);
                for (int x = x0; x < x1; x++)
                {
                    int hits = 0;
                    for (int y = y0; y < y1; y += 2)
                    {
                        int i = ((y * w) + x) * 4;
                        byte b = pixels[i], g = pixels[i + 1], r = pixels[i + 2];
                        if ((r + g + b) > 210)
                            hits++;
                    }
                    if (hits >= need)
                        return x;
                }
                return -1;
            }

            if (dialCanvas is null || vuHost is null)
            {
                Console.WriteLine("radio left align   : FAIL (RadioDialCanvas / RadioVuHost not found)");
                return 8;
            }

            if (skinService is null || skinService.Skins.Count == 0)
            {
                Console.WriteLine("radio left align   : skipped (no skins found next to the probe)");
            }
            else
            {
                foreach (var skinId in new[] { "McIntosh", "Default", "Default-Amber" })
                {
                    var skin = skinService.Find(skinId);
                    if (skin is null)
                        continue;
                    skinService.Apply(skin);
                    RadioLayout();

                    // TUNING / STEREO lamp+label pairs must share one vertical centre (no stray style margin).
                    var tLabel = win.FindName("RadioTuningLabel") as FrameworkElement;
                    var sLabel = win.FindName("RadioStereoLabel") as FrameworkElement;
                    var tLamp = win.FindName("RadioTuningLamp") as FrameworkElement;
                    var sLamp = win.FindName("RadioStereoLamp") as FrameworkElement;
                    if (tLabel is not null && sLabel is not null && tLamp is not null && sLamp is not null)
                    {
                        var tb = Bounds(tLabel, root);
                        var sb = Bounds(sLabel, root);
                        var tl = Bounds(tLamp, root);
                        var sl = Bounds(sLamp, root);
                        double labelDelta = (sb.Y + (sb.Height / 2)) - (tb.Y + (tb.Height / 2));
                        double lampDelta = (sl.Y + (sl.Height / 2)) - (tl.Y + (tl.Height / 2));
                        Console.WriteLine(FormattableString.Invariant(
                            $"radio status align : {skinId} label dy {labelDelta:0.##} | lamp dy {lampDelta:0.##} (TUNING y {tb.Y:0.#} h {tb.Height:0.#} | STEREO y {sb.Y:0.#} h {sb.Height:0.#})"));
                        if (Math.Abs(labelDelta) > 0.6 || Math.Abs(lampDelta) > 0.6)
                        {
                            Console.WriteLine($"FAIL: TUNING/STEREO are not vertically aligned for {skinId}");
                            return 9;
                        }
                    }

                    // Station display box: left/right edges must sit on the first/last preset button artwork
                    // (7 dip inside the ItemsControl bounds: 5 dip slot margin + (48 - 44) / 2).
                    var displayBox = win.FindName("RadioDisplayBox") as FrameworkElement;
                    var presetList = win.FindName("RadioPresetList") as FrameworkElement;
                    if (displayBox is not null && presetList is not null)
                    {
                        var db = Bounds(displayBox, root);
                        var pb = Bounds(presetList, root);
                        double expLeft = pb.X + 7.0;
                        double expRight = pb.Right - 7.0;
                        Console.WriteLine(FormattableString.Invariant(
                            $"radio display box  : {skinId} x {db.X:0.#}..{db.Right:0.#} | preset art {expLeft:0.#}..{expRight:0.#} | delta L {db.X - expLeft:0.#} R {db.Right - expRight:0.#}"));
                        if (Math.Abs(db.X - expLeft) > 1.0 || Math.Abs(db.Right - expRight) > 1.0)
                        {
                            Console.WriteLine($"FAIL: radio display box is not aligned to the preset buttons for {skinId}");
                            return 10;
                        }
                    }

                    // Needles: the VU needle is bottom-pivoted (points up), the tuning needle hangs from the top (points down).
                    var vuNeedle = win.FindName("RadioVuNeedle") as System.Windows.Shapes.Line;
                    var tuningNeedle = win.FindName("RadioTuningNeedle") as System.Windows.Shapes.Line;
                    if (vuNeedle is not null && tuningNeedle is not null)
                    {
                        double dialH = dialCanvas.ActualHeight;
                        Console.WriteLine(FormattableString.Invariant(
                            $"radio needles      : {skinId} vu pivot ({vuNeedle.X1:0.#},{vuNeedle.Y1:0.#}) tip y {vuNeedle.Y2:0.#} (up: {vuNeedle.Y2 < vuNeedle.Y1}) | tuning pivot y {tuningNeedle.Y1:0.#} tip y {tuningNeedle.Y2:0.#} (down: {tuningNeedle.Y2 > tuningNeedle.Y1}, dial h {dialH:0.#})"));
                        if (!(vuNeedle.Y2 < vuNeedle.Y1) || !(tuningNeedle.Y2 > tuningNeedle.Y1) || tuningNeedle.Y1 > dialH * 0.35)
                        {
                            Console.WriteLine($"FAIL: radio needle geometry is wrong for {skinId}");
                            return 11;
                        }
                    }

                    // VU hub / pin: needle root, rotation centre and pin centre must be the same point and the
                    // half-disc hub base must sit on that pivot (no floating pin).
                    var vuPin = win.FindName("RadioVuPin") as System.Windows.Shapes.Ellipse;
                    var vuHub = win.FindName("RadioVuHub") as System.Windows.Shapes.Path;
                    if (vuNeedle is not null && vuPin is not null)
                    {
                        double pinCx = Canvas.GetLeft(vuPin) + (vuPin.Width / 2);
                        double pinCy = Canvas.GetTop(vuPin) + (vuPin.Height / 2);
                        var rot = vuNeedle.RenderTransform as RotateTransform;
                        double rotX = rot?.CenterX ?? double.NaN;
                        double rotY = rot?.CenterY ?? double.NaN;
                        double dx = pinCx - vuNeedle.X1;
                        double dy = pinCy - vuNeedle.Y1;
                        double hubBottom = vuHub?.Data?.Bounds.Bottom ?? double.NaN;
                        double hubCenterX = vuHub?.Data?.Bounds.X + ((vuHub?.Data?.Bounds.Width ?? 0) / 2) ?? double.NaN;
                        Console.WriteLine(FormattableString.Invariant(
                            $"radio vu pin       : {skinId} root ({vuNeedle.X1:0.##},{vuNeedle.Y1:0.##}) | pin ({pinCx:0.##},{pinCy:0.##}) | rot ({rotX:0.##},{rotY:0.##}) | offset {Math.Sqrt((dx * dx) + (dy * dy)):0.##} | hub base y {hubBottom:0.##} cx {hubCenterX:0.##}"));
                        if (Math.Abs(dx) > 0.2 || Math.Abs(dy) > 0.2 || Math.Abs(rotX - pinCx) > 0.2 || Math.Abs(rotY - pinCy) > 0.2)
                        {
                            Console.WriteLine($"FAIL: radio VU needle root / pin / rotation centre are not the same point for {skinId}");
                            return 13;
                        }
                        if (!double.IsNaN(hubBottom) && (Math.Abs(hubBottom - vuNeedle.Y1) > 0.3 || Math.Abs(hubCenterX - vuNeedle.X1) > 0.3))
                        {
                            Console.WriteLine($"FAIL: radio VU hub is not centred on the needle pivot for {skinId}");
                            return 14;
                        }
                    }

                    // Lamps: locked -> TUNING blue + STEREO red (with glow), unlocked -> grey.
                    var tuningLamp = win.FindName("RadioTuningLamp") as System.Windows.Shapes.Ellipse;
                    var stereoLamp = win.FindName("RadioStereoLamp") as System.Windows.Shapes.Ellipse;
                    if (tuningLamp is not null && stereoLamp is not null)
                    {
                        string ColorOf(System.Windows.Media.Brush? b) => b is SolidColorBrush sc ? sc.Color.ToString() : "null";
                        vmType.GetProperty("RadioLocked")!.SetValue(vm, true);
                        RadioLayout();
                        string litT = ColorOf(tuningLamp.Fill), litS = ColorOf(stereoLamp.Fill);
                        bool glow = tuningLamp.Effect is not null && stereoLamp.Effect is not null;
                        vmType.GetProperty("RadioLocked")!.SetValue(vm, false);
                        RadioLayout();
                        string offT = ColorOf(tuningLamp.Fill);
                        Console.WriteLine($"radio lamps        : {skinId} locked TUNING {litT} STEREO {litS} glow {glow} | unlocked {offT}");
                        if (litT != "#FF2E9BFF" || litS != "#FFE83A1E" || offT != "#FF33373D" || !glow)
                        {
                            Console.WriteLine($"FAIL: radio lock-on lamps do not light for {skinId}");
                            return 12;
                        }
                    }

                    var snap = RadioSnap();
                    var dialBox = Bounds(dialCanvas, root);
                    var vuBox = Bounds(vuHost, root);
                    double dialFace = FirstBlueColumn(snap, dialBox);
                    double vuFace = FirstBlueColumn(snap, vuBox);
                    double delta = (dialFace < 0 || vuFace < 0) ? double.NaN : vuFace - dialFace;
                    Console.WriteLine(FormattableString.Invariant(
                        $"radio left align   : {skinId} dial canvas x {dialBox.X:0.#} w {dialBox.Width:0.#} | vu host x {vuBox.X:0.#} | dial face {dialFace:0.#} | vu face {vuFace:0.#} | delta {delta:0.#}"));

                    var radioPng = System.IO.Path.Combine(AppContext.BaseDirectory, $"radio-render-{skinId}.png");
                    var radioEncoder = new PngBitmapEncoder();
                    radioEncoder.Frames.Add(BitmapFrame.Create(snap));
                    using (var fs = System.IO.File.Create(radioPng))
                        radioEncoder.Save(fs);

                    if (double.IsNaN(delta) || Math.Abs(delta) > 1.5)
                    {
                        Console.WriteLine($"FAIL: radio dial/VU faces are not left aligned for {skinId}");
                        return 8;
                    }
                }

                // Detached bar display (RadioBarWindow): same left-alignment rule on a 1920x440 surface.
                var radioBar = new SasSelector.App.Views.RadioBarWindow((SasSelector.App.ViewModels.MainViewModel)vm);
                var radioBarRoot = (FrameworkElement)radioBar.Content;
                var barPosition = radioBar.GetType().GetMethod("PositionNeedle", BindingFlags.NonPublic | BindingFlags.Instance);
                for (int pass = 0; pass < 2; pass++)
                {
                    radioBarRoot.Measure(new Size(1920, 440));
                    radioBarRoot.Arrange(new Rect(0, 0, 1920, 440));
                    radioBarRoot.UpdateLayout();
                    barPosition?.Invoke(radioBar, null);
                }
                radioBarRoot.Measure(new Size(1920, 440));
                radioBarRoot.Arrange(new Rect(0, 0, 1920, 440));
                radioBarRoot.UpdateLayout();
                var barDial = radioBar.FindName("BarDialCanvas") as FrameworkElement;
                var barVu = radioBar.FindName("BarVuImage") as FrameworkElement;
                if (barDial is not null && barVu is not null)
                {
                    var barSnap = new RenderTargetBitmap(1920, 440, 96, 96, PixelFormats.Pbgra32);
                    barSnap.Render(radioBarRoot);
                    var barDialBox = Bounds(barDial, radioBarRoot);
                    var barVuBox = Bounds(barVu, radioBarRoot);
                    double barDialFace = FirstBlueColumn(barSnap, barDialBox);
                    double barVuFace = FirstBlueColumn(barSnap, barVuBox);
                    double barDelta = (barDialFace < 0 || barVuFace < 0) ? double.NaN : barVuFace - barDialFace;
                    Console.WriteLine(FormattableString.Invariant(
                        $"radio bar align    : root {radioBarRoot.ActualWidth:0.#}x{radioBarRoot.ActualHeight:0.#} | dial x {barDialBox.X:0.#} w {barDialBox.Width:0.#} | vu x {barVuBox.X:0.#} w {barVuBox.Width:0.#} | dial face {barDialFace:0.#} | vu face {barVuFace:0.#} | delta {barDelta:0.#}"));
                    if (double.IsNaN(barDelta) || Math.Abs(barDelta) > 1.5)
                    {
                        Console.WriteLine("FAIL: radio bar window dial/VU faces are not left aligned");
                        return 8;
                    }
                }
            }

            try
            {
                if (System.IO.File.Exists(probeConfig))
                    System.IO.File.Delete(probeConfig);
            }
            catch
            {
            }

            return 0;
        }

        private static void Collect(DependencyObject node, FrameworkElement root, List<(FrameworkElement, Rect)> sink)
        {
            if (node is FrameworkElement fe)
                sink.Add((fe, Bounds(fe, root)));

            var count = VisualTreeHelper.GetChildrenCount(node);
            for (var i = 0; i < count; i++)
                Collect(VisualTreeHelper.GetChild(node, i), root, sink);
        }

        private static Rect Bounds(FrameworkElement element, FrameworkElement root)
        {
            try
            {
                var transform = element.TransformToAncestor(root);
                return transform.TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
            }
            catch
            {
                return Rect.Empty;
            }
        }

        /// <summary>300x300 orange-to-blue horizontal ramp; blurring keeps the ramp so the backdrop width is measurable.</summary>
        private static ImageSource MakeArt()
        {
            const int n = 300;
            var pixels = new byte[n * n * 4];   // Pbgra32
            for (var y = 0; y < n; y++)
            {
                for (var x = 0; x < n; x++)
                {
                    var t = (double)x / (n - 1);
                    var i = ((y * n) + x) * 4;
                    pixels[i + 0] = (byte)Math.Round(40 + (190 * t));    // B
                    pixels[i + 1] = (byte)Math.Round(70 + (60 * t));     // G
                    pixels[i + 2] = (byte)Math.Round(210 - (170 * t));   // R
                    pixels[i + 3] = 255;                                 // A
                }
            }

            var bmp = new WriteableBitmap(n, n, 96, 96, PixelFormats.Pbgra32, null);
            bmp.WritePixels(new Int32Rect(0, 0, n, n), pixels, n * 4, 0);
            bmp.Freeze();
            return bmp;
        }
    }
}
