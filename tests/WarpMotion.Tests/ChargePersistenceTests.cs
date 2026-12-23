using SE2SubspaceDrive;
using Xunit;

namespace WarpMotion.Tests;

/// <summary>
/// Generator charge persistence (format 2). Every round trip goes through a model of the engine: the native ratio is a FixedPoint
/// (6 decimals, truncated), and the saved field is validated to [0, 1] (<c>[FixedPointRange(0.0, 1.0)]</c>, clamped). Format 1
/// passed its own unit test but lost charge in that clamp; these tests include it.
/// </summary>
public class ChargePersistenceTests
{
    private const double Standard = 6000, Capital = 30000;
    private const double StandardRef = SubspaceSettings.StandardSavedReferenceSC, CapitalRef = SubspaceSettings.CapitalSavedReferenceSC;

    private static double Fixed(double v) => Math.Truncate(v * 1e6) / 1e6;     // FixedPoint, 6 decimals
    private static double EngineField(double v) => Math.Clamp(Fixed(v), 0, 1);  // the save validator

    /// <summary>One save and load: the stored SC after reloading <paramref name="storedSC"/>.</summary>
    private static double Cycle(double storedSC, double capacity, double legacy, bool worldSave = true, double? loadCapacity = null,
        string playerName = "", bool shared = false)
    {
        double native = Fixed(storedSC / capacity);                                         // CurrentChargeLevel
        double field = EngineField(ChargePersistence.FieldForSave(native, worldSave, legacy, capacity));
        string name = playerName + (shared ? ChargePersistence.ShareMarker : "") + (worldSave ? ChargePersistence.ChargeMarker(capacity) : "");
        var markers = ChargePersistence.Parse(name);
        Assert.Equal(playerName, markers.Name);
        Assert.Equal(shared, markers.Shared);
        Assert.Null(markers.Problem);
        double to = loadCapacity ?? capacity;
        double ratio = ChargePersistence.LoadedRatio(field, markers.SavedCapacitySC, legacy, to);
        Assert.InRange(ratio, 0, 1);
        return ratio * to;
    }

    [Theory]
    [InlineData(0, Standard, StandardRef)]
    [InlineData(2718.5, Standard, StandardRef)]
    [InlineData(6000, Standard, StandardRef)]
    [InlineData(0, 500, SubspaceSettings.CompactSavedReferenceSC)]
    [InlineData(123.4, 500, SubspaceSettings.CompactSavedReferenceSC)]
    [InlineData(500, 500, SubspaceSettings.CompactSavedReferenceSC)]
    [InlineData(0, Capital, CapitalRef)]
    [InlineData(729.166, Capital, CapitalRef)]       // the ship's Capital of 19 Dec
    [InlineData(12345.678, Capital, CapitalRef)]
    [InlineData(24000, Capital, CapitalRef)]
    [InlineData(24000.5, Capital, CapitalRef)]
    [InlineData(27000, Capital, CapitalRef)]         // above the old capacity: lost to 24,000 by format 1
    [InlineData(30000, Capital, CapitalRef)]         // full: the 19 Dec defect (30,000 reloaded as 24,000)
    public void World_save_keeps_the_stored_charge(double stored, double capacity, double legacy)
    {
        double loaded = Cycle(stored, capacity, legacy);
        Assert.InRange(loaded, stored - 0.05, stored);   // at most the engine's 6-decimal truncation, never more than saved
    }

    [Theory]
    [InlineData(30000)]
    [InlineData(27000)]
    [InlineData(1234.5)]
    public void Repeated_save_and_load_cycles_never_drift_more_than_rounding(double stored)
    {
        double now = stored;
        for (int i = 0; i < 20; i++)
        {
            double next = Cycle(now, Capital, CapitalRef, shared: i % 2 == 0);
            Assert.True(next <= now + 1e-9, $"cycle {i}: {next} > {now} (charge created)");
            now = next;
        }
        Assert.InRange(now, stored - 0.5, stored);
    }

    [Theory]   // a save without the marker: every build before format 2 (field = charge ÷ the legacy reference)
    [InlineData(1.0, CapitalRef, Capital, 24000)]       // full pre-B Capital (24,000 SC capacity), and every format-1 Capital at or above 24,000
    [InlineData(0.5, CapitalRef, Capital, 12000)]
    [InlineData(0.030381, CapitalRef, Capital, 729.144)] // format 1, ship Capital of 19 Dec
    [InlineData(0.75, StandardRef, Standard, 4500)]     // Standard: unchanged capacity, unchanged format
    [InlineData(1.0, StandardRef, Standard, 6000)]
    public void Saves_without_the_marker_load_in_legacy_units_once(double field, double legacy, double capacity, double expected)
    {
        var markers = ChargePersistence.Parse("Subspace Generator");
        double first = ChargePersistence.LoadedRatio(field, markers.SavedCapacitySC, legacy, capacity) * capacity;
        Assert.Equal(expected, first, 3);
        // The next world save writes format 2: the migration factor is never applied again.
        Assert.InRange(Cycle(first, capacity, legacy), first - 0.05, first);
        Assert.InRange(Cycle(Cycle(first, capacity, legacy), capacity, legacy), first - 0.1, first);
    }

    [Fact]
    public void Mixed_standard_and_capital_installation_keeps_each_charge()
    {
        var generators = new (double Stored, double Capacity, double Legacy)[]
        {
            (6000, Standard, StandardRef), (30000, Capital, CapitalRef), (0, Capital, CapitalRef), (3333.3, Standard, StandardRef), (25000, Capital, CapitalRef),
        };
        foreach (var g in generators)
            Assert.InRange(Cycle(g.Stored, g.Capacity, g.Legacy), g.Stored - 0.05, g.Stored);
        Assert.InRange(generators.Sum(g => Cycle(g.Stored, g.Capacity, g.Legacy)), generators.Sum(g => g.Stored) - 0.25, generators.Sum(g => g.Stored));
    }

    [Theory]   // a later capacity change: the absolute charge is kept and clamped into the new capacity
    [InlineData(30000, 40000, 30000)]
    [InlineData(30000, 20000, 20000)]
    [InlineData(10000, 20000, 10000)]
    public void A_future_capacity_change_neither_creates_nor_destroys_charge(double stored, double newCapacity, double expected) =>
        Assert.InRange(Cycle(stored, Capital, CapitalRef, loadCapacity: newCapacity), expected - 0.05, expected);

    [Theory]   // blueprint and clipboard copies carry no marker: legacy units, bounded by the engine at 24,000 SC
    [InlineData(12000, 12000)]
    [InlineData(24000, 24000)]
    [InlineData(30000, 24000)]
    public void Copies_without_the_marker_stay_bounded(double stored, double expected) =>
        Assert.InRange(Cycle(stored, Capital, CapitalRef, worldSave: false), expected - 0.05, expected);

    [Theory]
    [InlineData("My generator", true)]
    [InlineData("", false)]
    [InlineData("Gen [A]: 2", true)]
    public void Markers_are_found_and_removed_in_any_order(string player, bool shared)
    {
        foreach (var name in new[]
        {
            player + (shared ? ChargePersistence.ShareMarker : "") + ChargePersistence.ChargeMarker(30000),
            player + ChargePersistence.ChargeMarker(30000) + (shared ? ChargePersistence.ShareMarker : ""),
        })
        {
            var m = ChargePersistence.Parse(name);
            Assert.Equal(player, m.Name);
            Assert.Equal(shared, m.Shared);
            Assert.Equal(30000, m.SavedCapacitySC);
            Assert.Null(m.Problem);
        }
        var plain = ChargePersistence.Parse(player);
        Assert.False(plain.Any);
        Assert.Equal(player, plain.Name);
        Assert.False(ChargePersistence.Parse(null).Any);
    }

    [Theory]   // a damaged or unknown marker never yields more than the legacy reading, and is still removed from the name
    [InlineData("\n[SubspaceCharge:2:abc]")]
    [InlineData("\n[SubspaceCharge:2:-30000]")]
    [InlineData("\n[SubspaceCharge:2:NaN]")]
    [InlineData("\n[SubspaceCharge:3:30000]")]
    [InlineData("\n[SubspaceCharge:2:30000")]
    public void Invalid_markers_fall_back_to_legacy_units(string marker)
    {
        var m = ChargePersistence.Parse("Gen" + marker);
        Assert.Equal("Gen", m.Name);
        Assert.Null(m.SavedCapacitySC);
        Assert.NotNull(m.Problem);
        Assert.Equal(24000, ChargePersistence.LoadedRatio(1.0, m.SavedCapacitySC, CapitalRef, Capital) * Capital, 6);
    }

    [Theory]
    [InlineData(double.NaN, 0)]
    [InlineData(double.PositiveInfinity, 0)]
    [InlineData(-0.5, 0)]
    [InlineData(1.7, 30000)]     // above range (only an edited save): bounded to capacity
    public void Invalid_field_values_stay_bounded(double field, double expected)
    {
        Assert.Equal(expected, ChargePersistence.LoadedRatio(field, 30000, CapitalRef, Capital) * Capital, 6);
        Assert.InRange(ChargePersistence.FieldForSave(field, true, CapitalRef, Capital), 0, 1);
        Assert.InRange(ChargePersistence.FieldForSave(field, false, CapitalRef, Capital), 0, 1);
    }
}
