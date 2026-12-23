// Subspace Drive: the warp field volume, shared by the game shader (warpfieldpixel.hlsl) and the VFX lab (tools/vfx-lab), which
// compiles this same file as GLSL behind a few macros (float3 -> vec3, lerp -> mix, ...). Keep it to the common subset: every
// literal a float literal (1.0, not 1), no attributes, no implicit int/float mixing, no struct initialisers.
//
// Field units: the ellipsoid is the unit sphere, z along the travel axis (+z the bow). The field is drawn FIELD_VOLUME times
// the fitted ellipsoid, so the hull sits at about FIELD_HULL.
//
// Temporal stability (the cinematic 1 flicker):
//   - every flow phase is time x a constant (per level, never decoded per frame): a speed that wobbles by 0.001 moves the
//     pattern by time x 0.001 (seconds since start: whole noise cells). Level changes crossfade two complete patterns.
//   - pre-integrated sheets: each luminous sheet (the zero set of a noise) is integrated analytically between two march samples
//     (the noise taken as linear between them: erf of a Gaussian ridge), so its light does not depend on where the samples land;
//     a camera or ship that moves does not make thin structures pop in and out.
//   - every ridge is at least a pixel wide in the direction across it (footprint), so no filament aliases into sparkle.
//   - erosion and unfold come from their own explicit values, never from the (pulsing) brightness.

static const float FIELD_HULL = 0.327;          // the hull in field units (0.85 / FIELD_VOLUME)
static const float FIELD_SQRT_PI = 1.7724539;

// ---------------------------------------------------------------- noise
// Gradient noise on an integer lattice (integer hash: no sin of large arguments); z wraps every 256 cells (continuous: the
// hash takes z & 255), so a flow coordinate can grow without limit once wrapped with FieldWrap.
float3 FieldGradient(int3 c)
{
    uint h = uint(c.x) * 73856093u ^ uint(c.y) * 19349663u ^ uint(c.z & 255) * 83492791u;
    h = (h ^ (h >> 15)) * 2246822519u;
    h = (h ^ (h >> 13)) * 3266489917u;
    h = h ^ (h >> 16);
    return float3(float(h & 0x3FFu), float((h >> 10) & 0x3FFu), float((h >> 20) & 0x3FFu)) * (2.0 / 1023.0) - 1.0;
}

float FieldNoise(float3 x)
{
    float3 i = floor(x);
    float3 f = x - i;
    float3 u = f * f * (3.0 - 2.0 * f);
    int3 c = int3(i);
    float n000 = dot(FieldGradient(c), f);
    float n100 = dot(FieldGradient(c + int3(1, 0, 0)), f - float3(1.0, 0.0, 0.0));
    float n010 = dot(FieldGradient(c + int3(0, 1, 0)), f - float3(0.0, 1.0, 0.0));
    float n110 = dot(FieldGradient(c + int3(1, 1, 0)), f - float3(1.0, 1.0, 0.0));
    float n001 = dot(FieldGradient(c + int3(0, 0, 1)), f - float3(0.0, 0.0, 1.0));
    float n101 = dot(FieldGradient(c + int3(1, 0, 1)), f - float3(1.0, 0.0, 1.0));
    float n011 = dot(FieldGradient(c + int3(0, 1, 1)), f - float3(0.0, 1.0, 1.0));
    float n111 = dot(FieldGradient(c + int3(1, 1, 1)), f - float3(1.0, 1.0, 1.0));
    return lerp(lerp(lerp(n000, n100, u.x), lerp(n010, n110, u.x), u.y), lerp(lerp(n001, n101, u.x), lerp(n011, n111, u.x), u.y), u.z);
}

// A noise z coordinate wrapped with the lattice period. Wrap the final coordinate (a wrapped value scaled afterwards would jump).
float FieldWrap(float z)
{
    return z - 256.0 * floor(z / 256.0);
}

// erf, Winitzki's approximation (|error| < 1.3e-4).
float FieldErf(float x)
{
    float x2 = x * x;
    float e = sqrt(1.0 - exp(-x2 * (1.2732395 + 0.147 * x2) / (1.0 + 0.147 * x2)));
    return x < 0.0 ? -e : e;
}

// Average of exp(-n^2 / w^2) over a segment along which n runs linearly from n0 to n1 (pre-integrated ridge).
float RidgeSegment(float n0, float n1, float w)
{
#ifdef FIELD_POINT_SAMPLED
    return exp(-(n1 / w) * (n1 / w));     // debug (lab A/B): plain point sampling
#endif
    float dn = n1 - n0;
    if (abs(dn) < 0.02 * w)
    {
        float m = 0.5 * (n0 + n1) / w;
        return exp(-m * m);
    }
    return 0.5 * FIELD_SQRT_PI * w * (FieldErf(n1 / w) - FieldErf(n0 / w)) / dn;
}

// A ridge never narrower than the pixel footprint fw (in noise units); wider is dimmer, by the square root only.
float RidgeWidth(float w, float fw)
{
    return max(w, fw);
}

// ---------------------------------------------------------------- level looks
struct LevelLook
{
    float speed;      // flow along the axis, noise cells per second
    float turb;       // domain warp
    float comp;       // compression ahead / stretch behind
    float twist;      // helical twist
    float gain;       // light
    float absorb;     // extinction (dark body)
    float unstable;   // emergency: the currents tear
    float3 deep;
    float3 body;
    float3 hi;
    float3 hot;
    float3 accent;    // a second body colour the curtains drift towards
};

// 0 Warp I, 1 Warp II, 2 Warp III, 3 emergency.
LevelLook FieldLevel(int index)
{
    LevelLook k;
    if (index <= 0)
    {
        // Cyan, turquoise and dark teal; elegant, calm.
        k.speed = 0.70; k.turb = 0.10; k.comp = 0.20; k.twist = 0.25; k.gain = 1.25; k.absorb = 0.25; k.unstable = 0.0;
        k.deep = float3(0.00, 0.05, 0.06); k.body = float3(0.02, 0.55, 0.72); k.hi = float3(0.10, 0.95, 0.82);
        k.hot = float3(0.62, 1.00, 0.96); k.accent = float3(0.00, 0.62, 0.55);
    }
    else if (index == 1)
    {
        // Electric blue and cobalt, cyan highlights; faster, layered.
        k.speed = 1.15; k.turb = 0.24; k.comp = 0.40; k.twist = 0.45; k.gain = 1.05; k.absorb = 0.35; k.unstable = 0.0;
        k.deep = float3(0.00, 0.02, 0.09); k.body = float3(0.05, 0.22, 1.00); k.hi = float3(0.12, 0.78, 1.00);
        k.hot = float3(0.65, 0.90, 1.00); k.accent = float3(0.12, 0.10, 0.85);
    }
    else if (index == 2)
    {
        // Deep violet, indigo, luminous lavender; dramatic directional turbulence.
        k.speed = 1.75; k.turb = 0.46; k.comp = 0.65; k.twist = 0.75; k.gain = 1.10; k.absorb = 0.45; k.unstable = 0.0;
        k.deep = float3(0.04, 0.00, 0.10); k.body = float3(0.30, 0.07, 0.95); k.hi = float3(0.68, 0.52, 1.00);
        k.hot = float3(0.88, 0.78, 1.00); k.accent = float3(0.14, 0.05, 0.65);
    }
    else
    {
        // Emergency: amber, orange and crimson; no dark body (dark orange reads as brown).
        k.speed = 1.35; k.turb = 0.85; k.comp = 0.45; k.twist = 0.7; k.gain = 1.6; k.absorb = 0.0; k.unstable = 1.0;
        k.deep = float3(0.0, 0.0, 0.0); k.body = float3(1.00, 0.30, 0.02); k.hi = float3(1.00, 0.66, 0.16);
        k.hot = float3(1.00, 0.88, 0.62); k.accent = float3(0.95, 0.05, 0.08);
    }
    return k;
}

struct FieldInput
{
    float time;
    float near;        // camera inside the hull region (first person) 0..1
    float intensity;   // the currents' light 0..1
    float unfold;      // launch: 0..1 (1: formed)
    float dissolve;    // exit / collapse: 0..1 (0: formed)
    float energy;      // charge energy 0..1 (charge filaments)
    float pulse;       // charge count swell 0..1
    float stretch;     // launch: the charge filaments streaming back, 0..1
    float viewCos;     // cos of the angle between this ray and the direction to the field centre
    float camDist;     // camera to field centre, metres
    float camInside;   // camera inside the field (third person close in) 0..1
    float3 hue;        // the field colour's hue (max channel 1): the charge filaments take it (cyan, then the level's colour)
    float slip;        // 1: the Slipstream launch concept (thin hull-hugging filaments, calm final count); 0: Cinematic5
};

// The camera: samples close to it fade (closer in first person, where the currents run just outside the windows); a camera
// inside the field (close third person) also loses what lies beside it, keeping what lies ahead towards the ship: no streams or
// charge ribbons sweeping past the lens from screen edge to screen edge.
float FieldCameraFade(FieldInput F, float t, float b)
{
    float camIn = lerp(0.2, 0.07, F.near), camOut = lerp(0.6, 0.32, F.near);
    return smoothstep(camIn, camOut, t / b)
        * lerp(1.0, smoothstep(0.4 * F.camDist, 0.8 * F.camDist, t * F.viewCos), F.camInside * (1.0 - F.near));
}

// ---------------------------------------------------------------- currents
// Subspace currents: translucent curtains wound round the travel axis in three layers at different radii and speeds, fine
// plasma filaments along the flow inside them, dark gaps between, a soft wake behind. One level's look along one ray, march
// from t0 to t1 (field-unit ray o + d t, with t in metres, b the minor semi-axis in metres). xyz light, w transmittance.
float4 MarchCurrents(FieldInput F, LevelLook K, float3 o, float3 d, float t0, float t1, float pixelAngle, float b, int steps)
{
    float3 col = float3(0.0, 0.0, 0.0);
    float T = 1.0;
    float n0[3];
    float w0[3];
    float x0[3];
    for (int j = 0; j < 3; j++)
    {
        n0[j] = 0.0; w0[j] = 0.0; x0[j] = 0.0;
    }
    float3 dn = normalize(d);
    float dt = (t1 - t0) / float(steps);
    float dq = dt / b;
    float time = F.time;
    float reachR = lerp(FIELD_HULL * 1.05, 1.3, F.unfold);
    float alongView = 1.0 - pow(abs(dn.z), 6.0);
    for (int i = 0; i <= steps; i++)
    {
        float t = t0 + float(i) * dt;
        float3 q = o + d * t;
        // Exit / collapse: the currents trail away behind the ship as they break up.
        q.z += 0.45 * F.dissolve;
        float rr = length(q.xy);
        float len = length(q);
        float fwQ = t * pixelAngle / b;          // a pixel, in field units
        float zc = q.z > 0.0 ? q.z * (1.0 + K.comp * q.z) : q.z * (1.0 - 0.35 * K.comp * min(-q.z, 1.0));
        float flow = zc + time * K.speed;
        float tail = max(-q.z, 0.0);
        // Irregular outer edge: a slow noise carried with the flow moves the envelope in and out (never the mesh outline).
        float edgeN = FieldNoise(float3(q.xy * 1.7, FieldWrap(flow * 0.45)) + 23.0);
        // Envelope: the flow divides at the bow (the streams start close to the axis ahead of the hull), runs round the hull and
        // dissipates gradually behind the stern; hollow round the axis; well inside the ellipsoid.
        float lenU = length(float3(q.xy, q.z * (q.z > 0.0 ? 0.7 : 1.0)));
        float env = smoothstep(0.98, 0.72, len + 0.16 * edgeN)
            * smoothstep(lerp(0.08, 0.04, F.near), lerp(0.26, 0.13, F.near), rr)
            * (1.0 - smoothstep(0.42, 0.98, tail + 0.18 * edgeN))
            * lerp(smoothstep(0.92, 0.55, q.z + 0.1 * edgeN), 1.0, F.near)
            * (1.0 - smoothstep(reachR - 0.25, reachR, lenU)) * (1.0 - 0.17 * F.near)
            * FieldCameraFade(F, t, b);
        // Behind the stern the wake grows turbulent.
        float turbZ = 1.0 + 1.4 * smoothstep(0.2, 0.9, tail);
        float2 cs = q.xy / max(rr, 1e-4);
        float3 wq = float3(q.xy * 1.6, FieldWrap(zc * 1.1 + time * K.speed * 0.35));
        float turb = K.turb * turbZ * (1.0 + 0.6 * K.unstable * (0.5 + 0.5 * FieldNoise(float3(3.1, 7.7, FieldWrap(time * 0.5)))));
        float2 warp = float2(FieldNoise(wq), FieldNoise(wq + 17.3)) * turb;
        float ang = atan2(cs.y, cs.x) + warp.x * 1.4 + 0.25 * zc * K.twist;
        float2 ring = float2(cos(ang), sin(ang));
        // Aerodynamic profile: the stream radius closes towards the axis ahead of the bow (dividing flow), opens a little
        // behind the stern (the wake spreads).
        float bowP = q.z > 0.0 ? sqrt(saturate(1.0 - (q.z / 0.78) * (q.z / 0.78))) : 1.0 + 0.12 * smoothstep(0.0, 0.8, tail);
        // Slow wander of each sheet's distance from the axis (with the flow and round it): no sheet is a cylinder, so no
        // outline (a ring or capsule) builds up where it is seen edge-on.
        float wander = FieldNoise(float3(ring * 1.5, FieldWrap(flow * 0.3)) + 47.0);
        // Edge-on sheets: the light of a thin sheet grows with the path through it (1 / cos); held to about 3x.
        // A camera in or just behind the field looks along the sheets (down a tube of them): dimmer still edge-on there.
        float facing = lerp(lerp(0.35, 0.15, F.camInside) + (1.0 - lerp(0.35, 0.15, F.camInside)) * smoothstep(0.05, 0.6, abs(dot(dn.xy, cs))),
            1.0, 0.7 * F.near);   // first person: the streams past the windows stay
        float alive = env > 0.002 ? 1.0 : 0.0;
        float3 emis = float3(0.0, 0.0, 0.0);
        float ext = 0.0;
        for (int L = 0; L < 3; L++)
        {
            float fl = float(L);
            // Launch: the streams grow out of the charge shells round the hull (unfold) to their own radii.
            float radius = (0.40 + 0.12 * fl) * lerp(0.72, 1.0, F.unfold) * bowP + warp.y * 0.5
                + (0.07 + 0.03 * fl) * (fl == 1.0 ? -wander : (fl == 0.0 ? edgeN : 0.7 * (edgeN + wander)));
            float bx = (rr - radius) / ((0.085 + 0.025 * fl) * (1.0 + 0.7 * tail));
            float band = exp(-bx * bx) * alive;
            float n1 = n0[L];
            float w1 = 0.0;
            float x1 = 0.0;
            float tint = 0.5;
            float k = 3.0 + 2.2 * fl;                           // curtains round the axis
            if (band > 0.01)
            {
                float f = flow * (1.0 + 0.45 * fl);              // outer layers stream faster: depth through parallax
                float3 P = float3(ring * k, FieldWrap(f * 0.55)) + fl * 31.7;
                n1 = FieldNoise(P);
                float gateN = FieldNoise(float3(ring * 1.3, FieldWrap(f * 0.2)) + fl * 7.1 + 3.0);
                float gate = smoothstep(0.0, 0.34, gateN);                       // transparent gaps between streams
                float crossN = FieldNoise(float3(ring * k * 3.2, FieldWrap(f * 0.3)) + fl * 13.3 + 5.0);   // fine strands along the flow
                if (F.dissolve > 0.001)
                {
                    // Erosion into directional wisps (stretched along the flow).
                    float er = 0.5 + 0.5 * FieldNoise(float3(ring * 3.0, FieldWrap(f * 0.25)) + 11.0 + fl);
                    gate *= smoothstep(F.dissolve * 1.1 - 0.1, F.dissolve * 1.1 + 0.15, er);
                }
                w1 = band * gate * env;
                float fwC = fwQ * k * 3.2 / max(rr, 0.15);
                x1 = sqrt(0.16 / RidgeWidth(0.16, fwC)) * exp(-crossN * crossN / (RidgeWidth(0.16, fwC) * RidgeWidth(0.16, fwC)));
                tint = saturate(0.5 + 1.1 * gateN);
            }
            if (i > 0 && (w1 > 0.0 || w0[L] > 0.0))
            {
                float wAvg = 0.5 * (w0[L] + w1);
                float xAvg = 0.5 * (x0[L] + x1);
                float na = w0[L] > 0.0 ? n0[L] : n1;
                float nb = w1 > 0.0 ? n1 : n0[L];
                float fwN = fwQ * k / max(rr, 0.15);             // the pixel across the curtains, in noise units
                float wf = RidgeWidth(0.016, fwN), wc = RidgeWidth(0.07, fwN), wg = RidgeWidth(0.24, fwN);
                float fil = sqrt(0.016 / wf) * RidgeSegment(na, nb, wf);
                float curtain = sqrt(0.07 / wc) * RidgeSegment(na, nb, wc) * (0.5 + 0.5 * xAvg);
                float glow = RidgeSegment(na, nb, wg);
                float3 body = lerp(lerp(K.accent, K.body, tint), K.hi, 0.35 * tint * tint);
                float strand = fil * xAvg;
                wAvg *= facing;
                emis += wAvg * (K.deep * glow * 0.15 + body * (curtain * 0.65 + glow * 0.06 * (1.0 - F.near))
                    + lerp(K.hi, K.hot, 0.45) * strand * 3.0 + K.hot * strand * strand * 1.3);
                ext += wAvg * (curtain * 0.25 + glow * 0.08) * K.absorb;
            }
            n0[L] = n1;
            w0[L] = w1;
            x0[L] = x1;
        }
        // The wake: a soft elongated stream behind the hull (hollow, so it never sits over the ship seen from behind).
        if (i > 0 && q.z < -0.2 && alive > 0.0)
        {
            float wt = tail - 0.2;
            float wr = 0.10 + 0.25 * wt;
            float ringR = (rr - 0.16 - 0.12 * wt) / wr;
            float wake = exp(-ringR * ringR) * smoothstep(0.0, 0.25, wt) * env * alongView;
            float streak = smoothstep(-0.1, 0.5, FieldNoise(float3(ring * 2.6, FieldWrap(flow * 0.35)) + 41.0));
            emis += (K.body * 0.5 + K.hi * 0.3) * wake * streak * 0.4 * (0.5 + 1.2 * K.comp);
        }
        if (i > 0)
        {
            col += T * emis * K.gain * dq * 1.4;
            T *= exp(-ext * dq * 1.6);
        }
    }
    col /= 1.0 + 0.35 * dot(col, float3(0.3, 0.5, 0.2));     // soft limiter: luminous, never an opaque white wash
    return float4(col * F.intensity * (0.35 + 0.65 * F.unfold), T);
}

// ---------------------------------------------------------------- charge
// A generator gathering energy: short curved cyan filaments close round the hull on three thin shells (intersected
// analytically: crisp at any distance), streaming along and round the hull as one body (a rigid swirl and drift, so every
// filament keeps its shape as it moves). Everything follows the continuous energy (no steps on the counts): density, length,
// brightness and the flow, which speeds up as the energy builds (a phase offset growing with the energy, never time x a
// changing rate, so the pattern never jumps); the counts only swell the light a little (pulse). Aligning with the travel axis
// through the final count and streaming back off the stern as the drive engages (stretch). Hidden behind the hull; brighter
// where the hull lies just behind (hugging). Patchy, limb-faded: never a shell.
float3 ChargeShells(FieldInput F, float3 o, float3 d, float tScene, float pixelAngle, float b)
{
    float energy = F.energy;
    // The palette from the field colour's hue, saturated (cyan: about the original 0.15/0.85/1; the level's colour in the final
    // count and the launch, so the filaments hand over to the currents in their colour).
    float3 sat = max(F.hue - 0.5 * min(F.hue.r, min(F.hue.g, F.hue.b)), float3(0.0, 0.0, 0.0));
    sat /= max(max(sat.r, max(sat.g, sat.b)), 1e-3);
    float3 haloColor = sat * sat;
    float3 filColor = sat;
    float3 coreColor = lerp(sat, float3(1.0, 1.0, 1.0), 0.7);
    float3 dn = normalize(d);
    float aim = smoothstep(0.6, 1.0, energy) + F.stretch;     // the energy turning directional (through the final count)
    float s = F.stretch;
    float3 acc = float3(0.0, 0.0, 0.0);
    for (int L = 0; L < 3; L++)
    {
        float fl = float(L);
        float on = saturate((energy - 0.25 * fl) / 0.2);          // layers join as the energy builds (one per count)
        if (on <= 0.0)
            continue;
        float R = FIELD_HULL * (lerp(0.90 + 0.06 * fl, 0.94 + 0.035 * fl, F.slip) + 0.25 * F.near) + lerp(0.035, 0.02, F.slip) * (1.0 + fl) * (1.0 - energy);
        // Launch: the shells stretch back along the hull and off the stern, their bow end held (no ballooning outwards).
        float zs = (1.0 + 1.5 * s) * R;
        float3 os = float3(o.xy / R, (o.z + 1.5 * s * R) / zs);
        float3 ds = float3(d.xy / R, d.z / zs);
        float A = dot(ds, ds), B = dot(os, ds);
        float disc = B * B - A * (dot(os, os) - 1.0);
        if (disc <= 0.0)
            continue;
        float sq = sqrt(disc);
        for (int h = 0; h < 2; h++)
        {
            float t = (-B + (h == 0 ? -sq : sq)) / A;
            if (t < 0.3 || t > tScene)
                continue;
            float3 q = o + d * t;
            float3 nrm = normalize(os + ds * t);
            float cosI = abs(dot(dn, nrm));
            float limb = smoothstep(0.12, 0.55, cosI);
            // One rigid swirl round the axis and a drift towards the stern: shapes travel, they do not boil.
            float swirl = (0.12 + 0.05 * fl) * F.time + 0.4 * energy + 0.8 * energy * energy;   // one sense: a readable direction
            float cw = cos(swirl), sw = sin(swirl);
            float2 xy = float2(q.x * cw - q.y * sw, q.x * sw + q.y * cw);
            float k = 6.0 + 2.0 * fl;
            // Slipstream: a calmer speed-up (the final count tightens and aligns, it does not race).
            float zk = (q.z * k) / (1.0 + 0.8 * energy + 3.2 * aim) + F.time * (0.30 + 0.12 * fl)
                + lerp(1.5, 0.7, F.slip) * energy * energy + 2.5 * s + lerp(1.2, 0.6, F.slip) * aim;
            float n1 = FieldNoise(float3(xy * k, FieldWrap(zk)) + fl * 13.1);
            float segment = smoothstep(-0.05, 0.35, FieldNoise(float3(xy * k * 1.6, FieldWrap(zk * 1.6)) + fl * 7.9 + 31.0));   // short strands
            float cover = smoothstep(-0.15, 0.25, FieldNoise(float3(xy * 1.5, FieldWrap(q.z * 1.5 + F.time * 0.1)) + fl * 5.0) + 0.6 * energy - 0.12);
            float fw = t * pixelAngle / b * k * 1.5 / max(cosI, 0.3);
            float w0 = lerp(0.022, 0.014, F.slip);                    // Slipstream: thinner strands ...
            float wid = max(w0, fw);
            float fil = sqrt(w0 / wid) * exp(-n1 * n1 / (wid * wid));
            float halo = exp(-n1 * n1 / lerp(0.018, 0.008, F.slip)) * lerp(1.0, 0.45, F.slip);   // ... with a tighter, fainter glow
            float hug = exp(-max(tScene - t, 0.0) / (0.12 * b));   // the hull just behind
            float gain = FieldCameraFade(F, t, b) * on * limb * cover * segment * (0.8 - 0.15 * fl) * (lerp(0.3, 0.12, F.slip) + 1.2 * hug);   // energy on the hull, faint in open space
            acc += gain * (haloColor * halo * 0.7 + filColor * fil * lerp(2.6, 3.2, F.slip) + coreColor * fil * fil * fil * lerp(0.6, 0.9, F.slip));
        }
    }
    return acc * pow(max(energy, 0.0001), 0.7) * (0.75 + 0.25 * F.pulse) * (1.0 - 0.5 * F.near);
}
