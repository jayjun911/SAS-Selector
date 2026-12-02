using BarcodeScanning;
using SasSelector.Core.Services;

namespace SasSelector.Mobile.Pages;

public partial class QrScannerPage : ContentPage
{
    private readonly Action<QrSyncPayload> _onScanned;
    private bool _handled;

    public QrScannerPage(Action<QrSyncPayload> onScanned)
    {
        InitializeComponent();
        _onScanned = onScanned;
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();

        await Methods.AskForRequiredPermissionAsync();
        await Task.Delay(150);
        ScannerView.CameraEnabled = true;
    }

    protected override void OnDisappearing()
    {
        ScannerView.CameraEnabled = false;
        base.OnDisappearing();
    }

    private void ScannerView_OnDetectionFinished(object? sender, OnDetectionFinishedEventArg e)
    {
        if (_handled || e.BarcodeResults is null || e.BarcodeResults.Count == 0)
            return;

        foreach (var item in e.BarcodeResults)
        {
            var raw = string.IsNullOrWhiteSpace(item.RawValue) ? item.DisplayValue : item.RawValue;
            if (string.IsNullOrWhiteSpace(raw))
                continue;

            if (!QrSyncCodec.TryDecode(raw, out var payload) || payload is null)
            {
                MainThread.BeginInvokeOnMainThread(() =>
                {
                    HintLabel.Text = "S.A.S Selector QR이 아닙니다. PC [모바일 QR 내보내기] QR을 비춰주세요.";
                });
                continue;
            }

            _handled = true;
            MainThread.BeginInvokeOnMainThread(async () =>
            {
                ScannerView.CameraEnabled = false;
                await Navigation.PopModalAsync();
                _onScanned(payload);
            });
            return;
        }
    }

    private async void Cancel_OnClicked(object? sender, EventArgs e)
    {
        ScannerView.CameraEnabled = false;
        await Navigation.PopModalAsync();
    }
}
