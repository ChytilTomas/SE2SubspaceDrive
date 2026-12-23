namespace SE2SubspaceDrive;

/// <summary>The four scalars of the native definition (tools/make-generator-mod.py, BLAST_SCALARS).</summary>
internal readonly record struct BlastScalars(float EmptyRadius, float FullRadius, float EmptyDamage, float FullDamage);

/// <summary>
/// Destruction explosion of a generator. The size sets the native explosion (radius and damage); the fill level (never the capacity in SC)
/// moves it between the Empty and Full scalars; a generator that was switched off is weaker still. PROVISIONAL values, 22 Dec 2026.
/// </summary>
internal static class GeneratorBlastModel
{
    public const float OffRadius = 0.75f, OffDamage = 0.4f;
    /// <summary>Switched off and at or below this fill level: no explosion, only the block's own small burst.</summary>
    public const double Discharged = 0.01;

    public static (float Radius, float Damage)? Scale(in BlastScalars s, double level, bool operating)
    {
        float fill = double.IsFinite(level) ? (float)Math.Clamp(level, 0, 1) : 0;
        if (!operating && fill <= Discharged)
            return null;
        float radius = float.Lerp(s.EmptyRadius, s.FullRadius, fill), damage = float.Lerp(s.EmptyDamage, s.FullDamage, fill);
        return operating ? (radius, damage) : (radius * OffRadius, damage * OffDamage);
    }

    /// <summary>On, on a powered grid. A block too damaged to work no longer takes power, so its last supply while it worked counts.</summary>
    public static bool Operating(bool enabled, bool gridOn, bool functional, bool supplied, bool suppliedBefore) =>
        enabled && gridOn && (functional ? supplied : suppliedBefore);
}
