using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using QRCoder;

namespace SasSelector.App.Views;

public partial class QrExportWindow : Window
{
    private readonly string _payload;

    public QrExportWindow(string payload, string summary)
    {
        InitializeComponent();
        SourceInitialized += (_, _) => Services.ThemeService.ApplyWindowChrome(this);
        _payload = payload;
        SummaryText.Text = summary;
        QrImage.Source = RenderQrBitmap(payload);
    }

    private static BitmapImage RenderQrBitmap(string text)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(text, QRCodeGenerator.ECCLevel.L);
        var pngQr = new PngByteQRCode(data);
        byte[] bytes = pngQr.GetGraphic(12);

        var bmp = new BitmapImage();
        using var ms = new MemoryStream(bytes);
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.StreamSource = ms;
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }

    private void CopyText_OnClick(object sender, RoutedEventArgs e)
    {
        Clipboard.SetText(_payload);
        SummaryText.Text = "QR 코드 텍스트를 클립보드에 복사했습니다.";
    }

    private void Close_OnClick(object sender, RoutedEventArgs e) => Close();
}
