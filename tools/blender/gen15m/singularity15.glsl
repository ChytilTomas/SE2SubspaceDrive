// The 5 m generator's singularity: the approved 2.5 m core (tools/blender/hybrid/singularity.glsl) in its own unit space (proxy radius .42), enlarged by P(6).w.
// More power is shown by structure, not brightness: extra plasma sheets in crossed, counter-turning planes, eight field arcs instead of four, finer
// filaments, a larger well, and streams that leave the machine's poles and wind into the core. kind: 0 Heavy Stator, 1 Gravitational Nexus, 2 Advanced Containment,
// 3 the approved 2.5 m core itself. 1.5 m generator: 4 Axial Stator, 5 Magnetic Cage, 6 Axial Cartridge: a tightly wrapped flow round a relatively larger
// well, one fine counter-turning cyan sheet, field arcs strung between the two opposing poles, and streams that spiral in from the electromagnets. 7: the cartridge with its glass chamber:
// more cyan-white, one filament from each of the twelve emitters (they turn with the rotors: P(7).zw), the ray first bent by the glass wall, and light and coverage
// returned apart (premultiplied), because the game blends core and glass by weighted, order-independent transparency. Same inputs as before: camera, scene colour, scene depth, one phase and four 0..1 channels.
#define PI 3.14159265
#define RB .42
vec4 P(int i) { return texelFetch(params, ivec2(i, 0), 0); }
float K_, kind_, RX = RB, shift_ = 0.0, zs_ = 1e9; float ph, form, fall, act, fill_; vec3 ro_, fw_, rt_, up_; float tanh_, ortho_, asp_; vec2 res_;
// integer lattice hash (as in the approved travel shaders): no sin or fract of large numbers, identical on every GPU
float hash(ivec3 i) { uint h = uint(i.x) * 374761393u + uint(i.y) * 668265263u + uint(i.z) * 2246822519u; h = (h ^ (h >> 15)) * 2246822519u; h = (h ^ (h >> 13)) * 3266489917u; h ^= h >> 16; return float(h & 65535u) / 65535.0; }
float vn(vec3 x) { vec3 fl = floor(x), f = x - fl; ivec3 i = ivec3(fl); f = f * f * f * (f * (f * 6.0 - 15.0) + 10.0);
  return mix(mix(mix(hash(i), hash(i + ivec3(1,0,0)), f.x), mix(hash(i + ivec3(0,1,0)), hash(i + ivec3(1,1,0)), f.x), f.y),
             mix(mix(hash(i + ivec3(0,0,1)), hash(i + ivec3(1,0,1)), f.x), mix(hash(i + ivec3(0,1,1)), hash(i + ivec3(1,1,1)), f.x), f.y), f.z); }
const vec3 DEEP = vec3(.012, .036, .22), BLUE = vec3(.030, .17, .95), CYAN = vec3(.10, .56, 1.0), ICE = vec3(.62, .87, 1.0), VIOL = vec3(.15, .085, .72);
vec2 project(vec3 p) { vec3 d = p - ro_; float z = dot(d, fw_); vec2 q = vec2(dot(d, rt_), dot(d, up_) / asp_); q /= ortho_ > 0.0 ? ortho_ * .5 : max(z, .01) * tanh_; return q * .5 + .5; }
// scene colour where the bent ray lands. The bend counts only over the free distance behind the core (near rings barely shift, the room behind does), and
// a sample that would fall on something nearer is faded out by depth, so rings never appear twice or tear.
float nearest(vec2 q, vec2 e) { return 1.0 / K_ * min(min(texture(depthTex, q + e).r, texture(depthTex, q - e).r), min(texture(depthTex, q + vec2(e.x, -e.y)).r, texture(depthTex, q + vec2(-e.x, e.y)).r)); }
vec3 behind(vec3 p, vec3 d, vec3 v0, vec2 uv) {
  float lim = kind_ > 3.5 ? .28 : 1.2, ze = dot(p - ro_, fw_), z0 = min(nearest(uv, 3.0 / res_), nearest(uv, 9.0 / res_)), free = clamp(z0 - ze, 0.0, lim); vec2 u0 = project(p + v0 * free), q = uv + project(p + d * free) - u0;
  q = mix(uv, q, smoothstep(0.0, .05, min(min(q.x, q.y), min(1.0 - q.x, 1.0 - q.y)))); float z1 = min(nearest(q, 3.0 / res_), nearest(q, 9.0 / res_));
  q = mix(uv, q, smoothstep(.45, .85, min(z1 - ze, lim) / max(free, .05))); shift_ = smoothstep(.15, 1.0, length((q - uv) * res_)); return texture(sceneTex, q).rgb; }

// geometry of one plasma sheet: normal, azimuth, height over the warped plane, radius in the plane, thickness
struct Sheet { vec3 n; float ang, h, rr, H; };
Sheet sheet(vec3 p, float r, vec3 n, vec3 K, float born, float gone, float thick, float dir) {
  Sheet s; s.n = n; vec3 B = cross(n, K); s.ang = atan(dot(p, B), dot(p, K)) * dir; s.h = dot(p, n) - r * (.10 * sin(s.ang * 2.0 - ph * .37 + r * 13.0) + .05 * sin(s.ang * 3.0 + ph * .29));
  s.rr = sqrt(max(r * r - s.h * s.h, 1e-6)); s.H = (.003 + s.rr * mix(.075, .125, smoothstep(.10, .28, s.rr))) * mix(1.7, 1.0, born) * mix(1.0, .6, gone) * thick; return s; }
// light and density of a sheet: two crossfaded advections of one noise field, as in the approved core, with one finer octave
vec4 plasma(Sheet s, float r, vec3 p, vec3 vd, float prof, float dens, float rin, float rout, float hr, float px, float gone, float seed, float violet, float speed, float dir) {      // speed doubles as the grain: outer sheets (below .6) get long filaments
  float om = .115 / (s.rr * sqrt(s.rr) * 5.0 + .055), fx = fract(ph * .11 + seed * .37), fy = fract(fx + .5), wa = 1.0 - abs(2.0 * fx - 1.0), wb = 1.0 - wa, nrm = 1.0 / sqrt(wa * wa + wb * wb), lr = log(s.rr + .075);
  float turn = s.ang - ph * speed, A1 = turn - om * (fx - .5) * 11.0, A2 = turn - om * (fy - .5) * 11.0 + 2.1; vec3 up1 = vec3(0, 0, lr * 7.0 + s.h * 13.0 - ph * .10 + seed * 31.0);
  float gr = speed > .6 ? 1.9 : .95; vec3 q1 = vec3(cos(A1), sin(A1), 0) * gr + up1, q2 = vec3(cos(A2), sin(A2), 0) * gr + up1 + 17.0;
  float a = (vn(q1) * wa + vn(q2) * wb - .5) * nrm, b = (vn(q1 * vec3(1.8, 1.8, 2.5) + a * 1.4 + 5.0) * wa + vn(q2 * vec3(1.8, 1.8, 2.5) + a * 1.4 + 5.0) * wb - .5) * nrm, c = (vn(q1 * vec3(3.0, 3.0, 6.4) + b * 1.8) * wa + vn(q2 * vec3(3.0, 3.0, 6.4) + b * 1.8) * wb - .5) * nrm;
  float e = (vn(q1 * vec3(6.2, 6.2, 13.0) + c * 2.2 + 9.0) * wa + vn(q2 * vec3(6.2, 6.2, 13.0) + c * 2.2 + 9.0) * wb - .5) * nrm;
  float arm = .5 + .5 * sin(turn * 2.0 + lr * 4.2 + a * 3.0 + .9 * sin(turn)), body = smoothstep(-.20, .34, a * .9 + b * .55 + (arm - .5) * .42), fine = exp(-pow((b * .8 + c * .55 + e * .16) / (.075 + 9.0 * px), 2.0)) * smoothstep(-.25, .25, a + (arm - .5) * .4), hair = exp(-pow((c * .7 + e * .55) / (.060 + 12.0 * px), 2.0)) * smoothstep(-.10, .30, b + (arm - .5) * .5);
  float hot = 1.0 - smoothstep(rin, rin + hr, s.rr), d = prof * dens * (.02 + .66 * body * body + 1.45 * fine * (.30 + .70 * body) + .75 * hair * body);
  vec3 tang = cross(s.n, p) * dir / max(s.rr, .01); float beam = 1.0 + .55 * dot(tang, -vd); beam *= beam;
  vec3 col = mix(mix(DEEP, BLUE, body), CYAN, clamp(fine * .58 + hair * .22 + hot * .55, 0.0, 1.0)); col = mix(col, ICE, clamp(hot * hot * (.25 + .55 * fine) * (1.0 - .7 * gone) + (.16 * fine + .10 * hair) * act, 0.0, .72));
  col = mix(col, VIOL * 1.25, clamp(.38 * smoothstep(.45, 1.0, s.rr / rout) * (1.0 - fine) + violet * (1.0 - .75 * fine), 0.0, 1.0)); return vec4(col * beam * (27.0 + 27.0 * hot * hot), d); }
// C: the two flat plasma tails of a minimum-field trap, spread level in front and upright at the back, streaked along the flow into the core
float fan(vec3 p, float r, out float off) {
  float k = 1.0 - r / RB, tw = .8 * (2.6 * k * sqrt(max(k, 0.0))), c = cos(tw), s = sin(tw); vec2 u = mat2(c, s, -s, c) * p.xz; if (p.y > 0.0) u = u.yx; off = u.y; float a = atan(u.x, abs(p.y)), sd = p.y > 0.0 ? 7.0 : 0.0, w = .006 + .040 * r;
  float n = vn(vec3(a * 7.0, r * 6.0 + ph * .85, sd)), l = vn(vec3(a * 30.0 + n * 2.0, r * 4.5 + ph * 1.05, sd + 3.0)), m = vn(vec3(a * 63.0 + n * 3.0, r * 6.0 + ph * 1.45, sd + 5.0));
  float f = .10 * smoothstep(.30, .75, n) + smoothstep(.25, .65, n) * (.85 * exp(-pow((l - .5) / .055, 2.0)) + .55 * exp(-pow((m - .5) / .07, 2.0)));
  return f * exp(-u.y * u.y / (w * w)) * smoothstep(.95, .25, abs(a) + .5 * (n - .5)) * smoothstep(.09, .17, r) * smoothstep(RB, .27, r + .10 * (l - .5)); }
float wrap(float a, float p) { return a - p * floor(a / p + .5); }
// streams from the machine's poles: x = squared distance to the nearest one, y = brightness along it, z = its number
vec3 stream(vec3 p, float r) {
  float k = 1.0 - r / RB, tw = 2.6 * k * sqrt(max(k, 0.0)) + .05 * sin(r * 40.0 - ph * 1.1), a, e, id, w; vec3 q = p;
  if (kind_ < .5) { q = vec3(p.x, p.z, p.y); a = atan(q.y, q.x) - tw; w = .7853982; id = floor((a - .19635) / w + .5); a = wrap(a - .19635, w); e = asin(clamp(q.z / r, -1.0, 1.0)); id = mod(id, 8.0) + (e > 0.0 ? 8.0 : 0.0); e = abs(e) - .56 * smoothstep(.10, .30, r); a *= cos(.56); }
  else if (kind_ > 4.5 && kind_ < 5.5) {      // eight magnets on the cube diagonals
    float t2 = tw * .45, c = cos(t2), s = sin(t2); vec3 u = vec3(c * p.x + s * p.y, c * p.y - s * p.x, p.z), g = sign(u); id = dot(max(g, 0.0), vec3(1, 2, 4)); u = abs(u) / r; a = (u.x - u.y) * .7071; e = u.z * .8165 - (u.x + u.y) * .40825; }
  else if (kind_ > 6.5) {      // from the electrode of each emitter on both rotors, wound the way the rotor turns
    float sg = p.z < 0.0 ? -1.0 : 1.0, t0 = mix(.62, .9791, smoothstep(.12, .37, r)); w = PI / 3.0; a = atan(p.y * sg, p.x) - (tw - .05 * sin(r * 40.0 - ph * 1.1)) * .80 - .05 * sin(r * 17.0 - ph * .8) * smoothstep(.43, .36, r) - (sg > 0.0 ? P(7).z : P(7).w); id = mod(floor(a / w + .5), 6.0); a = wrap(a, w) * sin(t0); e = acos(clamp(abs(p.z) / r, 0.0, 1.0)) - t0;
    a += .035 * sin(r * 31.0 + ph * 1.9 + id * 2.1) * smoothstep(.438, .40, r); id += sg > 0.0 ? 7.0 : 0.0; }
  else if (kind_ > 3.5) {      // n strands on a funnel round each pole of the main axis
    float n = kind_ > 5.5 ? 5.0 : 3.0, sg = p.z < 0.0 ? -1.0 : 1.0, th = acos(clamp(abs(p.z) / r, 0.0, 1.0)), t0 = kind_ > 5.5 ? mix(.62, .98, smoothstep(.12, .36, r)) : mix(.62, .27, smoothstep(.12, .40, r));
    w = 2.0 * PI / n; a = atan(p.y * sg, p.x) - tw * 1.25 - ph * .16; id = mod(floor(a / w + .5), n) + (sg > 0.0 ? 7.0 : 0.0); a = wrap(a, w) * sin(t0); e = th - t0; }
  else if (kind_ < 1.5) { a = atan(p.y, p.x) - tw; w = 1.0471976; id = floor((a - .7853982) / w + .5); a = wrap(a - .7853982, w); e = asin(clamp(p.z / r, -1.0, 1.0)); id = mod(id, 6.0) + (e > 0.0 ? 6.0 : 0.0); e = abs(e) - .9076 * smoothstep(.06, .26, r); a *= .616; }
  else { float c = cos(tw * .8), s = sin(tw * .8); vec2 u = mat2(c, s, -s, c) * p.xz; if (p.y > 0.0) u = u.yx; a = atan(u.x, abs(p.y)); e = asin(clamp(u.y / r, -1.0, 1.0)); w = .30 * smoothstep(.02, .30, r) + .05; id = clamp(floor(a / w + .5), -2.0, 2.0); a -= id * w; id += p.y > 0.0 ? 9.0 : 3.0; }
  float g = .5 + .5 * sin(ph * (.42 + .07 * mod(id, 3.0)) + id * 2.39), f = .40 + .60 * pow(.5 + .5 * sin(r * 46.0 + ph * 2.1 + id * 1.7), 3.0);
  if (kind_ > 6.5) return vec3((a * a + e * e) * r * r, mix(.55, 1.0, f) * max(smoothstep(.20 - .25 * act, .85, g + .15), .30) * smoothstep(.4385, .4365, r) * smoothstep(.085, .16, r) * (.78 + 1.5 * smoothstep(.39, .436, r)), id);
  return vec3((a * a + e * e) * r * r, f * smoothstep(.20 - .25 * act, .85, g + .15) * smoothstep(RB, RB - .035, r) * smoothstep(.085, .16, r), id); }

vec4 core(vec3 p, vec3 v, vec2 uv, float jit, float px, float edge) {
  bool big = kind_ < 2.5, small = kind_ > 3.5; float gone = smoothstep(0.0, 1.0, fall), born = smoothstep(0.0, 1.0, form), well = smoothstep(.45, 1.0, form) * (1.0 - smoothstep(.25, .85, fall));
  float rs = (big ? .073 : small ? .074 : .055) * well * (1.0 + .06 * act + .02 * sin(ph * 1.13)), h2 = dot(cross(p, v), cross(p, v)), T = 1.0, s = 0.0; vec3 C = vec3(0), v0 = v;
  float pk = big ? kind_ * 5.0 : small ? (kind_ - 4.0) * 4.3 : 0.0; vec3 n1 = normalize(vec3(.55 + .16 * sin(ph * .27 + pk), (kind_ == 1.0 ? -.72 : -.50) + .18 * sin(ph * .21 + 2.0 + pk), kind_ == 1.0 ? .45 : .80)), n2 = normalize(vec3(-.62 + .20 * sin(ph * .17 + .7 + pk), .42 + .16 * sin(ph * .19 + pk), .78)), K = normalize(cross(n1, n2));
  // the outer sheets: thin, violet-blue, against the main flow; the Nexus has two, the others one
  vec3 n3 = normalize(kind_ == 1.0 ? vec3(.62, .30 + .14 * sin(ph * .13), .72 + .16 * sin(ph * .11 + 1.0)) : vec3(.80, .52 + .14 * sin(ph * .13), .22 + .16 * sin(ph * .11 + 1.0))), k3 = normalize(cross(n3, vec3(0, .1, 1))), n4 = normalize(kind_ == 1.0 ? vec3(-.80 + .12 * sin(ph * .15), .34, .50) : vec3(.10, .62 + .14 * sin(ph * .15), -.76)), k4 = normalize(cross(n4, vec3(1, 0, .1)));
  float rin = max(rs * 1.6, .012 + .05 * (1.0 - gone) * (1.0 - well)), rout = mix(.41, (small ? .372 : .375) + .025 * act, born) * mix(1.0, .16, gone), dens = born * (1.0 - .35 * gone) * (.74 + .22 * fill_ + .64 * act);
  if (small) dens *= 1.5; dens *= 1.0 + .07 * sin(ph * 1.13) + .05 * sin(ph * 1.87 + 1.0); dens *= 1.0 - smoothstep(.80, .99, fall); float aw = max(big ? .0021 : small ? .0026 : .0030, px * 1.2), hr = .15 * mix(1.0, .25, gone), outer = big || small ? smoothstep(.35, .9, form) * (1.0 - smoothstep(.15, .7, fall)) : 0.0;
  vec3 m = normalize(vec3((small ? .10 : .35) * sin(ph * .067), (small ? .12 : .45) * cos(ph * .053), 1.0)), mu = normalize(cross(m, vec3(.2, 1, 0))), mv = cross(m, mu), m2 = normalize(vec3(1.0, .30 * sin(ph * .059), .38 * cos(ph * .047))), mu2 = normalize(cross(m2, vec3(0, .2, 1))), mv2 = cross(m2, mu2); vec4 aL, aF, aI, bI;
  for (int i = 0; i < 4; i++) { float k = float(i); aL[i] = .235 + .032 * k + .012 * sin(ph * .21 + k * 2.3); aF[i] = k * 1.71 + ph * (.045 + .012 * k) * (i % 2 == 0 ? 1.0 : -1.0);
    aI[i] = smoothstep(.28 - .30 * act, .95, .5 + .5 * sin(ph * (.31 + .043 * k) + k * 1.9)) * (.55 + .6 * act + .35 * (1.0 - fill_)); bI[i] = big ? smoothstep(.34 - .30 * act, .95, .5 + .5 * sin(ph * (.27 + .039 * k) + k * 2.6 + 4.0)) * (.42 + .55 * act) : 0.0; } float fI = smoothstep(.30, .75, form) * (1.0 - smoothstep(.35, .85, fall)); aI *= fI; bI *= fI;
  int N = big ? 230 : small ? 190 : 160; float fs = big ? .72 : small ? .84 : 1.0, sI = outer * (small ? 3.2 : 1.0) * (.40 + .75 * act + .20 * (1.0 - fill_));
  for (int i = 0; i < N; i++) {
    float r = length(p); if (s > 0.0 && r > RX) break; if (kind_ > 6.5 && dot(p - ro_, fw_) > zs_) break; if (r < rs * .82 || T < .012) { T = 0.0; break; }
    float env = max(1.0 - r * r / (RB * RB), 0.0); env = env * smoothstep(0.0, .45, env); vec3 n = normalize(mix(n1, n2, smoothstep(.07, .34, r))); Sheet a = sheet(p, r, n, K, born, gone, 1.0, 1.0), b, c; float hm = abs(a.h);
    if (small) { b = sheet(p, r, n3, k3, born, gone, .40, -1.0); hm = min(hm, abs(b.h) + .3 * smoothstep(.13, .07, r)); }
    if (big) { b = sheet(p, r, n3, k3, born, gone, .52, -1.0); hm = min(hm, abs(b.h) + .3 * smoothstep(.20, .10, r)); if (kind_ < 1.5) { c = sheet(p, r, n4, k4, born, gone, .46, 1.0); hm = min(hm, abs(c.h) + .3 * smoothstep(.16, .08, r)); } }
    float ds = clamp(.20 * hm + .0034 + .011 * a.rr, .0036, .026) * fs; ds = min(ds, .0022 + .046 * r + .16 * max(r - .16, 0.0)) * (i == 0 ? jit : .86 + .28 * fract(jit * 1.6667 + float(i) * .618034));
    vec4 dd = vec4(1), run = vec4(0), de = vec4(1), rue = vec4(0); for (int g = 0; g < (big ? 8 : 4); g++) { int k = g & 3; bool o = g > 3; if ((o ? bI[k] : aI[k]) > .004) {
      vec3 M = o ? m2 : m; float z = dot(p, M), st2 = max(1.0 - z * z / (r * r), 1e-3), L = aL[k] + (o ? .022 : 0.0), dl = r - L * st2 * (1.0 + .05 * sin(z * 34.0 + ph * .9 + float(g)));
      float f = atan(dot(p, o ? mv2 : mv), dot(p, o ? mu2 : mu)) - aF[k] * (o ? -1.3 : 1.0) - .16 * sin(z * 15.0 - ph * .6 + float(g) * 2.0); f = wrap(f, 2.0 * PI) * r * sqrt(st2);
      float D2 = dl * dl / (1.0 + 3.0 * z * z / (r * r)) + f * f, R2 = .35 + .65 * pow(.5 + .5 * sin(z * 2.64 / L - ph * 1.25 + float(g) * 2.1), 3.0); if (o) { de[k] = D2; rue[k] = R2; } else { dd[k] = D2; run[k] = R2; } ds = min(ds, .42 * sqrt(D2) + aw * .55); } }
    vec3 st = vec3(1, 0, 0); if ((big || small) && sI > .004 && r > .08) { st = stream(p, r); if (st.y > .01) ds = min(ds, .42 * sqrt(st.x) + aw * .60); } float fo = 1.0, fd = 0.0; if (kind_ > 1.5 && big && outer > .003 && r > .08) { fd = fan(p, r, fo); ds = min(ds, .24 * abs(fo) + .0032 + .006 * r); }
    float win = smoothstep(.36, .12, r); v += -.34 * rs * h2 * p / (r * r * r * r * r) * win * ds; vec3 vd = normalize(v);
    float clear = 1.0 - .80 * well * smoothstep(rs * 2.0, rs * .9, length(cross(p, v0))) * smoothstep(.02, -.05, dot(p, v0));
    float q = a.h / a.H, prof = clear * smoothstep(rin, rin * 1.7, a.rr) * smoothstep(rout, rout * .55, a.rr) * exp(-q * q) * env;
    if (prof > .006) { vec4 e = plasma(a, r, p, vd, prof, dens, rin, rout, hr, px, gone, 0.0, 0.0, .62, 1.0); C += T * e.rgb * e.a * ds; T *= exp(-e.a * ds * 15.0); }
    if (outer > .003) {
      if (small) { q = b.h / b.H; prof = clear * smoothstep(.115, .160, b.rr) * smoothstep(.335, .235, b.rr) * exp(-q * q) * env * 1.45; if (prof > .008) { vec4 e = plasma(b, r, p, vd, prof, dens * outer * .85, .11, .33, .03, px, gone, 1.0, .06, .74, -1.0); C += T * mix(e.rgb, CYAN * dot(e.rgb, vec3(.35, .4, .5)), .35) * e.a * ds; T *= exp(-e.a * ds * 9.0); } }
      else { q = b.h / b.H; prof = clear * smoothstep(.150, .215, b.rr) * smoothstep(.405, .330, b.rr) * exp(-q * q) * env * (kind_ > 1.5 ? .55 : 1.35); if (prof > .008) { vec4 e = plasma(b, r, p, vd, prof, dens * outer * .80, .15, .40, .03, px, gone, 1.0, .46, .40, -1.0); C += T * e.rgb * e.a * ds; T *= exp(-e.a * ds * 9.0); } }
      if (kind_ < 1.5) { q = c.h / c.H; prof = clear * smoothstep(.125, .180, c.rr) * smoothstep(kind_ > .5 ? .395 : .325, kind_ > .5 ? .300 : .250, c.rr) * exp(-q * q) * env * 1.2; if (prof > .008) { vec4 e = plasma(c, r, p, vd, prof, dens * outer * .80, .11, .33, .03, px, gone, 2.0, .22, .52, 1.0); C += T * e.rgb * e.a * ds; T *= exp(-e.a * ds * 9.0); } }
      if (fd > .004) { float d = fd * outer * dens * clear; C += T * mix(mix(CYAN, mix(BLUE, VIOL * 1.4, .6), smoothstep(.16, .36, r)), ICE, .10 + .35 * smoothstep(.26, .10, r)) * d * 34.0 * ds; T *= exp(-d * ds * 7.0); }
      float sg = sI * clear * st.y * (.0028 / aw * exp(-st.x / (aw * aw * 1.4)) * 52.0 + 4.6 * exp(-st.x / 2.4e-4)); C += T * mix(mix(BLUE, small ? CYAN : VIOL * 1.3, .5 * smoothstep(.20, .40, r)), ICE, .20 + .55 * st.y * smoothstep(.34, .12, r)) * sg * ds; }
    { vec4 gn = vec4(.0030 / aw * 62.0), g = aI * run * (gn * exp(-dd / (aw * aw)) + 3.0 * exp(-dd / 2.6e-4)), gb = bI * rue * (gn * exp(-de / (aw * aw)) + 3.0 * exp(-de / 2.6e-4)); float ga = dot(g, vec4(1)), hi = dot(g, run) / max(ga, 1e-4), ge = dot(gb, vec4(1));
      C += T * (mix(BLUE, CYAN, .35 + .6 * hi) * ga + mix(VIOL * 1.3, CYAN, .30) * ge) * env * ds * smoothstep(rs * 1.2, rs * 2.6, r); }
    float hz = vn(p * 9.0 + vec3(ph * .13, -ph * .11, ph * .17)) * .65 + vn(p * 21.0 - ph * .15) * .35; hz = smoothstep(.34, .78, hz);
    C += T * mix(DEEP, BLUE, .30 + .5 * hz) * hz * env * ds * exp(-r / mix(.20, .14, born)) * mix(1.0, smoothstep(.02, .16, r), well) * (1.25 + .9 * act + 3.2 * born * (1.0 - born) * 4.0) * smoothstep(0.0, .18, form) * (1.0 - smoothstep(.7, 1.0, fall));
    T *= exp(-(smoothstep(rs * 1.62, rs * .95, r) * 80.0 + 3.4 * env * env * exp(-r / .15)) * well * ds);
    p += vd * ds; s += ds;
  }
  vec3 vd = normalize(v), bg = T > .003 ? behind(p, vd, v0, uv) : vec3(0);
  if (kind_ > 6.5) {      // as core5pixel.hlsl writes it: light + bent copy of the scene, premultiplied, and its coverage
    float l = dot(C, vec3(.30, .50, .20)); C = max(mix(C, vec3(.60, 1.04, 1.12) * l * 1.5, .24 + .26 * smoothstep(.25, 1.6, l)), 0.0) * edge; float copy = T * edge * shift_; return vec4(C + bg * copy, clamp(max(edge * (1.0 - T) + copy, dot(C, vec3(.3, .5, .2)) * .05), 0.0, 1.0)); }
  return vec4(mix(texture(sceneTex, uv).rgb, max(C + bg * T, 0.0), edge), 1.0);
}
// one pane of the chamber wall: into the glass at the outer face, out at the inner one (index 1.5); the ray leaves almost parallel, moved by a few millimetres
void pane(inout vec3 o, inout vec3 d) {
  o += d * max(-dot(o, d) - 2.0, 0.0);      // start near the chamber: the wall is thin, and a far camera leaves too few digits for it
  float R0 = .472 / K_, R1 = .458 / K_, a = dot(d.xy, d.xy), b = dot(o.xy, d.xy), D = b * b - a * (dot(o.xy, o.xy) - R0 * R0); if (dot(o.xy, o.xy) < R0 * R0 || D <= 0.0 || a < 1e-6) return;
  vec3 h = o + d * (-b - sqrt(D)) / a; if (abs(h.z) > .336 / K_ || dot(h - o, d) < 0.0) return; vec3 e = refract(d, vec3(h.xy / R0, 0), 1.0 / 1.5); a = dot(e.xy, e.xy); b = dot(h.xy, e.xy); D = b * b - a * (R0 * R0 - R1 * R1); if (D <= 0.0) return;
  h += e * (-b - sqrt(D)) / a; e = refract(e, vec3(h.xy / R1, 0), 1.5); if (dot(e, e) < .5) return; o = h - e * 4.0; d = e; }
void main() {
  res_ = P(0).xy; asp_ = P(0).w; ro_ = P(1).xyz; ortho_ = P(1).w; fw_ = P(2).xyz; tanh_ = P(2).w; rt_ = P(3).xyz; up_ = P(4).xyz; ph = P(3).w; form = P(5).x; fall = P(5).y; act = P(5).z; fill_ = P(5).w; vec3 ctr = P(6).xyz; K_ = P(6).w; kind_ = P(7).x; zs_ = texture(depthTex, gl_FragCoord.xy / res_).r / K_;
  vec2 uv = gl_FragCoord.xy / res_, n = uv * 2.0 - 1.0; n.y *= asp_; vec3 bg = texture(sceneTex, uv).rgb; float z = texture(depthTex, uv).r / K_; ro_ = (ro_ - ctr) / K_; ortho_ /= K_; outc = kind_ > 6.5 ? vec4(0) : vec4(bg, 1.0); if (kind_ > 6.5) RX = .455; if (form < .001 || fall > .999) return;
  vec3 rd, ro; if (ortho_ > 0.0) { ro = ro_ + (rt_ * n.x + up_ * n.y) * ortho_ * .5; rd = fw_; } else { ro = ro_; rd = normalize(fw_ + (rt_ * n.x + up_ * n.y) * tanh_); }
  if (P(7).y > .5) pane(ro, rd);
  vec3 p = ro; float b = dot(p, rd), D = b * b - dot(p, p) + RX * RX; if (D <= 0.0) return; D = sqrt(D); float t0 = -b - D, cz = dot(rd, fw_), zc = dot(ro + rd * t0 - ro_, fw_); if (z < zc + .02 / K_) return;
  float jit = .4 + .6 * fract(52.9829189 * fract(dot(gl_FragCoord.xy, vec2(.06711056, .00583715)))), px = ortho_ > 0.0 ? ortho_ / res_.x : 2.0 * tanh_ * dot(p - b * rd - ro_, fw_) / res_.x;
  outc = core(p + rd * t0, rd, uv, jit, px, smoothstep(0.0, .14, D));
}
