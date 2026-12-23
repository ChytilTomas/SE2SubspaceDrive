// Subspace Drive: contained singularity of the 2.5 m generator, ray marched in a proxy sphere (R = .42 m; the inner ring never
// comes closer than .435 m). A volume, not a picture: a twisted accretion flow whose plane turns with radius, field arcs and haze
// round a dark well that bends the machine behind it. Ported 1:1 from the approved look (tools/blender/hybrid/singularity.glsl).
// Material: the native SafeZoneField template (tools/make-bubble-mod.py); EmissivityStrength = brightness of the core's own light.
// Entity data (Game/GeneratorSingularity.cs): Scale = the accumulated phase (speed changes never jump, so nothing reads the engine
// clock); PackedColor bytes = form (switch-on 0..1), fall (switch-off 0..1), act (activity), fill (charge), raw 0..255, not sRGB.
#include <Geometry/Template_Features.hlsli>

#include <Geometry/Materials/SafeZoneInputs.hlsli>

#include <Common/Packing.hlsli>
#include <Geometry/Template.hlsli>
#include <Geometry/Template_Pixel.hlsli>

static const float CORE_R = 0.42;                    // proxy sphere (m)
static const float CORE_MESH_R = 0.4242;             // the drawn sphere (make-bubble-mod.py CORE_SCALE)
static const int CORE_STEPS = 160;
static const float CORE_INVERSE_COLOR_BOOST = 0.2;   // the flat-shaded transparent pass multiplies by 5
static const float CORE_FAR_START = 90, CORE_FAR_END = 125;     // m: fades out before the plugin releases it
static const float CORE_PI = 3.14159265;
static const float3 DEEP = float3(.012, .036, .22), BLUE = float3(.030, .17, .95), CYAN = float3(.10, .56, 1.0);
static const float3 ICE = float3(.62, .87, 1.0), VIOL = float3(.15, .085, .72);

struct CoreFrame { float3 centre, x, y, z; };        // the core's own axes (z up in the block, front -y) in view space
struct CoreState { float ph, form, fall, act, fill; };

// Integer lattice hash (as in the travel shaders): no sin or frac of large numbers, identical on every GPU.
float CoreHash(int3 i)
{
    uint h = (uint)i.x * 374761393u + (uint)i.y * 668265263u + (uint)i.z * 2246822519u;
    h = (h ^ (h >> 15)) * 2246822519u;
    h = (h ^ (h >> 13)) * 3266489917u;
    h ^= h >> 16;
    return (float)(h & 65535u) / 65535.0;
}

float CoreNoise(float3 x)
{
    float3 fl = floor(x), f = x - fl;
    int3 i = (int3)fl;
    f = f * f * f * (f * (f * 6.0 - 15.0) + 10.0);
    return lerp(lerp(lerp(CoreHash(i), CoreHash(i + int3(1, 0, 0)), f.x), lerp(CoreHash(i + int3(0, 1, 0)), CoreHash(i + int3(1, 1, 0)), f.x), f.y),
                lerp(lerp(CoreHash(i + int3(0, 0, 1)), CoreHash(i + int3(1, 0, 1)), f.x), lerp(CoreHash(i + int3(0, 1, 1)), CoreHash(i + int3(1, 1, 1)), f.x), f.y), f.z);
}

float3 CoreToView(CoreFrame F, float3 p) { return F.centre + F.x * p.x + F.y * p.y + F.z * p.z; }

float2 CoreProject(CoreFrame F, float3 p)
{
    float3 q = CoreToView(F, p);
    return ComputeUV(q / max(-q.z, .01));
}

// Nearest scene depth (z, m) round uv at a pixel offset: conservative, so an edge counts as near.
float CoreDepthAt(float2 uv)
{
#ifdef USES_DEPTH_BUFFER
    float4 hw = DepthBuffer.Gather(LinearSampler, uv);
    return ComputeZDepth(max(max(hw.x, hw.y), max(hw.z, hw.w)));
#else
    return 1e4;
#endif
}

float CoreNearest(float2 q, float pixels)
{
    float2 e = pixels / Screen_.Resolution;
    return min(min(CoreDepthAt(q + e), CoreDepthAt(q - e)), min(CoreDepthAt(q + float2(e.x, -e.y)), CoreDepthAt(q + float2(-e.x, e.y))));
}

float3 CoreScene(float2 uv)
{
#ifdef USES_LBUFFER
    return LBuffer.SampleLevel(LinearSampler, uv, 0).rgb;
#else
    return 0;
#endif
}

// Scene colour where the bent ray lands. The bend counts only over the free distance behind the core (near rings barely shift, the
// room behind does), and a sample that would fall on something nearer is faded out by depth, so rings never appear twice or tear.
// shifted: 0 where the ray lands on its own pixel (that pixel is then left to the picture itself), 1 from one pixel on.
float3 CoreBehind(CoreFrame F, float3 p, float3 d, float3 v0, float2 uv, out float shifted)
{
    float ze = -CoreToView(F, p).z;
    float z0 = min(CoreNearest(uv, 3.0), CoreNearest(uv, 9.0)), room = clamp(z0 - ze, 0.0, 1.2);
    float2 u0 = CoreProject(F, p + v0 * room), q = uv + CoreProject(F, p + d * room) - u0;
    q = lerp(uv, q, smoothstep(0.0, .05, min(min(q.x, q.y), min(1.0 - q.x, 1.0 - q.y))));
    float z1 = min(CoreNearest(q, 3.0), CoreNearest(q, 9.0));
    q = lerp(uv, q, smoothstep(.45, .85, min(z1 - ze, 1.2) / max(room, .05)));
    shifted = smoothstep(.15, 1.0, length((q - uv) * Screen_.Resolution));
    return CoreScene(q);
}

// p: entry point, v: ray direction (core frame, m). Returns the core's own light; T: what is left of the scene behind; pEnd, vEnd: exit.
float3 CoreMarch(CoreState S, float3 p, float3 v, float jit, float px, out float T, out float3 pEnd, out float3 vEnd)
{
    float ph = S.ph, form = S.form, fall = S.fall, act = S.act, fill = S.fill;
    float gone = smoothstep(0.0, 1.0, fall), born = smoothstep(0.0, 1.0, form);
    float well = smoothstep(.45, 1.0, form) * (1.0 - smoothstep(.25, .85, fall));
    float3 cpv = cross(p, v);
    float rs = .055 * well * (1.0 + .06 * act + .02 * sin(ph * 1.13)), h2 = dot(cpv, cpv), s = 0.0;
    float3 C = 0, v0 = v;
    T = 1.0;
    // Inner and outer flow planes: about 65 degrees apart, each precessing at its own pace; K lies in both, so the azimuth is continuous through the twist.
    float3 n1 = normalize(float3(.55 + .16 * sin(ph * .27), -.50 + .18 * sin(ph * .21 + 2.0), .80));
    float3 n2 = normalize(float3(-.62 + .20 * sin(ph * .17 + .7), .42 + .16 * sin(ph * .19), .78));
    float3 K = normalize(cross(n1, n2));
    float rin = max(rs * 1.6, .012 + .05 * (1.0 - gone) * (1.0 - well)), rout = lerp(.41, .375 + .025 * act, born) * lerp(1.0, .16, gone);
    float dens = born * (1.0 - .35 * gone) * (.74 + .22 * fill + .64 * act);
    dens *= 1.0 + .07 * sin(ph * 1.13) + .05 * sin(ph * 1.87 + 1.0);
    dens *= 1.0 - smoothstep(.80, .99, fall);
    float aw = max(.0030, px * 1.2), hr = .15 * lerp(1.0, .25, gone);
    // Field arcs: dipole lines about a slowly tumbling axis; each swells and dies over several seconds, never a flash.
    float3 m = normalize(float3(.35 * sin(ph * .067), .45 * cos(ph * .053), 1.0)), mu = normalize(cross(m, float3(.2, 1, 0))), mv = cross(m, mu);
    const float4 k4 = float4(0, 1, 2, 3);
    float4 aL = .235 + .032 * k4 + .012 * sin(ph * .21 + k4 * 2.3);
    float4 aF = k4 * 1.71 + ph * (.045 + .012 * k4) * float4(1, -1, 1, -1);
    float4 aI = smoothstep(.28 - .30 * act, .95, .5 + .5 * sin(ph * (.31 + .043 * k4) + k4 * 1.9)) * (.55 + .6 * act + .35 * (1.0 - fill));
    aI *= smoothstep(.30, .75, form) * (1.0 - smoothstep(.35, .85, fall));
    // two crossfaded advections of one noise field: shear forever without winding up, contrast kept through the crossfade
    float fx = frac(ph * .11), fy = frac(ph * .11 + .5), wa = 1.0 - abs(2.0 * fx - 1.0), wb = 1.0 - wa, nrm = 1.0 / sqrt(wa * wa + wb * wb);

    [loop]
    for (int i = 0; i < CORE_STEPS; i++)
    {
        float r = length(p);
        if (s > 0.0 && r > CORE_R)
            break;
        if (r < rs * .82 || T < .012)
        {
            T = 0.0;
            break;
        }
        float tw = smoothstep(.07, .34, r);
        float3 n = normalize(lerp(n1, n2, tw)), B = cross(n, K);
        float ang = atan2(dot(p, B), dot(p, K));
        float h = dot(p, n) - r * (.10 * sin(ang * 2.0 - ph * .37 + r * 13.0) + .05 * sin(ang * 3.0 + ph * .29));
        float rr = sqrt(max(r * r - h * h, 1e-6));
        float H = (.003 + rr * lerp(.075, .125, smoothstep(.10, .28, rr))) * lerp(1.7, 1.0, born) * lerp(1.0, .6, gone);
        float env = 1.0 - r * r / (CORE_R * CORE_R);
        env = env * smoothstep(0.0, .45, env);
        float ds = clamp(.20 * abs(h) + .0034 + .011 * rr, .0036, .026);
        // uneven steps: no contour lines in thin plasma; fixed per pixel, so nothing crawls
        ds = min(ds, .0022 + .046 * r + .16 * max(r - .16, 0.0)) * (i == 0 ? jit : .86 + .28 * frac(jit * 1.6667 + (float)i * .618034));
        float4 dd = 1, run = 0;
        [unroll]
        for (int k = 0; k < 4; k++)
        {
            [branch]
            if (aI[k] > .004)      // squared distance to dipole line L = r / sin^2, azimuth F; the step shortens before it
            {
                float z = dot(p, m), st2 = max(1.0 - z * z / (r * r), 1e-3), dl = r - aL[k] * st2 * (1.0 + .05 * sin(z * 34.0 + ph * .9 + k4[k]));
                float f = atan2(dot(p, mv), dot(p, mu)) - aF[k] - .16 * sin(z * 15.0 - ph * .6 + k4[k] * 2.0);
                f -= 2.0 * CORE_PI * floor(f / (2.0 * CORE_PI) + .5);
                f *= r * sqrt(st2);
                dd[k] = dl * dl / (1.0 + 3.0 * z * z / (r * r)) + f * f;
                float wave = .5 + .5 * sin(z * 2.64 / aL[k] - ph * 1.25 + k4[k] * 2.1);
                run[k] = .35 + .65 * wave * wave * wave;
                ds = min(ds, .42 * sqrt(dd[k]) + aw * .55);
            }
        }
        float win = smoothstep(.36, .12, r), r2 = r * r;
        v += -.34 * rs * h2 * p / (r2 * r2 * r) * win * ds;
        float3 vd = normalize(v);
        // plasma thins where it passes in front of the well: the centre stays dark from every side
        float clear = 1.0 - .80 * well * smoothstep(rs * 2.0, rs * .9 - 1e-5, length(cross(p, v0))) * smoothstep(.02, -.05, dot(p, v0));
        float q = h / H;
        float prof = clear * smoothstep(rin, rin * 1.7, rr) * smoothstep(rout, rout * .55, rr) * exp(-q * q) * env;
        [branch]
        if (prof > .006)
        {
            float om = .115 / (rr * sqrt(rr) * 5.0 + .055), lr = log(rr + .075);
            // the whole flow circulates; the inner parts run ahead of it
            float turn = ang - ph * .62, A1 = turn - om * (fx - .5) * 11.0, A2 = turn - om * (fy - .5) * 11.0 + 2.1;
            float3 up1 = float3(0, 0, lr * 7.0 + h * 13.0 - ph * .10);
            float3 q1 = float3(cos(A1), sin(A1), 0) * 1.9 + up1, q2 = float3(cos(A2), sin(A2), 0) * 1.9 + up1 + 17.0;
            float a = (CoreNoise(q1) * wa + CoreNoise(q2) * wb - .5) * nrm;
            const float3 fb = float3(1.8, 1.8, 2.5), fc = float3(3.0, 3.0, 6.4);
            float b = (CoreNoise(q1 * fb + a * 1.4 + 5.0) * wa + CoreNoise(q2 * fb + a * 1.4 + 5.0) * wb - .5) * nrm;
            float c = (CoreNoise(q1 * fc + b * 1.8) * wa + CoreNoise(q2 * fc + b * 1.8) * wb - .5) * nrm;
            float arm = .5 + .5 * sin(turn * 2.0 + lr * 4.2 + a * 3.0 + .9 * sin(turn));
            float body = smoothstep(-.20, .34, a * .9 + b * .55 + (arm - .5) * .42);
            float strand = (b * .8 + c * .55) / (.10 + 9.0 * px);
            float fine = exp(-strand * strand) * smoothstep(-.25, .25, a + (arm - .5) * .4);
            float hot = 1.0 - smoothstep(rin, rin + hr, rr), d = prof * dens * (.02 + .75 * body * body + 1.55 * fine * (.30 + .70 * body));
            float3 tang = cross(n, p) / max(rr, .01);
            float beam = 1.0 + .55 * dot(tang, -vd);
            beam *= beam;
            float3 col = lerp(lerp(DEEP, BLUE, body), CYAN, saturate(fine * .62 + hot * .55));
            col = lerp(col, ICE, clamp(hot * hot * (.25 + .55 * fine) * (1.0 - .7 * gone) + .16 * fine * act, 0.0, .72));
            col = lerp(col, VIOL, .38 * smoothstep(.45, 1.0, rr / rout) * (1.0 - fine));
            C += T * col * d * beam * ds * (27.0 + 27.0 * hot * hot);
            T *= exp(-d * ds * 15.0);
        }
        {   // arcs: wider than a pixel only by getting dimmer
            float4 g = aI * run * (.0030 / aw * exp(-dd / (aw * aw)) * 62.0 + 3.0 * exp(-dd / 2.6e-4));
            float ga = g.x + g.y + g.z + g.w, hi = dot(g, run) / max(ga, 1e-4);
            C += T * lerp(BLUE, CYAN, .35 + .6 * hi) * ga * env * ds * smoothstep(rs * 1.2, rs * 2.6 + 1e-5, r);
        }
        // haze: thin, uneven, gone before the proxy ends, so there is no shell to see; during start-up it is the first sign of the anomaly
        float hz = CoreNoise(p * 9.0 + float3(ph * .13, -ph * .11, ph * .17)) * .65 + CoreNoise(p * 21.0 - ph * .15) * .35;
        hz = smoothstep(.34, .78, hz);
        C += T * lerp(DEEP, BLUE, .30 + .5 * hz) * hz * env * ds * exp(-r / lerp(.20, .14, born)) * lerp(1.0, smoothstep(.02, .16, r), well)
            * (1.25 + .9 * act + 3.2 * born * (1.0 - born) * 4.0) * smoothstep(0.0, .18, form) * (1.0 - smoothstep(.7, 1.0, fall));
        // the well swallows light over a soft depth: no ball outline
        T *= exp(-(smoothstep(rs * 1.62 + 1e-5, rs * .95, r) * 80.0 + 3.4 * env * env * exp(-r / .15)) * well * ds);
        p += vd * ds;
        s += ds;
    }
    pEnd = p;
    vEnd = normalize(v);
    return C;
}

void __MaterialPixel(
    const in StageTransfer input,
    const in SafeZoneFieldMaterial materialInstance,
    const in ColorScaleCustomData entityInstanceCustomData,
    const in EmptyCustomData instanceCustomData,
    const in EmptyCustomData globalCustomData,
    inout MaterialOutputInterface output)
{
    uint packed = entityInstanceCustomData.PackedColor;
    CoreState S;
    S.ph = entityInstanceCustomData.Scale;
    S.form = (packed & 255u) / 255.0;
    S.fall = ((packed >> 8) & 255u) / 255.0;
    S.act = ((packed >> 16) & 255u) / 255.0;
    S.fill = (packed >> 24) / 255.0;
    clip(S.form < .001 || S.fall > .999 ? -1 : 1);

    // The core frame: the model is authored z up, front -y and exported as (x, -y, -z).
    CoreFrame F;
    F.centre = input.Custom.NormalView;
    F.x = normalize(float3(input.Custom.TexCoordClose, input.Custom.TangentView.z));
    float3 modelZ = normalize(float3(input.Custom.TexCoordFar, input.Custom.TangentView.w));
    F.z = -modelZ;
    F.y = -cross(modelZ, F.x);

    float2 uv = ScreenToUV(input.PositionScreenSpace.xy);
    float3 ray = ComputeScreenRay(uv);
    float rayLength = length(ray);
    float3 dir = ray / rayLength;
    float b = -dot(F.centre, dir), cc = dot(F.centre, F.centre);
    float D = b * b - cc + CORE_R * CORE_R;
    clip(D - 1e-6);
    // Both sides of the sphere are drawn: only the entry fragment marches.
    float mesh = sqrt(max(b * b - cc + CORE_MESH_R * CORE_MESH_R, 0)), t = input.PositionScreenSpace.w * rayLength;
    clip(abs(t + b + mesh) <= abs(t + b - mesh) ? 1 : -1);
    D = sqrt(D);
    float t0 = max(-b - D, .02);

    float3 pv = dir * t0 - F.centre;
    float3 p = float3(dot(pv, F.x), dot(pv, F.y), dot(pv, F.z)), v = float3(dot(dir, F.x), dot(dir, F.y), dot(dir, F.z));
    float jit = .4 + .6 * frac(52.9829189 * frac(dot(input.PositionScreenSpace.xy, float2(.06711056, .00583715))));
    float px = 2.0 * -b / (Camera_.ProjectionMatrix._22 * Screen_.Resolution.y);      // metres per pixel at the core
    float T;
    float3 pe, ve;
    float3 C = max(CoreMarch(S, p, v, jit, px, T, pe, ve), 0);

    float shifted = 0;
    float3 scene = 0;
    [branch]
    if (T > .003)
        scene = CoreBehind(F, pe, ve, v, uv, shifted);
    float edge = smoothstep(0.0, .14, D) * (1 - smoothstep(CORE_FAR_START, CORE_FAR_END, sqrt(cc)));
    // Where the ray is not bent by a pixel the picture itself shows through (no copy of the scene, so no visible boundary).
    float3 light = C * (edge * materialInstance.EmissivityStrength);
    float copy = T * edge * shifted;
    float coverage = saturate(max(edge * (1 - T) + copy, dot(light, float3(.3, .5, .2)) * .05));
    clip(coverage - .0005);
    output.Color = (ColorLinearPremultiplied)float4((light + scene * copy) * CORE_INVERSE_COLOR_BOOST, coverage);
}

#include <Geometry/Passes/Pass_Pixel.hlsli>
