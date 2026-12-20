// Subspace Drive: warp lens. A camera-centred sphere (warplensvertex.hlsl: beyond the assembly from an external camera, 4 m
// round the camera in first person) that rebuilds the background from the lit scene buffer:
//   - distant layer: the real sky, flowed (two crossfading phases slide it outward along the travel axis), smeared radially
//     and rippled by a scrolling wave texture; landmarks stay recognisable;
//   - intermediate and near layers: procedural luminous streaks on the sphere (lanes around the travel axis, each with its own
//     speed, length, brightness and phase) that accelerate from the bow vanishing point towards the periphery and respawn
//     out of sight, so stars really travel (the sky itself is fixed to the screen); they follow the ship axis, not the
//     camera, so they respond to any camera rotation, in empty space too;
//   - environmental grade: depth-dependent colour, darkening and colour influence of the sky only (ship and cockpit are never
//     drawn over; bright stars, near obstacles and detail in the darks are protected);
//   - subspace aurora: broad translucent luminous curtains stretched along the travel axis, layered, domain-warped, flowing
//     bow -> stern with slow lateral undulation (additive on the sky; stronger towards the periphery; palette per level);
//   - convergence, broad refractive waves and the stern wake (see below);
//   - near the vanishing point ripple, waves, smear and flow fade out (no starburst on real objects), leaving a soft bulge.
// Geometry nearer than the protected reach (|Scale| x 0.25: the ship, cockpit) is never drawn over nor sampled, so the ship,
// cockpit and HUD stay sharp and are never copied (no ghosting).
// Material: the native SafeZoneField template (tools/make-bubble-mod.py).
//   TangentView.xy (vertex shader)  raw model uv: u around the travel axis, v bow -> stern (the screen gradient of v is the axis)
//   TexCoordFar   = scrolling wave texture.
//   RefractiveIndex            |n - 1| x 0.45 = ripple displacement (screen fraction)
//   EmissivityStrength         x 1.2 % screen height = smear half-length
//   HighlightStrength          x 0.3 % = wavefront push along the travel axis
//   HighlightFalloffPower / 20 = streak peak kept (stars stay bright when smeared)
//   CollisionHighlightDistance x 4 = periphery exponent (0: uniform)
//   EdgeSmoothness             x 10 = flow cycles per second
//   TransitionCloseDistance    % of screen height the scene slides per flow cycle; sign = flow direction (+ = along +v)
//   TransitionFarDistance      convergence strength, % of screen height
//   UVScale.x                  broad wave period, seconds
//   AnimationSpeed.x           broad wave push, % of screen height
//   Scale (entity)             fraction: 0.5 = aurora on (WarpBubble: off with no-aurora.txt beside the DLL, for comparison);
//                              the rest, 0..0.49, is the upshift ripple progress (0 none), x 1/0.49
//   UVScale.y                  2 = emergency lens (its entity colour g carries the alert, not the pulse)
//   AnimationSpeed.y           streak cycles per second (the intermediate layer; near streaks run NEAR_RATIO x faster). A
//                              constant per lens: the streak phase is time x rate, so a rate that varied in time would
//                              scramble the particles; depth only fades, colours and lengthens them.
//   Entity colour (per frame, set by WarpBubble; decoded linear):
//     alpha = refraction strength 0..1 (ripple, wave, convergence, broad waves, streak peaks)
//     r     = motion multiplier 0..1 (smear, flow, streaks: eased out by an exit)
//     g     = compression pulse, 0.5 = none; > 0.5 squeezes space round the ship, < 0.5 lets it rebound (exit beats)
//             emergency lens: the alert 0..1 (grade towards amber/crimson, distortion cleared round obstacles)
//     b     = subspace depth / 3: 0 normal space, 1 Warp I, 2 Warp II, 3 Warp III (grade and streaks interpolate)
#include <Geometry/Template_Features.hlsli>

#include <Geometry/Materials/SafeZoneInputs.hlsli>

#include <Common/Packing.hlsli>
#include <Geometry/Template.hlsli>
#include <Geometry/Template_Pixel.hlsli>

// BEGIN GENERATED TUNING (tools/make-bubble-mod.py: LEVELS and EMERGENCY tables; do not edit here)
static const float3 GRADE_TINT[4] = { float3(0.00243, 0.20864, 0.28315), float3(0.00243, 0.20864, 0.28315), float3(0.00857, 0.05951, 0.47932), float3(0.08022, 0.01444, 0.26225) };
static const float3 STREAK_TINT[4] = { float3(0.75000, 0.95000, 1.00000), float3(0.75000, 0.95000, 1.00000), float3(0.70000, 0.85000, 1.00000), float3(0.85000, 0.75000, 1.00000) };
static const float4 GRADE_DARK = float4(0, 0.1500, 0.3000, 0.4500);
static const float4 GRADE_INFLUENCE = float4(0, 0.1500, 0.2200, 0.3200);
static const float4 STREAK_GAIN = float4(0, 1.0000, 1.1500, 1.3000);
static const float4 STREAK_LENGTH = float4(0, 0.1000, 0.1400, 0.1800);
static const float4 NEAR_DENSITY = float4(0, 0.1530, 0.2210, 0.2890);
static const float3 GRADE_EMERGENCY_TINT = float3(0.43415, 0.04231, 0.00518);
static const float3 GRADE_EMERGENCY_STREAK = float3(1.00000, 0.55000, 0.25000);
static const float GRADE_EMERGENCY_DARK = 0.28;
static const float GRADE_EMERGENCY_INFLUENCE = 0.12;
static const float GRADE_STAR_LOW = 0.45, GRADE_STAR_HIGH = 1.6;
static const float AURORA_FOLD = 1.1, AURORA_SOFT = 0.34, AURORA_BASE = 0.3, AURORA_PEAK = 0.6;
static const float NEAR_BRIGHTNESS = 0.74, NEAR_WIDTH = 0.032;
static const float AURORA_EXPOSURE = 0.6, AURORA_FILAMENTS = 1.0, AURORA_ACCENT_SHARE = 0.5;
static const float4 AURORA_INTENSITY = float4(0, 1.2000, 1.3000, 1.6500);
static const float4 AURORA_COVERAGE = float4(0, 0.4000, 0.4500, 0.5500);
static const float4 AURORA_TURBULENCE = float4(0, 0.3500, 0.6500, 1.0000);
static const float4 AURORA_W0 = float4(0, 1.45, 0.7, 0.7);
static const float4 AURORA_W1 = float4(0, 0.65, 1.0, 1.0);
static const float4 AURORA_W2 = float4(0, 0.2, 0.6, 1.0);
static const float4 AURORA_W3 = float4(0, 0.0, 0.35, 0.85);
static const float AURORA_FU[4] = { 4, 6, 9, 14 };
static const float AURORA_FV[4] = { 1.2, 1.8, 2.6, 3.6 };
static const float AURORA_SPEED[4] = { 0.03, 0.07, 0.15, 0.28 };
static const float AURORA_AMP[4] = { 0.55, 0.85, 0.7, 0.5 };
static const float3 AURORA_PAL[12] = { float3(0.00243, 0.20864, 0.28315), float3(0.00802, 0.47932, 0.50888), float3(0.17789, 0.78354, 0.80695), float3(0.17789, 0.78354, 0.80695), float3(0.00518, 0.02624, 0.24228), float3(0.01764, 0.10946, 0.74540), float3(0.01521, 0.50289, 0.80695), float3(0.01521, 0.50289, 0.80695), float3(0.01764, 0.00518, 0.07421), float3(0.08022, 0.01444, 0.26225), float3(0.23840, 0.08022, 0.70838), float3(0.51492, 0.22697, 0.91310) };
static const float3 AURORA_ACCENT[4] = { float3(0.39157, 0.90466, 0.87137), float3(0.39157, 0.90466, 0.87137), float3(0.10702, 0.74540, 0.80695), float3(0.63076, 0.11697, 0.63076) };
static const float3 AURORA_EMERGENCY_PAL[4] = { float3(0.04231, 0.00182, 0.00182), float3(0.63076, 0.01298, 0.00700), float3(1.00000, 0.19462, 0.00913), float3(1.00000, 0.52712, 0.11697) };
static const float GRADE_OBSTACLE_SHARE = 0.35;
static const float STREAK_EXPOSURE = 1.5;
// END GENERATED TUNING

static const int LENS_TAPS = 8;
static const float NEAR_RATIO = 3.0;                 // near streaks run this much faster than the intermediate layer
static const float LENS_INVERSE_COLOR_BOOST = 0.2;   // the flat-shaded transparent pass multiplies by 5
static const float LENS_MODEL_UNIT = 0.25;           // model radius; Scale is the reach in model units
static const float LENS_WAKE = 1.2;                  // extra ripple and wavefront push towards the stern (x 1 + wake)
static const float LENS_WAVE_WIDTH = 0.07;           // broad wave half-width in v
static const float LENS_SHIFT_WIDTH = 0.17;          // upshift ripple half-width in v: soft, no edge
static const float LENS_SHIFT_PUSH = 0.02;           // its push along the axis (screen height, x the level's wave push); twice a periodic wave
static const float LENS_SHIFT_GLOW = 0.10;           // and a faint level-tint light inside it (never a flash)
static const float LENS_CORE_FADE_LOW = 0.08;        // smear, flow, ripple and waves fade out round the vanishing point ...
static const float LENS_CORE_FADE_HIGH = 0.46;       // ... fully in effect from here (axial = sin(pi v)); smooth, no hard disc
static const float LENS_CORE_RIPPLE_FLOOR = 0.08;     // share of ripple and waves kept at the very centre
static const float LENS_PULSE_STRENGTH = 0.06;       // exit compression pulse: screen height at its peak
static const float3 LENS_PEAK_TINT = float3(0.55, 0.72, 1.0);
static const float LENS_OBSTACLE_NEAR = 0.6;         // distortion kept next to real obstacles in normal travel ...
static const float LENS_OBSTACLE_ALERT = 0.05;       // ... and during an emergency (the player must see what caused it)
static const float LENS_OBSTACLE_RANGE = 4000;       // beyond the reach, metres over which the obstacle fade ends

float3 LensScene(float2 uv)
{
#ifdef USES_LBUFFER
    return LBuffer.SampleLevel(LinearSampler, uv, 0).rgb;
#else
    return 0;
#endif
}

// Nearest view distance around uv (conservative: an edge of the ship counts as near).
float LensDistance(float2 uv)
{
#ifdef USES_DEPTH_BUFFER
    float4 hw = DepthBuffer.Gather(LinearSampler, uv);
    return ComputeZDepth(max(max(hw.x, hw.y), max(hw.z, hw.w))) * length(ComputeScreenRay(uv));
#else
    return 1e9;
#endif
}

// One flow phase: taps along the smear, each rejected when it lands on protected geometry.
void LensPhase(float2 baseUV, float2 axisUV, float smearPixels, float reach, float jitter, float phaseWeight,
    inout float3 sum, inout float weightSum, inout float3 peak)
{
    [unroll]
    for (int k = 0; k < LENS_TAPS; k++)
    {
        float t = ((k + jitter) / LENS_TAPS) * 2 - 1;
        float2 uv = baseUV + axisUV * (t * smearPixels);
        float inside = all(uv > 0.001) && all(uv < 0.999) ? 1 : 0;
        float2 safeUV = saturate(uv);
        float valid = inside * saturate((LensDistance(safeUV) - reach) / max(1, reach * 0.05));
        float falloff = (1 - 0.55 * abs(t)) * phaseWeight;
        float3 c = LensScene(safeUV);
        sum += c * valid * falloff;
        weightSum += valid * falloff;
        peak = max(peak, c * valid * (1 - 0.6 * abs(t)) * saturate(phaseWeight * 2));
    }
}

float Hash(float n)
{
    return frac(sin(n) * 43758.5453123);
}

// Table lookups: levels 0..3 (normal space, Warp I, II, III) interpolated by the subspace depth.
float Level4(float4 table, float depth)
{
    float d = clamp(depth, 0, 2.9999);
    int i = (int)floor(d);
    return lerp(table[i], table[i + 1], d - i);
}

float3 Level3(float3 level1, float3 level2, float3 level3, float depth)
{
    float d = clamp(depth, 1, 2.9999) - 1;
    return d < 1 ? lerp(level1, level2, d) : lerp(level2, level3, d - 1);
}

// Lattice hash on integer cell coordinates. Integer arithmetic (no sin of a large argument, no float rounding that a compiler may
// reassociate), and one routine for all four corners of a cell, so two neighbouring cells always read the same value at a shared
// lattice point: no seams, however large the coordinates grow in a long session.
float LatticeHash(float x, float y, float seed)
{
    uint h = (uint)x * 374761393u + (uint)y * 668265263u + (uint)round(seed * 100) * 2246822519u;
    h = (h ^ (h >> 15)) * 2246822519u;
    h = (h ^ (h >> 13)) * 3266489917u;
    h ^= h >> 16;
    return (h & 0xFFFFFFu) * (1.0 / 16777216.0);
}

// The noise repeats every NOISE_Y_PERIOD lattice cells along the travel axis (at least 10 minutes of flow even at the fastest layer).
// The lattice is wrapped, never the value: the last cell interpolates towards the same corner values the first cell starts from,
// so the wrap is continuous.
static const float NOISE_Y_PERIOD = 1024;

// Periodic value noise: x wraps with an integer period (the azimuth u), y is free (along the travel axis) up to NOISE_Y_PERIOD.
float VNoise(float2 p, float period, float seed)
{
    float yp = p.y - NOISE_Y_PERIOD * floor(p.y / NOISE_Y_PERIOD);     // small, exact: keeps the fraction precise
    float2 i = float2(floor(p.x), floor(yp));
    float2 f = float2(frac(p.x), yp - i.y);
    f = f * f * (3 - 2 * f);
    float x0 = i.x - period * floor(i.x / period);
    float x1 = x0 + 1 >= period ? 0 : x0 + 1;
    float y0 = i.y;
    float y1 = i.y + 1 >= NOISE_Y_PERIOD ? 0 : i.y + 1;
    float a = LatticeHash(x0, y0, seed), b = LatticeHash(x1, y0, seed);
    float c = LatticeHash(x0, y1, seed), d = LatticeHash(x1, y1, seed);
    return lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y);
}

// Subspace aurora: broad curtains stretched along the travel axis (noise stretched along v, varying across u), domain-warped
// for slow lateral undulation, flowing bow -> stern; delicate filaments inside; dark space between. Layers differ in width,
// depth feel and speed; faster, finer layers join with the level. Colour follows the local density through the palette.
float3 Aurora(float u, float along, float time, float depth, float alert)
{
    float intensity = Level4(AURORA_INTENSITY, depth) * (1 + 0.9 * alert);
    if (intensity < 1e-4)
        return 0;
    float coverage = Level4(AURORA_COVERAGE, depth), turbulence = Level4(AURORA_TURBULENCE, depth) * (1 + 1.5 * alert);
    time *= 1 + 1.2 * alert;                         // an unstable field churns faster
    float4 weight = float4(Level4(AURORA_W0, depth), Level4(AURORA_W1, depth), Level4(AURORA_W2, depth), Level4(AURORA_W3, depth));
    float3 pal0 = lerp(Level3(AURORA_PAL[0], AURORA_PAL[4], AURORA_PAL[8], depth), AURORA_EMERGENCY_PAL[0], alert);
    float3 pal1 = lerp(Level3(AURORA_PAL[1], AURORA_PAL[5], AURORA_PAL[9], depth), AURORA_EMERGENCY_PAL[1], alert);
    float3 pal2 = lerp(Level3(AURORA_PAL[2], AURORA_PAL[6], AURORA_PAL[10], depth), AURORA_EMERGENCY_PAL[2], alert);
    float3 pal3 = lerp(Level3(AURORA_PAL[3], AURORA_PAL[7], AURORA_PAL[11], depth), AURORA_EMERGENCY_PAL[3], alert);
    float3 accent = lerp(Level3(AURORA_ACCENT[1], AURORA_ACCENT[2], AURORA_ACCENT[3], depth), AURORA_EMERGENCY_PAL[3], alert);
    float threshold = lerp(0.74, 0.40, saturate(coverage)) + 0.07 * alert;     // sparser, more distinct wisps in an emergency
    // Slow lateral undulation and a domain warp shared by the layers (different per layer through the offsets below).
    float undulate = VNoise(float2(u * 3, along * 1.6 + time * 0.021), 3, 3.1) - 0.5;
    float swirl = VNoise(float2(u * 5, along * 2.9 - time * 0.043), 5, 9.7) - 0.5;
    float3 sum = 0;
    [unroll]
    for (int l = 0; l < 4; l++)
    {
        float w = weight[l];
        if (w < 1e-3)
            continue;
        float fu = AURORA_FU[l], fv = AURORA_FV[l];
        float uu = u + undulate * (0.10 + 0.05 * l) + swirl * turbulence * 0.09;
        // Irregular folds: the curtain is shifted along the axis by a slow noise that varies round the axis.
        float fold = VNoise(float2(uu * fu, along * 1.1 + l * 3.1 - time * 0.017), fu, 6.1 + l) - 0.5;
        float y = (along + fold * AURORA_FOLD * (0.6 + 0.7 * turbulence)) * fv - time * AURORA_SPEED[l] * fv + l * 7.3;
        float field = 0.65 * VNoise(float2(uu * fu, y), fu, 1.7 + l) + 0.35 * VNoise(float2(uu * fu * 2, y * 1.7 + 3.0), fu * 2, 4.3 + l);
        float sheet = smoothstep(threshold, threshold + AURORA_SOFT, field);
        sheet *= sheet;
        float filament = VNoise(float2(uu * fu * 6, y * 0.7 + 11.0), fu * 6, 5.3 + l);
        filament = pow(saturate(1 - abs(2 * filament - 1)), 6);
        float unstable = 1 - 0.5 * alert * VNoise(float2(l * 3.3 + 1.0, time * 0.45), 64, 8.8);      // slow irregular guttering, never a strobe
        // Internal rays: fine variation across each curtain (nothing is a flat plateau; the stars behind stay visible).
        float rays = VNoise(float2(uu * fu * 5, y * 0.35 + 2.0), fu * 5, 12.0 + l);
        float lightness = sheet * (AURORA_BASE + AURORA_PEAK * sheet + AURORA_FILAMENTS * filament) * lerp(0.35, 1.25, rays) * unstable;
        float cp = saturate(field * 1.5 - 0.25 + 0.25 * filament) * 3;
        float3 colour = cp < 1 ? lerp(pal0, pal1, cp) : cp < 2 ? lerp(pal1, pal2, cp - 1) : lerp(pal2, pal3, cp - 2);
        colour = lerp(colour, accent, saturate(filament * sheet * AURORA_ACCENT_SHARE));
        sum += colour * (lightness * w * AURORA_AMP[l]);
    }
    sum *= intensity;
    return sum / (1 + 0.45 * dot(sum, float3(0.3, 0.5, 0.2)));     // soft limiter: the brightest areas never become opaque
}

// One layer of luminous streaks on the sphere. Lanes around the travel axis (u); each lane may carry a particle (or a few)
// that runs from the bow vanishing point towards the stern (along), accelerating, with its own speed, length and brightness.
// along: 0 at the bow vanishing point, 1 at the stern one.
float StreakLayer(float u, float along, float time, float lanes, int copies, float seed, float rate, float streakLength, float width,
    float density, float start, float span, float accel, float headSoft)
{
    float lane = floor(u * lanes);
    float x = frac(u * lanes) - 0.5;
    float h0 = Hash(lane * 1.713 + seed);
    if (h0 > density)
        return 0;
    float h1 = Hash(lane * 3.119 + seed + 11.0), h2 = Hash(lane * 5.317 + seed + 23.0), h3 = Hash(lane * 7.903 + seed + 37.0);
    float dx = (x - (h1 - 0.5) * 0.3) / width;
    float cross = exp(-dx * dx);
    float speed = rate * (0.6 + 0.8 * h2);
    float sum = 0;
    for (int k = 0; k < copies; k++)
    {
        float phase = frac(time * speed + h3 * 9.7 + (float)k / copies);
        float head = start + span * pow(phase, accel);
        float len = max(streakLength * (0.5 + h3) * (0.25 + 0.75 * phase), 1e-3);    // never 0: 0 / 0 gave NaN (black blocks)
        float d = head - along;
        float tail = d > -headSoft ? exp(-3.0 * max(d, 0) / len) * smoothstep(-headSoft, 0.5 * headSoft, d) : 0;
        float fade = smoothstep(0, 0.18, phase) * (1 - smoothstep(0.8, 1, phase));
        sum += tail * fade;
    }
    return sum * cross * (0.35 + 0.65 * h2);
}

void __MaterialPixel(
    const in StageTransfer input,
    const in SafeZoneFieldMaterial materialInstance,
    const in ColorScaleCustomData entityInstanceCustomData,
    const in EmptyCustomData instanceCustomData,
    const in EmptyCustomData globalCustomData,
    inout MaterialOutputInterface output)
{
    // Derivatives first, outside any branch.
    float u = input.Custom.TangentView.x;
    float v = input.Custom.TangentView.y;
    float2 grad = float2(ddx(v), ddy(v));

    float2 resolution = Screen_.Resolution;
    float2 screenUV = ScreenToUV(input.PositionScreenSpace.xy);
    float reach = abs(entityInstanceCustomData.Scale) * LENS_MODEL_UNIT;

    // The ship, cockpit and anything else inside the reach: leave the pixel alone.
    float ownDistance = LensDistance(screenUV);
    clip(ownDistance - reach);

    ColorLinear entityColor = entityInstanceCustomData.Color();
    bool emergencyLens = materialInstance.UVScale.y > 1.5;
    float strength = saturate(entityColor.Values.a);
    float motion = saturate(entityColor.Values.r);
    float alert = emergencyLens ? saturate(entityColor.Values.g) : 0;
    float pulse = emergencyLens ? 0 : entityColor.Values.g * 2 - 1;
    pulse = sign(pulse) * max(abs(pulse) - 0.02, 0) / 0.98;     // 8-bit dead zone
    float depth = saturate(entityColor.Values.b) * 3;
    float3 tint = LENS_PEAK_TINT;
    float time = Engine_.AnimationFrameTime;

    // Real obstacles ahead (beyond the protected reach): less distortion, and none to speak of in an emergency.
    float nearObstacle = 1 - smoothstep(reach, reach + LENS_OBSTACLE_RANGE, ownDistance);
    float keepDistortion = lerp(1, lerp(LENS_OBSTACLE_NEAR, LENS_OBSTACLE_ALERT, alert), nearObstacle);
    strength *= keepDistortion;
    motion *= keepDistortion;

    float waveMask = materialInstance.GetOpacity(input.Custom.TexCoordFar);
    float2 waveSlope = materialInstance.GetNormalRoughness(input.Custom.TexCoordFar).xy * 2 - 1;   // tangent-space normal xy

    float flowSign = materialInstance.TransitionCloseDistance < 0 ? -1 : 1;
    float along = flowSign > 0 ? saturate(v) : 1 - saturate(v);   // 0 at the bow vanishing point, 1 at the stern one

    // Distance from the travel axis: 0 at the vanishing points, 1 abeam.
    float axial = sin(3.14159265 * saturate(v));
    float periphery = pow(max(axial, 1e-3), materialInstance.CollisionHighlightDistance * 4);
    float wake = 1 + LENS_WAKE * saturate(along * 2 - 1);
    float core = smoothstep(LENS_CORE_FADE_LOW, LENS_CORE_FADE_HIGH, axial);   // 0 at the vanishing points
    float coreRipple = lerp(LENS_CORE_RIPPLE_FLOOR, 1, core);

    float gradLength = length(grad);
    float2 axisPixels = gradLength > 1e-9 ? grad / gradLength : float2(0, 0);
    float2 axisUV = axisPixels / resolution;

    float aspect = resolution.y / resolution.x;
    float ripple = abs(materialInstance.RefractiveIndex - 1) * 0.45 * strength * wake * coreRipple;
    float2 rippleUV = waveSlope * ripple * float2(aspect, 1);
    float wavePixels = (waveMask - 0.35) * materialInstance.HighlightStrength * 0.003 * strength * wake * coreRipple * resolution.y;

    // Broad refractive wavefront leaving the vanishing point every period.
    float period = max(0.5, materialInstance.UVScale.x);
    float front = frac(time / period) * 1.3 - 0.15;
    float bandX = (along - front) / LENS_WAVE_WIDTH;
    float band = exp(-bandX * bandX) * (0.6 + 0.8 * waveMask);
    wavePixels += band * materialInstance.AnimationSpeed.x * 0.01 * strength * coreRipple * resolution.y * flowSign;

    // Upshift ripple: one soft, wide swell travelling from the bow vanishing point to the stern in step with the speed gained
    // (the progress arrives in the fraction of Scale), zero at both ends: no start, no edge, no flash.
    float scaleFraction = frac(abs(entityInstanceCustomData.Scale));
    bool auroraOn = scaleFraction >= 0.5;
    float shiftProgress = saturate((scaleFraction - (auroraOn ? 0.5 : 0)) / 0.49);
    float shiftX = (along - (shiftProgress * 1.5 - 0.25)) / LENS_SHIFT_WIDTH;
    float shiftBand = exp(-shiftX * shiftX) * sin(3.14159265 * shiftProgress);
    wavePixels += shiftBand * materialInstance.AnimationSpeed.x * LENS_SHIFT_PUSH * strength * coreRipple * resolution.y * flowSign * (0.6 + 0.8 * waveMask);

    // Convergence: a soft gravitational bulge and twist round the vanishing points (peaks a third of the way out).
    float bulge = axial * (1 - axial) * (1 - axial) * 6.75;
    float convergencePixels = materialInstance.TransitionFarDistance * 0.01 * strength * bulge * resolution.y;
    float2 twistUV = float2(-axisUV.y, axisUV.x) * (convergencePixels * 0.6 * waveSlope.x);
    wavePixels += convergencePixels * (0.5 + 0.5 * waveMask);
    float smearPixels = materialInstance.EmissivityStrength * 0.012 * strength * motion * periphery * core * resolution.y;

    // Flow map: the scene slides along +v by flowPixels per cycle; two phases half a cycle apart crossfade, so the motion is
    // continuous. The wave texture offsets the phase locally, so the crossfade never pulses across the whole view at once.
    float flowRate = materialInstance.EdgeSmoothness * 10;
    float flowPixels = abs(materialInstance.TransitionCloseDistance) * 0.01 * strength * motion * (0.25 + 0.75 * periphery) * core
        * resolution.y;
    float phase0 = frac(time * flowRate + waveMask * 0.35);
    float phase1 = frac(phase0 + 0.5);
    float weight0 = 1 - abs(2 * phase0 - 1);

    // Exit beats: a ring of space squeezed towards the ship (and let go again), about the screen centre.
    float2 toCentre = (screenUV - 0.5) * float2(1, resolution.y / resolution.x) * 2;
    float ringR = length(toCentre);
    float ring = smoothstep(0.05, 0.45, ringR) * (1 - smoothstep(0.9, 1.7, ringR));
    float2 pulseUV = (screenUV - 0.5) * (LENS_PULSE_STRENGTH * pulse * ring);

    float2 baseUV = screenUV + rippleUV + twistUV + axisUV * wavePixels + pulseUV;
    float2 base0 = baseUV - axisUV * ((phase0 - 0.5) * flowPixels * flowSign);
    float2 base1 = baseUV - axisUV * ((phase1 - 0.5) * flowPixels * flowSign);

    // Interleaved gradient noise, fixed in screen space: steady streaks, no frame-to-frame sparkle.
    float jitter = frac(52.9829189 * frac(dot(input.PositionScreenSpace.xy, float2(0.06711056, 0.00583715))));

    float3 sum = 0;
    float weightSum = 0;
    float3 peak = 0;
    LensPhase(base0, axisUV, smearPixels, reach, jitter, weight0, sum, weightSum, peak);
    LensPhase(base1, axisUV, smearPixels, reach, frac(jitter + 0.5), 1 - weight0, sum, weightSum, peak);

    float3 center = LensScene(screenUV);
    float3 average = weightSum > 1e-4 ? sum / weightSum : center;
    float keep = saturate(materialInstance.HighlightFalloffPower / 20) * strength;
    float3 color = lerp(average, max(average, peak), keep);
    color += max(peak - average, 0) * tint * 0.5 * strength;

    // ---- Environmental grade: sky only. Mids darken and take the level's colour at constant luminance (detail and contrast
    // survive; blacks stay black, no overlay); bright stars and emissives are left alone; real obstacles are graded less.
    float3 gradeTint = Level3(GRADE_TINT[1], GRADE_TINT[2], GRADE_TINT[3], depth);
    float gradeDark = Level4(GRADE_DARK, depth), gradeInfluence = Level4(GRADE_INFLUENCE, depth);
    gradeTint = lerp(gradeTint, GRADE_EMERGENCY_TINT, alert);
    gradeDark = lerp(gradeDark, GRADE_EMERGENCY_DARK, alert);
    gradeInfluence = lerp(gradeInfluence, GRADE_EMERGENCY_INFLUENCE, alert);
    float gradeMask = lerp(1, GRADE_OBSTACLE_SHARE, nearObstacle);
    float lum = dot(color, float3(0.2126, 0.7152, 0.0722));
    float mids = 1 - smoothstep(GRADE_STAR_LOW, GRADE_STAR_HIGH, lum);
    float darken = 1 - gradeDark * gradeMask * mids;
    float3 darkened = color * darken;
    float3 tinted = gradeTint * (lum * darken / max(dot(gradeTint, float3(0.2126, 0.7152, 0.0722)), 1e-3));
    color = lerp(darkened, tinted, gradeInfluence * gradeMask * mids);

    // ---- Streaks: intermediate, near and fine distant layers on the sphere, accelerating towards the periphery.
    float streamGain = Level4(STREAK_GAIN, depth) * strength * motion;
    float3 streamTint = lerp(Level3(STREAK_TINT[1], STREAK_TINT[2], STREAK_TINT[3], depth), GRADE_EMERGENCY_STREAK, alert);
    float rate = materialInstance.AnimationSpeed.y, nearRate = rate * NEAR_RATIO;
    float streakLength = Level4(STREAK_LENGTH, depth), nearDensity = Level4(NEAR_DENSITY, depth);
    float outwards = smoothstep(0.1, 0.5, axial);       // stronger and faster towards the periphery
    float obstacleShare = 1 - 0.7 * nearObstacle * (1 - alert * 0.5);
    [branch]
    if (streamGain > 1e-4)
    {
        float fine = 1.00 * StreakLayer(u, along, time, 96, 2, 1.0, rate, streakLength, 0.06, 0.55, 0.02, 0.93, 2.1, 0.005)
                   + 0.35 * StreakLayer(u, along, time, 220, 1, 2.0, rate * 0.7, streakLength * 0.45, 0.07, 0.45, 0.02, 0.93, 1.8, 0.004);
        // Near streaks: thin, soft, tapered at both ends, each lane tinted between the level colour and its palette highlight.
        float nearStreak = NEAR_BRIGHTNESS * StreakLayer(u, along, time, 23, 1, 3.0, nearRate, streakLength * 3.0, NEAR_WIDTH,
            nearDensity, 0.10, 0.85, 2.6, 0.035) * outwards;
        float3 highlight = Level3(AURORA_ACCENT[1], AURORA_ACCENT[2], AURORA_ACCENT[3], depth);
        float3 nearTint = lerp(streamTint, highlight, 0.7 * Hash(floor(u * 23) * 3.7 + 1.3));
        color += (streamTint * fine + nearTint * nearStreak) * core * obstacleShare * streamGain * STREAK_EXPOSURE;
    }

    // ---- Aurora (sky only, additive on the dark space): off with no-aurora.txt (comparison).
    [branch]
    if (auroraOn)
    {
        float peripheral = smoothstep(0.10, 0.55, axial) * (0.4 + 0.6 * axial);
        float gain = strength * (0.35 + 0.65 * motion) * peripheral * (1 - 0.8 * nearObstacle);
        // An emergency keeps the wisps alive while the speed (and so the depth) runs down: at least Warp II richness.
        color += Aurora(u, along, time, lerp(depth, max(depth, 2.2), alert), alert) * gain * AURORA_EXPOSURE;
    }

    color += LENS_PEAK_TINT * (shiftBand * LENS_SHIFT_GLOW * strength * core);

    output.Color = (ColorLinearPremultiplied)float4(color * LENS_INVERSE_COLOR_BOOST, 1);
}

#include <Geometry/Passes/Pass_Pixel.hlsli>
