# core15pixel.hlsl -> GLSL for comp.py (SING=...), to compare the game shader with the approved one in the same passes:   python port_glsl.py OUT.glsl
import os, re, sys
HERE = os.path.dirname(os.path.abspath(__file__)); h = open(os.path.join(HERE, '../../../mod/SubspaceDrive/Shaders/subspace/core15pixel.hlsl'), encoding='utf-8').read(); g = open(os.path.join(HERE, 'singularity15.glsl'), encoding='utf-8').read()
const = ''.join(re.findall(r'^static const [^;]*(?:CORE_|ROTOR|TIP_|GLASS_|DEEP|BLUE)[^;]*;', h, re.M)); const += re.search(r'static const float3 ICE.*?;', h).group(0)
body = h[h.index('// ---- the core\n'):h.index('// The chamber wall in front')]
rep = [(r'\[(loop|branch)\]', ''), (r'\bfloat([234])\b', r'vec\1'), (r'\bbool4\b', 'bvec4'), (r'\blerp\b', 'mix'), (r'\bfrac\b', 'fract'), (r'\batan2\b', 'atan'), (r'\bfmod\b', 'mod'), (r'static const', 'const'), (r'\bfill\b', 'fill_'), (r'\bCoreNoise\b', 'vn')]
src = const + '\n' + body
src = src.replace('float3 C = 0, v0 = v;', 'float3 C = float3(0), v0 = v;').replace('if (!any(on)) return 0;', 'if (!any(on)) return float3(0);').replace('bool4 on = abs(dl) < .125;', 'bool4 on = lessThan(abs(dl), float4(.125));').replace('float4(0, 1, 2, 3)', 'float4(0., 1., 2., 3.)').replace('dot(q, 1.0)', 'dot(q, float4(1.0))')
src = src.replace('float4 dl = r - L', 'float4 dl = float4(r) - L').replace('float4 f = atan2(dot(p, V), dot(p, U)) - F', 'float4 f = float4(atan2(dot(p, V), dot(p, U))) - F').replace('step(I, .004)', 'step(I, float4(.004))')
src = re.sub(r'rotor = TIP_AZIMUTH[^;]*;', 'rotor = 0.0;', src).replace('- rotor;', '- (sg > 0.0 ? P(7).z : P(7).w);').replace('int(', 'int(')
for a, b in rep: src = re.sub(a, b, src)
head = g[:g.index('// geometry of one plasma sheet')]; head = re.sub(r'const vec3 DEEP.*?;\n', '', head)
tail = g[g.index('// one pane of the chamber wall'):]
i = tail.index('  outc = core('); tail = tail[:i] + '''  float T; vec3 pe, ve, C = max(CoreMarch(p + rd * t0, rd, jit, px, vec4(fw_, -dot(ro_, fw_)), zs_, T, pe, ve), vec3(0)); float edge = smoothstep(0.0, .14, D); vec3 bg2 = T > .003 ? behind(pe, ve, rd, uv) : vec3(0);
  C *= edge; float copy = T * edge * shift_; outc = vec4(C + bg2 * copy, clamp(max(edge * (1.0 - T) + copy, dot(C, vec3(.3, .5, .2)) * .05), 0.0, 1.0));
}
'''
open(sys.argv[1], 'w', encoding='utf-8', newline='\n').write(head + src + tail)
