using System.Windows;
using System.Windows.Media;
using SasSelector.Core.Models;
using SasSelector.Core.Network;
using SasSelector.Core.Services;

namespace SasSelector.App.Views;

public partial class InitialSetupWindow : Window
{
    private readonly IConfigService _configService;
    private readonly ISasApiClient _apiClient;
    private readonly IMacDiscoveryService _discoveryService;

    public InitialSetupWindow(
        IConfigService configService,
        ISasApiClient apiClient,
        IMacDiscoveryService discoveryService)
    {
        InitializeComponent();
        SourceInitialized += (_, _) => Services.ThemeService.ApplyWindowChrome(this);
        _configService = configService;
        _apiClient = apiClient;
        _discoveryService = discoveryService;

        var cfg = _configService.Current;
        HostBox.Text = cfg.DeviceHost;
        PortBox.Text = cfg.DevicePort.ToString();
        MacBox.Text = cfg.DeviceMac;
    }

    private async void AutoScan_Click(object sender, RoutedEventArgs e)
    {
        int port = ParsePort();
        SetBusy(true, "로컬 네트워크에서 S.A.S Selector 기기를 검색하고 있습니다...");
        try
        {
            var found = await _discoveryService.DiscoverFirstDeviceAsync(port: port, probeTimeoutMs: 900);
            if (found is null)
            {
                SetStatus("네트워크에서 기기를 자동으로 찾지 못했습니다. 기기 전원 및 Wi-Fi 연결을 확인하거나 IP를 직접 입력하세요.", isError: true);
                return;
            }

            HostBox.Text = found.IpAddress;
            MacBox.Text = found.MacAddress;
            var ssid = string.IsNullOrWhiteSpace(found.State.Ssid) ? "-" : found.State.Ssid;
            SetStatus($"기기 발견! IP: {found.IpAddress} · MAC: {found.MacAddress} · Wi-Fi: {ssid} — [연결 확인 및 저장]을 누르세요.", isError: false);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void ConnectAndSave_Click(object sender, RoutedEventArgs e)
    {
        var host = HostBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(host))
        {
            SetStatus("기기의 IP 주소 또는 호스트명을 입력하세요.", isError: true);
            HostBox.Focus();
            return;
        }

        int port = ParsePort();
        var tmpConfig = new AppConfig { DeviceHost = host, DevicePort = port };
        var baseUri = tmpConfig.BuildBaseUri();

        SetBusy(true, $"{baseUri} 연결을 확인하고 있습니다...");
        try
        {
            var state = await _apiClient.TryGetStateAsync(baseUri, 2500);
            if (state is null)
            {
                SetStatus($"{baseUri} 에 연결할 수 없습니다. IP와 전원 상태를 확인하거나 [자동 검색]을 시도하세요.", isError: true);
                return;
            }

            // Capture MAC via ARP from the verified IP (or fall back to manual MAC input)
            var resolvedMac = await _discoveryService.ResolveMacForHostAsync(
                string.IsNullOrWhiteSpace(state.Ip) ? host : state.Ip);
            var manualMac = MacAddressHelper.Normalize(MacBox.Text);
            var finalMac = !string.IsNullOrEmpty(resolvedMac) ? resolvedMac : manualMac;

            if (!string.IsNullOrEmpty(finalMac))
                MacBox.Text = finalMac;

            _configService.Update(c =>
            {
                c.HasCompletedInitialSetup = true;
                c.DeviceHost = host;
                c.DevicePort = port;
                if (!string.IsNullOrEmpty(finalMac))
                    c.DeviceMac = finalMac;
            });

            DialogResult = true;
            Close();
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void Skip_Click(object sender, RoutedEventArgs e)
    {
        _configService.Update(c => c.HasCompletedInitialSetup = true);
        DialogResult = false;
        Close();
    }

    private int ParsePort() =>
        int.TryParse(PortBox.Text.Trim(), out int p) && p is > 0 and <= 65535 ? p : 80;

    private void SetBusy(bool busy, string? message = null)
    {
        AutoScanBtn.IsEnabled = !busy;
        ConnectSaveBtn.IsEnabled = !busy;
        SkipBtn.IsEnabled = !busy;
        HostBox.IsEnabled = !busy;
        PortBox.IsEnabled = !busy;
        MacBox.IsEnabled = !busy;

        if (!string.IsNullOrWhiteSpace(message))
        {
            SetStatus(message, isError: false);
        }
    }

    private void SetStatus(string text, bool isError)
    {
        StatusText.Text = text;
        StatusText.Foreground = new SolidColorBrush(isError
            ? Color.FromRgb(0xFC, 0xA5, 0xA5)
            : Color.FromRgb(0x86, 0xEF, 0xAC));
        StatusText.Visibility = Visibility.Visible;
    }
}
