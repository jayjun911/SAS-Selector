using System.Text.Json.Serialization;

namespace SasSelector.Core.Models;

public enum OperatingMode
{
    Select = 0,
    Bypass = 1,
    Compare = 2,
    Test = 3
}

public enum DisplayMode
{
    Fft = 0,
    None = 2,
    TestText = 3,
    Vu1 = 4,
    Vu2 = 5,
    Vu3 = 6,
    Vu4 = 7
}

public enum FftGainLevel
{
    Db0 = 0,
    Db10 = 1,
    Db20 = 2
}

public enum TestViewMode
{
    Off = 0,
    Amp1And2 = 1,
    Amp2And3 = 2
}

/// <summary>
/// Raw JSON DTO returned by GET /api/state on the S.A.S Selector firmware.
/// </summary>
public sealed record DeviceStateDto
{
    [JsonPropertyName("p")] public int P { get; init; }
    [JsonPropertyName("menu")] public int Menu { get; init; }
    [JsonPropertyName("m")] public int M { get; init; }
    [JsonPropertyName("src")] public int Src { get; init; }
    [JsonPropertyName("amp")] public int Amp { get; init; }
    [JsonPropertyName("spk")] public int Spk { get; init; }
    [JsonPropertyName("d")] public int D { get; init; }
    [JsonPropertyName("vb")] public int Vb { get; init; }
    [JsonPropertyName("sh")] public int Sh { get; init; }
    [JsonPropertyName("sw")] public int Sw { get; init; }
    [JsonPropertyName("fg")] public int Fg { get; init; }
    [JsonPropertyName("g1")] public int G1 { get; init; }
    [JsonPropertyName("g2")] public int G2 { get; init; }
    [JsonPropertyName("g3")] public int G3 { get; init; }
    [JsonPropertyName("tv")] public int Tv { get; init; }
    [JsonPropertyName("tn")] public int Tn { get; init; }
    [JsonPropertyName("tm")] public string Tm { get; init; } = string.Empty;
    [JsonPropertyName("l")] public double L { get; init; }
    [JsonPropertyName("r")] public double R { get; init; }
    [JsonPropertyName("ch")] public int Ch { get; init; } = 3;
    [JsonPropertyName("v333")] public int V333 { get; init; } = 1;
    [JsonPropertyName("ssid")] public string Ssid { get; init; } = string.Empty;
    [JsonPropertyName("ip")] public string Ip { get; init; } = string.Empty;

    public DeviceState ToDomain() => new(this);
}

/// <summary>
/// Verified domain representation of S.A.S Selector hardware state.
/// </summary>
public sealed record DeviceState
{
    public DeviceState() { }

    public DeviceState(DeviceStateDto dto)
    {
        IsPoweredOn = dto.P != 0;
        IsHardwareMenuLocked = dto.Menu != 0;
        Mode = Enum.IsDefined(typeof(OperatingMode), dto.M)
            ? (OperatingMode)dto.M
            : OperatingMode.Select;
        SourceIndex = Math.Max(0, dto.Src);
        AmpIndex = Math.Max(0, dto.Amp);
        SpeakerIndex = Math.Max(0, dto.Spk);
        Display = Enum.IsDefined(typeof(DisplayMode), dto.D)
            ? (DisplayMode)dto.D
            : DisplayMode.None;
        // CRITICAL: Firmware 'vb' is Volume Bypass flag (1 = Volume OFF, 0 = Volume ON).
        IsVolumeOn = dto.Vb == 0;
        IsSpeakerGainHigh = dto.Sh != 0;
        IsSubwooferOn = dto.Sw != 0;
        FftGain = Enum.IsDefined(typeof(FftGainLevel), dto.Fg)
            ? (FftGainLevel)dto.Fg
            : FftGainLevel.Db0;
        Att1Raw = Math.Clamp(dto.G1, 0, 190);
        Att2Raw = Math.Clamp(dto.G2, 0, 190);
        Att3Raw = Math.Clamp(dto.G3, 0, 190);
        TestView = Enum.IsDefined(typeof(TestViewMode), dto.Tv)
            ? (TestViewMode)dto.Tv
            : TestViewMode.Off;
        IsAutoTuning = dto.Tn != 0;
        TuneMessage = dto.Tm ?? string.Empty;
        LevelLeftDb = dto.L;
        LevelRightDb = dto.R;
        ChannelCount = dto.Ch > 0 ? dto.Ch : 3;
        IsV333 = dto.V333 != 0;
        Ssid = dto.Ssid ?? string.Empty;
        Ip = dto.Ip ?? string.Empty;
    }

    public bool IsPoweredOn { get; init; }
    public bool IsHardwareMenuLocked { get; init; }
    public OperatingMode Mode { get; init; } = OperatingMode.Select;
    public int SourceIndex { get; init; }
    public int AmpIndex { get; init; }
    public int SpeakerIndex { get; init; }
    public DisplayMode Display { get; init; } = DisplayMode.Fft;
    public bool IsVolumeOn { get; init; } = true;
    public bool IsSpeakerGainHigh { get; init; }
    public bool IsSubwooferOn { get; init; }
    public FftGainLevel FftGain { get; init; } = FftGainLevel.Db0;
    public int Att1Raw { get; init; }
    public int Att2Raw { get; init; }
    public int Att3Raw { get; init; }
    public TestViewMode TestView { get; init; } = TestViewMode.Off;
    public bool IsAutoTuning { get; init; }
    public string TuneMessage { get; init; } = string.Empty;
    public double LevelLeftDb { get; init; } = -99.0;
    public double LevelRightDb { get; init; } = -99.0;
    public int ChannelCount { get; init; } = 3;
    public bool IsV333 { get; init; } = true;
    public string Ssid { get; init; } = string.Empty;
    public string Ip { get; init; } = string.Empty;

    public bool AreControlsEnabled => IsPoweredOn && !IsHardwareMenuLocked;
    public bool IsTestMode => Mode == OperatingMode.Test;
    public bool IsBypassMode => Mode == OperatingMode.Bypass;
    public bool IsSourceDisabled => !AreControlsEnabled || IsBypassMode;
    public bool IsAttenuationDisabled => !AreControlsEnabled || IsAutoTuning;

    /// <summary>
    /// Amp slots are only limited by power / on-device menu state.
    /// On V333 hardware, Subwoofer mode permanently locks SPK C only, so AMP 3 stays selectable.
    /// </summary>
    public bool IsAmpSlotDisabled(int ampIndex) => !AreControlsEnabled;

    public bool IsSpeakerSlotDisabled(int speakerIndex) =>
        !AreControlsEnabled || (IsV333 && IsSubwooferOn && speakerIndex > 1);

    public static string FormatAttenuationDb(int rawValue)
    {
        int clamped = Math.Clamp(rawValue, 0, 190);
        return $"-{clamped / 2.0:0.0} dB";
    }

    public static string FormatLevelDb(double db) =>
        db <= -90.0 ? "--- dB" : $"{db:0.0} dB";
}
