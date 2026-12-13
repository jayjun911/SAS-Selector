namespace SasSelector.Mobile.ViewModels;

using SasSelector.Mobile.Models;

/// <summary>Rack skin choice shown in the deck's MORE drawer (mobile parity with the desktop combo box).</summary>
/// <param name="Kind">Persisted value (<see cref="MobileLogoStyle"/>).</param>
/// <param name="Name">Text shown in the combo box.</param>
public sealed record SkinOption(MobileLogoStyle Kind, string Name)
{
    public override string ToString() => Name;
}
