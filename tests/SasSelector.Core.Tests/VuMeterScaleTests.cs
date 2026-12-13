using SasSelector.Core.Models;
using Xunit;

namespace SasSelector.Core.Tests;

public sealed class VuMeterScaleTests
{
    [Fact]
    public void ToAngle_MapsDecibelRangeOntoNeedleSweep()
    {
        // silence / negative peaks -> full left
        Assert.Equal(VuMeterScale.MinAngle, VuMeterScale.ToAngle(0f), 3);
        Assert.Equal(VuMeterScale.MinAngle, VuMeterScale.ToAngle(-1f), 3);

        // 0 dBFS -> full right
        Assert.Equal(VuMeterScale.MaxAngle, VuMeterScale.ToAngle(1f), 3);

        // -20 dBFS (peak 0.1) -> 60% of the sweep (sweep is -60..+60)
        Assert.Equal(12.0, VuMeterScale.ToAngle(0.1f), 1);

        // -50 dB is the left edge
        Assert.Equal(VuMeterScale.MinAngle, VuMeterScale.ToAngle(0.003162f), 1);
    }

    [Fact]
    public void IsSilent_ParksAtTheLeftStop_NearMinus55Dbfs()
    {
        // -60 dB is silence -> needle parks at the left stop, not "somewhere left of centre"
        Assert.True(VuMeterScale.IsSilent(0.001f));
        Assert.Equal(VuMeterScale.MinAngle, VuMeterScale.ToAngle(0.001f), 3);

        // -53 dB counts as playing (no hard park) but it is below the -50 dB scale floor, so the needle
        // still sits on the left stop.
        Assert.False(VuMeterScale.IsSilent(0.0022f));
        Assert.Equal(VuMeterScale.MinAngle, VuMeterScale.ToAngle(0.0022f), 3);

        // -46 dB is inside the scale and must visibly leave the left stop.
        Assert.True(VuMeterScale.ToAngle(0.005f) > VuMeterScale.MinAngle + 5.0);
    }

    [Fact]
    public void Trim_MovesTheWholeScaleDown()
    {
        // Measured on the real device: music peaks around -25..-8 dBFS. With the default -15 dB trim a
        // -10 dBFS peak must sit near the middle of the sweep instead of pinning to the right.
        double typical = VuMeterScale.ToAngle(0.316f, -15);      // ≈ -10 dBFS
        Assert.InRange(typical, -5.0, 10.0);

        // Exactly measured -2.1 dBFS peak -> ~+19° (same feel as the old ±45° sweep with -12 dB)
        Assert.InRange(VuMeterScale.ToAngle(0.786f, -15), 15.0, 23.0);

        // Exact mapping: 0 dBFS with -15 trim == -15 dB on the meter
        Assert.Equal(VuMeterScale.ToAngleFromDb(-15), VuMeterScale.ToAngle(1f, -15), 3);

        // Trim is clamped to the supported range
        Assert.Equal(VuMeterScale.MaxAngle, VuMeterScale.ToAngle(1f, 99), 3);
        Assert.Equal(VuMeterScale.ToAngleFromDb(VuMeterScale.MinTrimDb), VuMeterScale.ToAngle(1f, -99), 3);

        // Silence is parked regardless of the trim
        Assert.Equal(VuMeterScale.MinAngle, VuMeterScale.ToAngle(0.0005f, 0), 3);
    }

    [Fact]
    public void StepAngle_ParksExactlyOnTheLeftStop()
    {
        // From a right-hand reading, repeated ticks must land exactly on MinAngle (no hovering tail).
        double angle = VuMeterScale.ToAngle(0.3f);
        for (int i = 0; i < 200; i++)
            angle = VuMeterScale.StepAngle(angle, VuMeterScale.MinAngle);

        Assert.Equal(VuMeterScale.MinAngle, angle, 6);

        // Slew rate is limited to MaxStepDeg per tick
        double first = VuMeterScale.StepAngle(VuMeterScale.MinAngle, VuMeterScale.MaxAngle);
        Assert.Equal(VuMeterScale.MinAngle + VuMeterScale.MaxStepDeg, first, 6);

        // Release is slower than attack, and a close target snaps
        Assert.Equal(5.0, VuMeterScale.StepAngle(0.0, 10.0), 6);   // attack 50% of 10°
        Assert.Equal(8.8, VuMeterScale.StepAngle(10.0, 0.0), 6);   // release 12% of -10°
        Assert.Equal(3.3, VuMeterScale.StepAngle(3.0, 3.3), 6);    // within 0.4° -> snap
    }

    [Fact]
    public void Normalize_ClampsVuSensitivity()
    {
        // New configs start at the -15 dB default (keeps the feel of the old ±45° sweep)
        Assert.Equal(-15, new AppConfig().VuSensitivityDb);

        var cfg = new AppConfig { VuSensitivityDb = -500 };
        cfg.Normalize();
        Assert.Equal(VuMeterScale.MinTrimDb, cfg.VuSensitivityDb);

        cfg.VuSensitivityDb = 40;
        cfg.Normalize();
        Assert.Equal(VuMeterScale.MaxTrimDb, cfg.VuSensitivityDb);

        var copy = new AppConfig { VuSensitivityDb = -18 };
        Assert.Equal(-18, copy.Clone().VuSensitivityDb);
    }

    [Fact]
    public void StepAngleTimed_RisesMuchFasterThanTheLegacySixDegreeCap()
    {
        var tuning = VuMeterScale.Tuning;
        double attack = tuning.AttackMs, release = tuning.ReleaseMs, slew = tuning.MaxSlewDegPerSec;
        try
        {
            tuning.AttackMs = 45;
            tuning.ReleaseMs = 200;
            tuning.MaxSlewDegPerSec = 1100;

            double angle = VuMeterScale.MinAngle;
            for (int i = 0; i < 5; i++)   // 5 x 16 ms = 80 ms
                angle = VuMeterScale.StepAngleTimed(angle, VuMeterScale.MaxAngle, 16);

            double progress = (angle - VuMeterScale.MinAngle) / (VuMeterScale.MaxAngle - VuMeterScale.MinAngle);

            // Legacy ballistics need 20 ticks (1.2 s) for the same travel; the timed one is at ~80% after 5.
            Assert.True(progress > 0.7, $"rise progress after 80 ms was {progress:P0}");
            Assert.True(angle < VuMeterScale.MaxAngle, "the needle must not teleport onto the target");
        }
        finally
        {
            tuning.AttackMs = attack;
            tuning.ReleaseMs = release;
            tuning.MaxSlewDegPerSec = slew;
        }
    }

    [Fact]
    public void StepAngleTimed_FallsSlowerThanItRises()
    {
        var tuning = VuMeterScale.Tuning;
        double attack = tuning.AttackMs, release = tuning.ReleaseMs;
        try
        {
            tuning.AttackMs = 45;
            tuning.ReleaseMs = 200;

            double up = VuMeterScale.MinAngle;
            double down = VuMeterScale.MaxAngle;
            for (int i = 0; i < 5; i++)
            {
                up = VuMeterScale.StepAngleTimed(up, VuMeterScale.MaxAngle, 16);
                down = VuMeterScale.StepAngleTimed(down, VuMeterScale.MinAngle, 16);
            }

            double riseProgress = (up - VuMeterScale.MinAngle) / (VuMeterScale.MaxAngle - VuMeterScale.MinAngle);
            double fallProgress = (VuMeterScale.MaxAngle - down) / (VuMeterScale.MaxAngle - VuMeterScale.MinAngle);
            Assert.True(riseProgress > fallProgress, $"rise {riseProgress:P0} should lead fall {fallProgress:P0}");
        }
        finally
        {
            tuning.AttackMs = attack;
            tuning.ReleaseMs = release;
        }
    }

    [Fact]
    public void StepAngleTimed_RespectsTheSlewLimitAndSnapsWhenClose()
    {
        var tuning = VuMeterScale.Tuning;
        double slew = tuning.MaxSlewDegPerSec;
        try
        {
            tuning.MaxSlewDegPerSec = 100;   // 1.6 deg per 16 ms tick
            double step = VuMeterScale.StepAngleTimed(VuMeterScale.MinAngle, VuMeterScale.MaxAngle, 16);
            Assert.InRange(step - VuMeterScale.MinAngle, 0.0, 1.61);

            Assert.Equal(3.3, VuMeterScale.StepAngleTimed(3.0, 3.3, 16), 6);   // within 0.4° -> snap

            // A garbage target parks the needle at the left stop instead of throwing/NaN.
            double nan = VuMeterScale.StepAngleTimed(0, double.NaN, 16);
            Assert.False(double.IsNaN(nan));
            Assert.True(nan < 0);
        }
        finally
        {
            tuning.MaxSlewDegPerSec = slew;
        }
    }
}

