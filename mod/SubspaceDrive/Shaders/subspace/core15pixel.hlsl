// Subspace Drive: contained singularity of the 1.5 m generator (Integrated Axial Cartridge, variant C2), ray marched in a proxy sphere of .399 m inside the glass chamber
// (inner wall .458 m). A tightly wrapped flow round a relatively large well, one fine counter-turning cyan sheet, field arcs along the main axis and one filament from each
// of the twelve emitter tips. The two rotors turn by ROTOR_RATE x phase, one each way; Game/GeneratorSingularity.cs gives the rotor models the same angle in the same frame,
// so the filaments stay on their tips. The view ray is first bent by the chamber wall: that refraction exists in this file only, the 2.5 m and 5 m cores have none.
// Ported from tools/blender/gen15m/singularity15.glsl (kind 7) on the optimised structure of core5pixel.hlsl. Material, entity data and vertex shader (corevertex.hlsl): as corepixel.hlsl.
#include <Geometry/Template_Features.hlsli>

#include <Geometry/Materials/SafeZoneInputs.hlsli>

#include <Common/Packing.hlsli>
#include <Geometry/Template.hlsli>
#include <Geometry/Template_Pixel.hlsli>

static const float CORE_R = 0.42;                    // the flow ends here, core units
static const float CORE_RX = 0.455;                  // proxy sphere: the filaments reach the emitter tips at .438
static const float CORE_K = 0.368 / 0.42;            // metres per core unit
static const float CORE_MESH_R = 0.4598;             // the drawn sphere (make-bubble-mod.py CORE15_SCALE)
static const int CORE_STEPS = 150;
static const float ROTOR_RATE = 0.45;                // rad per unit of phase (SingularityModel.RotorRate)
static const float TIP_AZIMUTH = 0.31415927;         // 18 degrees: the first emitter tip from the rotor's zero
static const float GLASS_RO = 0.472 / CORE_K, GLASS_RI = 0.458 / CORE_K, GLASS_H = 0.336 / CORE_K;     // the chamber wall
static const float CORE_INVERSE_COLOR_BOOST = 0.2;   // the flat-shaded transparent pass multiplies by 5
static const float CORE_FAR_START = 72, CORE_FAR_END = 92;    // m: fades out before the plugin releases it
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

// Linear depth of this very pixel: the emitters reach into the sphere, the march ends on them.
float CoreDepthHere(float2 pixel)
{
#ifdef USES_DEPTH_BUFFER
    return ComputeZDepth(DepthBuffer.Load(int3(pixel, 0)).x);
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

static const float CORE_BEND = 0.28;      // the machine stands close behind the core: the bend counts over this distance at most

// Scene colour where the bent ray lands. The bend counts only over the free distance behind the core (near rings barely shift, the
// room behind does), and a sample that would fall on something nearer is faded out by depth, so rings never appear twice or tear.
// shifted: 0 where the ray lands on its own pixel (that pixel is then left to the picture itself), 1 from one pixel on.
float3 CoreBehind(CoreFrame F, float3 p, float3 d, float3 v0, float2 uv, out float shifted)
{
    float ze = -CoreToView(F, p).z;
    float z0 = min(CoreNearest(uv, 3.0), CoreNearest(uv, 9.0)), room = clamp((z0 - ze) / CORE_K, 0.0, CORE_BEND);
    float2 u0 = CoreProject(F, p + v0 * room), q = uv + CoreProject(F, p + d * room) - u0;
    q = lerp(uv, q, smoothstep(0.0, .05, min(min(q.x, q.y), min(1.0 - q.x, 1.0 - q.y))));
    float z1 = min(CoreNearest(q, 3.0), CoreNearest(q, 9.0));
    q = lerp(uv, q, smoothstep(.45, .85, min((z1 - ze) / CORE_K, CORE_BEND) / max(room, .05)));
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
    float dir = inner ? 1.0 : -1.0, lr = log(s.rr + .075), turn = s.ang - ph * (inner ? .62 : .74), om = .115 / (s.rr * sqrt(s.rr) * 5.0 + .055);
    float3 g = CoreGrain(turn, float3(0, 0, lr * 7.0 + s.h * 13.0 - ph * .10 + (inner ? 0.0 : 31.0)), om, 1.9, inner);
    float arm = .5 + .5 * sin(turn * 2.0 + lr * 4.2 + g.x * 3.0 + .9 * sin(turn)), body = smoothstep(-.20, .34, g.x * .9 + g.y * .55 + (arm - .5) * .42), t1 = (g.y * .8 + g.z * .60) / (.075 + 9.0 * px), t2 = (g.z * .80 - g.y * .35 + .06) / (.055 + 12.0 * px);
    float fine = exp(-t1 * t1) * smoothstep(-.25, .25, g.x + (arm - .5) * .4), hair = exp(-t2 * t2) * smoothstep(-.10, .30, g.y + (arm - .5) * .5);
    float hot = 1.0 - smoothstep(rin, rin + hr, s.rr), d = amount * (.02 + .66 * body * body + 1.45 * fine * (.30 + .70 * body) + .75 * hair * body), beam = 1.0 + .55 * dot(cross(n, p) * dir / max(s.rr, .01), -vd);
    beam *= beam;
    float3 col = lerp(lerp(DEEP, BLUE, body), CYAN, clamp(fine * .58 + hair * .22 + hot * .55, 0.0, 1.0));
    col = lerp(col, ICE, clamp(hot * hot * (.25 + .55 * fine) * (1.0 - .7 * gone) + (.16 * fine + .10 * hair) * act, 0.0, .72));
    col = lerp(col, VIOL * 1.25, clamp(.40 * smoothstep(.45, 1.0, s.rr / rout) * (1.0 - fine) + violet * (1.0 - .75 * fine), 0.0, 1.0));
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
// One filament from the electrode of each emitter, wound the way its rotor turns. x: squared distance to the nearest one, y: brightness along it.
float2 CoreStream(float3 p, float r, float rotor) {
    float k = 1.0 - r / CORE_R, tw = 2.6 * k * sqrt(max(k, 0.0)), sg = p.z < 0.0 ? -1.0 : 1.0, t0 = lerp(.62, .9791, smoothstep(.12, .37, r));
    float a = atan2(p.y * sg, p.x) - tw * .80 - .05 * sin(r * 17.0 - ph * .8) * smoothstep(.43, .36, r) - rotor;
    float w = CORE_PI / 3.0, n = floor(a / w + .5), id = n - 6.0 * floor(n / 6.0);
    a = (a - w * n) * sin(t0) + .035 * sin(r * 31.0 + ph * 1.9 + id * 2.1) * smoothstep(.438, .40, r);
    float e = acos(clamp(abs(p.z) / r, 0.0, 1.0)) - t0;
    id += sg > 0.0 ? 7.0 : 0.0;
    float g = .5 + .5 * sin(ph * (.42 + .07 * fmod(id, 3.0)) + id * 2.39), f = .5 + .5 * sin(r * 46.0 + ph * 2.1 + id * 1.7);
    f = .40 + .60 * f * f * f;
    return float2((a * a + e * e) * r * r, lerp(.55, 1.0, f) * max(smoothstep(.20 - .25 * act, .85, g + .15), .30) * smoothstep(.4385, .4365, r) * smoothstep(.085, .16, r) * (.78 + 1.5 * smoothstep(.39, .436, r)));
}
// p: entry point, v: ray direction (core frame, units of CORE_R / .42). depth: view depth of a point = depth.w + dot(depth.xyz, p); zs: where the scene begins.
// Returns the core's own light; T: what is left of the scene behind; pEnd, vEnd: exit.
float3 CoreMarch(float3 p, float3 v, float jit, float px, float4 depth, float zs, out float T, out float3 pEnd, out float3 vEnd) {
    float gone = smoothstep(0.0, 1.0, fall), born = smoothstep(0.0, 1.0, form), well = smoothstep(.45, 1.0, form) * (1.0 - smoothstep(.25, .85, fall));
    float3 cpv = cross(p, v);
    float rs = .074 * well * (1.0 + .06 * act + .02 * sin(ph * 1.13)), h2 = dot(cpv, cpv), s = 0.0, grow = lerp(1.7, 1.0, born) * lerp(1.0, .6, gone);
    float3 C = 0, v0 = v;
    T = 1.0;
    float3 n1 = normalize(float3(.55 + .16 * sin(ph * .27 + 12.9), -.50 + .18 * sin(ph * .21 + 14.9), .80)), n2 = normalize(float3(-.62 + .20 * sin(ph * .17 + 13.6), .42 + .16 * sin(ph * .19 + 12.9), .78)), K = normalize(cross(n1, n2));
    float3 n3 = normalize(float3(.80, .52 + .14 * sin(ph * .13), .22 + .16 * sin(ph * .11 + 1.0))), k3 = normalize(cross(n3, float3(0, .1, 1)));
    float rin = max(rs * 1.6, .012 + .05 * (1.0 - gone) * (1.0 - well)), rout = lerp(.41, .372 + .025 * act, born) * lerp(1.0, .16, gone), dens = 1.5 * born * (1.0 - .35 * gone) * (.74 + .22 * fill + .64 * act);
    dens *= 1.0 + .07 * sin(ph * 1.13) + .05 * sin(ph * 1.87 + 1.0);
    dens *= 1.0 - smoothstep(.80, .99, fall);
    float aw = max(.0026, px * 1.2), hr = .15 * lerp(1.0, .25, gone), outer = smoothstep(.35, .9, form) * (1.0 - smoothstep(.15, .7, fall));
    float3 m = normalize(float3(.10 * sin(ph * .067), .12 * cos(ph * .053), 1.0)), mu = normalize(cross(m, float3(.2, 1, 0))), mv = cross(m, mu);
    float4 k4 = float4(0, 1, 2, 3), aL = .235 + .032 * k4 + .012 * sin(ph * .21 + k4 * 2.3), aF = k4 * 1.71 + ph * (.045 + .012 * k4) * float4(1, -1, 1, -1), aI = smoothstep(.28 - .30 * act, .95, .5 + .5 * sin(ph * (.31 + .043 * k4) + k4 * 1.9)) * (.55 + .6 * act + .35 * (1.0 - fill));
    aI *= smoothstep(.30, .75, form) * (1.0 - smoothstep(.35, .85, fall));
    float sI = outer * 3.2 * (.40 + .75 * act + .20 * (1.0 - fill)), haze = 0.0, turns = ph * ROTOR_RATE / (2.0 * CORE_PI), rotor = TIP_AZIMUTH + 2.0 * CORE_PI * frac(turns);
    [loop] for (int i = 0; i < CORE_STEPS; i++) {
        float r = length(p);
        if ((s > 0.0 && r > CORE_RX) || depth.w + dot(depth.xyz, p) > zs) break;
        if (r < rs * .82 || T < .015) {
            T = 0.0;
            break;
        }
        float env = max(1.0 - r * r / (CORE_R * CORE_R), 0.0);
        env = env * smoothstep(0.0, .45, env);
        float3 n = normalize(lerp(n1, n2, smoothstep(.07, .34, r)));
        PlasmaSheet a = CoreSheet(p, r, n, K, grow, 1.0), b = CoreSheet(p, r, n3, k3, grow * .40, -1.0);
        float hm = min(abs(a.h), abs(b.h) + .3 * smoothstep(.13, .07, r)), ds = clamp(.20 * hm + .0034 + .011 * a.rr, .0036, .026);
        ds = min(ds, .0022 + .046 * r + .16 * max(r - .16, 0.0)) * (i == 0 ? jit : .86 + .28 * frac(jit * 1.6667 + float(i) * .618034));
        float3 g1 = CoreArcs(p, r, m, mu, mv, aL, aF, aI, 0.0, aw, ds);
        float2 st = float2(1, 0);
        [branch] if (sI > .004 && r > .08) {
            st = CoreStream(p, r, rotor);
            if (st.y > .01) ds = min(ds, .42 * sqrt(st.x) + aw * .60);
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
            prof = clear * smoothstep(.115, .160, b.rr) * smoothstep(.335, .235, b.rr) * exp(-q * q) * env * 1.45;
            [branch] if (prof > .010) {
                float4 e = CorePlasma(b, n3, p, vd, prof * dens * outer * .85, .11, .33, .03, px, gone, .06, false);
                C += T * lerp(e.rgb, CYAN * dot(e.rgb, float3(.35, .4, .5)), .35) * e.a * ds;
                T *= exp(-e.a * ds * 9.0);
            }
            if (st.y > .01) {
                float sg = sI * clear * st.y * (.0028 / aw * exp(-st.x / (aw * aw * 1.4)) * 52.0 + 4.6 * exp(-st.x / 2.4e-4));
                C += T * lerp(lerp(BLUE, CYAN, .5 * smoothstep(.20, .40, r)), ICE, .20 + .55 * st.y * smoothstep(.34, .12, r)) * sg * ds;
            }
        }
        if (g1.x > 0.0) C += T * lerp(BLUE, CYAN, .35 + .6 * g1.y / max(g1.x, 1e-4)) * g1.x * env * ds * smoothstep(rs * 1.2, rs * 2.6 + 1e-5, r);
        // broad: every second sample is enough
        if ((i & 1) == 0) haze = smoothstep(.34, .78, CoreNoise(p * 9.0 + float3(ph * .13, -ph * .11, ph * .17)) * .65 + CoreNoise(p * 21.0 - ph * .15) * .35);
        C += T * lerp(DEEP, BLUE, .30 + .5 * haze) * haze * env * ds * exp(-r / lerp(.20, .14, born)) * lerp(1.0, smoothstep(.02, .16, r), well) * (1.25 + .9 * act + 12.8 * born * (1.0 - born)) * smoothstep(0.0, .18, form) * (1.0 - smoothstep(.7, 1.0, fall));
        T *= exp(-(smoothstep(rs * 1.62 + 1e-5, rs * .95, r) * 80.0 + 3.4 * env * env * exp(-r / .15)) * well * ds);
        p += vd * ds;
        s += ds;
    }
    pEnd = p;
    vEnd = normalize(v);
    // more cyan-white than the larger cores, most where it is brightest
    float l = dot(C, float3(.30, .50, .20));
    return lerp(C, float3(.60, 1.04, 1.12) * l * 1.5, .24 + .26 * smoothstep(.25, 1.6, l));
}
// The chamber wall in front of the core: into the glass at the outer face, out at the inner one (index 1.5). The ray leaves almost parallel, moved by a few millimetres.
void CorePane(inout float3 o, inout float3 d) {
    float a = dot(d.xy, d.xy), b = dot(o.xy, d.xy), D = b * b - a * (dot(o.xy, o.xy) - GLASS_RO * GLASS_RO);
    if (dot(o.xy, o.xy) < GLASS_RO * GLASS_RO || D <= 0.0 || a < 1e-6) return;
    float3 h = o + d * (-b - sqrt(D)) / a;
    if (abs(h.z) > GLASS_H || dot(h - o, d) < 0.0) return;
    float3 e = refract(d, float3(h.xy / GLASS_RO, 0), 1.0 / 1.5);
    a = dot(e.xy, e.xy);
    b = dot(h.xy, e.xy);
    D = b * b - a * (GLASS_RO * GLASS_RO - GLASS_RI * GLASS_RI);
    if (D <= 0.0 || a < 1e-6) return;
    h += e * (-b - sqrt(D)) / a;
    e = refract(e, float3(h.xy / GLASS_RI, 0), 1.5);
    if (dot(e, e) < .5) return;
    o = h - e * 2.0;
    d = e;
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
    // Both sides of the sphere are drawn: only the entry fragment marches.
    float mesh = sqrt(max(b * b - cc + CORE_MESH_R * CORE_MESH_R, 0)), t = input.PositionScreenSpace.w * rayLength / CORE_K;
    clip(abs(t + b + mesh) <= abs(t + b - mesh) ? 1 : -1);
    // In the core's frame, from a point two units before the core (or the camera, if that is nearer): a far camera leaves too few digits for a 14 mm wall.
    float t0 = max(-b - 2.0, 0);
    float3 pv = dir * t0 - centre;
    float3 p = float3(dot(pv, F.x), dot(pv, F.y), dot(pv, F.z)), v = float3(dot(dir, F.x), dot(dir, F.y), dot(dir, F.z));
    CorePane(p, v);
    float along = dot(p, v), D = along * along - dot(p, p) + CORE_RX * CORE_RX;
    clip(D - 1e-6);
    D = sqrt(D);
    p += v * max(-along - D, 0);
    float4 depth = float4(-CORE_K * float3(F.x.z, F.y.z, F.z.z), -F.centre.z);
    float jit = .4 + .6 * frac(52.9829189 * frac(dot(input.PositionScreenSpace.xy, float2(.06711056, .00583715))));
    float px = 2.0 * -b / (Camera_.ProjectionMatrix._22 * Screen_.Resolution.y);      // core units per pixel at the core
    float T;
    float3 pe, ve;
    float3 C = max(CoreMarch(p, v, jit, px, depth, CoreDepthHere(input.PositionScreenSpace.xy), T, pe, ve), 0);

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
