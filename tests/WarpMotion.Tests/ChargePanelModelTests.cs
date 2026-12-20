using SE2SubspaceDrive;
using Xunit;

namespace WarpMotion.Tests;

/// <summary>The terminal's Subspace Charge section: SC figures and state words for a generator.</summary>
public class ChargePanelModelTests
{
    private static ChargeReading R(double stored = 1139.4, double cap = 6000, double rate = 0.599, double max = 10,
        bool functional = true, bool working = true, bool paused = false, bool shared = false) =>
        new(stored, cap, rate, max, functional, working, paused, shared);

    private static string V(ChargeReading r, string label) => ChargePanelModel.Rows(r).Single(x => x.Label == label).Value;
    private static bool Has(ChargeReading r, string label) => ChargePanelModel.Rows(r).Any(x => x.Label == label);

    [Fact]
    public void Charging_shows_stored_rate_and_time_to_full()
    {
        var r = R();
        Assert.Equal("1,139 / 6,000 SC (18 %)", V(r, "Stored"));
        Assert.Equal("Charging", V(r, "Status"));
        Assert.Equal("0.6 of 10 SC/s", V(r, "Charge rate"));
        Assert.Equal("2 h 15 min", V(r, "Time to full"));        // (6000 - 1139.4) / 0.599 = 8114.5 s
        Assert.Equal("Off", V(r, "Shared with docked ships"));
    }

    [Fact]
    public void Capital_figures_use_its_own_capacity_and_rate()
    {
        var r = R(stored: 30000, cap: 30000, rate: 0, max: 40, shared: true);
        Assert.Equal("30,000 / 30,000 SC (100 %)", V(r, "Stored"));
        Assert.Equal("Full", V(r, "Status"));
        Assert.Equal("0 of 40 SC/s", V(r, "Charge rate"));
        Assert.False(Has(r, "Time to full"));
        Assert.Equal("On", V(r, "Shared with docked ships"));
    }

    [Theory]
    [InlineData(false, true, false, 1.0, "Not functional")]
    [InlineData(true, true, true, 1.0, "Paused during warp")]
    [InlineData(true, false, false, 0.0, "Off or unpowered")]
    [InlineData(true, true, false, 0.0, "Waiting for grid power")]
    public void States_that_do_not_charge_never_show_a_rate_or_time(bool functional, bool working, bool paused, double rate, string status)
    {
        var r = R(rate: rate, functional: functional, working: working, paused: paused);
        Assert.Equal(status, V(r, "Status"));
        Assert.Equal("0 of 10 SC/s", V(r, "Charge rate"));
        Assert.False(Has(r, "Time to full"));
    }

    [Fact]
    public void Stored_never_rounds_up_to_full()
    {
        Assert.Equal("5,999 / 6,000 SC (99 %)", V(R(stored: 5999.9, rate: 10), "Stored"));
        Assert.Equal("Full", V(R(stored: 5999.6), "Status"));
    }

    [Theory]
    [InlineData(45.2, "46 s")]
    [InlineData(750, "12 min 30 s")]
    [InlineData(3600, "1 h 0 min")]
    [InlineData(double.PositiveInfinity, "—")]
    public void Durations_read_like_the_native_panel(double seconds, string text) => Assert.Equal(text, ChargePanelModel.Duration(seconds));
}
