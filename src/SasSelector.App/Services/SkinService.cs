using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using SasSelector.Core.Diagnostics;

namespace SasSelector.App.Services;

/// <summary>텍스트(라벨) 스타일 — 스킨 폴더의 style.json.</summary>
public sealed class SkinTextStyle
{
    public string? FontFile { get; init; }
    public string? FontFamily { get; init; }
    public double Size { get; init; } = 10;
    public string Weight { get; init; } = "SemiBold";
    public string Color { get; init; } = "#9A9EA6";
    public bool GlowEnabled { get; init; }
    public string GlowColor { get; init; } = "#000000";
    public double GlowBlur { get; init; }
    public double GlowOpacity { get; init; }
    public string Scope { get; init; } = "labels";
}

/// <summary>VU 바늘 기하/색 — 스킨 폴더의 skin.json needle 블록.</summary>
public sealed class NeedleSpec
{
    public string Color { get; init; } = "#0E1620";
    public double Width { get; init; } = 1.4;
    public double Length { get; init; } = 67.5;
    public double PivotX { get; init; } = 0.5243;   // 185 기준
    public double PivotY { get; init; } = 0.8717;   // 92 기준
    public double CapRadius { get; init; } = 3.15;
}

/// <summary>FM 다이얼 바늘 스펙 — 스킨 폴더의 radio.json. 다이얼 좌표는 이미지 폭 기준 정규화(0..1).</summary>
public sealed class RadioNeedleSpec
{
    public string Color { get; init; } = "#E83A1E";
    public double Width { get; init; } = 2.0;
    public double Dial88X { get; init; } = 0.301;
    public double Dial108X { get; init; } = 0.897;

    /// <summary>Glass-face left inset of radio-dial.png / radio-vu.png (fraction of the image width).
    /// Both assets carry their own bezel padding, so the panel shifts the VU host by the difference
    /// of the two insets to left-align the lit faces. Defaults = the bundled Default skin artwork
    /// (a skin without radio.json falls back to the Default PNGs).</summary>
    public double DialFaceLeftX { get; init; } = 0.00525;
    public double VuFaceLeftX { get; init; } = 0.01;

    /// <summary>Radio VU needle: pivot and length as fractions of the VU glass artwork (the needle
    /// hangs from the bottom centre like the rack VU). Defaults = the bundled Default artwork.</summary>
    public double VuPivotX { get; init; } = 0.4438;
    public double VuPivotY { get; init; } = 0.8717;
    public double VuNeedleLength { get; init; } = 0.7337;
    public string VuNeedleColor { get; init; } = "#14161A";
    public double VuNeedleWidth { get; init; } = 1.6;

    /// <summary>Half-disc hub (semicircle) at the VU bottom edge and the small cap pin on it. Fractions
    /// of the VU host height; the hub base sits on the needle pivot so the pin never floats in the glass.</summary>
    public double VuHubRadius { get; init; } = 0.085;
    public double VuPinRadius { get; init; } = 0.045;

    /// <summary>FM tuning meter needle (left of the dial): unlike the VU it is pivoted at the TOP of
    /// the glass and swings left/right downwards. Pivot and length are fractions of the dial image.</summary>
    public double TuningPivotX { get; init; } = 0.1097;
    public double TuningPivotY { get; init; } = 0.066;
    public double TuningNeedleLength { get; init; } = 0.549;
    public double TuningZoneMHz { get; init; } = 0.3;
    public double[] TuningStepAnglesNegative { get; init; } = [20, 20, 20];
    public double[] TuningStepAnglesPositive { get; init; } = [20, 20, 20];
    public double TuningParkAngle { get; init; } = 60;
    public double TuningSmoothing { get; init; } = 0.05;
    public string Layout { get; init; } = "rack";
    public double PowerButtonWidth { get; init; } = 34;
    public double PowerButtonHeight { get; init; } = 58;
}

/// <summary>스캔된 스킨(폴더). 폴더 이름 = Id = 표시명(오버라이드 가능).</summary>
public sealed class SkinInfo
{
    public required string Id { get; init; }
    public required string FolderPath { get; init; }
    public string DisplayName { get; set; } = string.Empty;
    public SkinTextStyle Style { get; set; } = new();
    public NeedleSpec Needle { get; set; } = new();
    public RadioNeedleSpec Radio { get; set; } = new();
    public double FrameWidth { get; set; }
    public string BaseColor { get; set; } = "#0A0B0D";
    public string SelectedBorderColor { get; set; } = "#C9962E";
    public string SelectedBgColor { get; set; } = "#3A2A10";
    public string SelectedGlowColor { get; set; } = "#C9962E";
    public double SelectedGlowOpacity { get; set; }
    public string TextColor { get; set; } = "#E8E6E3";
    public string MutedColor { get; set; } = "#9A9EA6";
    public string LineColor { get; set; } = "#2A2D33";
    public string SmallBgColor { get; set; } = "#15171B";
    public string SmallHoverColor { get; set; } = "#23262C";
    public double DisabledOpacity { get; set; } = 0.28;
    public bool HasComboColors { get; set; }
    public override string ToString() => DisplayName;
}

public interface ISkinService
{
    IReadOnlyList<SkinInfo> Skins { get; }
    SkinInfo? Current { get; }
    ImageSource? CurrentLogoOn { get; }
    ImageSource? CurrentLogoOff { get; }
    bool CurrentHasFrame { get; }
    double CurrentFrameWidth { get; }
    event EventHandler? SkinsChanged;

    void Initialize();
    SkinInfo? Find(string? id);
    void Apply(SkinInfo skin);
}

/// <summary>
/// assets\skins\&lt;Name&gt; 폴더를 런타임에 로드한다(재빌드 없음).
///  - 설치폴더\Skins\ (동봉) + %APPDATA%\SAS-Selector\Skins\ (사용자) 병합 스캔
///  - PNG → BitmapImage(OnLoad/Freeze) → Application.Resources["Skin.*"] (DynamicResource)
///  - style.json(글꼴/색/글로우), skin.json(needle/name) 반영
///  - FileSystemWatcher 로 폴더 추가/변경을 감지해 다시 스캔
/// </summary>
public sealed class SkinService : ISkinService, IDisposable
{
    private readonly List<SkinInfo> _skins = [];
    private readonly List<FileSystemWatcher> _watchers = [];
    private readonly System.Windows.Threading.DispatcherTimer _debounce;

    public IReadOnlyList<SkinInfo> Skins => _skins;
    public SkinInfo? Current { get; private set; }
    public ImageSource? CurrentLogoOn { get; private set; }
    public ImageSource? CurrentLogoOff { get; private set; }
    public bool CurrentHasFrame { get; private set; }
    public double CurrentFrameWidth { get; private set; }
    public event EventHandler? SkinsChanged;

    public static string UserRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SAS-Selector", "Skins");
    public static string BundledRoot => Path.Combine(AppContext.BaseDirectory, "Skins");

    public SkinService()
    {
        _debounce = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _debounce.Tick += (_, _) => { _debounce.Stop(); Refresh(); };
    }

    public void Initialize()
    {
        try { Directory.CreateDirectory(UserRoot); } catch { }
        Refresh();
        Watch(BundledRoot);
        Watch(UserRoot);
        try { DiagnosticsLog.Write("skin", $"init bundled='{BundledRoot}' user='{UserRoot}' skins={_skins.Count} ids={string.Join("|", _skins.Select(s => s.Id))}"); } catch { }
    }

    private void Watch(string root)
    {
        try
        {
            if (!Directory.Exists(root)) return;
            var w = new FileSystemWatcher(root)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite
            };
            FileSystemEventHandler h = (_, _) => Schedule();
            w.Created += h; w.Deleted += h; w.Changed += h;
            w.Renamed += (_, _) => Schedule();
            w.EnableRaisingEvents = true;
            _watchers.Add(w);
        }
        catch { }
    }

    private void Schedule()
    {
        var disp = Application.Current?.Dispatcher;
        if (disp is null) return;
        disp.BeginInvoke(() => { _debounce.Stop(); _debounce.Start(); });
    }

    public SkinInfo? Find(string? id) =>
        string.IsNullOrWhiteSpace(id) ? null
            : _skins.FirstOrDefault(s => string.Equals(s.Id, id, StringComparison.OrdinalIgnoreCase));

    private void Refresh()
    {
        var found = new Dictionary<string, SkinInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in new[] { BundledRoot, UserRoot })
        {
            if (!Directory.Exists(root)) continue;
            foreach (var dir in Directory.GetDirectories(root))
            {
                try
                {
                    var info = LoadSkin(dir);
                    if (info is not null) found[info.Id] = info;   // user root last -> overrides bundled
                }
                catch { }
            }
        }

        _skins.Clear();
        _skins.AddRange(found.Values.OrderBy(s => s.DisplayName, StringComparer.CurrentCultureIgnoreCase));
        SkinsChanged?.Invoke(this, EventArgs.Empty);
    }

    private static SkinInfo? LoadSkin(string dir)
    {
        var id = Path.GetFileName(dir.TrimEnd('\\', '/'));
        if (string.IsNullOrWhiteSpace(id)) return null;
        if (Directory.GetFiles(dir, "*.png").Length == 0) return null;

        var info = new SkinInfo { Id = id, FolderPath = dir, DisplayName = id };

        var skinJson = Path.Combine(dir, "skin.json");
        if (File.Exists(skinJson))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(skinJson));
                var r = doc.RootElement;
                if (r.TryGetProperty("name", out var nm) && nm.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(nm.GetString()))
                    info.DisplayName = nm.GetString()!;
                if (r.TryGetProperty("needle", out var nd) && nd.ValueKind == JsonValueKind.Object)
                    info.Needle = ParseNeedle(nd);
                if (r.TryGetProperty("baseColor", out var bc) && bc.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(bc.GetString()))
                    info.BaseColor = bc.GetString()!;
                if (r.TryGetProperty("frame", out var fr) && fr.ValueKind == JsonValueKind.Object)
                    info.FrameWidth = Num(fr, "width") ?? 0;
                if (r.TryGetProperty("selected", out var sel) && sel.ValueKind == JsonValueKind.Object)
                {
                    info.SelectedBorderColor = Str(sel, "border") ?? info.SelectedBorderColor;
                    info.SelectedBgColor = Str(sel, "bg") ?? info.SelectedBgColor;
                    info.SelectedGlowColor = Str(sel, "glow") ?? info.SelectedGlowColor;
                    info.SelectedGlowOpacity = Num(sel, "glowOpacity") ?? info.SelectedGlowOpacity;
                if (r.TryGetProperty("textColor", out var tc) && tc.ValueKind == JsonValueKind.String) info.TextColor = tc.GetString()!;
                if (r.TryGetProperty("mutedColor", out var mc) && mc.ValueKind == JsonValueKind.String) info.MutedColor = mc.GetString()!;
                if (r.TryGetProperty("lineColor", out var lc) && lc.ValueKind == JsonValueKind.String) info.LineColor = lc.GetString()!;
                if (r.TryGetProperty("smallBg", out var sb) && sb.ValueKind == JsonValueKind.String) info.SmallBgColor = sb.GetString()!;
                if (r.TryGetProperty("smallHover", out var sh) && sh.ValueKind == JsonValueKind.String) info.SmallHoverColor = sh.GetString()!;
                if (r.TryGetProperty("disabledOpacity", out var dop) && dop.ValueKind == JsonValueKind.Number) info.DisabledOpacity = dop.GetDouble();
                info.HasComboColors = r.TryGetProperty("textColor", out _);
                }
            }
            catch { }
        }

        var radioJson = Path.Combine(dir, "radio.json");
        if (File.Exists(radioJson))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(radioJson));
                var r = doc.RootElement;
                info.Radio = new RadioNeedleSpec
                {
                    Color = Str(r, "needleColor") ?? "#E83A1E",
                    Width = Num(r, "needleWidth") ?? 2.0,
                    Dial88X = Num(r, "dial88X") ?? 0.301,
                    Dial108X = Num(r, "dial108X") ?? 0.897,
                    DialFaceLeftX = Num(r, "dialFaceLeftX") ?? 0.00525,
                    VuFaceLeftX = Num(r, "vuFaceLeftX") ?? 0.01,
                    VuPivotX = Num(r, "vuPivotX") ?? 0.4438,
                    VuPivotY = Num(r, "vuPivotY") ?? 0.8717,
                    VuNeedleLength = Num(r, "vuNeedleLength") ?? 0.7337,
                    VuNeedleColor = Str(r, "vuNeedleColor") ?? "#14161A",
                    VuNeedleWidth = Num(r, "vuNeedleWidth") ?? 1.6,
                    VuHubRadius = Num(r, "vuHubRadius") ?? 0.085,
                    VuPinRadius = Num(r, "vuPinRadius") ?? 0.045,
                    TuningPivotX = Num(r, "tuningPivotX") ?? 0.1097,
                    TuningPivotY = Num(r, "tuningPivotY") ?? 0.066,
                    TuningNeedleLength = Num(r, "tuningNeedleLength") ?? 0.549,
                    TuningZoneMHz = Num(r, "tuningZoneMHz") ?? 0.3,
                    TuningStepAnglesNegative = r.TryGetProperty("tuningStepAnglesNegative", out var tsn) && tsn.ValueKind == System.Text.Json.JsonValueKind.Array ? tsn.EnumerateArray().Select(e => e.GetDouble()).ToArray() : [20, 20, 20],
                    TuningStepAnglesPositive = r.TryGetProperty("tuningStepAnglesPositive", out var tsp) && tsp.ValueKind == System.Text.Json.JsonValueKind.Array ? tsp.EnumerateArray().Select(e => e.GetDouble()).ToArray() : [20, 20, 20],
                    TuningParkAngle = Num(r, "tuningParkAngle") ?? 60,
                    TuningSmoothing = Num(r, "tuningSmoothing") ?? 0.05,
                    Layout = Str(r, "layout") ?? "rack",
                    PowerButtonWidth = Num(r, "powerButtonWidth") ?? 34,
                    PowerButtonHeight = Num(r, "powerButtonHeight") ?? 58
                };
            }
            catch { }
        }

        var styleJson = Path.Combine(dir, "style.json");
        if (File.Exists(styleJson))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(styleJson));
                info.Style = ParseStyle(doc.RootElement);
            }
            catch { }
        }

        return info;
    }

    private static NeedleSpec ParseNeedle(JsonElement e) => new()
    {
        Color = Str(e, "color") ?? "#0E1620",
        Width = Num(e, "width") ?? 1.4,
        Length = Num(e, "length") ?? 67.5,
        PivotX = Num(e, "pivotX") ?? 0.5243,
        PivotY = Num(e, "pivotY") ?? 0.8717,
        CapRadius = Num(e, "capRadius") ?? 3.15
    };

    private static SkinTextStyle ParseStyle(JsonElement e)
    {
        string? file = null, family = null;
        double size = 10;
        string weight = "SemiBold";
        if (e.TryGetProperty("font", out var f) && f.ValueKind == JsonValueKind.Object)
        {
            file = Str(f, "file");
            family = Str(f, "family");
            size = Num(f, "size") ?? 10;
            weight = Str(f, "weight") ?? "SemiBold";
        }

        bool glow = false; string glowColor = "#000000"; double blur = 0, opacity = 0;
        if (e.TryGetProperty("glow", out var g) && g.ValueKind == JsonValueKind.Object)
        {
            glow = g.TryGetProperty("enabled", out var en) && en.ValueKind == JsonValueKind.True;
            glowColor = Str(g, "color") ?? "#000000";
            blur = Num(g, "blurRadius") ?? 0;
            opacity = Num(g, "opacity") ?? 0;
        }

        return new SkinTextStyle
        {
            FontFile = file, FontFamily = family, Size = size, Weight = weight,
            Color = Str(e, "color") ?? "#9A9EA6",
            GlowEnabled = glow, GlowColor = glowColor, GlowBlur = blur, GlowOpacity = opacity,
            Scope = Str(e, "scope") ?? "labels"
        };
    }

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static double? Num(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

    public void Apply(SkinInfo skin)
    {
        var res = Application.Current?.Resources;
        if (res is null) return;

        Current = skin;
        var d = skin.FolderPath;

        res["SkinPowerOn"] = Load(d, "power-on");
        res["SkinPowerOff"] = Load(d, "power-off");
        res["SkinButtonOn"] = Load(d, "button-on");
        res["SkinButtonOff"] = Load(d, "button-off");
        res["SkinVuOn"] = Load(d, "vu-on");
        res["SkinVuOff"] = Load(d, "vu-off");
        CurrentLogoOn = Load(d, "logo-on");
        CurrentLogoOff = Load(d, "logo-off");
        res["SkinBgPanel"] = Load(d, "bg-panel");
        res["SkinRadioDial"] = Load(d, "radio-dial");
        res["SkinRadioVu"] = Load(d, "radio-vu");
        res["SkinRadioPreset"] = Load(d, "radio-preset");
        res["SkinRadioPresetDown"] = Load(d, "radio-preset-down");
        res["SkinRadioRoller"] = Load(d, "radio-roller");
        res["SkinRadioDimOn"] = Load(d, "radio-dim-on");
        res["SkinRadioDimOff"] = Load(d, "radio-dim-off");
        res["SkinRadioArrowLeft"] = Load(d, "radio-arrow-left");
        res["SkinRadioArrowRight"] = Load(d, "radio-arrow-right");
        res["SkinRadioArrowLeftPressed"] = Load(d, "radio-arrow-left-pressed");
        res["SkinRadioArrowRightPressed"] = Load(d, "radio-arrow-right-pressed");
        res["SkinRadioPillarLeft"] = Load(d, "panel-frame-left");
        res["SkinRadioPillarRight"] = Load(d, "panel-frame-right");
        res["SkinRadioNeedleBrush"] = Brush(skin.Radio.Color);
        res["SkinRadioNeedleWidth"] = skin.Radio.Width;
        res["SkinRadioDial88X"] = skin.Radio.Dial88X;
        res["SkinRadioDial108X"] = skin.Radio.Dial108X;
        res["SkinRadioDialFaceLeftX"] = skin.Radio.DialFaceLeftX;
        res["SkinRadioVuFaceLeftX"] = skin.Radio.VuFaceLeftX;
        res["SkinRadioVuPivotX"] = skin.Radio.VuPivotX;
        res["SkinRadioVuPivotY"] = skin.Radio.VuPivotY;
        res["SkinRadioVuNeedleLength"] = skin.Radio.VuNeedleLength;
        res["SkinRadioVuNeedleBrush"] = Brush(skin.Radio.VuNeedleColor);
        res["SkinRadioVuNeedleWidth"] = skin.Radio.VuNeedleWidth;
        res["SkinRadioVuHubRadius"] = skin.Radio.VuHubRadius;
        res["SkinRadioVuPinRadius"] = skin.Radio.VuPinRadius;
        res["SkinRadioTuningPivotX"] = skin.Radio.TuningPivotX;
        res["SkinRadioTuningPivotY"] = skin.Radio.TuningPivotY;
        res["SkinRadioTuningNeedleLength"] = skin.Radio.TuningNeedleLength;
        res["SkinRadioTuningZoneMHz"] = skin.Radio.TuningZoneMHz;
        res["SkinRadioTuningStepAnglesNegative"] = skin.Radio.TuningStepAnglesNegative;
        res["SkinRadioTuningStepAnglesPositive"] = skin.Radio.TuningStepAnglesPositive;
        res["SkinRadioTuningParkAngle"] = skin.Radio.TuningParkAngle;
        res["SkinRadioTuningSmoothing"] = skin.Radio.TuningSmoothing;
        res["SkinMorePanel"] = Load(d, "more-panel");
        // Panel-layout skins (absolute placement over a full panel image).
        res["SkinRadioPanel"] = Load(d, "radio-panel");
        res["SkinVuNeedleImage"] = Load(d, "vu-needle");
        res["SkinRadioKnob"] = Load(d, "radio-knob");
        res["SkinRadioVuNeedleImage"] = Load(d, "radio-vu-needle");
        res["SkinRadioDialNeedleImage"] = Load(d, "radio-dial-needle");
        res["SkinRadioDisplay"] = Load(d, "radio-display");
        res["SkinRadioLogo"] = Load(d, "radio-logo");
        res["SkinRadioDialOff"] = Load(d, "radio-dial-off");
        res["SkinRadioVuOff"] = Load(d, "radio-vu-off");
        res["SkinRadioKnobLabel"] = Load(d, "radio-knob-label");
        res["SkinRadioStepLabel"] = Load(d, "radio-step-label");
        res["SkinRadioStepLeft"] = Load(d, "radio-step-left");
        res["SkinRadioStepRight"] = Load(d, "radio-step-right");
        res["SkinRadioStepDownLeft"] = Load(d, "radio-step-down-left");
        res["SkinRadioStepDownRight"] = Load(d, "radio-step-down-right");
        res["SkinLayoutPanel"] = string.Equals(skin.Radio.Layout, "panel", StringComparison.OrdinalIgnoreCase);
        var lcdFont = Path.Combine(d, "DeltaDotumKR.ttf");
        var presetFont = Path.Combine(d, "Orbitron.ttf");
        res["SkinPresetFontFamily"] = File.Exists(presetFont)
            ? new FontFamily(new Uri(Path.GetDirectoryName(presetFont) + "\\"), "./#Orbitron")
            : new FontFamily("Segoe UI");
        res["SkinDisplayFontFamily"] = File.Exists(lcdFont)
            ? new FontFamily(new Uri(Path.GetDirectoryName(lcdFont) + "\\"), "./#DeltaDotumKR")
            : new FontFamily("Segoe UI");
        res["SkinTextBrush"] = Brush(skin.TextColor);
        res["SkinMutedBrush"] = Brush(skin.MutedColor);
        res["SkinLineBrush"] = Brush(skin.LineColor);
        res["SkinSmallBgBrush"] = Brush(skin.SmallBgColor);
        res["SkinSmallHoverBrush"] = Brush(skin.SmallHoverColor);
        res["SkinDisabledOpacity"] = skin.DisabledOpacity;
        {
            var (surface, popup, line, text, muted) = skin.HasComboColors
                ? (skin.SmallBgColor, skin.SmallBgColor, skin.LineColor, skin.TextColor, skin.MutedColor)
                : ("#12151B", "#171A21", "#262B36", "#E8EAF0", "#8B93A5");
            foreach (var dict in new[] { res }.Concat(res.MergedDictionaries))
            {
                dict["SurfaceAltBrush"] = Brush(surface);
                dict["PopupBgBrush"] = Brush(popup);
                dict["LineBrush"] = Brush(line);
                dict["TextBrush"] = Brush(text);
                dict["MutedBrush"] = Brush(muted);
            }
        }

        res["SkinLabelFont"] = LoadFont(d, skin.Style);
        res["SkinLabelBrush"] = Brush(skin.Style.Color);
        res["SkinLabelEffect"] = MakeGlow(skin.Style);

        var pfL = Load(d, "panel-frame-left");
        var pfR = Load(d, "panel-frame-right");
        res["SkinPanelFrameLeft"] = pfL;
        res["SkinPanelFrameRight"] = pfR;
        res["SkinMoreFrameLeft"] = Load(d, "more-frame-left");
        res["SkinMoreFrameRight"] = Load(d, "more-frame-right");
        CurrentHasFrame = pfL is not null || pfR is not null;
        double fw = skin.FrameWidth > 0
            ? skin.FrameWidth
            : (pfL is BitmapImage pfbi && pfbi.PixelHeight > 0 ? pfbi.PixelWidth * 180.0 / pfbi.PixelHeight : 0);
        CurrentFrameWidth = fw;
        res["SkinFrameWidth"] = fw;
        res["SkinBaseBrush"] = Brush(skin.BaseColor);
        res["SkinSmallSelBorder"] = Brush(skin.SelectedBorderColor);
        res["SkinSmallSelBg"] = Brush(skin.SelectedBgColor);
        res["SkinSmallSelGlow"] = MakeGlowBrush(skin.SelectedGlowColor, skin.SelectedGlowOpacity);

        var n = skin.Needle;
        double px = n.PivotX * 185.0, py = n.PivotY * 92.0;
        res["SkinNeedleBrush"] = Brush(n.Color);
        res["SkinNeedleWidth"] = n.Width;
        res["SkinNeedleLength"] = n.Length;
        res["SkinNeedleLeft"] = px - n.Width / 2.0;
        res["SkinNeedleTop"] = py - n.Length;
        res["SkinCapSize"] = n.CapRadius * 2.0;
        res["SkinCapLeft"] = px - n.CapRadius;
        res["SkinCapTop"] = py - n.CapRadius;

        try { DiagnosticsLog.Write("skin", $"apply id='{skin.Id}' folder='{skin.FolderPath}' btnOn={(res["SkinButtonOn"] != null)} btnOff={(res["SkinButtonOff"] != null)} bg={(res["SkinBgPanel"] != null)} fontOk={(res["SkinLabelFont"] != null)} resCount={res.Count}"); } catch { }
    }

    private static ImageSource? Load(string dir, string name)
    {
        var path = Path.Combine(dir, name + ".png");
        if (!File.Exists(path))
            path = Path.Combine(BundledRoot, "Default", name + ".png");   // 폴백
        if (!File.Exists(path)) return null;

        try
        {
            var bmp = new BitmapImage();
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.StreamSource = fs;
                bmp.EndInit();
            }
            bmp.Freeze();
            return bmp;
        }
        catch (Exception ex) { try { DiagnosticsLog.WriteException("skin", ex); } catch { } return null; }
    }

    private static FontFamily LoadFont(string dir, SkinTextStyle style)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(style.FontFile))
            {
                var ff = Path.Combine(dir, style.FontFile);
                if (File.Exists(ff) && !string.IsNullOrWhiteSpace(style.FontFamily))
                {
                    var folder = Path.GetDirectoryName(ff)!;
                    return new FontFamily(new Uri(folder + "\\"), "./#" + style.FontFamily);
                }
            }
            if (!string.IsNullOrWhiteSpace(style.FontFamily))
                return new FontFamily(style.FontFamily);
        }
        catch { }
        return new FontFamily("Segoe UI");
    }

    private static SolidColorBrush Brush(string hex)
    {
        try { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); b.Freeze(); return b; }
        catch { var b = new SolidColorBrush(Colors.Gray); b.Freeze(); return b; }
    }

    private static Effect MakeGlowBrush(string colorHex, double opacity)
    {
        if (opacity > 0)
        {
            try
            {
                var e = new DropShadowEffect
                {
                    Color = (Color)ColorConverter.ConvertFromString(colorHex),
                    BlurRadius = 6,
                    ShadowDepth = 0,
                    Opacity = opacity,
                    RenderingBias = RenderingBias.Performance
                };
                e.Freeze();
                return e;
            }
            catch { }
        }
        var z = new DropShadowEffect { Opacity = 0, BlurRadius = 0 };
        z.Freeze();
        return z;
    }

    private static Effect MakeGlow(SkinTextStyle style)
    {
        if (style.GlowEnabled && style.GlowOpacity > 0)
        {
            try
            {
                var eff = new DropShadowEffect
                {
                    Color = (Color)ColorConverter.ConvertFromString(style.GlowColor),
                    BlurRadius = style.GlowBlur,
                    ShadowDepth = 0,
                    Opacity = style.GlowOpacity,
                    RenderingBias = RenderingBias.Performance
                };
                eff.Freeze();
                return eff;
            }
            catch { }
        }
        var none = new DropShadowEffect { Opacity = 0, BlurRadius = 0 };
        none.Freeze();
        return none;
    }

    public void Dispose()
    {
        foreach (var w in _watchers) { try { w.Dispose(); } catch { } }
        _watchers.Clear();
        _debounce.Stop();
    }
}
