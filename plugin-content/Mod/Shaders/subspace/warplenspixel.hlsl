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
//   TexCoordFar.xy, TangentView.w = the ship's side axis (model +X) in view space (the Subspace Breach's frame); the scrolling
//   wave texture's uv is rebuilt here from the raw uv (LensWaveUV).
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
//                              the rest, 0..0.49 (x 1/0.49 = the event), one event at a time: below 1/3 the upshift ripple
//                              progress (0 none), 1/3..2/3 a charge (its energy: the sky stays untouched, only a shimmer round
//                              the ship), 2/3..1 the engage (or hard stop) wave
//   Vertex slots (warplensvertex.hlsl): NormalView = the assembly centre in view space; TexCoordClose, TangentView.z = the bow.
//   External lens (Scale > 0): |Scale| x 0.25 = 1.4 x (camera distance to the assembly centre + its half diagonal) + 250, so the
//   ship's size on screen is known; the space effects centre on the ship. First person: on the vanishing point ahead.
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
static const float3 GRADE_TINT[4] = { float3(0.00243, 0.20864, 0.28315), float3(0.00243, 0.20864, 0.28315), float3(0.00857, 0.05951, 0.47932), float3(0.10946, 0.03955, 0.26225) };
static const float3 STREAK_TINT[4] = { float3(0.75000, 0.95000, 1.00000), float3(0.75000, 0.95000, 1.00000), float3(0.70000, 0.85000, 1.00000), float3(0.85000, 0.75000, 1.00000) };
static const float4 GRADE_DARK = float4(0, 0.1500, 0.3000, 0.5200);
static const float4 GRADE_INFLUENCE = float4(0, 0.1500, 0.2200, 0.3000);
static const float4 STREAK_GAIN = float4(0, 1.0000, 1.1500, 1.3000);
static const float4 STREAK_LENGTH = float4(0, 0.1000, 0.1400, 0.1800);
static const float4 NEAR_DENSITY = float4(0, 0.1530, 0.2210, 0.2890);
static const float3 GRADE_EMERGENCY_TINT = float3(0.43415, 0.04231, 0.00518);
static const float3 GRADE_EMERGENCY_STREAK = float3(1.00000, 0.55000, 0.25000);
static const float GRADE_EMERGENCY_DARK = 0.28;
static const float GRADE_EMERGENCY_INFLUENCE = 0.12;
static const float GRADE_STAR_LOW = 0.45, GRADE_STAR_HIGH = 1.6;
static const float AURORA_FOLD = 1.1, AURORA_SOFT = 0.34, AURORA_BASE = 0.3, AURORA_PEAK = 0.6;
static const float NEAR_BRIGHTNESS = 0.62, NEAR_WIDTH = 0.024;
static const float AURORA_EXPOSURE = 0.6, AURORA_FILAMENTS = 1.0, AURORA_ACCENT_SHARE = 0.5;
static const float4 AURORA_INTENSITY = float4(0, 1.2000, 1.3000, 1.6500);
static const float4 AURORA_COVERAGE = float4(0, 0.4000, 0.4500, 0.4200);
static const float4 AURORA_TURBULENCE = float4(0, 0.3500, 0.6500, 1.0000);
static const float4 AURORA_W0 = float4(0, 1.45, 0.7, 0.7);
static const float4 AURORA_W1 = float4(0, 0.65, 1.0, 1.0);
static const float4 AURORA_W2 = float4(0, 0.2, 0.6, 1.0);
static const float4 AURORA_W3 = float4(0, 0.0, 0.35, 0.85);
static const float AURORA_FU[4] = { 4, 6, 9, 14 };
static const float AURORA_FV[4] = { 1.2, 1.8, 2.6, 3.6 };
static const float AURORA_SPEED[4] = { 0.03, 0.07, 0.15, 0.28 };
static const float AURORA_AMP[4] = { 0.55, 0.85, 0.7, 0.5 };
static const float3 AURORA_PAL[12] = { float3(0.00243, 0.20864, 0.28315), float3(0.00802, 0.47932, 0.50888), float3(0.17789, 0.78354, 0.80695), float3(0.17789, 0.78354, 0.80695), float3(0.00518, 0.02624, 0.24228), float3(0.01764, 0.10946, 0.74540), float3(0.01521, 0.50289, 0.80695), float3(0.01521, 0.50289, 0.80695), float3(0.01600, 0.00802, 0.04667), float3(0.10946, 0.03955, 0.26225), float3(0.31855, 0.15896, 0.70838), float3(0.59062, 0.33245, 0.91310) };
static const float3 AURORA_ACCENT[4] = { float3(0.39157, 0.90466, 0.87137), float3(0.39157, 0.90466, 0.87137), float3(0.10702, 0.74540, 0.80695), float3(0.52712, 0.19120, 0.63076) };
static const float3 AURORA_EMERGENCY_PAL[4] = { float3(0.04231, 0.00182, 0.00182), float3(0.63076, 0.01298, 0.00700), float3(1.00000, 0.19462, 0.00913), float3(1.00000, 0.52712, 0.11697) };
static const float GRADE_OBSTACLE_SHARE = 0.35;
static const float STREAK_EXPOSURE = 1.5;
// END GENERATED TUNING

static const int LENS_TAPS = 12;
// The smear's taps sit on a grid fixed to the sky (v, the angle from the bow vanishing point; one jitter per column round the
// axis): the flow slides the window over them and the camera turns them with the stars, so no star ever falls between taps
// from one frame to the next (the cinematic 2 background flicker: taps fixed on screen, sliding over the stars).
static const float SMEAR_GRID = 2.6e-3;              // tap spacing in v (about 7 pixels at 1200 lines)
static const float SMEAR_CAP = 3.0;                  // luminance a tap brings into the smear; above it (the sun) the light
                                                     // stays where it is (no thick pill)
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

// One flow phase: taps on the sky grid within the smear window (centre c, half-width half, both in v), each rejected when it
// lands on protected geometry. The window weight is zero at both ends, so a tap enters and leaves it without a pop; the
// brightest-sample term is a self-weighted mean (continuous, close to the maximum when one star dominates). Below a minimum
// window (no smear) the phase fades to its point sample.
void LensPhase(float2 baseUV, float2 axisUV, float g, float vBase, float c, float smearV, float reach, float jw, float phaseWeight,
    inout float3 sum, inout float weightSum, inout float3 peakSum, inout float peakWeight)
{
    float minHalf = 1.5 * SMEAR_GRID;
    float halfW = clamp(smearV, minHalf, 0.5 * (LENS_TAPS - 1) * SMEAR_GRID);
    float spread = saturate(smearV / minHalf);
    float peakPhase = saturate(phaseWeight * 2);
    float first = ceil((c - halfW) / SMEAR_GRID - jw);
    [unroll]
    for (int k = 0; k <= LENS_TAPS; k++)
    {
        // k == LENS_TAPS: the window's centre, a point sample (only while the smear is short)
        float vn = k < LENS_TAPS ? (first + k + jw) * SMEAR_GRID : c;
        float x = (vn - c) / halfW;
        float w = k < LENS_TAPS ? saturate(1 - x * x) * spread : 2 * (1 - spread);
        float2 uv = baseUV + axisUV * ((vn - vBase) / g);
        float inside = all(uv > 0.001) && all(uv < 0.999) ? 1 : 0;
        float2 safeUV = saturate(uv);
        float valid = w > 0 ? inside * saturate((LensDistance(safeUV) - reach) / max(1, reach * 0.05)) : 0;
        float3 col = LensScene(safeUV);
        float L = dot(col, float3(0.2126, 0.7152, 0.0722));
        col *= min(1, SMEAR_CAP / max(L, 1e-4));
        sum += col * (w * valid * phaseWeight);
        weightSum += w * valid * phaseWeight;
        float wp = w * valid * peakPhase;
        float a = wp * min(L, SMEAR_CAP) + 1e-6;
        a = a * a * a;
        peakSum += a * col * wp;
        peakWeight += a;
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
    time += 2.5 * alert;                             // an unstable field lurches on (an offset: a faster rate x the clock would scramble it)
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

// ---- About the ship (in units of the ship's radius on screen). While the drive charges the universe stays as it is: only a
// heat haze right round the hull. The engage is the moment space yields: a transparent wave with an organic (never circular)
// front races out (refraction only, no ring of light, no flash; the mapping stays one to one, so nothing is ever seen twice),
// and subspace (grade, smear, flow, streaks, aurora) opens up behind it.
static const float HAZE_SHIP = 0.05;         // heat haze: largest offset, ship radii on screen ...
static const float HAZE_MIN = 0.003;         // ... kept between these, screen heights (about 3 to 12 pixels at 1080p), so it reads
static const float HAZE_MAX = 0.011;         // the same for any ship size, camera distance and resolution
static const float HAZE_AROUND = 24;         // its grain: cells round the ship ...
static const float HAZE_OUT = 3.5;           // ... and per ship radius outwards (the grain scales with the ship on screen)
static const float HAZE_RISE = 0.9;          // cells per second the haze streams outwards from the hull
static const float WAVE_FRINGE = 0.0022;     // its faint chromatic split (screen height)
// Launch "Gravitational Eclipse" (prototype: tools/vfx-lab/index.html?launch=dc&v=C), following the field's phase front
// (warpfieldpixel.hlsl PhaseFrontZ) a moment late: optical only. Just outside the hull's own outline (found in the depth
// buffer) space darkens a little, bends outward (the sky magnified round the hull) and shows thin, broken silver caustics along
// the outline; strongest at the front's station, settled before the 1 s engage event ends. Sky only: the ship, cockpit and HUD
// are never touched. No ring, no bubble, no opaque region.
static const bool ECL_ON = false;            // Subspace Breach: off (its dark band read as a circle round the ship; the Breach
                                             // carries the launch now)
static const float ECL_LAG = 0.08;           // behind the phase front, seconds
static const float ECL_HULL_LENGTH = 0.9;    // the hull's half length (x the assembly's half diagonal) and ...
static const float ECL_HULL_WIDTH = 0.45;    // ... its half width (x the half length)
static const float4 ECL_GAIN = float4(0, 0.8, 1.0, 1.25);     // per level: subtle, more pronounced, strongest
static const float ECL_BAND = 0.18;          // the refraction band hugging the outline, x the hull's half width on screen
static const float ECL_SHADE = 0.25;         // a faint contact shade in the band (capped at 0.2: optical, not a dark region)
static const float ECL_PUSH = 0.12;          // bending (the sky drawn in towards the hull), x the hull's half width on screen (below the band: no fold) ...
static const float ECL_MAX = 0.03;           // ... capped, screen heights
static const float ECL_BAND_MIN = 0.02;      // ... at least (screen heights): a small, far ship still bends the sky round it
static const float ECL_HAZE = 0.035;         // first person: heat-haze shimmer outside the windows, screen heights ...
static const float ECL_LIFT = 0.25;          // ... and a brief lift of the sky seen through them (x the sky), plus silver
static const float ECL_LIFT_SILVER = 0.015;
static const float CHARGE_HAZE = 0;          // the heat haze round the hull while charging: off (the sky is untouched until launch)
// Cinematic redesign (prototype: tools/vfx-lab/index.html). Less radial blur and painted streaks; the volumetric currents
// (warpfieldpixel.hlsl) carry the energy, the lens bends space:
static const float SMEAR_SCALE = 0.45;       // share of the generated smear length kept
static const float4 STREAK_KEEP = float4(0, 0.33, 0.28, 0.28);   // share of the procedural streaks kept (Warp I keeps a little
                                                                 // more: its forward motion relies on them)
static const float4 AURORA_KEEP = float4(0, 0.1, 0.1, 0.09);     // the sky aurora is the far layer behind the field's currents
                                                                // (LaunchAB2: a third of Cinematic5's; its curtains, stretched along the
                                                                // travel axis, read as a full-screen radial fan seen from behind)
static const float2 AURORA_CLEAR = float2(1.4, 4.0);  // ... and none round the ship (ship radii on screen: none inside .x, full
                                                    // beyond .y): space flows round the ship, nothing bursts from it
static const float STAR_TINT = 0.6;          // travel: smeared star colour pulled towards the level palette (no green streaks)
static const float4 COMPRESS = float4(0, 0.16, 0.28, 0.42);   // C: space compressed ahead / expanded behind (monotone, edges fixed)
static const float4 LENSING = float4(0, 0.45, 0.6, 0.8);      // A: Einstein radius about the ship, ship radii (subtle)
static const float LENS_DARK = 0.12;         // A: the lens's faint dimming, fore and aft only (never a ring)
static const float LENS_DISPERSION = 0.08;   // A: red pushed out, blue held back, share of the bend
static const float4 WAKE = float4(0, 0.25, 0.5, 0.9);         // C: turbulent wake behind the field (screen push, x the ship size)
static const float WAKE_MAX = 0.012;         // its largest push, screen heights
static const float LAUNCH_DESAT = 0.3;       // launch: share of the smear's colour removed (no tinted fragments)
static const float STAND_AMP = 0.050;        // cruise: the breathing lens just outside the hull (ship radii of push)
static const float STAND_RING = 1.35;        // ... where it sits
static const float FIRST_PERSON_RADIUS = 0.16;   // first person: the "ship" round the vanishing point ahead, screen heights

// Curl of a scalar noise potential in cell units (finite differences): a divergence-free flow, so the haze bends light
// sideways like rising hot air and never pinches or swells the background.
float2 CurlNoise(float2 q, float period, float seed)
{
    const float e = 0.35;
    float n = VNoise(q, period, seed);
    float dx = (VNoise(q + float2(e, 0), period, seed) - n) / e;
    float dy = (VNoise(q + float2(0, e), period, seed) - n) / e;
    return float2(dy, -dx);
}

// C: compression ahead, expansion behind. A monotone remap along rays from the focus of expansion (the vanishing point ahead):
// x -> x + k x (1 - x) between the focus and the screen edge, so the edge stays put, nothing folds, nothing is seen twice.
float2 RemapFromFocus(float2 uv, float2 focus, float k, float aspectX)
{
    float2 box = float2(aspectX, 1);
    float2 s = uv * box, fs = focus * box;
    float2 fr = s - fs;
    float r = length(fr);
    if (r < 1e-5 || abs(k) < 1e-4)
        return uv;
    float2 dir = fr / r;
    float2 safe = float2(abs(dir.x) > 1e-4 ? dir.x : 1e-4, abs(dir.y) > 1e-4 ? dir.y : 1e-4);
    float2 ta = -fs / safe, tb = (box - fs) / safe;
    float2 tmin = min(ta, tb), tmax = max(ta, tb);
    float rIn = max(max(tmin.x, tmin.y), 0), rOut = min(tmax.x, tmax.y);
    float x = saturate((r - rIn) / max(rOut - rIn, 1e-4));
    float F = x + k * x * (1 - x);
    return (fs + dir * (rIn + F * (rOut - rIn))) / box;
}

// Heat haze round the hull: curl noise on polar cells about the ship (angle, distance), streaming outwards and slowly turning;
// two octaves. Returns (tangential, radial) offsets, about -1..1.
float2 Haze(float angle, float rShip, float time)
{
    float2 q = float2(angle * HAZE_AROUND + time * 0.12, rShip * HAZE_OUT - time * HAZE_RISE);
    return 0.42 * (0.7 * CurlNoise(q, HAZE_AROUND, 41.0) + 0.3 * CurlNoise(q * 2 + float2(0, -time * 0.8), HAZE_AROUND * 2, 43.0));
}

// ---- Subspace Breach (prototype: tools/vfx-lab/index.html?launch=br). An invisible boundary between normal space and subspace,
// an irregular sheet across the travel axis in the ship's own frame, seen only through what it does to the sky: it bends the
// sky seen through it (by its relief's slope) and carries delicate silver edges (the zero sets of a second relief, broken into
// strands, brighter where seen edge on) with the level's accents, and a faint sheen where it is seen edge on or focuses light.
// Charge: it waits ahead of the bow and shows only sparse highlights that grow with the energy (no refraction: the background
// never moves). Launch: it switches on and sweeps bow -> stern in 1 s with two fainter trailing layers (the hull Phase Cascade,
// warpfieldpixel.hlsl PhaseFrontZ, is its crossing of the hull), then dissolves. Sky only (behind the depth test): the
// cockpit, instruments and HUD stay sharp. From inside the hull it fades within a few metres of the eye, so near the cockpit it
// slides out of the forward view into the side windows, then behind (no full-screen pass); outside the hull it fades within
// about two hull half lengths of the camera (never a screen-filling web). Its reach round the axis is noisy: no circle.
static const float BREACH_AHEAD = 2.4;       // where it waits, hull half lengths ahead of the hull centre ...
static const float BREACH_TRAVEL = 5.4;      // ... and how far it sweeps in BREACH_SECONDS (keep in step with PhaseFrontZ)
static const float BREACH_SECONDS = 1.0;
static const float BREACH_WIDTH = 0.45;      // its lateral scale, x the hull half length (about the hull's half width)
static const float BREACH_EXPOSURE = 1.0;    // its light, added in display space over the sky (as in the lab)
static const float BREACH_SHIFT_MAX = 0.04;  // largest sky displacement, screen heights
static const float3 BREACH_SILVER = float3(0.9, 0.95, 1.0);
static const float3 BREACH_ACCENT[3] = { float3(0.45, 0.88, 1.0), float3(0.30, 0.50, 1.0), float3(0.64, 0.42, 1.0) };   // display space

// 3D gradient noise (about -0.7..0.7) on an integer lattice hash (no sin of a large argument).
float3 BreachGrad(float3 c)
{
    int3 i = (int3)c;
    uint h = asuint(i.x) * 374761393u + asuint(i.y) * 668265263u + asuint(i.z) * 2246822519u;
    h = (h ^ (h >> 15)) * 2246822519u;
    h = (h ^ (h >> 13)) * 3266489917u;
    h ^= h >> 16;
    return float3(h & 1023u, (h >> 10) & 1023u, (h >> 20) & 1023u) * (2.0 / 1023.0) - 1;
}

float GNoise(float3 x)
{
    float3 i = floor(x), f = x - i, u = f * f * (3 - 2 * f);
    float n000 = dot(BreachGrad(i), f), n100 = dot(BreachGrad(i + float3(1, 0, 0)), f - float3(1, 0, 0));
    float n010 = dot(BreachGrad(i + float3(0, 1, 0)), f - float3(0, 1, 0)), n110 = dot(BreachGrad(i + float3(1, 1, 0)), f - float3(1, 1, 0));
    float n001 = dot(BreachGrad(i + float3(0, 0, 1)), f - float3(0, 0, 1)), n101 = dot(BreachGrad(i + float3(1, 0, 1)), f - float3(1, 0, 1));
    float n011 = dot(BreachGrad(i + float3(0, 1, 1)), f - float3(0, 1, 1)), n111 = dot(BreachGrad(i + float3(1, 1, 1)), f - float3(1, 1, 1));
    return lerp(lerp(lerp(n000, n100, u.x), lerp(n010, n110, u.x), u.y), lerp(lerp(n001, n101, u.x), lerp(n011, n111, u.x), u.y), u.z);
}

// A thin bright line at the zero set of n, antialiased by its footprint: wider than a pixel only by getting dimmer.
float BreachRidge(float n, float w, float fw)
{
    float wid = max(w, fw);
    return (w / wid) * exp(-n * n / (wid * wid));
}

// lv: the level's value, Warp I..III (level 1..3, continuous).
float BreachLv(float a, float b, float c, float level)
{
    float l = clamp(level - 1, 0, 2);
    return l < 1 ? lerp(a, b, l) : lerp(b, c, l - 1);
}

float BreachRelief(float2 q, float tm, float seed, float level)
{
    return 0.55 * GNoise(float3(q * 0.45, seed + tm * 0.15)) + 0.22 * GNoise(float3(q * 1.1, seed + 4.6 - tm * 0.2))
        + BreachLv(0.0, 0.07, 0.13, level) * GNoise(float3(q * 2.6, seed + 8.2 + tm * 0.35));
}

// One layer of the boundary at station z0 (metres along the axis from the hull centre). o, d: the eye and the view ray in the
// ship's frame (side, up, axis; metres); rd: the view ray in view space; w: its weight. Adds its sky shift (uv) and light.
void BreachLayer(inout float2 shiftUV, inout float3 light, float3 o, float3 d, float3 rd, float3 ua, float3 va, float hw, float half_,
    float z0, float seed, float w, float tm, float level, float refr, float glow, float chargeLit, float3 accent, float pixelAngle,
    float2 screenUV)
{
    if (w < 1e-3)
        return;
    float dz = abs(d.z) > 1e-3 ? d.z : (d.z < 0 ? -1e-3 : 1e-3);
    float t = (z0 - o.z) / dz;
    [unroll]
    for (int i = 0; i < 2; i++)
    {
        float3 p = o + d * t;
        t = (z0 + hw * BreachRelief(p.xy / hw, tm, seed, level) - o.z) / dz;
    }
    if (t <= 0)
        return;
    float2 q = (o + d * t).xy / hw;
    float r = length(q);
    float rn = r * (1 + 0.35 * GNoise(float3(q / max(r, 1e-3) * 1.4, seed + 2.3 + 0.05 * tm)) + 0.15 * GNoise(float3(q * 0.5, seed + 9.1)));
    bool eyeInHull = abs(o.z) < half_ && length(o.xy) < hw;
    float nearFade = eyeInHull ? smoothstep(0.6, 3.0, t) : smoothstep(0.6 * half_, 2.0 * half_, t);
    float env = (1 - smoothstep(1.4, 4.2, rn)) * nearFade * (1 - smoothstep(9.0 * half_, 16.0 * half_, t)) * w;
    if (env < 1e-3)
        return;
    // The relief's slope bends the rays through it; its curvature focuses light.
    const float e = 0.12;
    float hc = BreachRelief(q, tm, seed, level), hx1 = BreachRelief(q + float2(e, 0), tm, seed, level);
    float hy1 = BreachRelief(q + float2(0, e), tm, seed, level), hd = BreachRelief(q - float2(e, e) * 0.7071, tm, seed, level);
    float2 g = float2(hx1 - hc, hy1 - hc) / e;
    float lap = (hx1 + hy1 + hd * 1.4142 - (2 + 1.4142) * hc) / (e * e);
    float3 nrm = normalize(float3(-g, 1));
    float graze = 1 - abs(dot(d, nrm));
    [branch]
    if (refr > 1e-3)
    {
        float3 r1 = normalize(rd + (g.x * ua + g.y * va) * (refr * env * BreachLv(0.09, 0.12, 0.15, level)));
        if (rd.z < -0.05 && r1.z < -0.05)
            shiftUV += ComputeUV(r1 / -r1.z) - screenUV;
    }
    float n2 = GNoise(float3(q * 0.9, seed + 11.0 + tm * 0.22)) + BreachLv(0.0, 0.15, 0.3, level) * GNoise(float3(q * 2.3, seed + 4.0 - tm * 0.3));
    float fw = 1.4 * pixelAngle * t / hw / max(1 - graze, 0.15);
    float strand = smoothstep(-0.25, 0.25, GNoise(float3(q * 0.6, seed + 5.0 + tm * 0.1)));
    float core = BreachRidge(n2, min(0.025, 2.5 * fw), fw) * strand, halo = BreachRidge(n2, min(0.1, 7.0 * fw), fw) * strand;
    float edgeOn = 0.4 + 1.6 * graze * graze;
    float sheen = 0.02 + 0.1 * graze * graze * graze + 0.035 * max(-lap, 0);
    float3 lit = (BREACH_SILVER * core * 0.9 + accent * halo * 0.3) * edgeOn + lerp(BREACH_SILVER, accent, 0.4) * sheen;
    float sparse = smoothstep(0.62 - 0.4 * chargeLit, 0.82 - 0.35 * chargeLit, GNoise(float3(q * 0.5, seed + 2.0 + tm * 0.12)) * 0.5 + 0.5);
    float3 charged = (BREACH_SILVER * core * 1.1 + accent * halo * 0.3) * (0.5 + graze) * sparse;
    light += (lit * glow + charged * chargeLit * 0.9) * env * BreachLv(0.85, 1.0, 1.15, level);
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

    // Events (the fraction of Scale): the upshift ripple, a charge, the engage wave.
    float scaleFraction = frac(abs(entityInstanceCustomData.Scale));
    bool auroraOn = scaleFraction >= 0.5;
    float lensEvent = saturate((scaleFraction - (auroraOn ? 0.5 : 0)) / 0.49);
    float shiftProgress = lensEvent < 1.0 / 3 ? lensEvent * 3 : 0;
    bool charging = lensEvent >= 1.0 / 3 && lensEvent < 2.0 / 3;
    float charge = charging ? saturate((lensEvent * 3 - 1.02) / 0.97) : 0;
    float launch = lensEvent >= 2.0 / 3 ? saturate((lensEvent * 3 - 2.02) / 0.97) + 1e-3 : 0;
    // A charge leaves the universe alone: no refraction, smear, flow, streaks or aurora; its strength drives the shimmer only.
    float shimmerStrength = strength;
    strength *= charging ? 0 : 1;
    motion *= charging ? 0 : 1;

    // Real obstacles ahead (beyond the protected reach): less distortion, and none to speak of in an emergency.
    float nearObstacle = 1 - smoothstep(reach, reach + LENS_OBSTACLE_RANGE, ownDistance);
    float keepDistortion = lerp(1, lerp(LENS_OBSTACLE_NEAR, LENS_OBSTACLE_ALERT, alert), nearObstacle);
    strength *= keepDistortion;
    motion *= keepDistortion;

    // ---- Space about the ship (external camera: the assembly centre; first person: the vanishing point ahead), in ship radii.
    float lensScale = entityInstanceCustomData.Scale;
    float3 origin = input.Custom.NormalView;
    float3 bow = float3(input.Custom.TexCoordClose, input.Custom.TangentView.z);
    float aspectX = resolution.x / resolution.y;
    float2 centreUV;
    float shipRadius, onScreen;
    bool external = lensScale > 0 && origin.z < -1;
    if (external)
    {
        float halfDiagonal = max((reach - 250) / 1.4 - length(origin), 1);
        centreUV = ComputeUV(origin / -origin.z);
        shipRadius = clamp(0.5 * Camera_.ProjectionMatrix._22 * halfDiagonal / -origin.z, 0.015, 0.6);
        onScreen = 1;
    }
    else
    {
        float3 ahead = bow.z < 0 ? bow : -bow;
        centreUV = ComputeUV(ahead / max(-ahead.z, 1e-3));
        shipRadius = FIRST_PERSON_RADIUS;
        onScreen = smoothstep(0.15, 0.45, abs(bow.z));
    }
    float2 fromCentre = (screenUV - centreUV) * float2(aspectX, 1) / shipRadius;
    float rShip = length(fromCentre);
    float2 radial = fromCentre / max(rShip, 1e-4);
    float2 shipToUV = float2(1 / aspectX, 1) * shipRadius;
    // Engage: subspace opens up behind the wave's front (grade, smear, flow, streaks, aurora); ahead of it space is still
    // ordinary. The front is irregular (angular noise) and soft, so no circle is ever seen; it has crossed the whole view by
    // the end of the wave. Not on the hard stop's wave (the emergency lens): there subspace is already all round.
    float angle = atan2(radial.y, radial.x + 1e-6) * 0.15915494 + 0.5;     // 0..1 round the ship (never atan2(0, 0))
    // The front reaches further ahead of the ship than abeam (an external camera): directional, never a circle.
    float2 aheadScreen = -normalize(grad + 1e-9);
    // Cinematic 4: no front sweeping the screen (it read as a colour cut). Subspace eases in everywhere at once, from just after
    // the impact, a little ahead near the ship; the currents (warpfieldpixel.hlsl, unfolding over 0.4 s) are formed first. The
    // engage's intensity ramp (WarpBubble.EngageRampSeconds, 1.2 s) carries it on past the end of this 1 s event.
    float reveal = 1;
    if (launch > 0 && !emergencyLens)
    {
        float easeIn = 1 - exp(-pow(max(launch - 0.12, 0) / 0.5, 2.0));
        reveal = easeIn;     // everywhere at once (no front); the engage ramp (WarpBubble) then follows the actual speed
    }
    strength *= reveal;
    motion *= reveal;

    float2 waveUV = float2(u, v) * materialInstance.UVScaleFar + frac(time * materialInstance.AnimationSpeedFar);   // LensWaveUV
    float waveMask = materialInstance.GetOpacity(waveUV);
    float2 waveSlope = materialInstance.GetNormalRoughness(waveUV).xy * 2 - 1;   // tangent-space normal xy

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
    float shiftX = (along - (shiftProgress * 1.5 - 0.25)) / LENS_SHIFT_WIDTH;
    float shiftBand = exp(-shiftX * shiftX) * sin(3.14159265 * shiftProgress);
    wavePixels += shiftBand * materialInstance.AnimationSpeed.x * LENS_SHIFT_PUSH * strength * coreRipple * resolution.y * flowSign * (0.6 + 0.8 * waveMask);

    // Convergence: a soft gravitational bulge and twist round the vanishing points (peaks a third of the way out).
    float bulge = axial * (1 - axial) * (1 - axial) * 6.75;
    float convergencePixels = materialInstance.TransitionFarDistance * 0.01 * strength * bulge * resolution.y;
    float2 twistUV = float2(-axisUV.y, axisUV.x) * (convergencePixels * 0.6 * waveSlope.x);
    wavePixels += convergencePixels * (0.5 + 0.5 * waveMask);
    float smearPixels = SMEAR_SCALE * materialInstance.EmissivityStrength * 0.012 * strength * motion * periphery * core * resolution.y;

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

    float3 accent = lerp(Level3(AURORA_ACCENT[1], AURORA_ACCENT[2], AURORA_ACCENT[3], depth), AURORA_EMERGENCY_PAL[3], alert);
    float2 spaceShift = 0;
    float3 spaceLight = 0;
    float waveBand = 0;
    // Cruise, seen from outside: a lens of bent space just outside the hull that breathes and slowly ripples.
    float standing = (external ? 1 : 0) * strength * smoothstep(0.4, 1.4, depth);
    float standR = rShip - STAND_RING;
    spaceShift += radial * (standing * (STAND_AMP * exp(-standR * standR / 0.2) * (0.85 + 0.15 * sin(time * 0.9))
        + 0.012 * sin(rShip * 9 - time * 1.6) * exp(-abs(standR) * 2.2)));
    // The charge haze: right round the hull from outside, towards the screen edges in first person; noticeable from the first
    // count (square root of the energy), it carries on into the first moments of the engage and lets go with the wave.
    float shimmer = CHARGE_HAZE * (charging ? sqrt(saturate(shimmerStrength)) : launch > 0 && !emergencyLens ? 1 - smoothstep(0.05, 0.3, launch) : 0);
    float2 shimmerSH = 0;
    [branch]
    if (shimmer > 1e-3)
    {
        float around = external ? smoothstep(0.35, 0.9, rShip) * exp(-max(rShip - 1.0, 0) / 0.55) : smoothstep(0.55, 1.25, ringR);
        float2 haze = Haze(angle, rShip, time);
        float hazeSH = clamp(HAZE_SHIP * shipRadius, HAZE_MIN, HAZE_MAX);
        shimmerSH = (float2(-radial.y, radial.x) * haze.x + radial * haze.y) * (hazeSH * shimmer * around * keepDistortion);
    }
    // Launch: the Gravitational Eclipse (see ECL_*), optical only. Seen from outside: the distance to the hull's outline is
    // marched in the depth buffer from the pixel towards the hull's axis (so it follows the real silhouette) and the sky in a
    // thin band along it bends outward; nothing past the band (no halo, no round falloff). From the cockpit: a patchy heat
    // haze passes the windows with the front (never a ring).
    float2 eclUV = 0;
    float eclShade = 0, eclVary = 0, eclLift = 0;
    [branch]
    if (ECL_ON && launch > 0 && !emergencyLens)
    {
        float tau = launch;     // seconds (the engage event lasts 1 s)
        float amp = smoothstep(0.03, 0.28, tau) * (1 - smoothstep(0.55, 1.0, tau));
        float zE = 1.05 - 2.2 * smoothstep(0, 1, (tau - ECL_LAG - 0.06) / 0.68);
        float halfDiagonal = max((reach - 250) / 1.4 - length(origin), 1);
        float hA = halfDiagonal * ECL_HULL_LENGTH, hw = hA * ECL_HULL_WIDTH;
        float3 w = normalize(bow);
        float3 ua = normalize(cross(abs(w.y) < 0.99 ? float3(0, 1, 0) : float3(1, 0, 0), w)), va = cross(w, ua);
        float3 rd = normalize(ComputeScreenRay(screenUV));
        float3 o = float3(dot(-origin, ua) / hw, dot(-origin, va) / hw, dot(-origin, w) / hA);
        float3 d = float3(dot(rd, ua) / hw, dot(rd, va) / hw, dot(rd, w) / hA);
        float gain = Level4(ECL_GAIN, depth);
        float2 sPix = screenUV * float2(aspectX, 1);
        float wob = VNoise(sPix * 3.2 + float2(0, time * 0.12), 1000, 81.0);
        eclVary = VNoise(sPix * 9.0 + float2(time * 0.3, 0), 1000, 83.0);
        float nearness = 0, dist = 1e3, hwS = 1, zc = zE;
        float2 outward = 0;
        if (external)
        {
            float tc = max(-dot(o, d) / dot(d, d), 0);
            zc = clamp((o + d * tc).z, -1.5, 1.5);
            float3 axisP = origin + w * (zc * hA);
            float2 axisUV = ComputeUV(axisP / -min(axisP.z, -1e-3));
            float2 toAxis = (axisUV - screenUV) * float2(aspectX, 1);
            float L = length(toAxis);
            hwS = hw * Camera_.ProjectionMatrix._22 * 0.5 / max(-axisP.z, 1);
            outward = -toAxis / max(L, 1e-5);
            // The first step onto the ship (nearer than the reach), then halved three times: screen heights to the outline.
            float eclBand = max(ECL_BAND * hwS, ECL_BAND_MIN);
            float range = min(L, 5 * eclBand), lo = 0, hi = -1;
            [loop]
            for (int k = 1; k <= 6 && hi < 0; k++)
            {
                float r = range * k / 6;
                if (LensDistance(saturate(screenUV - outward * r * float2(1 / aspectX, 1))) < reach)
                    hi = r;
                else
                    lo = r;
            }
            if (hi > 0)
            {
                [unroll]
                for (int j = 0; j < 3; j++)
                {
                    float mid = 0.5 * (lo + hi);
                    if (LensDistance(saturate(screenUV - outward * mid * float2(1 / aspectX, 1))) < reach)
                        hi = mid;
                    else
                        lo = mid;
                }
                dist = 0.5 * (lo + hi);
            }
            nearness = hi > 0 ? exp(-dist / eclBand) : 0;
            hwS = max(hwS, ECL_BAND_MIN / ECL_BAND);    // the bend below scales with the band (stays under it: no fold)
        }
        else
        {
            // First person: strongest where the sky is seen just past the hull's side at the front's station.
            float dz = (zE - o.z) * hA, phi0 = atan2(1.3 * hw, dz), phi = acos(clamp(dot(rd, w), -1, 1));
            float x = (phi - phi0) / 0.45;
            nearness = exp(-x * x) * (0.6 + 0.8 * VNoise(sPix * 2.5 + float2(time * 0.2, 0), 1000, 85.0));
            float3 aheadV = bow.z < 0 ? bow : -bow;
            outward = normalize((screenUV - ComputeUV(aheadV / max(-aheadV.z, 1e-3))) * float2(aspectX, 1) + 1e-6);
        }
        float xa = (zc - zE) / 0.45;
        float energy = amp * gain * (exp(-xa * xa) + (zc > zE ? 0.4 * exp(-(zc - zE) / 0.6) : 0));
        eclShade = energy * nearness * (0.75 + 0.5 * wob);
        if (external)
            eclUV = -outward * min(eclShade * hwS * ECL_PUSH, ECL_MAX) * float2(1 / aspectX, 1);   // sampled from further out: never the hull
        else
        {
            float2 hz = float2(VNoise(sPix * 7.0 + float2(time * 0.9, 0), 1000, 89.0), VNoise(sPix * 7.0 + float2(0, time * 0.9) + 17.3,
                1000, 91.0)) * 2 - 1;
            eclUV = (outward * 0.4 + hz) * (ECL_HAZE * eclShade) * float2(1 / aspectX, 1);
            eclLift = eclShade;     // first person: the haze and a brief lift of the sky, no shade
            eclShade = 0;
        }
        float edge = min(min(screenUV.x, 1 - screenUV.x) * aspectX, min(screenUV.y, 1 - screenUV.y));
        float2 trial = saturate(screenUV - eclUV);
        eclUV *= smoothstep(0, 0.1, edge) * saturate((LensDistance(trial) - reach) / max(1, reach * 0.05)) * keepDistortion;
    }
    // Subspace Breach (see BREACH_*): its timeline from the lens events; laid out in the ship's frame (bow, side from the vertex
    // shader), sized by the hull's half length, which the reach gives back (as for the eclipse).
    float2 brUV = 0;
    float3 brLight = 0;
    float brChargeLit = 0, brRefr = 0, brGlow = 0, brZ = BREACH_AHEAD;
    float brLevel = clamp(charging ? saturate(entityColor.Values.r) * 3 : depth, 1, 3);     // a charge carries the level in r
    if (charging)
    {
        float p = pow(saturate((charge - 0.15) / 0.85), 0.625);     // the countdown's progress back from its energy (ChargeBuild)
        float s = smoothstep(0.3, 1.0, p);
        brChargeLit = pow(max(s, 1e-4), 1.4) * (0.85 + 0.3 * saturate(pulse));
    }
    else if (launch > 0 && !emergencyLens)
    {
        float tb = launch / BREACH_SECONDS;
        brZ = BREACH_AHEAD - BREACH_TRAVEL * smoothstep(0, 1, tb);
        brRefr = smoothstep(0, 0.15, launch) * (1 - smoothstep(0.6, 1.0, launch));
        brGlow = smoothstep(0, 0.1, launch) * (1 - smoothstep(0.55, 1.0, launch));
        brChargeLit = (1 - smoothstep(0, 0.15, launch)) * 1.15;
    }
    [branch]
    if (brChargeLit + brRefr + brGlow > 1e-3)
    {
        float half_ = max((reach - 250) / 1.4 - length(origin), 1) * ECL_HULL_LENGTH;
        float hw = half_ * BREACH_WIDTH;
        float3 w = normalize(bow);
        float3 sideRaw = float3(input.Custom.TexCoordFar, input.Custom.TangentView.w);
        float3 ua = normalize(sideRaw - w * dot(sideRaw, w) + 1e-6), va = cross(w, ua);
        float3 rd = normalize(ComputeScreenRay(screenUV));
        float3 o = float3(dot(-origin, ua), dot(-origin, va), dot(-origin, w));
        float3 d = float3(dot(rd, ua), dot(rd, va), dot(rd, w));
        float pixelAngle = 2 / (Camera_.ProjectionMatrix._22 * resolution.y);
        float3 brAccent = Level3(BREACH_ACCENT[0], BREACH_ACCENT[1], BREACH_ACCENT[2], brLevel);
        float z0 = brZ * half_;
        BreachLayer(brUV, brLight, o, d, rd, ua, va, hw, half_, z0, 3.1, 1.0, time, brLevel, brRefr, brGlow, brChargeLit, brAccent, pixelAngle, screenUV);
        BreachLayer(brUV, brLight, o, d, rd, ua, va, hw, half_, z0 + 0.42 * half_, 17.3, 0.55 * brRefr, time, brLevel, brRefr, brGlow, brChargeLit, brAccent, pixelAngle, screenUV);
        BreachLayer(brUV, brLight, o, d, rd, ua, va, hw, half_, z0 + 0.84 * half_, 31.5, 0.3 * brRefr, time, brLevel, brRefr, brGlow, brChargeLit, brAccent, pixelAngle, screenUV);
        float shiftLen = length(brUV * float2(aspectX, 1));
        brUV *= min(1, BREACH_SHIFT_MAX / max(shiftLen, 1e-6));
        // Never sample the ship (no ghost hull) nor off screen.
        float edge = min(min(screenUV.x, 1 - screenUV.x) * aspectX, min(screenUV.y, 1 - screenUV.y));
        brUV *= smoothstep(0, 0.08, edge) * saturate((LensDistance(saturate(screenUV - brUV)) - reach) / max(1, reach * 0.05)) * keepDistortion;
        brLight *= keepDistortion * BREACH_EXPOSURE;
    }
    // A: gravitational lensing about the ship (subtle): the background round it is drawn towards it (magnified into arcs), a
    // faint dark halo and photon ring; capped so no sample ever reaches into the ship's own silhouette (no ghost hull).
    float lensBand = 0, lensDark = 0;
    [branch]
    if (external)
    {
        // Directional: the bend and the dimming sit fore and aft along the travel axis, fading abeam (no ring, no halo).
        float fore = dot(radial, aheadScreen);
        float axial2 = fore * fore;
        float thetaE = Level4(LENSING, depth) * strength * (0.35 + 0.65 * axial2);
        float bend = min(thetaE * thetaE / max(rShip, 0.5), 0.5 * max(rShip - 1.15, 0));
        spaceShift -= radial * bend;
        lensBand = saturate(bend * 6);
        lensDark = LENS_DARK * thetaE * axial2 * exp(-(rShip - 1.2) * (rShip - 1.2) / 0.8);
    }
    spaceShift *= onScreen * keepDistortion;
    spaceLight *= onScreen;
    waveBand *= onScreen;

    float2 baseUV = screenUV + rippleUV + twistUV + axisUV * wavePixels + pulseUV + spaceShift * shipToUV + shimmerSH * float2(1 / aspectX, 1) - eclUV - brUV;
    // C: compression about the vanishing point ahead (expansion about the stern one when the bow faces the camera), and the
    // turbulent wake trailing the field (depth-dependent: the closest approach of the view ray to the line behind the ship).
    [branch]
    if (strength * motion > 1e-3)
    {
        float3 aheadAxis = bow.z < 0 ? bow : -bow;
        float2 focusUV = ComputeUV(aheadAxis / max(-aheadAxis.z, 1e-3));
        float k = Level4(COMPRESS, depth) * strength * motion * (bow.z < 0 ? 1 : -0.6);
        baseUV += RemapFromFocus(screenUV, focusUV, k, aspectX) - screenUV;
        [branch]
        if (external)
        {
            float halfDiagonal = max((reach - 250) / 1.4 - length(origin), 1);
            float3 rd = normalize(ComputeScreenRay(screenUV));
            float3 wl = -normalize(bow), w0 = origin + normalize(bow) * (-0.6 * halfDiagonal);
            float bb = dot(rd, wl), dd = dot(rd, w0), ee = dot(wl, w0);
            float den = max(1 - bb * bb, 1e-4);
            float tr = (dd - bb * ee) / den, wlen = max(min(halfDiagonal * 3, length(origin) - halfDiagonal * 1.2), 0);
            float tw = clamp((bb * dd - ee) / den, 0, wlen);
            float3 off = rd * tr - (w0 + wl * tw);
            float width = halfDiagonal * (0.6 + 0.5 * tw / halfDiagonal);
            float wake = exp(-dot(off, off) / (width * width)) * smoothstep(0, 0.3 * halfDiagonal, tw) * (1 - smoothstep(0.5 * wlen, wlen, tw));
            float3 sideW = normalize(cross(wl, abs(wl.y) < 0.99 ? float3(0, 1, 0) : float3(1, 0, 0)));
            float around = atan2(dot(off, cross(wl, sideW)), dot(off, sideW) + 1e-6) * 0.15915494 + 0.5;
            float speed = 2.0;     // a constant: a depth-dependent rate x the clock jumps the pattern whenever the depth changes
            float2 swirl = CurlNoise(float2(around * 8, tw / halfDiagonal * 2 - time * speed), 8, 61.0);
            float push = min(wake * Level4(WAKE, depth) * strength * motion * halfDiagonal * 0.05 * Camera_.ProjectionMatrix._22 * 0.5 / max(tr, halfDiagonal), WAKE_MAX);
            baseUV += swirl * push * float2(1 / aspectX, 1) * (1 + alert);
        }
    }

    // The smear along the travel axis, harder for a moment as the ship leaves.
    float smearLength = smearPixels;
    float2 smearUV = axisUV;

    // The sky grid (see SMEAR_GRID): v at the distorted base, the window centres slid by the flow, one jitter per column round
    // the axis (fixed to the sky, so it turns with the stars).
    float g = max(gradLength, 1e-7);
    float vBase = v + dot((baseUV - screenUV) * resolution, axisPixels) * g;
    float jw = frac(floor(frac(u) * 1024) * 0.6180339887);
    float smearV = smearLength * g;
    float c0 = vBase - (phase0 - 0.5) * flowPixels * flowSign * g;
    float c1 = vBase - (phase1 - 0.5) * flowPixels * flowSign * g;

    float3 sum = 0;
    float weightSum = 0;
    float3 peakSum = 0;
    float peakWeight = 0;
    LensPhase(baseUV, smearUV, g, vBase, c0, smearV, reach, jw, weight0, sum, weightSum, peakSum, peakWeight);
    LensPhase(baseUV, smearUV, g, vBase, c1, smearV, reach, jw, 1 - weight0, sum, weightSum, peakSum, peakWeight);

    float3 center = LensScene(screenUV);
    float3 average = weightSum > 1e-4 ? sum / weightSum : center;
    float3 peak = peakWeight > 1e-12 ? peakSum / peakWeight : average;
    // The light above SMEAR_CAP (the sun, a bright planet limb) stays where it is, unsmeared, in its own colour.
    float2 baseSafe = saturate(baseUV);
    float3 baseScene = LensScene(baseSafe);
    float baseL = dot(baseScene, float3(0.2126, 0.7152, 0.0722));
    float3 excess = baseScene * (max(baseL - SMEAR_CAP, 0) / max(baseL, 1e-4))
        * saturate((LensDistance(baseSafe) - reach) / max(1, reach * 0.05));
    float keep = saturate(materialInstance.HighlightFalloffPower / 20) * strength;
    // Kept streak peaks with a soft knee: ordinary stars stay as they were, the very brightest no longer become thick white bars.
    // Warp III: a firmer knee (its fast smear made a few very bright stars into thick white bars).
    float deep = saturate(depth - 2);
    float3 lifted = max(peak - average, 0);
    lifted /= 1 + (0.7 + 0.9 * deep) * dot(lifted, float3(0.2126, 0.7152, 0.0722));
    // Launch: the stretched stars keep their light but not their tint (a pink cluster smeared into pink fragments); travel keeps
    // natural star colour.
    float launchDesat = launch > 0 && !emergencyLens ? 1 - smoothstep(0.75, 1, launch) : 0;
    lifted = lerp(lifted, dot(lifted, float3(0.2126, 0.7152, 0.0722)) * float3(0.9, 0.97, 1.0), launchDesat);
    average = lerp(average, dot(average, float3(0.2126, 0.7152, 0.0722)), launchDesat * LAUNCH_DESAT);
    float3 paletteTint = Level3(STREAK_TINT[1], STREAK_TINT[2], STREAK_TINT[3], depth);
    paletteTint /= max(dot(paletteTint, float3(0.2126, 0.7152, 0.0722)), 1e-3);
    lifted = lerp(lifted, dot(lifted, float3(0.2126, 0.7152, 0.0722)) * paletteTint, STAR_TINT * strength * (1 - launchDesat));
    float3 color = average + lifted * (keep + tint * 0.5 * strength) + excess;

    // A wave splits the light faintly where it passes: red pushed out, blue held back (never from the ship itself).
    [branch]
    if (waveBand + lensBand > 0.01)
    {
        float2 fringe = radial * float2(1 / aspectX, 1) * (WAVE_FRINGE * waveBand + LENS_DISPERSION * lensBand * 0.02 * shipRadius);
        float2 uvRed = saturate(baseUV + fringe), uvBlue = saturate(baseUV - fringe);
        float okRed = saturate((LensDistance(uvRed) - reach) / max(1, reach * 0.05));
        float okBlue = saturate((LensDistance(uvBlue) - reach) / max(1, reach * 0.05));
        color.r = lerp(color.r, LensScene(uvRed).r, okRed * saturate((waveBand + 0.5 * lensBand) * 1.5));
        color.b = lerp(color.b, LensScene(uvBlue).b, okBlue * saturate((waveBand + 0.5 * lensBand) * 1.5));
    }
    color *= 1 - lensDark * onScreen;
    // The eclipse: a faint contact shade in the refraction band (optical, never a dark region).
    color *= 1 - min(ECL_SHADE * eclShade * (0.8 + 0.4 * eclVary), 0.2) * keepDistortion;
    color += (color * ECL_LIFT + float3(0.86, 0.92, 1.0) * ECL_LIFT_SILVER) * min(eclLift, 1.2) * keepDistortion;

    // ---- Environmental grade: sky only. Mids darken and take the level's colour at constant luminance (detail and contrast
    // survive; blacks stay black, no overlay); bright stars and emissives are left alone; real obstacles are graded less.
    float3 gradeTint = Level3(GRADE_TINT[1], GRADE_TINT[2], GRADE_TINT[3], depth);
    float gradeDark = Level4(GRADE_DARK, depth), gradeInfluence = Level4(GRADE_INFLUENCE, depth);
    gradeTint = lerp(gradeTint, GRADE_EMERGENCY_TINT, alert);
    gradeDark = lerp(gradeDark, GRADE_EMERGENCY_DARK, alert);
    gradeInfluence = lerp(gradeInfluence, GRADE_EMERGENCY_INFLUENCE, alert);
    float gradeMask = lerp(1, GRADE_OBSTACLE_SHARE, nearObstacle) * reveal;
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
        // Engage: the near streaks (and their accent colour) come last, in the second half of the wave.
        float nearIn = launch > 0 && !emergencyLens ? smoothstep(0.5, 1, launch) : 1;
        nearStreak *= nearIn;
        float3 nearTint = lerp(streamTint, highlight, 0.7 * nearIn * Hash(floor(u * 23) * 3.7 + 1.3));
        // Soft knee: overlapping streaks never build a hard white bar (firmer at Warp III).
        fine /= 1 + (0.35 + 0.35 * deep) * fine;
        nearStreak /= 1 + 0.8 * nearStreak;
        color += (streamTint * fine + nearTint * nearStreak) * core * obstacleShare * streamGain * STREAK_EXPOSURE * Level4(STREAK_KEEP, depth);
    }

    // ---- Aurora (sky only, additive on the dark space): off with no-aurora.txt (comparison).
    [branch]
    if (auroraOn)
    {
        float peripheral = (0.3 + 0.7 * smoothstep(0.10, 0.55, axial)) * (0.4 + 0.6 * axial);   // never an empty hole ahead
        float gain = strength * (0.35 + 0.65 * motion) * peripheral * (1 - 0.8 * nearObstacle);
        // Launch: the aurora comes in late and gently with the speed (no full-screen fan at the engage).
        gain *= launch > 0 && !emergencyLens ? smoothstep(0.3, 1, launch) : 1;
        gain *= lerp(1, smoothstep(AURORA_CLEAR.x, AURORA_CLEAR.y, rShip), onScreen * (1 - alert));
        // An emergency keeps the wisps alive while the speed (and so the depth) runs down: at least Warp II richness.
        color += Aurora(u, along, time, lerp(depth, max(depth, 2.2), alert), alert) * gain * AURORA_EXPOSURE * Level4(AURORA_KEEP, depth);
    }

    color += LENS_PEAK_TINT * (shiftBand * LENS_SHIFT_GLOW * strength * core);
    // The Breach's light, added in display space as in the lab (restrained, never opaque).
    [branch]
    if (any(brLight > 1e-4))
    {
        float3 display = pow(max(color, 0), 1 / 2.2) + brLight;
        color = pow(display, 2.2);
    }
    color += spaceLight;

    output.Color = (ColorLinearPremultiplied)float4(color * LENS_INVERSE_COLOR_BOOST, 1);
}

#include <Geometry/Passes/Pass_Pixel.hlsli>
