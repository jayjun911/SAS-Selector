namespace SasSelector.Mobile.Services;

/// <summary>
/// Microphone level smoothing (fast attack / slow release), tuned live from the deck's MORE drawer
/// debug sliders. Values are time constants in milliseconds. Kept out of the Android-only file so all
/// target frameworks compile the view model.
/// </summary>
public static class MicLevelTuning
{
    /// <summary>How fast the meter follows a louder level (small = snappier needle).</summary>
    public static double AttackMs { get; set; } = 15;

    /// <summary>How fast it follows a quieter level (big = the needle falls like a real VU).</summary>
    public static double ReleaseMs { get; set; } = 220;
}
