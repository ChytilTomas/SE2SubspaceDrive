// The game version of singularity5.glsl kind 2 (Advanced Containment), the source of mod/SubspaceDrive/Shaders/subspace/core5pixel.hlsl: the same picture for less
// than half the time (work is skipped where a feature cannot reach the sample, the outer sheet is not sheared, one octave less). comp.py uses it with SING=singularity5_game.glsl.
#define STEPS 165
#define FS 1.0
#define PI 3.14159265
#define RB .42
vec4 P(int i) { return texelFetch(params, ivec2(i, 0), 0); }
float K_, kind_; float ph, form, fall, act, fill_; vec3 ro_, fw_, rt_, up_; float tanh_, ortho_, asp_; vec2 res_;
// integer lattice hash (as in the approved travel shaders): no sin or fract of large numbers, identical on every GPU
// the same values as singularity5.glsl: the eight corners share the lattice products
vec4 mixh(uvec4 h) { h = (h ^ (h >> 15)) * 2246822519u; h = (h ^ (h >> 13)) * 3266489917u; h ^= h >> 16; return vec4(h & 65535u) / 65535.0; }
float vn(vec3 x) { vec3 fl = floor(x), f = x - fl; ivec3 i = ivec3(fl); f = f * f * f * (f * (f * 6.0 - 15.0) + 10.0); uvec4 h = uint(i.x) * 374761393u + uint(i.y) * 668265263u + uint(i.z) * 2246822519u + uvec4(0u, 374761393u, 668265263u, 1043026656u);
  vec4 q = mix(mixh(h), mixh(h + 2246822519u), f.z); vec2 e = mix(q.xy, q.zw, f.y); return mix(e.x, e.y, f.x); }
const vec3 DEEP = vec3(.012, .036, .22), BLUE = vec3(.030, .17, .95), CYAN = vec3(.10, .56, 1.0), ICE = vec3(.62, .87, 1.0), VIOL = vec3(.15, .085, .72);
vec2 project(vec3 p) { vec3 d = p - ro_; float z = dot(d, fw_); vec2 q = vec2(dot(d, rt_), dot(d, up_) / asp_); q /= ortho_ > 0.0 ? ortho_ * .5 : max(z, .01) * tanh_; return q * .5 + .5; }
// scene colour where the bent ray lands. The bend counts only over the free distance behind the core (near rings barely shift, the room behind does), and
// a sample that would fall on something nearer is faded out by depth, so rings never appear twice or tear.
float nearest(vec2 q, vec2 e) { return 1.0 / K_ * min(min(texture(depthTex, q + e).r, texture(depthTex, q - e).r), min(texture(depthTex, q + vec2(e.x, -e.y)).r, texture(depthTex, q + vec2(-e.x, e.y)).r)); }
vec3 behind(vec3 p, vec3 d, vec3 v0, vec2 uv) {
  float ze = dot(p - ro_, fw_), z0 = min(nearest(uv, 3.0 / res_), nearest(uv, 9.0 / res_)), free = clamp(z0 - ze, 0.0, 1.2); vec2 u0 = project(p + v0 * free), q = uv + project(p + d * free) - u0;
  q = mix(uv, q, smoothstep(0.0, .05, min(min(q.x, q.y), min(1.0 - q.x, 1.0 - q.y)))); float z1 = min(nearest(q, 3.0 / res_), nearest(q, 9.0 / res_));
  return texture(sceneTex, mix(uv, q, smoothstep(.45, .85, min(z1 - ze, 1.2) / max(free, .05)))).rgb; }

// ---- the core
// One noise field on a plasma sheet. two: sheared by the flow (two crossfaded advections); otherwise it only turns with it. Returns the three octaves.
vec3 grain(float turn, vec3 up1, float om, float gr, bool two) {
  if (!two) { vec3 q = vec3(cos(turn), sin(turn), 0) * gr + up1; float a = vn(q) - .5, b = vn(q * vec3(1.8, 1.8, 2.5) + a * 1.4 + 5.0) - .5, c = vn(q * vec3(3.0, 3.0, 6.4) + b * 1.8) - .5; return vec3(a, b, c); }
  float fx = fract(ph * .11), fy = fract(fx + .5), wa = 1.0 - abs(2.0 * fx - 1.0), wb = 1.0 - wa, nrm = 1.0 / sqrt(wa * wa + wb * wb), A1 = turn - om * (fx - .5) * 11.0, A2 = turn - om * (fy - .5) * 11.0 + 2.1;
  vec3 q1 = vec3(cos(A1), sin(A1), 0) * gr + up1, q2 = vec3(cos(A2), sin(A2), 0) * gr + up1 + 17.0; float a = (vn(q1) * wa + vn(q2) * wb - .5) * nrm, b = (vn(q1 * vec3(1.8, 1.8, 2.5) + a * 1.4 + 5.0) * wa + vn(q2 * vec3(1.8, 1.8, 2.5) + a * 1.4 + 5.0) * wb - .5) * nrm;
  return vec3(a, b, (vn(q1 * vec3(3.0, 3.0, 6.4) + b * 1.8) * wa + vn(q2 * vec3(3.0, 3.0, 6.4) + b * 1.8) * wb - .5) * nrm); }
struct Sheet { float ang, h, rr, H; };
Sheet sheet(vec3 p, float r, vec3 n, vec3 K, float thick, float dir) {
  Sheet s; vec3 B = cross(n, K); s.ang = atan(dot(p, B), dot(p, K)) * dir; s.h = dot(p, n) - r * (.10 * sin(s.ang * 2.0 - ph * .37 + r * 13.0) + .05 * sin(s.ang * 3.0 + ph * .29));
  s.rr = sqrt(max(r * r - s.h * s.h, 1e-6)); s.H = (.003 + s.rr * mix(.075, .125, smoothstep(.10, .28, s.rr))) * thick; return s; }
vec4 plasma(Sheet s, vec3 n, vec3 p, vec3 vd, float amount, float rin, float rout, float hr, float px, float gone, float violet, bool inner) {
  float dir = inner ? 1.0 : -1.0, lr = log(s.rr + .075), turn = s.ang - ph * (inner ? .62 : .40), om = .115 / (s.rr * sqrt(s.rr) * 5.0 + .055);
  vec3 g = grain(turn, vec3(0, 0, lr * 7.0 + s.h * 13.0 - ph * .10 + (inner ? 0.0 : 31.0)), om, inner ? 1.9 : .95, inner);
  float arm = .5 + .5 * sin(turn * 2.0 + lr * 4.2 + g.x * 3.0 + .9 * sin(turn)), body = smoothstep(-.20, .34, g.x * .9 + g.y * .55 + (arm - .5) * .42), t1 = (g.y * .8 + g.z * .60) / (.075 + 9.0 * px), t2 = (g.z * .80 - g.y * .35 + .06) / (.055 + 12.0 * px);
  float fine = exp(-t1 * t1) * smoothstep(-.25, .25, g.x + (arm - .5) * .4), hair = exp(-t2 * t2) * smoothstep(-.10, .30, g.y + (arm - .5) * .5);
  float hot = 1.0 - smoothstep(rin, rin + hr, s.rr), d = amount * (.02 + .66 * body * body + 1.45 * fine * (.30 + .70 * body) + .75 * hair * body), beam = 1.0 + .55 * dot(cross(n, p) * dir / max(s.rr, .01), -vd); beam *= beam;
  vec3 col = mix(mix(DEEP, BLUE, body), CYAN, clamp(fine * .58 + hair * .22 + hot * .55, 0.0, 1.0)); col = mix(col, ICE, clamp(hot * hot * (.25 + .55 * fine) * (1.0 - .7 * gone) + (.16 * fine + .10 * hair) * act, 0.0, .72));
  col = mix(col, VIOL * 1.25, clamp(.44 * smoothstep(.45, 1.0, s.rr / rout) * (1.0 - fine) + violet * (1.0 - .75 * fine), 0.0, 1.0)); return vec4(col * beam * (27.0 + 27.0 * hot * hot), d); }
// four field arcs of one family (dipole lines about M): light, light x flow, step limit. The lines share the azimuth.
vec3 arcs(vec3 p, float r, vec3 M, vec3 U, vec3 V, vec4 L, vec4 F, vec4 I, float n0, float aw, inout float ds) {
  vec4 k4 = n0 + vec4(0, 1, 2, 3); float z = dot(p, M), st2 = max(1.0 - z * z / (r * r), 1e-3); vec4 dl = r - L * st2 * (1.0 + .05 * sin(z * 34.0 + ph * .9 + k4)); bvec4 on = lessThan(abs(dl), vec4(.125));      // farther off it cannot light this sample or shorten the step
  if (!any(on)) return vec3(0); vec4 f = atan(dot(p, V), dot(p, U)) - F - .16 * sin(z * 15.0 - ph * .6 + k4 * 2.0); f -= 2.0 * PI * floor(f / (2.0 * PI) + .5); f *= r * sqrt(st2); vec4 D2 = dl * dl / (1.0 + 3.0 * z * z / (r * r)) + f * f + step(I, vec4(.004)), w = .5 + .5 * sin(z * 2.64 / L - ph * 1.25 + k4 * 2.1);
  vec4 R = .35 + .65 * w * w * w, q = I * R * (.186 / aw * exp(-D2 / (aw * aw)) + 3.0 * exp(-D2 / 2.6e-4)); ds = min(ds, .42 * sqrt(min(min(D2.x, D2.y), min(D2.z, D2.w))) + aw * .55); return vec3(dot(q, vec4(1)), dot(q, R), 0); }
vec3 core(vec3 p, vec3 v, vec2 uv, float jit, float px) {
  float gone = smoothstep(0.0, 1.0, fall), born = smoothstep(0.0, 1.0, form), well = smoothstep(.45, 1.0, form) * (1.0 - smoothstep(.25, .85, fall));
  vec3 cpv = cross(p, v); float rs = .073 * well * (1.0 + .06 * act + .02 * sin(ph * 1.13)), h2 = dot(cpv, cpv), T = 1.0, s = 0.0, grow = mix(1.7, 1.0, born) * mix(1.0, .6, gone); vec3 C = vec3(0), v0 = v;
  vec3 n1 = normalize(vec3(.55 + .16 * sin(ph * .27 + 10.0), -.50 + .18 * sin(ph * .21 + 12.0), .80)), n2 = normalize(vec3(-.62 + .20 * sin(ph * .17 + .7), .42 + .16 * sin(ph * .19), .78)), K = normalize(cross(n1, n2)), n3 = normalize(vec3(.80, .52 + .14 * sin(ph * .13), .22 + .16 * sin(ph * .11 + 1.0))), k3 = normalize(cross(n3, vec3(0, .1, 1)));
  float rin = max(rs * 1.6, .012 + .05 * (1.0 - gone) * (1.0 - well)), rout = mix(.41, .375 + .025 * act, born) * mix(1.0, .16, gone), dens = born * (1.0 - .35 * gone) * (.74 + .22 * fill_ + .64 * act);
  dens *= 1.0 + .07 * sin(ph * 1.13) + .05 * sin(ph * 1.87 + 1.0); dens *= 1.0 - smoothstep(.80, .99, fall); float aw = max(.0021, px * 1.2), hr = .15 * mix(1.0, .25, gone), outer = smoothstep(.35, .9, form) * (1.0 - smoothstep(.15, .7, fall));
  vec3 m = normalize(vec3(.35 * sin(ph * .067), .45 * cos(ph * .053), 1.0)), mu = normalize(cross(m, vec3(.2, 1, 0))), mv = cross(m, mu), m2 = normalize(vec3(1.0, .30 * sin(ph * .059), .38 * cos(ph * .047))), mu2 = normalize(cross(m2, vec3(0, .2, 1))), mv2 = cross(m2, mu2);
  vec4 k4 = vec4(0, 1, 2, 3), aL = .235 + .032 * k4 + .012 * sin(ph * .21 + k4 * 2.3), aF = k4 * 1.71 + ph * (.045 + .012 * k4) * vec4(1, -1, 1, -1), aI = smoothstep(.28 - .30 * act, .95, .5 + .5 * sin(ph * (.31 + .043 * k4) + k4 * 1.9)) * (.55 + .6 * act + .35 * (1.0 - fill_)), bI = smoothstep(.34 - .30 * act, .95, .5 + .5 * sin(ph * (.27 + .039 * k4) + k4 * 2.6 + 4.0)) * (.42 + .55 * act);
  float fI = smoothstep(.30, .75, form) * (1.0 - smoothstep(.35, .85, fall)), sI = outer * (.40 + .75 * act + .20 * (1.0 - fill_)), haze = 0.0; aI *= fI; bI *= fI;
  for (int i = 0; i < STEPS; i++) {
    float r = length(p); if (s > 0.0 && r > RB) break; if (r < rs * .82 || T < .015) { T = 0.0; break; }
    float env = 1.0 - r * r / (RB * RB); env = env * smoothstep(0.0, .45, env); vec3 n = normalize(mix(n1, n2, smoothstep(.07, .34, r))); Sheet a = sheet(p, r, n, K, grow, 1.0), b = sheet(p, r, n3, k3, grow * .52, -1.0);
    float hm = min(abs(a.h), abs(b.h) + .3 * smoothstep(.20, .10, r)), ds = clamp(.20 * hm + .0034 + .011 * a.rr, .0036, .026) * FS; ds = min(ds, .0022 + .046 * r + .16 * max(r - .16, 0.0)) * (i == 0 ? jit : .86 + .28 * fract(jit * 1.6667 + float(i) * .618034));
    vec3 g1 = arcs(p, r, m, mu, mv, aL, aF, aI, 0.0, aw, ds), g2 = arcs(p, r, m2, mu2, mv2, aL + .022, aF * -1.3, bI, 4.0, aw, ds); float ga = g1.x, gh = g1.y, ge = g2.x;
    // the two flat plasma tails of the seam's field, level in front and upright at the back, with bright streams in them
    float fd = 0.0, sy = 0.0, sx = 1.0; if (outer > .003 && r > .08) {
      float k = 1.0 - r / RB, tw = .8 * (2.6 * k * sqrt(max(k, 0.0))), c = cos(tw), e = sin(tw); vec2 u = mat2(c, e, -e, c) * p.xz; bool back = p.y > 0.0; if (back) u = u.yx; ds = min(ds, .24 * abs(u.y) + .0032 + .006 * r);
      if (abs(u.y) < .062) { float an = atan(u.x, abs(p.y)), w = .006 + .040 * r, sd = back ? 7.0 : 0.0, sh = exp(-u.y * u.y / (w * w)) * smoothstep(1.2, .25, abs(an)) * smoothstep(.09, .17, r) * smoothstep(RB, .27, r - .05);
        if (sh > .01) { float nn = vn(vec3(an * 7.0, r * 6.0 + ph * .85, sd)), l = (vn(vec3(an * 30.0 + nn * 2.0, r * 4.5 + ph * 1.05, sd + 3.0)) - .5) / .055, q = (vn(vec3(an * 63.0 + nn * 3.0, r * 6.0 + ph * 1.45, sd + 5.0)) - .5) / .07;
          fd = (.10 * smoothstep(.30, .75, nn) + smoothstep(.25, .65, nn) * (.85 * exp(-l * l) + .55 * exp(-q * q))) * exp(-u.y * u.y / (w * w)) * smoothstep(.95, .25, abs(an) + .5 * (nn - .5)) * smoothstep(.09, .17, r) * smoothstep(RB, .27, r + .0055 * l); }
        float ws = .30 * smoothstep(.02, .30, r) + .05, id = clamp(floor(an / ws + .5), -2.0, 2.0), da = (an - id * ws) * r; sx = da * da + u.y * u.y; id += back ? 9.0 : 3.0;
        float gl = .5 + .5 * sin(ph * (.42 + .07 * mod(id, 3.0)) + id * 2.39), fl = .5 + .5 * sin(r * 46.0 + ph * 2.1 + id * 1.7); sy = (.40 + .60 * fl * fl * fl) * smoothstep(.20 - .25 * act, .85, gl + .15) * smoothstep(RB, RB - .035, r) * smoothstep(.085, .16, r); if (sy > .01) ds = min(ds, .42 * sqrt(sx) + aw * .60); } }
    float r2 = r * r; v += -.34 * rs * h2 * p / (r2 * r2 * r) * smoothstep(.36, .12, r) * ds; vec3 vd = normalize(v);
    float clear = 1.0 - .80 * well * smoothstep(rs * 2.0, rs * .9 - 1e-5, length(cross(p, v0))) * smoothstep(.02, -.05, dot(p, v0));
    float q = a.h / a.H, prof = clear * smoothstep(rin, rin * 1.7, a.rr) * smoothstep(rout, rout * .55, a.rr) * exp(-q * q) * env;
    if (prof > .008) { vec4 e = plasma(a, n, p, vd, prof * dens, rin, rout, hr, px, gone, 0.0, true); C += T * e.rgb * e.a * ds; T *= exp(-e.a * ds * 15.0); }
    if (outer > .003) {
      q = b.h / b.H; prof = clear * smoothstep(.150, .215, b.rr) * smoothstep(.405, .330, b.rr) * exp(-q * q) * env * .55; if (prof > .010) { vec4 e = plasma(b, n3, p, vd, prof * dens * outer * .80, .15, .40, .03, px, gone, .50, false); C += T * e.rgb * e.a * ds; T *= exp(-e.a * ds * 9.0); }
      if (fd > .004) { float d = fd * outer * dens * clear; C += T * mix(mix(CYAN, mix(BLUE, VIOL * 1.4, .66), smoothstep(.16, .36, r)), ICE, .10 + .35 * smoothstep(.26, .10, r)) * d * 34.0 * ds; T *= exp(-d * ds * 7.0); }
      if (sy > .01) { float sg = sI * clear * sy * (.0028 / aw * exp(-sx / (aw * aw * 1.4)) * 52.0 + 4.6 * exp(-sx / 2.4e-4)); C += T * mix(mix(BLUE, VIOL * 1.3, .58 * smoothstep(.20, .40, r)), ICE, .20 + .55 * sy * smoothstep(.34, .12, r)) * sg * ds; } }
    if (ga + ge > 0.0) C += T * (mix(BLUE, CYAN, .35 + .6 * gh / max(ga, 1e-4)) * ga + mix(VIOL * 1.3, CYAN, .30) * ge) * env * ds * smoothstep(rs * 1.2, rs * 2.6 + 1e-5, r);
    if ((i & 1) == 0) haze = smoothstep(.34, .78, vn(p * 9.0 + vec3(ph * .13, -ph * .11, ph * .17)) * .65 + vn(p * 21.0 - ph * .15) * .35);      // broad: every second sample is enough
    C += T * mix(DEEP, BLUE, .30 + .5 * haze) * haze * env * ds * exp(-r / mix(.20, .14, born)) * mix(1.0, smoothstep(.02, .16, r), well) * (1.25 + .9 * act + 12.8 * born * (1.0 - born)) * smoothstep(0.0, .18, form) * (1.0 - smoothstep(.7, 1.0, fall));
    T *= exp(-(smoothstep(rs * 1.62 + 1e-5, rs * .95, r) * 80.0 + 3.4 * env * env * exp(-r / .15)) * well * ds);
    p += vd * ds; s += ds;
  }
  vec3 vd = normalize(v), bg = T > .003 ? behind(p, vd, v0, uv) : vec3(0);
  return C + bg * T;
}
void main() {
  res_ = P(0).xy; asp_ = P(0).w; ro_ = P(1).xyz; ortho_ = P(1).w; fw_ = P(2).xyz; tanh_ = P(2).w; rt_ = P(3).xyz; up_ = P(4).xyz; ph = P(3).w; form = P(5).x; fall = P(5).y; act = P(5).z; fill_ = P(5).w; vec3 ctr = P(6).xyz; K_ = P(6).w; kind_ = P(7).x;
  vec2 uv = gl_FragCoord.xy / res_, n = uv * 2.0 - 1.0; n.y *= asp_; vec3 bg = texture(sceneTex, uv).rgb; float z = texture(depthTex, uv).r / K_; ro_ = (ro_ - ctr) / K_; ortho_ /= K_; outc = vec4(bg, 1.0); if (form < .001 || fall > .999) return;
  vec3 rd, ro; if (ortho_ > 0.0) { ro = ro_ + (rt_ * n.x + up_ * n.y) * ortho_ * .5; rd = fw_; } else { ro = ro_; rd = normalize(fw_ + (rt_ * n.x + up_ * n.y) * tanh_); }
  vec3 p = ro; float b = dot(p, rd), D = b * b - dot(p, p) + RB * RB; if (D <= 0.0) return; D = sqrt(D); float t0 = -b - D, cz = dot(rd, fw_), zc = t0 * cz; if (z < zc + .02 / K_) return;
  float jit = .4 + .6 * fract(52.9829189 * fract(dot(gl_FragCoord.xy, vec2(.06711056, .00583715)))), px = ortho_ > 0.0 ? ortho_ / res_.x : 2.0 * tanh_ * (-b) / res_.x; 
  outc = vec4(mix(bg, max(core(p + rd * t0, rd, uv, jit, px), 0.0), smoothstep(0.0, .14, D)), 1.0);
}
