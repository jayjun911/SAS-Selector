using SasSelector.Core.Models;
using Xunit;

namespace SasSelector.Core.Tests;

public sealed class PortAliasTests
{
    [Fact]
    public void Formatter_UsesCleanRoleAndAliasWithoutRedundantSlotCodes()
    {
        var aliases = new PortAliases
        {
            Sources = ["LAiV DAC", "", "Turntable"],
            Amps = ["", "HA 300 MK3", ""],
            Speakers = ["B&W 805 D4", "", "Sub Ready"]
        };

        Assert.Equal("Source 1 (LAiV DAC)", PortAliasHelper.FormatDisplay(aliases, PortKind.Source, 0));
        Assert.Equal("Source 2", PortAliasHelper.FormatDisplay(aliases, PortKind.Source, 1));
        Assert.Equal("Amp 2 (HA 300 MK3)", PortAliasHelper.FormatDisplay(aliases, PortKind.Amp, 1));
        // Subwoofer mode locks SPK C only; AMP 3 keeps its normal label and stays selectable.
        Assert.Equal("Amp 3", PortAliasHelper.FormatDisplay(aliases, PortKind.Amp, 2, isSubwooferLocked: true));
        Assert.Equal("AMP 3", PortAliasHelper.GetSlotCode(PortKind.Amp, 2, isSubwooferLocked: true));
        Assert.Equal("Speaker A (B&W 805 D4)", PortAliasHelper.FormatDisplay(aliases, PortKind.Speaker, 0));
        Assert.Equal("Speaker C (Sub Ready) [SUB]", PortAliasHelper.FormatDisplay(aliases, PortKind.Speaker, 2, isSubwooferLocked: true));
        Assert.Equal("Speaker C [SUB]", PortAliasHelper.FormatDisplay(new PortAliases(), PortKind.Speaker, 2, isSubwooferLocked: true));
        Assert.Equal("Source 1 · LAiV DAC", PortAliasHelper.FormatChip(aliases, PortKind.Source, 0));

        var subOnState = new DeviceState { IsPoweredOn = true, IsV333 = true, IsSubwooferOn = true };
        Assert.False(subOnState.IsAmpSlotDisabled(0));
        Assert.False(subOnState.IsAmpSlotDisabled(1));
        Assert.False(subOnState.IsAmpSlotDisabled(2));
        Assert.True(subOnState.IsSpeakerSlotDisabled(2));
        Assert.False(subOnState.IsSourceDisabled);

        var subOffState = new DeviceState { IsPoweredOn = true, IsV333 = true, IsSubwooferOn = false };
        Assert.False(subOffState.IsAmpSlotDisabled(2));
        Assert.False(subOffState.IsSpeakerSlotDisabled(2));
    }

    [Fact]
    public void SlotUsage_BlankAliasStaysUsable_ExplicitUnusedMarkerDisables()
    {
        var aliases = new PortAliases
        {
            Sources = ["PC DAC", "미사용", "  "],
            Amps = ["", "HA 300", "disabled"],
            Speakers = ["B&W", "", "(미사용)"]
        };

        Assert.True(PortAliasHelper.IsSlotUsed(aliases, PortKind.Source, 0));
        Assert.False(PortAliasHelper.IsSlotUsed(aliases, PortKind.Source, 1));   // "미사용"
        Assert.True(PortAliasHelper.IsSlotUsed(aliases, PortKind.Source, 2));    // blank => IN 3

        Assert.True(PortAliasHelper.IsSlotUsed(aliases, PortKind.Amp, 0));       // blank => AMP 1
        Assert.True(PortAliasHelper.IsSlotUsed(aliases, PortKind.Amp, 1));
        Assert.False(PortAliasHelper.IsSlotUsed(aliases, PortKind.Amp, 2));      // "disabled"

        Assert.True(PortAliasHelper.IsSlotUsed(aliases, PortKind.Speaker, 0));
        Assert.True(PortAliasHelper.IsSlotUsed(aliases, PortKind.Speaker, 1));   // blank => SPK B
        Assert.False(PortAliasHelper.IsSlotUsed(aliases, PortKind.Speaker, 2));  // "(미사용)"

        // No alias configuration at all still means the physical ports are usable.
        Assert.True(PortAliasHelper.IsSlotUsed(null, PortKind.Source, 0));
        Assert.True(PortAliasHelper.IsSlotUsed(new PortAliases(), PortKind.Speaker, 2));

        // Out-of-range indexes are never usable.
        Assert.False(PortAliasHelper.IsSlotUsed(aliases, PortKind.Source, -1));
        Assert.False(PortAliasHelper.IsSlotUsed(aliases, PortKind.Source, PortAliases.SlotCount));
    }

    [Fact]
    public void BlankAlias_ShowsDefaultSlotCode_NotUnusedLabel()
    {
        var blank = new PortAliases();

        Assert.False(PortAliasHelper.IsUnusedAlias(""));
        Assert.False(PortAliasHelper.IsUnusedAlias("   "));
        Assert.False(PortAliasHelper.IsUnusedAlias(null));
        Assert.False(PortAliasHelper.IsUnusedAlias("미사용 DAC"));
        Assert.Equal("IN 2", PortAliasHelper.GetPrimaryLabel(blank, PortKind.Source, 1));
        Assert.Equal("AMP 1", PortAliasHelper.GetPrimaryLabel(blank, PortKind.Amp, 0));
        Assert.Equal("SPK A", PortAliasHelper.GetPrimaryLabel(blank, PortKind.Speaker, 0));
        Assert.Equal("Source 2", PortAliasHelper.FormatDisplay(blank, PortKind.Source, 1));
    }

    [Theory]
    [InlineData("미사용")]
    [InlineData(" 미사용 ")]
    [InlineData("(미사용)")]
    [InlineData("[ 미사용 ]")]
    [InlineData("disable")]
    [InlineData("DISABLE")]
    [InlineData("Disabled")]
    [InlineData("unused")]
    [InlineData("사용안함")]
    [InlineData("사용 안 함")]
    [InlineData("없음")]
    public void UnusedMarkers_AreCaseInsensitiveAndTolerateBrackets(string alias) =>
        Assert.True(PortAliasHelper.IsUnusedAlias(alias));

    [Theory]
    [InlineData("LAiV DAC")]
    [InlineData("미사용 DAC")]
    [InlineData("disabled amp")]
    [InlineData("-")]
    public void RegularAliases_AreNotUnusedMarkers(string alias) =>
        Assert.False(PortAliasHelper.IsUnusedAlias(alias));
}
