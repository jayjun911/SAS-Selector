using SasSelector.Core.Services;
using ZXing.Net.Maui;

namespace SasSelector.Mobile.Pages;

public partial class QrScannerPage : ContentPage
{
    private readonly Action<QrSyncPayload> _onScanned;
    private bool _handled;

    public QrScannerPage(Action<QrSyncPayload> onScanned)
    {
        InitializeComponent();
        _onScanned = onScanned;
        BarcodeView.Options = new BarcodeReaderOptions
        {
            Formats = BarcodeFormat.QrCode,
            AutoRotate = true,
            Multiple = false
        };
    }

    private void BarcodeView_OnBarcodesDetected(object? sender, BarcodeDetectionEventArgs e)
    {
        if (_handled)
            return;

        var raw = e.Results?.FirstOrDefault()?.Value;
        if (string.IsNullOrWhiteSpace(raw))
            return;

        if (!QrSyncCodec.TryDecode(raw, out var payload) || payload is null)
        {
            MainThread.BeginInvokeOnMainThread(() =>
            {
                HintLabel.Text = "S.A.S Selector 설정 QR이 아닙니다. PC 앱 QR을 비춰주세요.";
            });
            return;
        }

        _handled = true;
        BarcodeView.IsDetecting = false;

        MainThread.BeginInvokeOnMainThread(async () =>
        {
            await Navigation.PopModalAsync();
            _onScanned(payload);
        });
    }

    private async void Cancel_OnClicked(object? sender, EventArgs e)
    {
        BarcodeView.IsDetecting = false;
        await Navigation.PopModalAsync();
    }
}
