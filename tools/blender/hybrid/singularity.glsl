// Contained singularity, ray marched in a proxy sphere (R = .42 m; the inner ring never comes closer than .435 m). It is a volume, not a picture:
// a twisted accretion flow whose plane turns with radius, field arcs and haze round a dark well that bends the machine behind it.
// Inputs are only what an SE2 SafeZoneField HLSL material has: camera, scene colour, scene depth, one accumulated phase + four 0..1 channels.
#define PI 3.14159265
#define RB .42
vec4 P(int i) { return texelFetch(params, ivec2(i, 0), 0); }
float ph, form, fall, act, fill_; vec3 ro_, fw_, rt_, up_; float tanh_, ortho_, asp_; vec2 res_;
// integer lattice hash (as in the approved travel shaders): no sin or fract of large numbers, identical on every GPU
float hash(ivec3 i) { uint h = uint(i.x) * 374761393u + uint(i.y) * 668265263u + uint(i.z) * 2246822519u; h = (h ^ (h >> 15)) * 2246822519u; h = (h ^ (h >> 13)) * 3266489917u; h ^= h >> 16; return float(h & 65535u) / 65535.0; }
float vn(vec3 x) { vec3 fl = floor(x), f = x - fl; ivec3 i = ivec3(fl); f = f * f * f * (f * (f * 6.0 - 15.0) + 10.0);
  return mix(mix(mix(hash(i), hash(i + ivec3(1,0,0)), f.x), mix(hash(i + ivec3(0,1,0)), hash(i + ivec3(1,1,0)), f.x), f.y),
             mix(mix(hash(i + ivec3(0,0,1)), hash(i + ivec3(1,0,1)), f.x), mix(hash(i + ivec3(0,1,1)), hash(i + ivec3(1,1,1)), f.x), f.y), f.z); }
const vec3 DEEP = vec3(.012, .036, .22), BLUE = vec3(.030, .17, .95), CYAN = vec3(.10, .56, 1.0), ICE = vec3(.62, .87, 1.0), VIOL = vec3(.15, .085, .72);
vec2 project(vec3 p) { vec3 d = p - ro_; float z = dot(d, fw_); vec2 q = vec2(dot(d, rt_), dot(d, up_) / asp_); q /= ortho_ > 0.0 ? ortho_ * .5 : max(z, .01) * tanh_; return q * .5 + .5; }
// scene colour where the bent ray lands. The bend counts only over the free distance behind the core (near rings barely shift, the room behind does), and
// a sample that would fall on something nearer is faded out by depth, so rings never appear twice or tear.
float nearest(vec2 q, vec2 e) { return min(min(texture(depthTex, q + e).r, texture(depthTex, q - e).r), min(texture(depthTex, q + vec2(e.x, -e.y)).r, texture(depthTex, q + vec2(-e.x, e.y)).r)); }
vec3 behind(vec3 p, vec3 d, vec3 v0, vec2 uv) {
  float ze = dot(p - ro_, fw_), z0 = min(nearest(uv, 3.0 / res_), nearest(uv, 9.0 / res_)), free = clamp(z0 - ze, 0.0, 1.2); vec2 u0 = project(p + v0 * free), q = uv + project(p + d * free) - u0;
  q = mix(uv, q, smoothstep(0.0, .05, min(min(q.x, q.y), min(1.0 - q.x, 1.0 - q.y)))); float z1 = min(nearest(q, 3.0 / res_), nearest(q, 9.0 / res_));
  return texture(sceneTex, mix(uv, q, smoothstep(.45, .85, min(z1 - ze, 1.2) / max(free, .05)))).rgb; }

vec3 core(vec3 p, vec3 v, vec2 uv, float jit, float px) {
  float gone = smoothstep(0.0, 1.0, fall), born = smoothstep(0.0, 1.0, form), well = smoothstep(.45, 1.0, form) * (1.0 - smoothstep(.25, .85, fall));
  float rs = .055 * well * (1.0 + .06 * act + .02 * sin(ph * 1.13)), h2 = dot(cross(p, v), cross(p, v)), T = 1.0, s = 0.0; vec3 C = vec3(0), v0 = v;
  // inner and outer flow planes: about 65 degrees apart, each precessing at its own pace; K lies in both, so the azimuth is continuous through the twist
  vec3 n1 = normalize(vec3(.55 + .16 * sin(ph * .27), -.50 + .18 * sin(ph * .21 + 2.0), .80)), n2 = normalize(vec3(-.62 + .20 * sin(ph * .17 + .7), .42 + .16 * sin(ph * .19), .78)), K = normalize(cross(n1, n2));
  float rin = max(rs * 1.6, .012 + .05 * (1.0 - gone) * (1.0 - well)), rout = mix(.41, .375 + .025 * act, born) * mix(1.0, .16, gone), dens = born * (1.0 - .35 * gone) * (.74 + .22 * fill_ + .64 * act);
  dens *= 1.0 + .07 * sin(ph * 1.13) + .05 * sin(ph * 1.87 + 1.0); dens *= 1.0 - smoothstep(.80, .99, fall); float aw = max(.0030, px * 1.2), hr = .15 * mix(1.0, .25, gone);
  // field arcs: dipole lines about a slowly tumbling axis; each swells and dies over several seconds, never a flash
  vec3 m = normalize(vec3(.35 * sin(ph * .067), .45 * cos(ph * .053), 1.0)), mu = normalize(cross(m, vec3(.2, 1, 0))), mv = cross(m, mu); vec4 aL, aF, aI;
  for (int i = 0; i < 4; i++) { float k = float(i); aL[i] = .235 + .032 * k + .012 * sin(ph * .21 + k * 2.3); aF[i] = k * 1.71 + ph * (.045 + .012 * k) * (i % 2 == 0 ? 1.0 : -1.0);
    aI[i] = smoothstep(.28 - .30 * act, .95, .5 + .5 * sin(ph * (.31 + .043 * k) + k * 1.9)) * (.55 + .6 * act + .35 * (1.0 - fill_)); } aI *= smoothstep(.30, .75, form) * (1.0 - smoothstep(.35, .85, fall));
  for (int i = 0; i < 160; i++) {
    float r = length(p); if (s > 0.0 && r > RB) break; if (r < rs * .82 || T < .012) { T = 0.0; break; }
    float tw = smoothstep(.07, .34, r); vec3 n = normalize(mix(n1, n2, tw)), B = cross(n, K); float ang = atan(dot(p, B), dot(p, K));
    float h = dot(p, n) - r * (.10 * sin(ang * 2.0 - ph * .37 + r * 13.0) + .05 * sin(ang * 3.0 + ph * .29)), rr = sqrt(max(r * r - h * h, 1e-6)), H = (.003 + rr * mix(.075, .125, smoothstep(.10, .28, rr))) * mix(1.7, 1.0, born) * mix(1.0, .6, gone);
    float env = 1.0 - r * r / (RB * RB); env = env * smoothstep(0.0, .45, env);
    float ds = clamp(.20 * abs(h) + .0034 + .011 * rr, .0036, .026); ds = min(ds, .0022 + .046 * r + .16 * max(r - .16, 0.0)) * (i == 0 ? jit : .86 + .28 * fract(jit * 1.6667 + float(i) * .618034));      // uneven steps: no contour lines in thin plasma; fixed per pixel, so nothing crawls
    vec4 dd = vec4(1), run = vec4(0); for (int k = 0; k < 4; k++) if (aI[k] > .004) {      // squared distance to dipole line L = r / sin^2, azimuth F; the step shortens before it
      float z = dot(p, m), st2 = max(1.0 - z * z / (r * r), 1e-3), dl = r - aL[k] * st2 * (1.0 + .05 * sin(z * 34.0 + ph * .9 + float(k)));
      float f = atan(dot(p, mv), dot(p, mu)) - aF[k] - .16 * sin(z * 15.0 - ph * .6 + float(k) * 2.0); f -= 2.0 * PI * floor(f / (2.0 * PI) + .5); f *= r * sqrt(st2);
      dd[k] = dl * dl / (1.0 + 3.0 * z * z / (r * r)) + f * f; run[k] = .35 + .65 * pow(.5 + .5 * sin(z * 2.64 / aL[k] - ph * 1.25 + float(k) * 2.1), 3.0); ds = min(ds, .42 * sqrt(dd[k]) + aw * .55); }
    float win = smoothstep(.36, .12, r); v += -.34 * rs * h2 * p / (r * r * r * r * r) * win * ds; vec3 vd = normalize(v);
    float clear = 1.0 - .80 * well * smoothstep(rs * 2.0, rs * .9, length(cross(p, v0))) * smoothstep(.02, -.05, dot(p, v0));      // plasma thins where it passes in front of the well: the centre stays dark from every side
    float q = h / H, prof = clear * smoothstep(rin, rin * 1.7, rr) * smoothstep(rout, rout * .55, rr) * exp(-q * q) * env;
    if (prof > .006) {      // two crossfaded advections of one noise field: shear forever without winding up, contrast kept through the crossfade
      float om = .115 / (rr * sqrt(rr) * 5.0 + .055), fx = fract(ph * .11), fy = fract(ph * .11 + .5), wa = 1.0 - abs(2.0 * fx - 1.0), wb = 1.0 - wa, nrm = 1.0 / sqrt(wa * wa + wb * wb); float lr = log(rr + .075);
      // the whole flow circulates; the inner parts run ahead of it
      float turn = ang - ph * .62, A1 = turn - om * (fx - .5) * 11.0, A2 = turn - om * (fy - .5) * 11.0 + 2.1; vec3 up1 = vec3(0, 0, lr * 7.0 + h * 13.0 - ph * .10);
      vec3 q1 = vec3(cos(A1), sin(A1), 0) * 1.9 + up1, q2 = vec3(cos(A2), sin(A2), 0) * 1.9 + up1 + 17.0;
      float a = (vn(q1) * wa + vn(q2) * wb - .5) * nrm, b = (vn(q1 * vec3(1.8, 1.8, 2.5) + a * 1.4 + 5.0) * wa + vn(q2 * vec3(1.8, 1.8, 2.5) + a * 1.4 + 5.0) * wb - .5) * nrm, c = (vn(q1 * vec3(3.0, 3.0, 6.4) + b * 1.8) * wa + vn(q2 * vec3(3.0, 3.0, 6.4) + b * 1.8) * wb - .5) * nrm;
      float arm = .5 + .5 * sin(turn * 2.0 + lr * 4.2 + a * 3.0 + .9 * sin(turn)), body = smoothstep(-.20, .34, a * .9 + b * .55 + (arm - .5) * .42), fine = exp(-pow((b * .8 + c * .55) / (.10 + 9.0 * px), 2.0)) * smoothstep(-.25, .25, a + (arm - .5) * .4);
      float hot = 1.0 - smoothstep(rin, rin + hr, rr), d = prof * dens * (.02 + .75 * body * body + 1.55 * fine * (.30 + .70 * body));
      vec3 tang = cross(n, p) / max(rr, .01); float beam = 1.0 + .55 * dot(tang, -vd); beam *= beam;
      vec3 col = mix(mix(DEEP, BLUE, body), CYAN, clamp(fine * .62 + hot * .55, 0.0, 1.0)); col = mix(col, ICE, clamp(hot * hot * (.25 + .55 * fine) * (1.0 - .7 * gone) + .16 * fine * act, 0.0, .72)); col = mix(col, VIOL, .38 * smoothstep(.45, 1.0, rr / rout) * (1.0 - fine));
      C += T * col * d * beam * ds * (27.0 + 27.0 * hot * hot); T *= exp(-d * ds * 15.0);
    }
    { vec4 g = aI * run * (.0030 / aw * exp(-dd / (aw * aw)) * 62.0 + 3.0 * exp(-dd / 2.6e-4)); float ga = g.x + g.y + g.z + g.w, hi = dot(g, run) / max(ga, 1e-4);      // wider than a pixel only by getting dimmer
      C += T * mix(BLUE, CYAN, .35 + .6 * hi) * ga * env * ds * smoothstep(rs * 1.2, rs * 2.6, r); }
    // haze: thin, uneven, gone before the proxy ends, so there is no shell to see; during start-up it is the first sign of the anomaly
    float hz = vn(p * 9.0 + vec3(ph * .13, -ph * .11, ph * .17)) * .65 + vn(p * 21.0 - ph * .15) * .35; hz = smoothstep(.34, .78, hz);
    C += T * mix(DEEP, BLUE, .30 + .5 * hz) * hz * env * ds * exp(-r / mix(.20, .14, born)) * mix(1.0, smoothstep(.02, .16, r), well) * (1.25 + .9 * act + 3.2 * born * (1.0 - born) * 4.0) * smoothstep(0.0, .18, form) * (1.0 - smoothstep(.7, 1.0, fall));
    T *= exp(-(smoothstep(rs * 1.62, rs * .95, r) * 80.0 + 3.4 * env * env * exp(-r / .15)) * well * ds);      // the well swallows light over a soft depth: no ball outline
    p += vd * ds; s += ds;
  }
  vec3 vd = normalize(v), bg = T > .003 ? behind(p, vd, v0, uv) : vec3(0);
  return C + bg * T;
}
void main() {
  res_ = P(0).xy; asp_ = P(0).w; ro_ = P(1).xyz; ortho_ = P(1).w; fw_ = P(2).xyz; tanh_ = P(2).w; rt_ = P(3).xyz; up_ = P(4).xyz; ph = P(3).w; form = P(5).x; fall = P(5).y; act = P(5).z; fill_ = P(5).w; vec3 ctr = P(6).xyz;
  vec2 uv = gl_FragCoord.xy / res_, n = uv * 2.0 - 1.0; n.y *= asp_; vec3 bg = texture(sceneTex, uv).rgb; float z = texture(depthTex, uv).r; outc = vec4(bg, 1.0); if (form < .001 || fall > .999) return;
  vec3 rd, ro; if (ortho_ > 0.0) { ro = ro_ + (rt_ * n.x + up_ * n.y) * ortho_ * .5; rd = fw_; } else { ro = ro_; rd = normalize(fw_ + (rt_ * n.x + up_ * n.y) * tanh_); }
  vec3 p = ro - ctr; float b = dot(p, rd), D = b * b - dot(p, p) + RB * RB; if (D <= 0.0) return; D = sqrt(D); float t0 = -b - D, cz = dot(rd, fw_), zc = t0 * cz; if (z < zc + .02) return;
  float jit = .4 + .6 * fract(52.9829189 * fract(dot(gl_FragCoord.xy, vec2(.06711056, .00583715)))), px = ortho_ > 0.0 ? ortho_ / res_.x : 2.0 * tanh_ * (-b) / res_.x; ro_ -= ctr;
  outc = vec4(mix(bg, max(core(p + rd * t0, rd, uv, jit, px), 0.0), smoothstep(0.0, .14, D)), 1.0);
}
