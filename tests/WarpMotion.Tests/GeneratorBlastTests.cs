using System.Runtime.CompilerServices;
using System.Text.Json;
using SE2SubspaceDrive;
using Xunit;

/// <summary>The destruction model and the shipped definitions (mod/SubspaceDrive/Assets/Generator) together.</summary>
public class GeneratorBlastTests
{
    private const string Block = "235c92de-c788-46f2-aab0-972b2e305115";
    private static readonly string[] Sizes = ["Compact", "Standard", "Capital"];
    // block health: mass x 0.8 (functional blocks); a block is destroyed when 70 % of it is gone
    private static readonly Dictionary<string, double> Fatal = new() { ["Compact"] = 1500 * .8 * .7, ["Standard"] = 12000 * .8 * .7, ["Capital"] = 50000 * .8 * .7 };

    private static JsonElement Value(string file, [CallerFilePath] string here = "")
    {
        string path = Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "mod", "SubspaceDrive", "Assets", "Generator", file);
        return JsonDocument.Parse(File.ReadAllText(path)).RootElement.GetProperty("$Value");
    }

    private static (double Radius, double Damage) Explosion(string size)
    {
        var v = Value($"SubspaceFieldGenerator{size}_Explosion.def");
        var damage = v.GetProperty("DamageTypeToDamage");
        string text = damage.GetRawText();
        Assert.Contains(Block, text);
        return (v.GetProperty("ExplosionRadius").GetDouble(), damage.ValueKind == JsonValueKind.Object ? damage.GetProperty(Block).GetDouble()
            : damage.EnumerateArray().First(e => e.GetProperty("$Key").GetString() == Block).GetProperty("$Value").GetDouble());
    }

    private static BlastScalars Scalars(string size)
    {
        var v = Value($"SubspaceFieldGenerator{size}_DestructionExplosion.def");
        float F(string name) => v.GetProperty(name).GetSingle();
        return new BlastScalars(F("EmptyRadiusScalar"), F("FullRadiusScalar"), F("EmptyDamageScalar"), F("FullDamageScalar"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Compact")]
    [InlineData("Capital")]
    public void Every_added_component_has_its_prefab_entry(string size)
    {
        foreach (string side in new[] { "Server", "Client" })
        {
            JsonElement Diff(string file, params string[] path) =>
                path.Aggregate(Value($"SubspaceFieldGenerator{size}_{side}{file}.partialdef").GetProperty("Manipulator"), (e, name) => e.GetProperty(name));
            string[] Added(JsonElement list) => [.. list.GetProperty("Changed").EnumerateArray().Where(c => c.GetProperty("Kind").GetString() == "Insert")
                .Select(c => list.GetProperty("Keys")[c.GetProperty("Index").GetInt32()].GetString()!)];
            Assert.Equal(Added(Diff("Composition", "Components")), Added(Diff("", "_entity", "ObjectBuilders")));
        }
    }

    [Fact]
    public void Larger_generators_explode_harder()
    {
        var all = Sizes.Select(Explosion).ToArray();
        for (int i = 1; i < all.Length; i++)
            Assert.True(all[i].Radius > all[i - 1].Radius && all[i].Damage > all[i - 1].Damage);
    }

    [Fact]
    public void Charge_raises_and_switching_off_lowers_every_blast()
    {
        foreach (string size in Sizes)
        {
            var s = Scalars(size);
            var (empty, half, full) = (GeneratorBlastModel.Scale(s, 0, true)!.Value, GeneratorBlastModel.Scale(s, .5, true)!.Value, GeneratorBlastModel.Scale(s, 1, true)!.Value);
            Assert.True(empty.Damage < half.Damage && half.Damage < full.Damage && empty.Radius < half.Radius && half.Radius < full.Radius);
            Assert.Equal((1f, 1f), full);
            var off = GeneratorBlastModel.Scale(s, 1, false)!.Value;
            Assert.True(off.Damage <= full.Damage * .5 && off.Radius < full.Radius);
            Assert.Null(GeneratorBlastModel.Scale(s, 0, false));        // off and discharged: no explosion
            Assert.Null(GeneratorBlastModel.Scale(s, double.NaN, false));
            Assert.Equal(empty, GeneratorBlastModel.Scale(s, double.NaN, true));
            Assert.Equal(full, GeneratorBlastModel.Scale(s, 5, true));  // never above full
        }
    }

    [Fact]
    public void One_blast_never_destroys_an_intact_generator_of_the_same_or_a_larger_size()
    {
        for (int i = 0; i < Sizes.Length; i++)
            for (int j = i; j < Sizes.Length; j++)
                Assert.True(Explosion(Sizes[i]).Damage < Fatal[Sizes[j]], $"{Sizes[i]} against {Sizes[j]}");
    }

    [Theory]
    [InlineData(true, true, true, true, false, true)]       // working
    [InlineData(true, true, true, false, true, false)]      // no power now
    [InlineData(true, true, false, false, true, true)]      // broken by the hit, was supplied before
    [InlineData(true, true, false, false, false, false)]
    [InlineData(false, true, false, true, true, false)]     // switched off
    [InlineData(true, false, true, true, true, false)]      // ship powered down
    public void Operating_state(bool enabled, bool gridOn, bool functional, bool supplied, bool before, bool expected) =>
        Assert.Equal(expected, GeneratorBlastModel.Operating(enabled, gridOn, functional, supplied, before));
}
