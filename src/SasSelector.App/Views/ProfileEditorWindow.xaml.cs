using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using SasSelector.App.Services;
using SasSelector.Core.Models;
using SasSelector.Core.Services;

namespace SasSelector.App.Views;

public sealed record AudioChoice(string? Id, string? Name, bool IsMissing = false)
{
    /// <summary>
    /// Display text for the combo box. The "(연결 안 됨)" marker is display-only and is never stored back
    /// into the profile / event rule (Name always holds the clean device friendly name).
    /// </summary>
    public string DisplayName => Id is null
        ? "변경 안 함"
        : IsMissing
            ? $"{Name ?? Id}{AudioDeviceNameHelper.MissingSuffix}"
            : Name ?? Id;

    public override string ToString() => DisplayName;
}

public sealed record IntChoice(int? Value, string DisplayName)
{
    public override string ToString() => DisplayName;
}

public sealed record BoolChoice(bool? Value, string DisplayName)
{
    public override string ToString() => DisplayName;
}

public sealed record ApoModeChoice(EqualizerApoMode Mode, string DisplayName)
{
    public override string ToString() => DisplayName;
}

public partial class ProfileEditorWindow : Window
{
    private readonly Guid _profileId;
    private readonly bool _isDeviceSubwooferOn;

    public ProfileEditorWindow(
        SoundChainProfile? existing,
        IReadOnlyList<AudioEndpointInfo> playbackDevices,
        IReadOnlyList<AudioEndpointInfo> recordingDevices,
        PortAliases aliases,
        bool isDeviceSubwooferOn)
    {
        InitializeComponent();
        SourceInitialized += (_, _) => ThemeService.ApplyWindowChrome(this);

        _profileId = existing?.Id ?? Guid.NewGuid();
        _isDeviceSubwooferOn = isDeviceSubwooferOn;
        NameBox.Text = existing?.Name ?? string.Empty;
        NotifyCheck.IsChecked = existing?.NotifyWhenTriggered ?? true;

        var pbItems = BuildEndpointChoices(playbackDevices, existing?.PlaybackDeviceId, existing?.PlaybackDeviceName);
        var recItems = BuildEndpointChoices(recordingDevices, existing?.RecordingDeviceId, existing?.RecordingDeviceName);
        var commPbItems = BuildEndpointChoices(playbackDevices, existing?.CommunicationPlaybackDeviceId, existing?.CommunicationPlaybackDeviceName);
        var commRecItems = BuildEndpointChoices(recordingDevices, existing?.CommunicationRecordingDeviceId, existing?.CommunicationRecordingDeviceName);

        PlaybackCombo.ItemsSource = pbItems;
        RecordingCombo.ItemsSource = recItems;
        CommPlaybackCombo.ItemsSource = commPbItems;
        CommRecordingCombo.ItemsSource = commRecItems;

        PlaybackCombo.SelectedItem = FindAudioChoice(pbItems, existing?.PlaybackDeviceId);
        RecordingCombo.SelectedItem = FindAudioChoice(recItems, existing?.RecordingDeviceId);
        CommPlaybackCombo.SelectedItem = FindAudioChoice(commPbItems, existing?.CommunicationPlaybackDeviceId);
        CommRecordingCombo.SelectedItem = FindAudioChoice(commRecItems, existing?.CommunicationRecordingDeviceId);

        var apoModes = new List<ApoModeChoice>
        {
            new(EqualizerApoMode.Unchanged, "변경 안 함"),
            new(EqualizerApoMode.Bypass, "APO 바이패스 (필터 끄기)"),
            new(EqualizerApoMode.IncludeFile, "설정 파일 Include (.txt)")
        };
        ApoModeCombo.ItemsSource = apoModes;
        ApoModeCombo.SelectedItem = apoModes.FirstOrDefault(m => m.Mode == (existing?.EqualizerApoMode ?? EqualizerApoMode.Unchanged)) ?? apoModes[0];
        ApoPathBox.Text = existing?.EqualizerApoIncludePath ?? string.Empty;
        UpdateApoPathVisibility();

        if (_isDeviceSubwooferOn)
        {
            ChainSubHint.Text = "기기 Subwoofer ON · Speaker C [SUB]만 상시 서브우퍼 출력으로 고정되어 선택 옵션에서 제외됩니다. (Amp 3은 계속 사용 가능) 별칭이 없거나 '미사용'인 포트도 제외됩니다.";
            var subItems = new List<BoolChoice>
            {
                new(null, "변경 안 함"),
                new(true, "Subwoofer ON"),
                new(false, "Subwoofer OFF")
            };
            SubwooferCombo.ItemsSource = subItems;
            SubwooferCombo.IsEnabled = true;
            SubwooferCombo.SelectedItem = subItems.FirstOrDefault(x => x.Value == existing?.SasSubwoofer) ?? subItems[0];
        }
        else
        {
            ChainSubHint.Text = "기기 Subwoofer OFF · Speaker C가 일반 채널로 활성화되며, 체인의 Subwoofer 설정은 비활성화됩니다. 별칭이 없거나 '미사용'인 포트는 선택 옵션에서 제외됩니다.";
            var disabledSubItems = new List<BoolChoice>
            {
                new(null, "비활성 (기기 Subwoofer OFF)")
            };
            SubwooferCombo.ItemsSource = disabledSubItems;
            SubwooferCombo.SelectedIndex = 0;
            SubwooferCombo.IsEnabled = false;
        }

        // Source 1..3 are ALWAYS available regardless of Subwoofer mode
        var srcItems = BuildPortChoices(PortKind.Source, aliases, excludeSubChannel3: false);
        // AMP 3 stays selectable while Subwoofer is ON; only SPK C is dedicated to SUB.
        var ampItems = BuildPortChoices(PortKind.Amp, aliases, excludeSubChannel3: false);
        var spkItems = BuildPortChoices(PortKind.Speaker, aliases, excludeSubChannel3: _isDeviceSubwooferOn);

        SourceCombo.ItemsSource = srcItems;
        AmpCombo.ItemsSource = ampItems;
        SpeakerCombo.ItemsSource = spkItems;

        SourceCombo.SelectedItem = srcItems.FirstOrDefault(x => x.Value == existing?.SasSourceIndex) ?? srcItems[0];
        AmpCombo.SelectedItem = ampItems.FirstOrDefault(x => x.Value == existing?.SasAmpIndex) ?? ampItems[0];
        SpeakerCombo.SelectedItem = spkItems.FirstOrDefault(x => x.Value == existing?.SasSpeakerIndex) ?? spkItems[0];
    }

    public SoundChainProfile? ResultProfile { get; private set; }

    private void ApoModeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e) => UpdateApoPathVisibility();

    private void UpdateApoPathVisibility()
    {
        bool showPath = (ApoModeCombo.SelectedItem as ApoModeChoice)?.Mode == EqualizerApoMode.IncludeFile;
        ApoPathRow.IsEnabled = showPath;
        ApoPathRow.Opacity = showPath ? 1.0 : 0.45;
    }

    private void BrowseApoFile_Click(object sender, RoutedEventArgs e)
    {
        var initialDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "EqualizerAPO", "config");
        if (!string.IsNullOrWhiteSpace(ApoPathBox.Text) && Path.GetDirectoryName(ApoPathBox.Text) is string d && Directory.Exists(d))
            initialDir = d;
        else if (!Directory.Exists(initialDir))
            initialDir = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

        var dlg = new OpenFileDialog
        {
            Title = "Equalizer APO Include 파일 선택",
            Filter = "Equalizer APO Config (*.txt)|*.txt|All Files (*.*)|*.*",
            InitialDirectory = initialDir
        };

        if (dlg.ShowDialog(this) == true)
        {
            ApoPathBox.Text = dlg.FileName;
        }
    }

    private void ClearApoFile_Click(object sender, RoutedEventArgs e) => ApoPathBox.Text = string.Empty;

    private static List<AudioChoice> BuildEndpointChoices(
        IReadOnlyList<AudioEndpointInfo> endpoints,
        string? savedId,
        string? savedName)
    {
        var list = new List<AudioChoice> { new(null, "변경 안 함") };
        foreach (var ep in endpoints)
        {
            list.Add(new AudioChoice(ep.Id, ep.FriendlyName));
        }

        if (!string.IsNullOrWhiteSpace(savedId) &&
            !list.Any(x => string.Equals(x.Id, savedId, StringComparison.OrdinalIgnoreCase)))
        {
            var cleanName = AudioDeviceNameHelper.StripMissingSuffix(savedName);
            list.Add(new AudioChoice(
                savedId,
                string.IsNullOrWhiteSpace(cleanName) ? savedId : cleanName,
                IsMissing: true));
        }

        return list;
    }

    private static AudioChoice FindAudioChoice(List<AudioChoice> items, string? id) =>
        items.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase)) ?? items[0];

    private static List<IntChoice> BuildPortChoices(PortKind kind, PortAliases aliases, bool excludeSubChannel3)
    {
        var list = new List<IntChoice> { new(null, "변경 안 함") };
        int count = excludeSubChannel3 ? 2 : PortAliases.SlotCount;
        for (int i = 0; i < count; i++)
        {
            // Ports marked "미사용" (or left blank) are disabled and cannot be part of a sound chain.
            if (!PortAliasHelper.IsSlotUsed(aliases, kind, i))
                continue;

            list.Add(new IntChoice(i, PortAliasHelper.FormatDisplay(aliases, kind, i)));
        }
        return list;
    }

    private void ClearPlayback_Click(object sender, RoutedEventArgs e) => PlaybackCombo.SelectedIndex = 0;
    private void ClearRecording_Click(object sender, RoutedEventArgs e) => RecordingCombo.SelectedIndex = 0;
    private void ClearCommPlayback_Click(object sender, RoutedEventArgs e) => CommPlaybackCombo.SelectedIndex = 0;
    private void ClearCommRecording_Click(object sender, RoutedEventArgs e) => CommRecordingCombo.SelectedIndex = 0;

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        var name = NameBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            MessageBox.Show(this, "프로필 이름을 입력하세요.", "입력 확인", MessageBoxButton.OK, MessageBoxImage.Warning);
            NameBox.Focus();
            return;
        }

        var apoMode = (ApoModeCombo.SelectedItem as ApoModeChoice)?.Mode ?? EqualizerApoMode.Unchanged;
        var apoPath = ApoPathBox.Text.Trim();
        if (apoMode == EqualizerApoMode.IncludeFile && string.IsNullOrWhiteSpace(apoPath))
        {
            MessageBox.Show(this, "Include할 Equalizer APO .txt 파일을 선택하세요.", "입력 확인", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var pb = PlaybackCombo.SelectedItem as AudioChoice;
        var rec = RecordingCombo.SelectedItem as AudioChoice;
        var cpb = CommPlaybackCombo.SelectedItem as AudioChoice;
        var crec = CommRecordingCombo.SelectedItem as AudioChoice;

        ResultProfile = new SoundChainProfile
        {
            Id = _profileId,
            Name = name,
            NotifyWhenTriggered = NotifyCheck.IsChecked == true,
            PlaybackDeviceId = pb?.Id,
            PlaybackDeviceName = pb?.Id is null ? null : pb.Name,
            RecordingDeviceId = rec?.Id,
            RecordingDeviceName = rec?.Id is null ? null : rec.Name,
            CommunicationPlaybackDeviceId = cpb?.Id,
            CommunicationPlaybackDeviceName = cpb?.Id is null ? null : cpb.Name,
            CommunicationRecordingDeviceId = crec?.Id,
            CommunicationRecordingDeviceName = crec?.Id is null ? null : crec.Name,
            EqualizerApoMode = apoMode,
            EqualizerApoIncludePath = apoMode == EqualizerApoMode.IncludeFile ? apoPath : null,
            SasSourceIndex = (SourceCombo.SelectedItem as IntChoice)?.Value,
            SasAmpIndex = (AmpCombo.SelectedItem as IntChoice)?.Value,
            SasSpeakerIndex = (SpeakerCombo.SelectedItem as IntChoice)?.Value,
            SasSubwoofer = _isDeviceSubwooferOn ? (SubwooferCombo.SelectedItem as BoolChoice)?.Value : null
        };

        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
