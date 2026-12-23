// Subspace Drive: contained singularity of the redesigned 5 m generator (Advanced Containment), ray marched in a proxy sphere (R = 1.16 m; the
// inner ring never comes closer than 1.229 m). The approved 2.5 m core (corepixel.hlsl) in the same units, enlarged by CORE_K, with more structure instead of more
// brightness: an outer counter-turning violet sheet, eight field arcs, a larger well and the two flat plasma tails of the seam coil's field.
// Ported 1:1 from tools/blender/gen5m/singularity5_game.glsl. Material, entity data and vertex shader (corevertex.hlsl): as corepixel.hlsl.
#include <Geometry/Template_Features.hlsli>

#include <Geometry/Materials/SafeZoneInputs.hlsli>

#include <Common/Packing.hlsli>
#include <Geometry/Template.hlsli>
#include <Geometry/Template_Pixel.hlsli>

static const float CORE_R = 0.42;                    // proxy sphere in core units
static const float CORE_K = 1.16 / 0.42;             // metres per core unit
static const float CORE_MESH_R = 0.4242;             // the drawn sphere (make-bubble-mod.py CORE5_SCALE)
static const int CORE_STEPS = 165;
static const float CORE_INVERSE_COLOR_BOOST = 0.2;   // the flat-shaded transparent pass multiplies by 5
static const float CORE_FAR_START = 155, CORE_FAR_END = 215;    // m: fades out before the plugin releases it
static const float CORE_PI = 3.14159265;
static const float3 DEEP = float3(.012, .036, .22), BLUE = float3(.030, .17, .95), CYAN = float3(.10, .56, 1.0);
static const float3 ICE = float3(.62, .87, 1.0), VIOL = float3(.15, .085, .72);

struct CoreFrame { float3 centre, x, y, z; };        // the core's own axes (z up in the block, front -y) in view space
static float ph, form, fall, act, fill;               // the entity data: phase, switch-on, switch-off, activity, charge

// Integer lattice noise (as in the travel shaders), identical on every GPU; the eight corners share the lattice products.
float4 CoreHash4(uint4 h)
{
    h = (h ^ (h >> 15)) * 2246822519u;
    h = (h ^ (h >> 13)) * 3266489917u;
    h ^= h >> 16;
    return (float4)(h & 65535u) / 65535.0;
}

float CoreNoise(float3 x)
{
    float3 fl = floor(x), f = x - fl;
    int3 i = (int3)fl;
    f = f * f * f * (f * (f * 6.0 - 15.0) + 10.0);
    uint4 h = (uint)i.x * 374761393u + (uint)i.y * 668265263u + (uint)i.z * 2246822519u + uint4(0u, 374761393u, 668265263u, 1043026656u);
    float4 q = lerp(CoreHash4(h), CoreHash4(h + 2246822519u), f.z);
    float2 e = lerp(q.xy, q.zw, f.y);
    return lerp(e.x, e.y, f.x);
}

float3 CoreToView(CoreFrame F, float3 p) { return F.centre + (F.x * p.x + F.y * p.y + F.z * p.z) * CORE_K; }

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
    float z0 = min(CoreNearest(uv, 3.0), CoreNearest(uv, 9.0)), room = clamp((z0 - ze) / CORE_K, 0.0, 1.2);
    float2 u0 = CoreProject(F, p + v0 * room), q = uv + CoreProject(F, p + d * room) - u0;
    q = lerp(uv, q, smoothstep(0.0, .05, min(min(q.x, q.y), min(1.0 - q.x, 1.0 - q.y))));
    float z1 = min(CoreNearest(q, 3.0), CoreNearest(q, 9.0));
    q = lerp(uv, q, smoothstep(.45, .85, min((z1 - ze) / CORE_K, 1.2) / max(room, .05)));
    shifted = smoothstep(.15, 1.0, length((q - uv) * Screen_.Resolution));
    return CoreScene(q);
}

// ---- the core
// One noise field on a plasma sheet. two: sheared by the flow (two crossfaded advections); otherwise it only turns with it. Returns the three octaves.
float3 CoreGrain(float turn, float3 up1, float om, float gr, bool two) {
    if (!two) {
        float3 q = float3(cos(turn), sin(turn), 0) * gr + up1;
        float a = CoreNoise(q) - .5, b = CoreNoise(q * float3(1.8, 1.8, 2.5) + a * 1.4 + 5.0) - .5, c = CoreNoise(q * float3(3.0, 3.0, 6.4) + b * 1.8) - .5;
        return float3(a, b, c);
    }
    float fx = frac(ph * .11), fy = frac(fx + .5), wa = 1.0 - abs(2.0 * fx - 1.0), wb = 1.0 - wa, nrm = 1.0 / sqrt(wa * wa + wb * wb), A1 = turn - om * (fx - .5) * 11.0, A2 = turn - om * (fy - .5) * 11.0 + 2.1;
    float3 q1 = float3(cos(A1), sin(A1), 0) * gr + up1, q2 = float3(cos(A2), sin(A2), 0) * gr + up1 + 17.0;
    float a = (CoreNoise(q1) * wa + CoreNoise(q2) * wb - .5) * nrm, b = (CoreNoise(q1 * float3(1.8, 1.8, 2.5) + a * 1.4 + 5.0) * wa + CoreNoise(q2 * float3(1.8, 1.8, 2.5) + a * 1.4 + 5.0) * wb - .5) * nrm;
    return float3(a, b, (CoreNoise(q1 * float3(3.0, 3.0, 6.4) + b * 1.8) * wa + CoreNoise(q2 * float3(3.0, 3.0, 6.4) + b * 1.8) * wb - .5) * nrm);
}
struct PlasmaSheet {
    float ang, h, rr, H;
};
PlasmaSheet CoreSheet(float3 p, float r, float3 n, float3 K, float thick, float dir) {
    PlasmaSheet s;
    float3 B = cross(n, K);
    s.ang = atan2(dot(p, B), dot(p, K)) * dir;
    s.h = dot(p, n) - r * (.10 * sin(s.ang * 2.0 - ph * .37 + r * 13.0) + .05 * sin(s.ang * 3.0 + ph * .29));
    s.rr = sqrt(max(r * r - s.h * s.h, 1e-6));
    s.H = (.003 + s.rr * lerp(.075, .125, smoothstep(.10, .28, s.rr))) * thick;
    return s;
}
float4 CorePlasma(PlasmaSheet s, float3 n, float3 p, float3 vd, float amount, float rin, float rout, float hr, float px, float gone, float violet, bool inner) {
    float dir = inner ? 1.0 : -1.0, lr = log(s.rr + .075), turn = s.ang - ph * (inner ? .62 : .40), om = .115 / (s.rr * sqrt(s.rr) * 5.0 + .055);
    float3 g = CoreGrain(turn, float3(0, 0, lr * 7.0 + s.h * 13.0 - ph * .10 + (inner ? 0.0 : 31.0)), om, inner ? 1.9 : .95, inner);
    float arm = .5 + .5 * sin(turn * 2.0 + lr * 4.2 + g.x * 3.0 + .9 * sin(turn)), body = smoothstep(-.20, .34, g.x * .9 + g.y * .55 + (arm - .5) * .42), t1 = (g.y * .8 + g.z * .60) / (.075 + 9.0 * px), t2 = (g.z * .80 - g.y * .35 + .06) / (.055 + 12.0 * px);
    float fine = exp(-t1 * t1) * smoothstep(-.25, .25, g.x + (arm - .5) * .4), hair = exp(-t2 * t2) * smoothstep(-.10, .30, g.y + (arm - .5) * .5);
    float hot = 1.0 - smoothstep(rin, rin + hr, s.rr), d = amount * (.02 + .66 * body * body + 1.45 * fine * (.30 + .70 * body) + .75 * hair * body), beam = 1.0 + .55 * dot(cross(n, p) * dir / max(s.rr, .01), -vd);
    beam *= beam;
    float3 col = lerp(lerp(DEEP, BLUE, body), CYAN, clamp(fine * .58 + hair * .22 + hot * .55, 0.0, 1.0));
    col = lerp(col, ICE, clamp(hot * hot * (.25 + .55 * fine) * (1.0 - .7 * gone) + (.16 * fine + .10 * hair) * act, 0.0, .72));
    col = lerp(col, VIOL * 1.25, clamp(.44 * smoothstep(.45, 1.0, s.rr / rout) * (1.0 - fine) + violet * (1.0 - .75 * fine), 0.0, 1.0));
    return float4(col * beam * (27.0 + 27.0 * hot * hot), d);
}
// four field arcs of one family (dipole lines about M): light, light x flow, step limit. The lines share the azimuth.
float3 CoreArcs(float3 p, float r, float3 M, float3 U, float3 V, float4 L, float4 F, float4 I, float n0, float aw, inout float ds) {
    // farther off it cannot light this sample or shorten the step
    float4 k4 = n0 + float4(0, 1, 2, 3);
    float z = dot(p, M), st2 = max(1.0 - z * z / (r * r), 1e-3);
    float4 dl = r - L * st2 * (1.0 + .05 * sin(z * 34.0 + ph * .9 + k4));
    bool4 on = abs(dl) < .125;
    [branch] if (!any(on)) return 0;
    float4 f = atan2(dot(p, V), dot(p, U)) - F - .16 * sin(z * 15.0 - ph * .6 + k4 * 2.0);
    f -= 2.0 * CORE_PI * floor(f / (2.0 * CORE_PI) + .5);
    f *= r * sqrt(st2);
    float4 D2 = dl * dl / (1.0 + 3.0 * z * z / (r * r)) + f * f + step(I, .004), w = .5 + .5 * sin(z * 2.64 / L - ph * 1.25 + k4 * 2.1);
    float4 R = .35 + .65 * w * w * w, q = I * R * (.186 / aw * exp(-D2 / (aw * aw)) + 3.0 * exp(-D2 / 2.6e-4));
    ds = min(ds, .42 * sqrt(min(min(D2.x, D2.y), min(D2.z, D2.w))) + aw * .55);
    return float3(dot(q, 1.0), dot(q, R), 0);
}
// p: entry point, v: ray direction (core frame, units of CORE_R / .42). Returns the core's own light; T: what is left of the scene behind; pEnd, vEnd: exit.
float3 CoreMarch(float3 p, float3 v, float jit, float px, out float T, out float3 pEnd, out float3 vEnd) {
    float gone = smoothstep(0.0, 1.0, fall), born = smoothstep(0.0, 1.0, form), well = smoothstep(.45, 1.0, form) * (1.0 - smoothstep(.25, .85, fall));
    float3 cpv = cross(p, v);
    float rs = .073 * well * (1.0 + .06 * act + .02 * sin(ph * 1.13)), h2 = dot(cpv, cpv), s = 0.0, grow = lerp(1.7, 1.0, born) * lerp(1.0, .6, gone);
    float3 C = 0, v0 = v;
    T = 1.0;
    float3 n1 = normalize(float3(.55 + .16 * sin(ph * .27 + 10.0), -.50 + .18 * sin(ph * .21 + 12.0), .80)), n2 = normalize(float3(-.62 + .20 * sin(ph * .17 + .7), .42 + .16 * sin(ph * .19), .78)), K = normalize(cross(n1, n2)), n3 = normalize(float3(.80, .52 + .14 * sin(ph * .13), .22 + .16 * sin(ph * .11 + 1.0))), k3 = normalize(cross(n3, float3(0, .1, 1)));
    float rin = max(rs * 1.6, .012 + .05 * (1.0 - gone) * (1.0 - well)), rout = lerp(.41, .375 + .025 * act, born) * lerp(1.0, .16, gone), dens = born * (1.0 - .35 * gone) * (.74 + .22 * fill + .64 * act);
    dens *= 1.0 + .07 * sin(ph * 1.13) + .05 * sin(ph * 1.87 + 1.0);
    dens *= 1.0 - smoothstep(.80, .99, fall);
    float aw = max(.0021, px * 1.2), hr = .15 * lerp(1.0, .25, gone), outer = smoothstep(.35, .9, form) * (1.0 - smoothstep(.15, .7, fall));
    float3 m = normalize(float3(.35 * sin(ph * .067), .45 * cos(ph * .053), 1.0)), mu = normalize(cross(m, float3(.2, 1, 0))), mv = cross(m, mu), m2 = normalize(float3(1.0, .30 * sin(ph * .059), .38 * cos(ph * .047))), mu2 = normalize(cross(m2, float3(0, .2, 1))), mv2 = cross(m2, mu2);
    float4 k4 = float4(0, 1, 2, 3), aL = .235 + .032 * k4 + .012 * sin(ph * .21 + k4 * 2.3), aF = k4 * 1.71 + ph * (.045 + .012 * k4) * float4(1, -1, 1, -1), aI = smoothstep(.28 - .30 * act, .95, .5 + .5 * sin(ph * (.31 + .043 * k4) + k4 * 1.9)) * (.55 + .6 * act + .35 * (1.0 - fill)), bI = smoothstep(.34 - .30 * act, .95, .5 + .5 * sin(ph * (.27 + .039 * k4) + k4 * 2.6 + 4.0)) * (.42 + .55 * act);
    float fI = smoothstep(.30, .75, form) * (1.0 - smoothstep(.35, .85, fall)), sI = outer * (.40 + .75 * act + .20 * (1.0 - fill)), haze = 0.0;
    aI *= fI;
    bI *= fI;
    [loop] for (int i = 0; i < CORE_STEPS; i++) {
        float r = length(p);
        if (s > 0.0 && r > CORE_R) break;
        if (r < rs * .82 || T < .015) {
            T = 0.0;
            break;
        }
        float env = 1.0 - r * r / (CORE_R * CORE_R);
        env = env * smoothstep(0.0, .45, env);
        float3 n = normalize(lerp(n1, n2, smoothstep(.07, .34, r)));
        PlasmaSheet a = CoreSheet(p, r, n, K, grow, 1.0), b = CoreSheet(p, r, n3, k3, grow * .52, -1.0);
        float hm = min(abs(a.h), abs(b.h) + .3 * smoothstep(.20, .10, r)), ds = clamp(.20 * hm + .0034 + .011 * a.rr, .0036, .026);
        ds = min(ds, .0022 + .046 * r + .16 * max(r - .16, 0.0)) * (i == 0 ? jit : .86 + .28 * frac(jit * 1.6667 + float(i) * .618034));
        float3 g1 = CoreArcs(p, r, m, mu, mv, aL, aF, aI, 0.0, aw, ds), g2 = CoreArcs(p, r, m2, mu2, mv2, aL + .022, aF * -1.3, bI, 4.0, aw, ds);
        float ga = g1.x, gh = g1.y, ge = g2.x;
        // the two flat plasma tails of the seam's field, level in front and upright at the back, with bright streams in them
        float fd = 0.0, sy = 0.0, sx = 1.0;
        [branch] if (outer > .003 && r > .08) {
            float k = 1.0 - r / CORE_R, tw = .8 * (2.6 * k * sqrt(max(k, 0.0))), c = cos(tw), e = sin(tw);
            float2 u = float2(c * p.x - e * p.z, e * p.x + c * p.z);
            bool back = p.y > 0.0;
            if (back) u = u.yx;
            ds = min(ds, .24 * abs(u.y) + .0032 + .006 * r);
            [branch] if (abs(u.y) < .062) {
                float an = atan2(u.x, abs(p.y)), w = .006 + .040 * r, sd = back ? 7.0 : 0.0, sh = exp(-u.y * u.y / (w * w)) * smoothstep(1.2, .25, abs(an)) * smoothstep(.09, .17, r) * smoothstep(CORE_R, .27, r - .05);
                [branch] if (sh > .01) {
                    float nn = CoreNoise(float3(an * 7.0, r * 6.0 + ph * .85, sd)), l = (CoreNoise(float3(an * 30.0 + nn * 2.0, r * 4.5 + ph * 1.05, sd + 3.0)) - .5) / .055, q = (CoreNoise(float3(an * 63.0 + nn * 3.0, r * 6.0 + ph * 1.45, sd + 5.0)) - .5) / .07;
                    fd = (.10 * smoothstep(.30, .75, nn) + smoothstep(.25, .65, nn) * (.85 * exp(-l * l) + .55 * exp(-q * q))) * exp(-u.y * u.y / (w * w)) * smoothstep(.95, .25, abs(an) + .5 * (nn - .5)) * smoothstep(.09, .17, r) * smoothstep(CORE_R, .27, r + .0055 * l);
                }
                float ws = .30 * smoothstep(.02, .30, r) + .05, id = clamp(floor(an / ws + .5), -2.0, 2.0), da = (an - id * ws) * r;
                sx = da * da + u.y * u.y;
                id += back ? 9.0 : 3.0;
                float gl = .5 + .5 * sin(ph * (.42 + .07 * fmod(id, 3.0)) + id * 2.39), fl = .5 + .5 * sin(r * 46.0 + ph * 2.1 + id * 1.7);
                sy = (.40 + .60 * fl * fl * fl) * smoothstep(.20 - .25 * act, .85, gl + .15) * smoothstep(CORE_R, CORE_R - .035, r) * smoothstep(.085, .16, r);
                if (sy > .01) ds = min(ds, .42 * sqrt(sx) + aw * .60);
            }
        }
        float r2 = r * r;
        v += -.34 * rs * h2 * p / (r2 * r2 * r) * smoothstep(.36, .12, r) * ds;
        float3 vd = normalize(v);
        float clear = 1.0 - .80 * well * smoothstep(rs * 2.0, rs * .9 - 1e-5, length(cross(p, v0))) * smoothstep(.02, -.05, dot(p, v0));
        float q = a.h / a.H, prof = clear * smoothstep(rin, rin * 1.7, a.rr) * smoothstep(rout, rout * .55, a.rr) * exp(-q * q) * env;
        [branch] if (prof > .008) {
            float4 e = CorePlasma(a, n, p, vd, prof * dens, rin, rout, hr, px, gone, 0.0, true);
            C += T * e.rgb * e.a * ds;
            T *= exp(-e.a * ds * 15.0);
        }
        if (outer > .003) {
            q = b.h / b.H;
            prof = clear * smoothstep(.150, .215, b.rr) * smoothstep(.405, .330, b.rr) * exp(-q * q) * env * .55;
            [branch] if (prof > .010) {
                float4 e = CorePlasma(b, n3, p, vd, prof * dens * outer * .80, .15, .40, .03, px, gone, .50, false);
                C += T * e.rgb * e.a * ds;
                T *= exp(-e.a * ds * 9.0);
            }
            if (fd > .004) {
                float d = fd * outer * dens * clear;
                C += T * lerp(lerp(CYAN, lerp(BLUE, VIOL * 1.4, .66), smoothstep(.16, .36, r)), ICE, .10 + .35 * smoothstep(.26, .10, r)) * d * 34.0 * ds;
                T *= exp(-d * ds * 7.0);
            }
            if (sy > .01) {
                float sg = sI * clear * sy * (.0028 / aw * exp(-sx / (aw * aw * 1.4)) * 52.0 + 4.6 * exp(-sx / 2.4e-4));
                C += T * lerp(lerp(BLUE, VIOL * 1.3, .58 * smoothstep(.20, .40, r)), ICE, .20 + .55 * sy * smoothstep(.34, .12, r)) * sg * ds;
            }
        }
        if (ga + ge > 0.0) C += T * (lerp(BLUE, CYAN, .35 + .6 * gh / max(ga, 1e-4)) * ga + lerp(VIOL * 1.3, CYAN, .30) * ge) * env * ds * smoothstep(rs * 1.2, rs * 2.6 + 1e-5, r);
        // broad: every second sample is enough
        if ((i & 1) == 0) haze = smoothstep(.34, .78, CoreNoise(p * 9.0 + float3(ph * .13, -ph * .11, ph * .17)) * .65 + CoreNoise(p * 21.0 - ph * .15) * .35);
        C += T * lerp(DEEP, BLUE, .30 + .5 * haze) * haze * env * ds * exp(-r / lerp(.20, .14, born)) * lerp(1.0, smoothstep(.02, .16, r), well) * (1.25 + .9 * act + 12.8 * born * (1.0 - born)) * smoothstep(0.0, .18, form) * (1.0 - smoothstep(.7, 1.0, fall));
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
    ph = entityInstanceCustomData.Scale;
    form = (packed & 255u) / 255.0;
    fall = ((packed >> 8) & 255u) / 255.0;
    act = ((packed >> 16) & 255u) / 255.0;
    fill = (packed >> 24) / 255.0;
    clip(form < .001 || fall > .999 ? -1 : 1);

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
    float3 centre = F.centre / CORE_K;
    float b = -dot(centre, dir), cc = dot(centre, centre);
    float D = b * b - cc + CORE_R * CORE_R;
    clip(D - 1e-6);
    // Both sides of the sphere are drawn: only the entry fragment marches.
    float mesh = sqrt(max(b * b - cc + CORE_MESH_R * CORE_MESH_R, 0)), t = input.PositionScreenSpace.w * rayLength / CORE_K;
    clip(abs(t + b + mesh) <= abs(t + b - mesh) ? 1 : -1);
    D = sqrt(D);
    float t0 = max(-b - D, .02 / CORE_K);

    float3 pv = dir * t0 - centre;
    float3 p = float3(dot(pv, F.x), dot(pv, F.y), dot(pv, F.z)), v = float3(dot(dir, F.x), dot(dir, F.y), dot(dir, F.z));
    float jit = .4 + .6 * frac(52.9829189 * frac(dot(input.PositionScreenSpace.xy, float2(.06711056, .00583715))));
    float px = 2.0 * -b / (Camera_.ProjectionMatrix._22 * Screen_.Resolution.y);      // core units per pixel at the core
    float T;
    float3 pe, ve;
    float3 C = max(CoreMarch(p, v, jit, px, T, pe, ve), 0);

    float shifted = 0;
    float3 scene = 0;
    [branch]
    if (T > .003)
        scene = CoreBehind(F, pe, ve, v, uv, shifted);
    float edge = smoothstep(0.0, .14, D) * (1 - smoothstep(CORE_FAR_START, CORE_FAR_END, sqrt(cc) * CORE_K));
    // Where the ray is not bent by a pixel the picture itself shows through (no copy of the scene, so no visible boundary).
    float3 light = C * (edge * materialInstance.EmissivityStrength);
    float copy = T * edge * shifted;
    float coverage = saturate(max(edge * (1 - T) + copy, dot(light, float3(.3, .5, .2)) * .05));
    clip(coverage - .0005);
    output.Color = (ColorLinearPremultiplied)float4((light + scene * copy) * CORE_INVERSE_COLOR_BOOST, coverage);
}

#include <Geometry/Passes/Pass_Pixel.hlsli>
