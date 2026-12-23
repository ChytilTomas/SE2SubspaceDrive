// Subspace Drive: the warp field, rendered as a volume (cinematic redesign; prototype: tools/vfx-lab/index.html).
// The ellipsoid model is only a proxy that puts pixels where the field can be: each pixel ray-marches the ellipsoid itself
// (analytic intersection in view space, warpfieldvertex.hlsl hands over its centre, axis and aspect) and accumulates emission
// front to back with a little absorption. No surface is ever drawn: density fades to nothing well inside the ellipsoid and
// round the ship's axis, so there is no outline, no shell, no wedge.
//   - cruise: subspace currents (concepts B + C): aurora-like translucent curtains wound round the travel axis, in three
//     layers at different radii and speeds (parallax gives depth), each with fine luminous filaments where two noise sheets
//     cross, dark gaps between them, slow natural colour variation. Domain-warped (organic), streaming bow -> stern, bunched
//     towards the bow and stretched into a wake towards the stern (compression). Speed, turbulence, twist, compression and
//     density rise with the level; the palette follows the level colour (cyan/teal, deep blue/cyan, violet/indigo/lavender),
//     amber/orange/crimson in an emergency.
//   - charge: cyan-white filaments on three thin shells that close in on the hull as the energy builds (patchy clusters, never
//     a complete shell); the shells are intersected analytically, so the filaments stay crisp at any distance, and never
//     thinner than ~1.5 pixels (footprint antialiasing): visible from a normal third-person distance. Brighter where the hull
//     lies just behind (depth-aware hugging); hidden behind the hull.
//   - launch, "Phase Cascade" (prototype: tools/vfx-lab/index.html?launch=dc&v=D): no filaments. The charge gathers as light on
//     the hull's own surfaces (towards the bow, a soft precursor there on the final count); on the engage a thin activation front
//     (silver core, level-coloured glow, feathered) runs along the hull bow -> stern and dissolves at the stern; the currents
//     unfold behind it. The light sits on the visible surfaces themselves, rebuilt from the depth buffer (position, facing,
//     creases), so the front follows the ship's actual shape. It is added light (no albedo), never a ring in space.
// The field state has no hardware depth test (tools/make-bubble-mod.py): the depth test is done here. The currents march only
// where the old test passed; a fragment behind the hull (the far side, with the camera inside the field) only lights the hull.
// The scene depth ends every ray: energy is drawn in front of the hull and the cockpit, never over them from behind.
// The camera: samples near it fade, and a camera inside the field (close third person) sees only what lies ahead towards the
// ship (no streams sweeping past the lens, no full-screen fan or wash).
// Entity data (WarpBubble): Scale = 4 x the major semi-axis (metres) + a fraction:
//   0.01..0.24  charging, the energy 0..1     0.26..0.37  launch (below)     0.38..0.49  dissolve 0..1
//   The launch range holds eight sub-bands: the band is the hull's half length in field units (HULL_BAND_*), the position in it
//   (0.02..0.98) the launch time over LAUNCH_SECONDS (WarpBubble.LaunchSeconds, HullBandLow/Step).
//   > 0.495     threat modes (a world-space sphere round a route obstruction: the scan ring and the baseline)
// The level comes from the material (exact); colour: rgb = level colour x glow (sRGB-decoded; its hue only says how far a
// level change has got: the crossfade);
// alpha = the warp lens weight in the transparency blend (0: no lens). Transparency is weighted blended OIT (weight
// (1 + z/200)^-8, at least 0.01); the light is renormalised against the lens so it reads the same in first person and outside.
// Threat mode (unchanged): almost invisible body, a glow where the surface meets geometry (depth-aware contact band), pulsing.
#include <Geometry/Template_Features.hlsli>

#include <Geometry/Materials/SafeZoneInputs.hlsli>

#include <Common/Packing.hlsli>
#include <Geometry/Template.hlsli>
#include <Geometry/Template_Pixel.hlsli>

static const float FIELD_INVERSE_COLOR_BOOST = 0.2;
static const float FIELD_RENORM_MAX = 60;        // first person: the lens sits 4 m away, the field's far side can be 100 m+
static const float THREAT_BODY = 0.06;
static const float THREAT_CONTACT = 3.0;
static const float THREAT_BASE_BAND = 0.25;
static const float THREAT_RIM = 0.15;
static const float THREAT_BAND = 0.07;
static const float THREAT_RENORM_MAX = 100;

// The ship field (warpfieldcore.hlsli, shared with the VFX lab). FIELD_VOLUME must match WarpBubble.FieldVolume.
static const float FIELD_VOLUME = 2.6;
static const int FIELD_STEPS = 24;                // march segments outside; the sheets are pre-integrated, so no sparkle between them
static const int FIELD_STEPS_NEAR = 18;           // first person (the whole screen)
static const float CHARGE_EXPOSURE = 1.3;
// Phase Cascade (see above)
static const float LAUNCH_SECONDS = 1.6;          // WarpBubble.LaunchSeconds: the launch time is sent over this window
static const float HULL_BAND_LOW = 0.08, HULL_BAND_STEP = 0.04;   // WarpBubble.HullBandLow / HullBandStep
static const float CURRENTS_DELAY = 0.3;          // the currents unfold once the front has set off (Weibull scale 0.6 s after)
static const float PHASE_EXPOSURE = 4.0;
static const float PHASE_COCKPIT = 2.5;           // first person: the front's glint along the cockpit's edges and struts
static const float3 PHASE_SILVER = float3(0.93, 0.96, 1.0);

#include "warpfieldcore.hlsli"

float3 FieldToSRGB(float3 c)
{
    return lerp(c * 12.92, 1.055 * pow(max(c, 1e-6), 1.0 / 2.4) - 0.055, step(0.0031308, c));
}

float FieldOITWeight(float z)
{
    return clamp(pow(abs(1 / (1 + z / 200)), 8), 0.01, 1);
}

float FieldLayer(const in SafeZoneFieldMaterial materialInstance, float2 texCoord, float blur)
{
    float sum = 0;
    [unroll]
    for (int k = 0; k < 4; k++)
        sum += materialInstance.GetOpacity(texCoord + float2(0, (k - 1.5) * blur));
    return sum * 0.25;
}

// The phase front's station along the hull (hull half lengths, +1 the bow): it forms at the bow on the engage sound, eases along
// and is past the stern by about 0.75 s.
// Subspace Breach: the front is the boundary's crossing of the hull. It comes from 2.4 hull half lengths ahead (where the
// boundary waited during the charge) and sweeps past the stern within 1 s (warplenspixel.hlsl BREACH_AHEAD / BREACH_TRAVEL:
// keep in step); it reaches the bow about 0.33 s after the launch sound and the stern about 0.62 s.
float PhaseFrontZ(float t)
{
    return 2.4 - 5.4 * smoothstep(0.0, 1.0, t / 1.0);
}

// Light on a hull surface point hs (field units) at the launch time launchT (s; 9: none) and the charge energy (0..1).
// zpp: hull half lengths per pixel along the axis (keeps the thin core at least a pixel wide); facing: |surface normal . axis|;
// crease: edges and corners (they catch more of the light).
float3 PhaseCascade(float3 hs, float hullField, float launchT, float energy, float pulse, float3 accent, float levelGain,
    float facing, float crease, float zpp, float time)
{
    float z = hs.z / hullField;
    float onHull = smoothstep(0.45, 0.38, length(hs.xy)) * smoothstep(1.35, 1.2, abs(z));   // the ship, not the space round it
    float detail = 0.75 * (1 + 1.2 * crease);
    float3 light = 0;
    [branch]
    if (launchT < 1.1)
    {
        float x = z - PhaseFrontZ(launchT);
        float wc = max(0.04, 1.5 * zpp);
        float core = exp(-x * x / (wc * wc));      // full brightness when the ship is small (the core stays ~1.5 px wide)
        float wg = max(x > 0 ? 0.18 : 0.1, 2.5 * zpp);
        float glow = exp(-x * x / (wg * wg)) + (x > 0 ? 0.25 * exp(-x / 0.35) : 0);     // a short afterglow towards the bow
        float amp = smoothstep(0, 0.1, launchT) * (1 - smoothstep(0.75, 1.05, launchT));   // still bright on the stern faces
        float fine = 0.8 + 0.4 * FieldNoise(float3(z * 14, (hs.x + hs.y) * 30, time * 1.3));
        // Faces square to the axis (the bow and stern faces, all a view along the axis shows) catch the front all at once: a
        // short pulse of light as it reaches them.
        float faces = 1 + 0.8 * smoothstep(0.75, 0.95, facing);
        light += (PHASE_SILVER * core * 3.0 * faces + accent * glow * 0.6) * (detail * fine * levelGain * amp);
    }
    [branch]
    if (energy > 0.003)
    {
        // The charge: faint light on the structure (count 3), gathering towards the bow (2), focused, a precursor at the bow (1).
        // Progress from the energy (WarpBubble.ChargeBuild inverted): no steps on the counts.
        float p = energy < 0.171 ? energy / 0.171 * 0.1 : pow(max((energy - 0.15) / 0.85, 0), 1 / 1.6);
        if (launchT < 9)
            p = 1;
        float gather = smoothstep(0.3, 0.9, p);
        float bias = lerp(1, smoothstep(-0.6, 1, z), gather);
        float xp = (z - 0.95) / lerp(0.35, 0.12, gather);
        float pre = exp(-xp * xp) * smoothstep(0.62, 1, p);
        float shimmer = 0.85 + 0.3 * FieldNoise(float3(z * 6 + time * (0.4 + 1.2 * p), (hs.x - hs.y) * 20, time * 0.5));
        light += (accent * 0.35 * bias * shimmer + lerp(accent, PHASE_SILVER, 0.5) * pre * 0.45) * (energy * (0.8 + 0.4 * pulse) * detail * 0.5);
    }
    return light * onHull;
}

void __MaterialPixel(
    const in StageTransfer input,
    const in SafeZoneFieldMaterial materialInstance,
    const in ColorScaleCustomData entityInstanceCustomData,
    const in EmptyCustomData instanceCustomData,
    const in EmptyCustomData globalCustomData,
    inout MaterialOutputInterface output)
{
    float2 screenUV = ScreenToUV(input.PositionScreenSpace.xy);
    float3 screenRay = ComputeScreenRay(screenUV);
    float rayLength = length(screenRay);
    float3 viewDir = screenRay / rayLength;
    float time = Engine_.AnimationFrameTime;
    float zPosition = input.PositionScreenSpace.w;
    float scale = entityInstanceCustomData.Scale;
    float scaleFraction = frac(scale);
    bool threat = scaleFraction > 0.495;

    float depth = 1e9;
#ifdef USES_DEPTH_BUFFER
    depth = ComputeZDepth(DepthBuffer[input.PositionScreenSpace.xy].r);
#endif
    // The visible surface (view space) and its derivatives, here, outside any branch: facing and creases for the phase front.
    float3 surfP = viewDir * min(depth, 1e5) * rayLength;
    float3 dPx = ddx(surfP), dPy = ddy(surfP);
    float3 surfN = normalize(cross(dPy, dPx) + 1e-9);
    float crease = saturate(length(fwidth(surfN)) * 2.0);
    ColorLinear entityColor = entityInstanceCustomData.Color();
    float3 baseColor = entityColor.Values.rgb;
    float lensWeight = entityColor.Values.a;

    [branch]
    if (threat)
    {
        // Threat mode (route obstruction highlight): unchanged from the accepted version.
        clip(depth * 1.002 + 0.05 - zPosition);     // the hardware depth test this state no longer has
        bool baseline = scaleFraction > 0.6;
        float2 rawUV = input.Custom.TangentView.xy;
        float2 close = rawUV * materialInstance.UVScale + frac(Engine_.AnimationFrameTime * materialInstance.AnimationSpeed);
        float2 far = rawUV * materialInstance.UVScaleFar + frac(Engine_.AnimationFrameTime * materialInstance.AnimationSpeedFar);
        float softDistance = max(1e-3, (baseline ? THREAT_BASE_BAND : THREAT_BAND) * scale);
        float depthFactor = saturate(abs(depth - zPosition) * rayLength / softDistance);
        float a = FieldLayer(materialInstance, close, 0.006 + abs(materialInstance.AnimationSpeed.y) * 0.035);
        float b = FieldLayer(materialInstance, far, 0.006 + abs(materialInstance.AnimationSpeedFar.y) * 0.035);
        float energy = saturate(0.65 * a + 0.5 * b);
        // Grazing from the sphere's own geometry: the fragment's view-space position against the sphere centre.
        float3 centre = input.Custom.NormalView;
        float3 position = viewDir * zPosition * rayLength;
        float vn = dot(normalize(position - centre), -viewDir);
        float contact = pow(1 - depthFactor, 2.0);
        float grazing = pow(1 - saturate(abs(vn)), materialInstance.HighlightFalloffPower);
        float highlight = (THREAT_RIM * grazing + THREAT_CONTACT * contact) * materialInstance.HighlightStrength * (0.6 + 0.4 * energy);
        float3 glowT = baseColor * (pow(energy, 1.8) * materialInstance.EmissivityStrength * THREAT_BODY + highlight);
        float insideDistFactor = vn > 0 ? 0 : (zPosition - scale * 2) / scale;
        glowT *= smoothstep(0, 1, saturate(1 - insideDistFactor)) * smoothstep(3, 30, zPosition);
        float renormT = lensWeight > 0.003 ? min(THREAT_RENORM_MAX, lensWeight / FieldOITWeight(zPosition)) : 1;
        float coverageT = saturate(dot(glowT, float3(0.3, 0.5, 0.2)) * 0.05);
        clip(coverageT - 0.001);
        output.Color = (ColorLinearPremultiplied)float4(glowT * renormT * FIELD_INVERSE_COLOR_BOOST, coverageT);
        return;
    }

    // ---- The ship field: one march per pixel, from the fragment that enters the ellipsoid (the far one when the camera is inside).
    float3 centre = input.Custom.NormalView;
    float3 axis = normalize(float3(input.Custom.TexCoordClose, input.Custom.TangentView.z));
    // The model's aspect (major / minor semi-axis) from the vertex shader, snapped to the generated set.
    float ratio = input.Custom.TexCoordFar.x / max(input.Custom.TexCoordFar.y, 1e-6);
    float aspect = ratio < 1.3 ? 1 : ratio < 2.05 ? 1.6 : ratio < 3.25 ? 2.5 : 4;
    float a = 0.25 * (scale - scaleFraction), b = a / aspect;
    float3 side = normalize(cross(abs(axis.y) < 0.99 ? float3(0, 1, 0) : float3(1, 0, 0), axis));
    float3 up = cross(axis, side);
    float3 oc = -centre;
    float3 o = float3(dot(oc, side) / b, dot(oc, up) / b, dot(oc, axis) / a);
    float3 d = float3(dot(viewDir, side) / b, dot(viewDir, up) / b, dot(viewDir, axis) / a);
    float A = dot(d, d), B = dot(o, d), disc = B * B - A * (dot(o, o) - 1);
    clip(disc);
    float sq = sqrt(disc);
    float t0 = (-B - sq) / A, t1 = (-B + sq) / A;
    float tFragment = zPosition * rayLength;
    bool inside = t0 < 0;
    // Outside: only the entry fragment marches (the exit fragment of the same ray would double the light).
    clip(inside || abs(tFragment - t0) <= abs(tFragment - t1) ? 1 : -1);
    float tScene = depth * rayLength;
    bool occluded = tFragment > tScene * 1.002 + 0.05;     // the old hardware depth test: behind the visible surface
    float t1Field = t1;
    t0 = max(t0, 0.3);
    t1 = min(t1, tScene);
    clip(t1 - t0);

    // Decoding. The engine hands the colour over linearised: back to the sRGB values WarpBubble wrote.
    float3 srgb = FieldToSRGB(baseColor);
    float bright = max(max(srgb.r, srgb.g), srgb.b);
    // The level: the material says which (exact, steady); the hue only says how far a level change has got (crossfade).
    float speedY = abs(materialInstance.AnimationSpeed.y);
    int baseLevel = speedY < 0.2 ? -1 : speedY < 0.7 ? 0 : speedY < 1.07 ? 1 : speedY < 1.5 ? 3 : 2;
    float green = srgb.g / max(bright, 1e-4);
    float hueLevel = green >= 0.55 ? (0.84 - green) / 0.29 : 1 + (0.55 - green) / 0.35;
    hueLevel = clamp(hueLevel, 0, 2);
    int levelA = baseLevel;
    int levelB = baseLevel;
    float levelMix = 0;
    if (baseLevel >= 0 && baseLevel <= 2 && bright > 0.15 && abs(hueLevel - baseLevel) > 0.12)
    {
        levelA = (int)min(floor(hueLevel), 1);
        levelB = levelA + 1;
        levelMix = saturate(hueLevel - levelA);
        levelMix = smoothstep(0.12, 0.88, levelMix);
    }

    FieldInput F;
    F.time = time;
    F.near = smoothstep(FIELD_HULL * 1.3, FIELD_HULL * 0.9, length(o));
    F.intensity = saturate(bright / 0.5);
    F.energy = scaleFraction > 0.005 && scaleFraction < 0.25 ? saturate((scaleFraction - 0.01) / 0.23) : 0;
    // The launch: the time (s) and the hull's half length (field units); the currents unfold CURRENTS_DELAY after the front.
    float launchT = 9, hullField = FIELD_HULL;
    [branch]
    if (scaleFraction > 0.255 && scaleFraction < 0.375)
    {
        float u = saturate((scaleFraction - 0.26) / 0.11) * 8;
        float band = min(floor(u), 7);
        launchT = saturate((u - band - 0.02) / 0.96) * LAUNCH_SECONDS;
        hullField = HULL_BAND_LOW + band * HULL_BAND_STEP;
    }
    F.unfold = launchT < 9 ? (launchT <= CURRENTS_DELAY ? 0 : 1 - exp(-pow((launchT - CURRENTS_DELAY) / 0.6, 2.2))) : 1;
    bool phaseOn = tScene < t1Field && (launchT < 1.1 || F.energy > 0.003);   // the hull (inside the field) lit by the charge or front
    clip(occluded && !phaseOn ? -1 : 1);
    F.dissolve = scaleFraction > 0.375 && scaleFraction < 0.495 ? saturate((scaleFraction - 0.38) / 0.11) : 0;
    F.stretch = 0;
    F.viewCos = dot(normalize(viewDir), centre / max(length(centre), 1e-3));
    F.camDist = length(centre);
    // Inside, or just behind / beside the field (the close third-person camera): the streams and the wake run all round it.
    F.camInside = smoothstep(1.6, 0.85, length(o));
    F.hue = srgb / max(bright, 1e-4);
    F.slip = 1;     // the Slipstream launch concept (thin hull-hugging filaments, calm final count; lab: tools/vfx-lab ?launch=ab)
    // The charge look's glow carries the count swells (WarpBubble.ChargeLook).
    F.pulse = saturate((bright - 0.10 - 0.5 * F.energy) / (0.14 * (0.4 + 0.6 * F.energy) + 1e-3));
    float pixelAngle = 2.0 / (Camera_.ProjectionMatrix._22 * Screen_.Resolution.y);   // radians per pixel

    float3 col = 0;
    float T = 1;
    [branch]
    if (baseLevel >= 0 && !occluded)
    {
        int steps = F.near > 0.5 ? FIELD_STEPS_NEAR : FIELD_STEPS;
        float4 m = MarchCurrents(F, FieldLevel(levelA), o, d, t0, t1, pixelAngle, b, steps);
        [branch]
        if (levelMix > 0.001 && levelMix < 0.999)
            m = lerp(m, MarchCurrents(F, FieldLevel(levelB), o, d, t0, t1, pixelAngle, b, steps), levelMix);
        else if (levelMix >= 0.999)
            m = MarchCurrents(F, FieldLevel(levelB), o, d, t0, t1, pixelAngle, b, steps);
        col = m.rgb;
        T = m.a;
    }
    // Charge and Phase Cascade: light on the hull's own surfaces (the filament shells, ChargeShells, are no longer drawn).
    [branch]
    if (phaseOn)
    {
        float3 hs = o + d * tScene;
        float3 sat = max(F.hue - 0.5 * min(F.hue.r, min(F.hue.g, F.hue.b)), float3(0, 0, 0));
        sat /= max(max(sat.r, max(sat.g, sat.b)), 1e-3);
        float3 accent = lerp(sat, float3(1, 1, 1), 0.2);       // cyan, cobalt, violet: accents round a silver core
        float gainA = levelA == 0 ? 0.8 : levelA == 2 ? 1.25 : 1, gainB = levelB == 0 ? 0.8 : levelB == 2 ? 1.25 : 1;
        float levelGain = lerp(gainA, gainB, levelMix);
        float zpp = min((abs(dot(dPx, axis)) + abs(dot(dPy, axis))) / (a * hullField), 0.2);
        float facing = abs(dot(surfN, axis));
        float energy = launchT < 9 ? 1 - smoothstep(0, 0.25, launchT) : F.energy;
        float pulse = launchT < 9 ? 0 : F.pulse;
        // First person: the cockpit's own interior (just round the camera) is left alone; outside it, a gentler pass.
        float keep = (1 - F.near * (1 - smoothstep(4, 10, tScene))) * (1 - 0.5 * F.near) * smoothstep(1.5, 4, tScene);
        col += PhaseCascade(hs, hullField, launchT, energy, pulse, accent, levelGain, facing, crease, zpp, time) * (PHASE_EXPOSURE * keep);
        // First person: the front passes through the cockpit as a glint on its edges and struts only (flat panels and
        // screens untouched: no wash). Slowed to cross the cockpit (about 5 m) while the front crosses about 35 m round it.
        [branch]
        if (F.near > 0.01 && launchT < 1.1)
        {
            float ahead = (PhaseFrontZ(launchT) - o.z / hullField) * hullField * a;   // metres the front is ahead of the camera
            float zm = (hs.z - o.z) * a;                                              // metres the surface is ahead
            float xs = (zm - 0.15 * ahead) / 0.9;
            float ampS = smoothstep(0, 0.1, launchT) * (1 - smoothstep(0.6, 1.0, launchT)) * exp(-(ahead / 20) * (ahead / 20));
            float shimmer = 0.85 + 0.3 * FieldNoise(float3(zm * 1.5, (hs.x + hs.y) * 12, time));
            col += lerp(accent, PHASE_SILVER, 0.6) * (exp(-xs * xs) * crease * ampS * shimmer * levelGain * PHASE_COCKPIT * F.near
                * smoothstep(0.3, 1.2, tScene));
        }
    }

    float renormalise = lensWeight > 0.003 ? min(FIELD_RENORM_MAX, lensWeight / FieldOITWeight(zPosition)) : 1;
    float lit = dot(col, float3(0.3, 0.5, 0.2));
    float coverage = saturate(lit * 0.05 + (1 - T) * 0.15 * min(renormalise, 3));
    clip(lit + coverage - 0.0005);
    output.Color = (ColorLinearPremultiplied)float4(col * renormalise * FIELD_INVERSE_COLOR_BOOST, coverage);
}

#include <Geometry/Passes/Pass_Pixel.hlsli>
