using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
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

            var provider = (IServiceProvider)appType
                .GetMethod("ConfigureServices", BindingFlags.NonPublic | BindingFlags.Static)
                .Invoke(null, null);

            var win = (Window)provider.GetService(typeof(SasSelector.App.Views.MainWindow));
            var vm = win.DataContext ?? provider.GetService(typeof(SasSelector.App.ViewModels.MainViewModel));
            var vmType = vm.GetType();

            var art = MakeArt();
            vmType.GetProperty("AlbumView").SetValue(vm, true);
            vmType.GetProperty("AlbumArtSource").SetValue(vm, art);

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
