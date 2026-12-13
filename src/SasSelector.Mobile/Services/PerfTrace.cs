using System.Diagnostics;

namespace SasSelector.Mobile.Services;

/// <summary>
/// Temporary startup breadcrumbs. Writes an elapsed-ms stamped line to logcat (tag <c>SASPERF</c>)
/// so the real cost split between XAML inflation, binding and first layout can be measured on device:
/// <c>adb logcat -s SASPERF</c>.
/// </summary>
internal static class PerfTrace
{
    private static readonly Stopwatch Clock = Stopwatch.StartNew();

    public static void Mark(string label)
    {
#if ANDROID
        Android.Util.Log.Info("SASPERF", $"{Clock.ElapsedMilliseconds,6}ms  {label}");
#else
        Debug.WriteLine($"[SASPERF] {Clock.ElapsedMilliseconds,6}ms  {label}");
#endif
    }
}
