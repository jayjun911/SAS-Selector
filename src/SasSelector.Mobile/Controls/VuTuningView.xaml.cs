using System;

namespace SasSelector.Mobile.Controls;

/// <summary>
/// VU meter reaction settings (settings page, third tab): microphone switch, sensitivity trim and the
/// needle ballistics sliders. Values are persisted in the mobile config.
/// </summary>
public partial class VuTuningView : ContentView
{
    public VuTuningView()
    {
        InitializeComponent();
    }
}
