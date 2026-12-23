namespace SE2SubspaceDrive;

/// <summary>
/// Pure rules of the generators' singularities (no game types), as approved in the previews (tools/blender/hybrid/timeline.py):
/// a gradual formation when the block starts working, a calm standby that never freezes, more circulation while charging and most in
/// warp, and a contraction that ends in an empty chamber. Everything is a ramp and the phase is accumulated, so nothing ever jumps.
/// </summary>
internal sealed class SingularityModel
{
    /// <summary>Seconds from switch-on to the stable form, from switch-off to an empty chamber, and to recover a shutdown cut short.</summary>
    public const float StartSeconds = 5.6f, StopSeconds = 4.8f, RecoverSeconds = 2.4f;

    /// <summary>What the server knows of a generator: stored charge 0..1, gaining charge, its ship is in warp.</summary>
    internal readonly record struct Input(float Fill, bool Charging, bool Warp);

    /// <summary>1.5 m generator: radians its two emitter rotors turn per unit of phase, one each way (core15pixel.hlsl ROTOR_RATE is the same
    /// number, so the filaments stay on the emitter tips). About 2 turns a minute in standby, 6 in warp.</summary>
    public const float RotorRate = 0.45f;
    /// <summary>Seconds the rotors take to full speed and to rest; at rest before the chamber is empty.</summary>
    public const float SpinUpSeconds = 5, SpinDownSeconds = 4.5f;

    private const float FirstPhase = 11, Turn = 2 * MathF.PI / RotorRate;
    private float _charging, _warp, _spin;

    /// <summary>The core's circulation follows rotors that start from rest and stop again (1.5 m generator).</summary>
    public bool Rotors { get; init; }

    /// <summary>How far the rotors have turned, 0..2 pi; the exact expression of the shader.</summary>
    public float RotorAngle => 2 * MathF.PI * (Phase * RotorRate / (2 * MathF.PI) % 1);

    public float Form { get; private set; }
    public float Fall { get; private set; }
    public float Act { get; private set; }
    public float Fill { get; private set; }
    public float Phase { get; private set; } = FirstPhase;

    /// <summary>Anything in the chamber at all.</summary>
    public bool Alive => Form > 0.004f;

    /// <summary>A generator already running when first seen (world load): formed, not announced.</summary>
    public void Join(in Input input)
    {
        (Form, Fall, Fill) = (1, 0, input.Fill);
        (_charging, _warp, _spin) = (input.Charging ? 1 : 0, input.Warp ? 1 : 0, 1);
        Step(0, true, input);
    }

    /// <summary>Out of sight: the phase starts over, so a float stays exact however long the block runs. Rotors keep their angle.</summary>
    public void Unseen() => Phase = Rotors ? FirstPhase + (Phase - FirstPhase) % Turn : FirstPhase;

    public void Step(float dt, bool working, in Input input)
    {
        if (working)
        {
            if (Fall > 0)
                Fall = MathF.Max(0, Fall - dt / RecoverSeconds);
            else
                Form = MathF.Min(1, Form + dt / StartSeconds);
        }
        else if (Form > 0)
        {
            Fall += dt / StopSeconds;
            if (Fall >= 1)
                (Form, Fall, _charging, _warp) = (0, 0, 0, 0);
        }
        _charging = Toward(_charging, input.Charging && working, dt, 1.6f, 2.4f);
        _warp = Toward(_warp, input.Warp && working, dt, 2.6f, 2.4f);
        Fill += (input.Fill - Fill) * (1 - MathF.Exp(-dt / 0.8f));     // published a few times a second
        Act = MathF.Min(1, .14f * Smooth(0, .7f, Form) + .26f * Smooth(0, 1, _charging) + .08f * Fill + .60f * Smooth(0, 1, _warp));
        _spin = Toward(_spin, working, dt, SpinUpSeconds, SpinDownSeconds);
        Phase += (.36f + Act) * (Rotors ? Smooth(0, 1, _spin) : 1) * dt;
    }

    /// <summary>The light on the machine: with the core, breathing slowly (three incommensurate periods), never flickering.</summary>
    public float Light => Smooth(.10f, 1, Form) * (1 - Smooth(0, .92f, Fall)) * (.55f + .20f * Fill + .95f * Act)
        * (1 + (.045f + .05f * Act) * (MathF.Sin(Phase * 1.13f) + .6f * MathF.Sin(Phase * 1.87f + 1) + .4f * MathF.Sin(Phase * 3.1f + 2)));

    /// <summary>The status strips, 0..1.</summary>
    public float Strip => MathF.Min(1, Smooth(0, .30f, Form) * (1 - Smooth(.45f, 1, Fall)) * (.72f + .30f * Act));

    private static float Toward(float x, bool on, float dt, float up, float down) =>
        Math.Clamp(x + (on ? dt / up : -dt / down), 0, 1);

    private static float Smooth(float a, float b, float x)
    {
        x = Math.Clamp((x - a) / (b - a), 0, 1);
        return x * x * x * (x * (6 * x - 15) + 10);
    }
}
