// Subspace Drive: the ship-enclosing warp field: distorted spacetime, not a shield. One family for all levels (Warp III
// foundation): sparse, feathered energy in two layers flowing along the axis, broad translucent waves sweeping bow -> stern,
// no outline (faded at grazing angles), no texture convergence at the poles. The levels differ by flow speed, turbulence
// (textures) and the warp lens behind; emission stays low. Light only, small coverage, no scene sampling (no ghost copies of
// the ship): the warp lens does the refraction.
// Vertex shader warpfieldvertex.hlsl: TangentView.xy = raw model uv (v bow -> stern).
// Material numbers (SafeZoneField template, tools/make-bubble-mod.py):
//   EmissivityStrength         emission of the soft energy
//   HighlightStrength / Power  faint grazing and contact glow (scaled by local energy)
//   RefractiveIndex            1.0 -> 1.1: share of the electric-blue second layer and of the rare white peaks
//   CollisionHighlightDistance x Scale, EdgeSmoothness: soft fade where the field meets geometry
//   TransitionCloseDistance    broad wave strength
//   TransitionFarDistance      broad wave period, seconds (sign: direction, + = bow -> stern)
//   AnimationSpeed / UVScale (+Far): the two energy layers
// Threat mode (WarpBubble.ShowThreat, a world-space sphere round a route obstruction; marked by the .5 fraction of Scale): the body
// is almost invisible, the glow sits where the surface meets geometry (depth-aware contact band, any object), the renormalisation
// against the lens is uncapped so it survives behind the warp lens, and the glow pulses (bright peaks, soft intervals).
// Entity colour: rgb = level colour x glow; alpha = the warp lens weight in the transparency blend (0: no lens). Transparency
// is weighted blended OIT (weight (1 + z/200)^-8, at least 0.01); the glow is renormalised against the lens so it reads the
// same in first person (lens 4 m away) and from outside (lens beyond the ship).
#include <Geometry/Template_Features.hlsli>

#include <Geometry/Materials/SafeZoneInputs.hlsli>

#include <Common/Packing.hlsli>
#include <Geometry/Template.hlsli>
#include <Geometry/Template_Pixel.hlsli>

static const float FIELD_INVERSE_COLOR_BOOST = 0.2;
static const float FIELD_POLE_FADE_LOW = 0.10;   // sin(pi v) below this: no field at all ...
static const float FIELD_POLE_FADE = 0.50;       // ... fully there from here (the poles pinch the energy texture into radial petals and blobs: no field near the vanishing point)
static const float FIELD_EDGE_FADE = 0.6;        // |N.V| below this fades out (no shell outline)
static const float FIELD_WAVE_WIDTH = 0.11;      // broad wave half-width in v
static const float FIELD_PEAKS = 1.0;            // white transient peaks (x RefractiveIndex share)
static const float FIELD_WAVE_EMISSION = 0.1;    // broad waves are refractive (the lens); only this trace of light, inside the wisps
static const float FIELD_RIM = 0.35;             // grazing glow share (x HighlightStrength, scaled by local energy)
static const float FIELD_CONTACT = 0.5;          // contact glow share
static const float FIELD_NEAR_FADE_LOW = 3;      // the field fades out over this camera distance range (metres): no sliver or
static const float FIELD_NEAR_FADE_HIGH = 30;    // ribbon when the camera is next to, or crosses, the field surface
static const float FIELD_RENORM_MAX = 5;         // cap on the first-person brightness match (the lens sits 4 m away)
static const float THREAT_BODY = 0.06;           // threat mode: share of the field body light (the contact glow carries it)
static const float THREAT_CONTACT = 3.0;         // contact glow (HDR level at the surface: the first version, 0.15, was invisible)
static const float THREAT_BASE_BAND = 0.25;      // baseline band: share of Scale = the sphere radius
static const float THREAT_RIM = 0.15;            // grazing glow share
static const float THREAT_BAND = 0.07;           // contact band: share of Scale (the sphere is Scale/4 across, so 0.28 of its radius)
static const float THREAT_RENORM_MAX = 100;      // the weight floor of the transparency blend is 0.01

float FieldOITWeight(float z)
{
    return clamp(pow(abs(1 / (1 + z / 200)), 8), 0.01, 1);
}

// Opacity texture averaged along v (the flow direction): directional softness.
float FieldLayer(const in SafeZoneFieldMaterial materialInstance, float2 texCoord, float blur)
{
    float sum = 0;
    [unroll]
    for (int k = 0; k < 4; k++)
        sum += materialInstance.GetOpacity(texCoord + float2(0, (k - 1.5) * blur));
    return sum * 0.25;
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
    float3 viewDir = normalize(screenRay);
    float vn = dot(input.Custom.NormalView, -viewDir);
    float time = Engine_.AnimationFrameTime;
    float rawV = saturate(input.Custom.TangentView.y);

    float zPosition = input.PositionScreenSpace.w;
    float sphereRadius = entityInstanceCustomData.Scale;
    float insideDistFactor = vn > 0 ? 0 : (zPosition - sphereRadius * 2) / sphereRadius;
    float overallOpacity = smoothstep(0, 1, saturate(1 - insideDistFactor));

    float depth = 1e9;
#ifdef USES_DEPTH_BUFFER
    depth = ComputeZDepth(DepthBuffer[input.PositionScreenSpace.xy].r);
#endif
    float scaleFraction = frac(sphereRadius);            // the ship field always has none; .5 = threat scan ring, .75 = threat baseline
    bool threat = scaleFraction > 0.25;
    bool baseline = scaleFraction > 0.6;
    float softDistance = max(1e-3, (baseline ? THREAT_BASE_BAND : threat ? THREAT_BAND : materialInstance.CollisionHighlightDistance) * sphereRadius);
    float depthFactor = saturate(abs(depth - zPosition) * length(screenRay) / softDistance);
    // Threat mode keeps the glow at the surface itself (no soft fade-in there): the band is the whole falloff.
    overallOpacity *= threat ? 1 : smoothstep(0, max(1e-3, materialInstance.EdgeSmoothness), depthFactor);

    // No outline, no pole convergence.
    float shape = smoothstep(FIELD_NEAR_FADE_LOW, FIELD_NEAR_FADE_HIGH, zPosition) * (threat ? 1 : smoothstep(0, FIELD_EDGE_FADE, abs(vn)) * smoothstep(FIELD_POLE_FADE_LOW, FIELD_POLE_FADE, sin(3.14159265 * rawV)));

    float blurClose = 0.006 + abs(materialInstance.AnimationSpeed.y) * 0.035;
    float blurFar = 0.006 + abs(materialInstance.AnimationSpeedFar.y) * 0.035;
    float a = FieldLayer(materialInstance, input.Custom.TexCoordClose, blurClose);
    float b = FieldLayer(materialInstance, input.Custom.TexCoordFar, blurFar);
    float energy = saturate(0.65 * a + 0.5 * b);

    ColorLinear entityColor = entityInstanceCustomData.Color();
    float3 baseColor = entityColor.Values.rgb;
    float brightness = dot(baseColor, float3(0.3, 0.5, 0.2));
    float secondary = saturate((materialInstance.RefractiveIndex - 1) * 10);
    float3 electricBlue = float3(0.16, 0.42, 1.0) * brightness * 1.6;
    float3 color = lerp(baseColor, electricBlue, secondary * saturate(b * 1.6));

    // Broad translucent wave sweeping along the axis every period, broken up by the second layer.
    float period = max(0.5, abs(materialInstance.TransitionFarDistance));
    float along = materialInstance.TransitionFarDistance < 0 ? 1 - rawV : rawV;
    float front = frac(time / period) * 1.4 - 0.2;
    float bandX = (along - front) / FIELD_WAVE_WIDTH;
    float band = exp(-bandX * bandX);
    float wave = band * materialInstance.TransitionCloseDistance * FIELD_WAVE_EMISSION * b * b;

    float contact = pow(1 - depthFactor, threat ? 2.0 : materialInstance.HighlightFalloffPower);
    float grazing = pow(1 - saturate(abs(vn)), materialInstance.HighlightFalloffPower);
    float highlightEnergy = threat ? 0.6 + 0.4 * energy : energy;     // threat: a wispy scan pattern on a steady glow
    float highlight = (FIELD_RIM * (threat ? THREAT_RIM / FIELD_RIM : 1) * grazing + (threat ? THREAT_CONTACT / FIELD_CONTACT : 1) * FIELD_CONTACT * contact)
        * materialInstance.HighlightStrength * highlightEnergy;

    // Feathered emission: energy^1.8 keeps the low haze faint and the waves soft-edged.
    float3 glow = color * (pow(energy, 1.8) * materialInstance.EmissivityStrength * (threat ? THREAT_BODY : 1) + highlight + (threat ? 0 : wave));

    // Rare, small white peaks on the strongest energy (secondary-coloured levels only).
    float flicker = pow(saturate(sin(time * 5 + b * 17 + a * 5)), 24);
    glow += brightness * FIELD_PEAKS * secondary * smoothstep(0.8, 0.97, a) * flicker;
    glow *= shape;

    float lensWeight = entityColor.Values.a;
    float renormalise = lensWeight > 0.003 ? min(threat ? THREAT_RENORM_MAX : FIELD_RENORM_MAX, lensWeight / FieldOITWeight(zPosition)) : 1;

    float coverage = saturate(dot(glow, float3(0.3, 0.5, 0.2)) * 0.05) * overallOpacity;
    clip(coverage - 0.001);
    output.Color = (ColorLinearPremultiplied)float4(glow * overallOpacity * renormalise * FIELD_INVERSE_COLOR_BOOST, coverage);
}

#include <Geometry/Passes/Pass_Pixel.hlsli>
