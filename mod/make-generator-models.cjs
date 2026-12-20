// Phase 7A: original Standard (2.5 m) and Capital (5 m) Subspace Field Generator models.
// Writes FBX LODs, .model assets, collision glTFs and metas into mod/SubspaceDrive/Assets/Generator/Models/<Variant>, plus
// Models/manifest.json, which tools/make-generator-mod.py reads to write the definitions (subparts, build stages, dummies).
// Run: node mod/make-generator-models.cjs        (deterministic: same input, same files and asset IDs)
// Geometry is authored z-up, front = -y, block centre at the origin; toGame() converts to model space as in the LPT pipeline.
// The mesh kit (obox, profile, panels, cylinder, rod, bolt, tube, prism, grillePanel, LOD part culling) and the ASCII FBX
// writer are reused from SE2LaserPowerTransmission mod/make-transmitter.cjs (same author, MIT).
// Rings are native nested subparts (vanilla gyroscope pattern): Ring1 stands in the front plane and turns about the block's
// x axis on the side-tower bearings, Ring2 about Ring1's z axis, Ring3 (Capital) about Ring2's x axis. All axes pass through the
// block centre, so the generator asserts the movement envelopes (solids of revolution and distance shells) stay clear.
// Visual specification: the Phase 7A six-view reference sheets (Standard and Capital Subspace Generator).
const fs = require('node:fs');
const path = require('node:path');
const {createHash} = require('node:crypto');
const assert = require('node:assert/strict');

const ROOT = path.join(__dirname, 'SubspaceDrive', 'Assets', 'Generator', 'Models');
const VANILLA = 'C:/Program Files (x86)/Steam/steamapps/common/Space Engineers 2 - Mod SDK/GameData/Vanilla/Assets';
const read = file => JSON.parse(fs.readFileSync(file, 'utf8').replace(/^\uFEFF/, ''));
const write = (file, value) => fs.writeFileSync(file, JSON.stringify(value, null, 2) + '\n');

// Same deterministic ids as tools/make-generator-mod.py (uuid5 in the project namespace).
const NS = Buffer.from('6f1a3c525d0b4c2e9a775b3e2d9c1a10', 'hex');
function uuid5(name) {
  const h = createHash('sha1').update(Buffer.concat([NS, Buffer.from(name, 'utf8')])).digest();
  h[6] = (h[6] & 0x0f) | 0x50; h[8] = (h[8] & 0x3f) | 0x80;
  const x = h.subarray(0, 16).toString('hex');
  return `${x.slice(0,8)}-${x.slice(8,12)}-${x.slice(12,16)}-${x.slice(16,20)}-${x.slice(20)}`;
}

// Vanilla block materials (references read from the SDK) and the mod's own emissive regions.
const shell = 'PaintedMetalColorable', grey = 'PaintedMetalGrey', black = 'PaintedMetalDarker', chrome = 'Chrome', yellow = 'PaintedMetalYellow';
const stripes = 'WarningStripes', brushed = 'BrushedMetal', grille = 'GratingMetallic', terminal = 'Terminal', dull = 'MetalDull';
// Emissive regions: separate mesh parts so the plugin can SetMaterial each one (Phase 7B states: charging, ready, Warp I-III,
// low charge, depleted, warning). Their model default is the not-working look; the block's material swapper lights some while working.
const core = 'SubspaceCore', filament = 'SubspaceFilament', status = 'SubspaceStatus', warn = 'SubspaceWarning';
const charge = i => 'SubspaceCharge' + i, ringGlow = i => 'SubspaceRing' + i;
const vanillaRef = {};
for (const name of [shell, grey, black, chrome, yellow, stripes, brushed, grille, terminal, dull, 'EmissiveOff'])
  vanillaRef[name] = read(path.join(VANILLA, 'BlockMaterials', name + '.def')).$Value.Guid;
const modMaterial = name => uuid5('SubspaceMaterial.' + name);   // written by make-generator-mod.py
function materialRef(name) {
  const base = name.replace(/_Subpart$/, '');
  if (vanillaRef[base]) return vanillaRef[base];
  if (base === core || base === filament) return modMaterial('SubspaceCoreDormant');
  if (/^Gen(Std|Cap)Metal[A-Z]?$/.test(base)) return modMaterial(base);      // baked atlases (tools/blender)
  if (base === 'SubspaceStdCore' || base === 'SubspaceCapCore') return modMaterial(base + 'Dormant');
  if (/^Subspace(Status|Warning|Charge\d|Ring\d)$/.test(base)) return vanillaRef.EmissiveOff;
  throw new Error('no material for ' + name);
}
const uvScale = {[grille]:2.2, [stripes]:1.6, [brushed]:.9};

// ================================================================ mesh kit (from SE2LaserPowerTransmission mod/make-transmitter.cjs)
const add = (a,b) => a.map((v,i)=>v+b[i]);
const sub = (a,b) => a.map((v,i)=>v-b[i]);
const mul = (a,k) => a.map(v=>v*k);
const dot = (a,b) => a[0]*b[0]+a[1]*b[1]+a[2]*b[2];
const cross = ([x,y,z],[a,b,c]) => [y*c-z*b,z*a-x*c,x*b-y*a];
const unit = a => mul(a, 1/Math.hypot(...a));
const lerp = (a,b,t) => add(a,mul(sub(b,a),t));
const ring = (c,u,v,r,a) => add(c,add(mul(u,r*Math.cos(a)),mul(v,r*Math.sin(a))));
const up = [0,0,1];
const xAxis = [1,0,0];
const yAxis = [0,1,0];
const barrel = [0,-1,0];
const toGame = ([x,y,h]) => [x,-y,-h];
const tau = Math.PI*2;
const corners = [[-1,-1],[1,-1],[-1,1],[1,1]];

// Detail level: 0 = LOD0 (everything), 1 = no fasteners/fine trim, 2 = silhouettes and main panels, 3 = silhouette proxy.
let Q = 0;
const S = n => Math.max([8,8,6,6,6][Q], Math.round(n/[1.25,3.9,6.5,12,12][Q]));
const fine = Q0 => Q===0, mid = () => Q<=1, coarse = () => Q<=2;

let stage = 0;
function mesh() {
  const faces = [];
  // Faces are wound to match their normals (explicit) or to face away from the solid's centre (flat faces of convex parts).
  const emit = (points, material, normals, centre) => {
    const n = points.reduce((m,p,i)=>{const q=points[(i+1)%points.length]; return [m[0]+(p[1]-q[1])*(p[2]+q[2]),m[1]+(p[2]-q[2])*(p[0]+q[0]),m[2]+(p[0]-q[0])*(p[1]+q[1])];},[0,0,0]);
    let flip = false;
    if (normals) flip = dot(n, normals.reduce((a,b)=>add(a,b))) < 0;
    else if (centre) flip = dot(n, sub(mul(points.reduce((a,b)=>add(a,b)),1/points.length),centre)) < 0;
    faces.push(flip ? {points:[...points].reverse(), material, normals:normals&&[...normals].reverse(), stage} : {points, material, normals, stage});
  };
  // Box with chamfered edges along axes u, v (w = u x v); size along (u, v, w).
  function obox(center, [sx,sy,sz], bevel, material, u=xAxis, v=yAxis) {
    const w = cross(u,v), P = (a,b,c) => add(center,add(mul(u,a),add(mul(v,b),mul(w,c))));
    const x=sx/2, y=sy/2, z=sz/2, e=Math.min(bevel, x*.45, y*.45, z*.45);
    if (e<=.0015 || bevel<=.006*KS || Q>=2 || Q===1 && bevel<.02*KS) return box(center,[sx,sy,sz],material,u,v);   // chamfers vanish at distance
    const tiers = [[-z,e],[-z+e,0],[z-e,0],[z,e]].map(([level,inset])=>{
      const a=x-inset, b=y-inset, c=e-inset;
      return [[a,b-c],[a-c,b],[-a+c,b],[-a,b-c],[-a,-b+c],[-a+c,-b],[a-c,-b],[a,-b+c]].map(([p,q])=>P(p,q,level));
    });
    emit(tiers[0],material,null,center);
    for(let i=1;i<4;i++) for(let j=0;j<8;j++){const k=(j+1)%8; emit([tiers[i-1][j],tiers[i-1][k],tiers[i][k],tiers[i][j]],material,null,center);}
    emit(tiers[3],material,null,center);
  }
  function box(center, size, material, u=xAxis, v=yAxis) {
    const w = cross(u,v);
    const c = [[-1,-1,-1],[1,-1,-1],[-1,1,-1],[1,1,-1],[-1,-1,1],[1,-1,1],[-1,1,1],[1,1,1]]
      .map(([a,b,d])=>add(center,add(mul(u,a*size[0]/2),add(mul(v,b*size[1]/2),mul(w,d*size[2]/2)))));
    for (const f of [[0,2,3,1],[4,5,7,6],[0,1,5,4],[2,6,7,3],[0,4,6,2],[1,3,7,5]]) emit(f.map(i=>c[i]),material,null,center);
  }
  // Surface of revolution through (axial, radius) stops; cap closes a partial sweep with its two end profiles.
  function profile(center, axis, stops, material, segments=48, start=0, sweep=tau, u=xAxis, cap=false) {
    const v=cross(axis,u);
    const at = (a,radius,angle) => ring(add(center,mul(axis,a)),u,v,radius,angle);
    for(let k=1;k<stops.length;k++) {
      const [a,r]=stops[k-1], [b,s]=stops[k];
      if (a===b && r===s) continue;
      const normal = angle=>unit(add(mul(axis,r-s),mul(add(mul(u,Math.cos(angle)),mul(v,Math.sin(angle))),b-a)));
      for(let j=0;j<segments;j++) {
        const t=start+sweep*j/segments, q=start+sweep*(j+1)/segments;
        const A=at(a,r,t), B=at(a,r,q), C=at(b,s,q), D=at(b,s,t), N=normal(t), M=normal(q);
        if (r===0) emit([A,C,D],material,[N,M,N]);
        else if (s===0) emit([A,B,C],material,[N,M,M]);
        else emit([A,B,C,D],material,[N,M,M,N]);
      }
    }
    if (cap && sweep<tau) {
      const mid = start+sweep/2;
      for (const [angle,side] of [[start,-1],[start+sweep,1]]) {
        const pts = stops.map(([a,r])=>at(a,r,angle));
        const out = unit(add(mul(u,-Math.sin(angle)),mul(v,Math.cos(angle))));
        const n = mul(out, side);
        emit(pts, material, pts.map(()=>n));
      }
      void mid;
    }
  }
  // Armour ring split into `count` panels with seams of `gap` radians (one closed ring on coarse LODs).
  function panels(center, axis, stops, material, count, gap, offset=0, u=xAxis, pick=()=>material) {
    if (Q>=1) { profile(center,axis,stops,material,S(64),0,tau,u); return; }
    for (let i=0;i<count;i++) profile(center,axis,stops,pick(i),S(Math.max(6,Math.round(64/count))),offset+i*tau/count+gap/2,tau/count-gap,u,true);
  }
  function cylinder(center, axis, length, radius, material, segments=32, u=xAxis) {
    const h=length/2, edge=Math.min(.035,h/3,radius/3);
    profile(center,axis,[[-h,0],[-h,radius-edge],[-h+edge,radius],[h-edge,radius],[h,radius-edge],[h,0]],material,segments,0,tau,u);
  }
  const perp = axis => unit(cross(Math.abs(axis[2])>.9?xAxis:up,axis));
  function rod(a,b,r,material,segments=8) {
    const axis=unit(sub(b,a));
    cylinder(lerp(a,b,.5),axis,Math.hypot(...sub(b,a))+.01,r,material,segments,perp(axis));
  }
  // Hex bolt head on a surface with outward normal n.
  function bolt(p, n, size=.022, material=chrome) {
    if (!fine()) return;
    // square head: four sides and a top (10 triangles); its base sits on the surface and is never seen
    const u = perp(n), v = cross(n,u), ring = h => Array.from({length:4},(_,i)=>add(add(p,mul(n,h)),add(mul(u,size*Math.cos(i*tau/4+tau/8)),mul(v,size*Math.sin(i*tau/4+tau/8)))));
    const lo = ring(-size*.1), hi = ring(size*.6), c = add(p,mul(n,size*.25));
    for (let i=0;i<4;i++){const k=(i+1)%4; emit([lo[i],lo[k],hi[k],hi[i]],material,null,c);}
    emit(hi,material,null,c);
  }
  // Smooth tube through points (Catmull-Rom), parallel-transported rings, smooth normals, end caps.
  function tube(points, r, material, segments=10, steps=6, bands=null, collars=true) {
    const P = [points[0], ...points, points[points.length-1]], path = [];
    for (let i=1;i<P.length-2;i++) for (let s=0;s<steps;s++) {
      const t=s/steps, [p0,p1,p2,p3]=[P[i-1],P[i],P[i+1],P[i+2]];
      path.push([0,1,2].map(k=>.5*((2*p1[k])+(-p0[k]+p2[k])*t+(2*p0[k]-5*p1[k]+4*p2[k]-p3[k])*t*t+(-p0[k]+3*p1[k]-3*p2[k]+p3[k])*t*t*t)));
    }
    path.push(points[points.length-1]);
    const seg = segments < 0 ? -segments : S(segments);
    let T = unit(sub(path[1],path[0])), N = perp(T);
    const rings = path.map((p,i)=>{
      const t = unit(sub(path[Math.min(i+1,path.length-1)], path[Math.max(i-1,0)]));
      N = unit(sub(N, mul(t, dot(N,t)))); T = t;
      const B = cross(t,N);
      return Array.from({length:seg},(_,j)=>{const a=j*tau/seg, d=add(mul(N,Math.cos(a)),mul(B,Math.sin(a))); return {p:add(p,mul(d,r)),n:d};});
    });
    for (let i=1;i<rings.length;i++) for (let j=0;j<seg;j++) {
      const k=(j+1)%seg, a=rings[i-1][j], b=rings[i-1][k], c=rings[i][k], d=rings[i][j];
      emit([a.p,b.p,c.p,d.p],material,[a.n,b.n,c.n,d.n]);
    }
    for (const [i,dir] of [[0,-1],[rings.length-1,1]]) {
      const t = unit(sub(path[Math.min(i+1,path.length-1)],path[Math.max(i-1,0)]));
      emit(rings[i].map(x=>x.p),material,rings[i].map(()=>mul(t,dir)));
    }
    if (bands && fine()) for (const f of bands) {
      const i = Math.round(f*(path.length-1)), t = unit(sub(path[Math.min(i+1,path.length-1)],path[Math.max(i-1,0)]));
      cylinder(path[i],t,.05,r*1.18,yellow,seg,perp(t));
    }
    for (const i of [0,path.length-1]) if (collars && fine()) {
      const t = unit(sub(path[Math.min(i+1,path.length-1)],path[Math.max(i-1,0)]));
      cylinder(path[i],t,.07,r*1.45,chrome,seg,perp(t));
    }
  }
  // Chamfered prism: convex polygon in the (U, V) plane at origin o, extruded along W from t0 to t1.
  function prism(poly, t0, t1, bevel, material, o=[0,0,0], U=yAxis, V=up, W=xAxis) {
    [t0,t1]=[Math.min(t0,t1),Math.max(t0,t1)];
    const n=poly.length, P=([p,q],t)=>add(o,add(mul(U,p),add(mul(V,q),mul(W,t))));
    const area = poly.reduce((s,[x,y],i)=>{const [a,b]=poly[(i+1)%n]; return s+x*b-a*y;},0), sgn=Math.sign(area);
    const inset = d => poly.map((p,i)=>{
      const a=poly[(i+n-1)%n], b=poly[(i+1)%n];
      const n1=unit2([(p[1]-a[1])*sgn,-(p[0]-a[0])*sgn]), n2=unit2([(b[1]-p[1])*sgn,-(b[0]-p[0])*sgn]);
      const k=d/(1+n1[0]*n2[0]+n1[1]*n2[1]);
      return [p[0]-(n1[0]+n2[0])*k, p[1]-(n1[1]+n2[1])*k];
    });
    const e=Math.min(bevel,(t1-t0)*.45), c=mul(add(P(poly.reduce((s,p)=>[s[0]+p[0]/n,s[1]+p[1]/n],[0,0]),0),mul(W,(t0+t1)/2)),1);
    const tiers = e>.0015 && Q<3 ? [[inset(e),t0],[poly,t0+e],[poly,t1-e],[inset(e),t1]] : [[poly,t0],[poly,t1]];
    const rings = tiers.map(([p,t])=>p.map(q=>P(q,t)));
    emit([...rings[0]],material,null,c);
    for (let i=1;i<rings.length;i++) for (let j=0;j<n;j++){const k=(j+1)%n; emit([rings[i-1][j],rings[i-1][k],rings[i][k],rings[i][j]],material,null,c);}
    emit([...rings[rings.length-1]],material,null,c);
  }
  // Recessed grille on a face: frame bars of depth d around an opening, dark backing and an alpha-cutout grille inside.
  function grillePanel(o, N, U, w, h, border, d, material) {
    const V = cross(N,U);
    for (const [cu,cv,su,sv] of [[0,(h-border)/2,w,border],[0,-(h-border)/2,w,border],[(w-border)/2,0,border,h-2*border],[-(w-border)/2,0,border,h-2*border]])
      obox(add(o,add(add(mul(U,cu),mul(V,cv)),mul(N,d/2))),[su,sv,d],Math.min(.012,d*.4),material,U,V);
    box(add(o,mul(N,.002)),[w-border*2+.01,h-border*2+.01,.004],black,U,V);
    if (mid()) box(add(o,mul(N,d*.45)),[w-border*2+.004,h-border*2+.004,.004],grille,U,V);
    if (fine()) for (const [a,b] of corners) bolt(add(o,add(add(mul(U,a*(w-border)/2),mul(V,b*(h-border)/2)),mul(N,d))),N,.016);
  }
  // Far LODs drop whole parts whose footprint (second-largest bounding extent) is below a threshold; the terminal and the proxy's status lights stay.
  const part = f => (...args) => {
    const n = faces.length; f(...args);
    const added = faces.slice(n);
    if (Q<1 || added.some(x=>x.material==='Terminal'||Q===3&&x.material===status)) return;
    const pts = added.flatMap(x=>x.points);
    const ext = [0,1,2].map(k=>Math.max(...pts.map(p=>p[k]))-Math.min(...pts.map(p=>p[k]))).sort((a,b)=>b-a);
    if (ext[1] < [0,.08,.20,.75,.75][Q]*KS) faces.length = n;
  };
  return {faces,...Object.fromEntries(Object.entries({box,obox,profile,panels,cylinder,rod,bolt,tube,prism,grillePanel}).map(([k,f])=>[k,part(f)]))};
}
const unit2 = ([x,y]) => {const l=Math.hypot(x,y); return [x/l,y/l];};

function half(faces,right) {
  const inside = p => right ? p[0]>=0 : p[0]<=0;
  return faces.flatMap(face=>{
    if(face.points.every(inside)) return [face];
    const out=[], normals=[], uvs=[];
    for(let i=0;i<face.points.length;i++){
      const k=(i+1)%face.points.length, a=face.points[i], b=face.points[k];
      if(inside(a)) { out.push(a); normals.push(face.normals?.[i]); uvs.push(face.uv?.[i]); }
      if(a[0]*b[0]<0) { const t=-a[0]/(b[0]-a[0]); out.push(lerp(a,b,t)); normals.push(face.normals&&unit(lerp(face.normals[i],face.normals[k],t)));
        uvs.push(face.uv&&[0,1].map(c=>face.uv[i][c]+(face.uv[k][c]-face.uv[i][c])*t)); }
    }
    return out.length>=3 ? [{points:out,material:face.material,stage:face.stage,normals:face.normals&&normals,uv:face.uv&&uvs}] : [];
  });
}

// ================================================================ Subspace Field Generator geometry
// Phase 7A reconstruction from the six-view sheets. Both generators are a slim portal (sculpted side towers, angled shoulder
// armour, octagonal window) standing on a deeper plinth, as the sheets' side views show; the block keeps its full-cube cell,
// collider and six mount faces. The ring/core pivot sits above the block centre (zc), because the plinth is thick.
// Rings: ring 1 stands in the front plane and turns about the vertical axis on the top and bottom spindles; its 3 and 9 o'clock
// hubs carry the next ring on x. The innermost ring is a gimbal cage (two crossed bands) round the plasma core.
// Ring frames: n = plane normal, a = own rotation axis (pins to the parent), c = n x a (bosses for the child's pins), cage = second band's normal.
const zAxis = up;
const frames = list => list.map(f => ({...f, c: cross(f.n, f.a)}));
const VARIANTS = {
  // Standard: game mesh and baked textures from tools/blender/gen_standard.py (source); its pivot height comes from there too
  Standard: {s:1, H:1.25, zc:.04, coreR:.34, innerReach:null, coreZ:1.15, frame: frameStandard, source: path.join(__dirname, 'blender', 'standard-game.json'),
    FR: frames([{n:yAxis, a:zAxis}, {n:zAxis, a:xAxis, cage:[Math.cos(.44), Math.sin(.44), 0]}]),
    housing: [[.815,.845,.11,chrome],[.845,.89,.19,brushed],[.89,.96,.30,shell],[.96,1.0,.26,dull]],
    rings: [{R:.67, w:.10, d:.10, ta:.02, tw:.018, segs:4, hubR:.10, pinR:.032, boss:.04},
            {R:.48, w:.06, d:.08, ta:.015, tw:.012, segs:2, hubR:.065, pinR:.026, boss:.025}]},
  // Capital: game mesh and baked textures from tools/blender/gen_capital.py
  Capital: {s:2, H:2.5, zc:.15, coreR:.60, innerReach:1.17, coreZ:1, frame: frameCapital, source: path.join(__dirname, 'blender', 'capital-game.json'),
    FR: frames([{n:yAxis, a:zAxis}, {n:yAxis, a:xAxis}, {n:xAxis, a:zAxis, cage:zAxis}]),
    housing: [[1.62,1.66,.22,chrome],[1.66,1.72,.36,brushed],[1.72,1.80,.47,shell],[1.80,1.86,.40,dull]],
    rings: [{R:1.38, w:.22, d:.24, ta:.04, tw:.04, segs:4, hubR:.18, pinR:.06, boss:.08},
            {R:1.02, w:.14, d:.17, ta:.03, tw:.03, segs:3, hubR:.12, pinR:.045, boss:.06},
            {R:0.74, w:.11, d:.17, ta:.022, tw:.018, segs:2, hubR:.08, pinR:.032, boss:.04}]},
};
const perpOf = axis => unit(cross(Math.abs(axis[2])>.9?xAxis:up,axis));
let KS = 1;   // part-culling and fastener scale (kit thresholds are for 2.5-5 m parts)
const radial = (F, t) => add(mul(F.a, Math.cos(t)), mul(F.c, Math.sin(t)));
const tangent = (F, t) => add(mul(F.a, -Math.sin(t)), mul(F.c, Math.cos(t)));
// Hollow bearing ring along `axis` from t0 to t1 (t0 < t1), bore rh, outer rb: a closed section, so normals face out.
function annulus(m, axis, t0, t1, rh, rb, material, seg, c = [0,0,0]) {
  m.profile(c, axis, [[t0,rh],[t0,rb],[t1,rb],[t1,rh],[t0,rh]], material, seg, 0, tau, perpOf(axis));
}
const hubTop = r => r.R + r.w/2 + r.tw + r.boss;    // outer end of a ring's own bearing boss
// Armour plate of thickness t on a face (outward normal N, width along U), bolts near its corners.
function plate(m, c, N, U, w, h, t, material = shell, bolts = true) {
  const V = cross(N, U), k = KS;
  m.obox(add(c, mul(N, t/2)), [w, h, t], Math.min(t*.45, .02*k), material, U, V);
  if (bolts) for (const [a, b] of corners) m.bolt(add(c, add(add(mul(U, a*(w/2 - .035*k)), mul(V, b*(h/2 - .035*k))), mul(N, t))), N, .011*k);
}
// Recessed light: emissive strip on the surface between raised dark rails, so it reads as set into the armour.
function slot(m, c, N, U, len, wid, material) {
  const V = cross(N, U), k = KS;
  m.box(add(c, mul(N, .002*k)), [len, wid, .004*k], material, U, V);
  for (const sv of [-1, 1]) m.box(add(c, mul(V, sv*(wid/2 + .006*k))), [len + .024*k, .012*k, .016*k], black, U, V);
}
// Louvred vent: dark well on the surface, frame, n slats across V.
function louvre(m, c, N, U, w, h, n, d) {
  const V = cross(N, U), k = KS;
  m.box(add(c, mul(N, .002*k)), [w, h, .004*k], black, U, V);
  for (const sv of [-1, 1]) m.obox(add(c, add(mul(V, sv*(h/2 + .012*k)), mul(N, d/2))), [w + .048*k, .024*k, d], .006*k, grey, U, V);
  for (const su of [-1, 1]) m.obox(add(c, add(mul(U, su*(w/2 + .012*k)), mul(N, d/2))), [.024*k, h, d], .006*k, grey, U, V);
  for (let i = 0; i < n; i++) m.box(add(c, add(mul(V, -h/2 + (i + .5)*h/n), mul(N, d*.4))), [w - .01*k, h/n*.42, d*.7], brushed, U, V);
}
// Cooling fin stack: dark well, n proud fins (depth d) standing out of a face, a frame round it. Fins run along U.
function fins(m, c, N, U, w, h, n, d) {
  const V = cross(N, U), k = KS;
  m.box(add(c, mul(N, .002*k)), [w, h, .004*k], black, U, V);
  for (const sv of [-1, 1]) m.obox(add(c, add(mul(V, sv*(h/2 + .02*k)), mul(N, d*.55))), [w + .08*k, .04*k, d*1.1], .008*k, grey, U, V);
  for (const su of [-1, 1]) m.obox(add(c, add(mul(U, su*(w/2 + .02*k)), mul(N, d*.55))), [.04*k, h, d*1.1], .008*k, grey, U, V);
  for (let i = 0; i < n; i++) m.obox(add(c, add(mul(V, -h/2 + (i + .5)*h/n), mul(N, d/2))), [w - .02*k, Math.min(.03*k, h/n*.45), d], .005*k, brushed, U, V);
}
// Extruded silhouettes: convex polygon in a view plane, extruded through the depth. xz = front view (depth y), yz = side view (depth x).
const xz = (m, poly, y0, y1, mat, bev) => m.prism(poly, y0, y1, bev, mat, [0,0,0], xAxis, zAxis, yAxis);
const yz = (m, poly, x0, x1, mat, bev) => m.prism(poly, x0, x1, bev, mat, [0,0,0], yAxis, zAxis, xAxis);
const xy = (m, poly, z0, z1, mat, bev) => m.prism(poly, z0, z1, bev, mat, [0,0,0], xAxis, yAxis, zAxis);
const mirror = (poly, sx) => poly.map(([x, z]) => [sx*x, z]);
const oct = (r, cx = 0, cy = 0) => Array.from({length: 8}, (_, i) => { const a = (i + .5)*tau/8; return [cx + r*Math.cos(a), cy + r*Math.sin(a)]; });

// One ring band in plane n, hubs at theta 0/90/180/270 deg of frame F (a, c): chamfered structural band, armour segments with
// seams, recessed inlay lights on both faces and the rim, hub blocks with bolted side plates. Authored about the pivot (origin).
function band(m, V, r, F, glow) {
  const {s} = V, {R, w, d, ta, tw, segs} = r;
  const ri = R - w/2, ro = R + w/2, da = d/2, e = Math.min(.012*s, w*.15), lift = ri + .014*s;
  m.profile([0,0,0], F.n, [[-da,ri+e],[-da,ro-e],[-da+e,ro],[da-e,ro],[da,ro-e],[da,ri+e],[da-e,ri],[-da+e,ri],[-da,ri+e]], dull, S(76*Math.sqrt(s)), 0, tau, F.a);
  const hubLen = (.13 + w*.5)*s, reserve = (hubLen/2 + .025*s)/R, gap = .03*s/R;
  for (let q = 0; q < 4; q++) {
    const start = q*tau/4 + reserve, span = (tau/4 - 2*reserve)/segs;
    for (let j = 0; j < segs; j++) {
      const a0 = start + j*span + gap/2, sw = span - gap, th = a0 + sw/2;
      m.profile([0,0,0], F.n, [[-da,lift],[-(da+ta),lift],[-(da+ta),ro+tw-e],[-(da+ta)+e,ro+tw],[da+ta-e,ro+tw],[da+ta,ro+tw-e],[da+ta,lift],[da,lift]],
        shell, S(Math.max(6, 30*sw*Math.sqrt(s))), a0, sw, F.a, true);
      // inner lip of the segment (armour wraps the inner edge too; LOD0 only)
      if (fine()) m.profile([0,0,0], F.n, [[-(da+ta*.6),ri-.004*s],[-(da+ta*.6),ri+.02*s],[(da+ta*.6),ri+.02*s],[(da+ta*.6),ri-.004*s],[-(da+ta*.6),ri-.004*s]],
        dull, S(Math.max(6, 24*sw*Math.sqrt(s))), a0, sw, F.a, true);
      const T = tangent(F, th), D = radial(F, th), lit = segs === 1 || (segs % 2 ? j % 2 === 0 : j % 2 === 1);
      for (const side of [-1, 1]) {
        const fc = add(mul(D, (lift + ro + tw)/2), mul(F.n, side*(da + ta)));
        if (lit) slot(m, fc, mul(F.n, side), T, R*sw*.8, (ro + tw - lift)*.34, glow);
        else for (const sd of [-1, 1]) m.bolt(add(fc, mul(T, sd*R*sw*.32)), mul(F.n, side), .009*s);
      }
      if (lit) slot(m, mul(D, ro + tw - .002*s), D, T, R*sw*.4, (da + ta)*.5, glow);
    }
  }
  return {ri, ro, da, hubLen};
}
// Hub block at theta: dark block through the band, bolted side cheeks.
function hubBlock(m, V, r, F, th, extra = 0) {
  const {s} = V, D = radial(F, th), T = tangent(F, th), {R, w, d, ta, tw} = r, hubLen = (.13 + w*.5)*s;
  const r0 = R - w/2 - .012*s - extra, r1 = R + w/2 + tw + .01*s, dd = d/2 + ta;
  m.obox(mul(D, (r0 + r1)/2), [r1 - r0, 2*dd + .024*s, hubLen], .012*s, dull, D, F.n);
  for (const side of [-1, 1]) {
    const pc = add(mul(D, (r0 + r1)/2 + .005*s), mul(F.n, side*(dd + .012*s)));
    m.obox(pc, [(r1 - r0)*.8, hubLen*.78, .014*s], .005*s, shell, D, T);
    for (const sd of [-1, 1]) m.bolt(add(add(pc, mul(D, sd*(r1 - r0)*.28)), mul(F.n, side*.007*s)), mul(F.n, side), .01*s);
  }
  return {D, r0, r1};
}

function buildRing(m, V, k) {
  const {s} = V, r = V.rings[k], F = V.FR[k], child = V.rings[k+1], glow = ringGlow(k+1);
  stage = 0;
  const {ri} = band(m, V, r, F, glow);
  const parentPin = k === 0 ? V.bearing.pinEnd : V.rings[k-1].R - V.rings[k-1].w/2 - .027*s;
  for (const th of [0, Math.PI/2, Math.PI, 3*Math.PI/2]) {
    const axial = Math.abs(Math.cos(th)) > .5;
    const {D, r1} = hubBlock(m, V, r, F, th);
    if (axial) {
      // own bearing: stepped boss, chrome cap, pin into the parent's bore
      const top = hubTop(r);
      m.cylinder(mul(D, (r1 + top)/2), D, top - r1, r.hubR, dull, S(36), perpOf(D));
      m.cylinder(mul(D, r1 + (top - r1)*.35), D, .012*s, r.hubR*1.12, chrome, S(36), perpOf(D));
      m.cylinder(mul(D, top - .004*s), D, .008*s, r.hubR*.72, chrome, S(36), perpOf(D));
      m.cylinder(mul(D, (top + parentPin)/2), D, parentPin - top, r.pinR, chrome, S(20), perpOf(D));
      if (k === 0 && child) {
        // inner collar continuing the spindle towards the inner rings (stops outside their sweep)
        const t0 = (V.innerReach ?? 9) + .02*s;
        if (ri - .01*s > t0) { m.cylinder(mul(D, (t0 + ri)/2), D, ri - t0, r.hubR*.7, grey, S(28), perpOf(D)); annulus(m, D, t0, t0 + .012*s, 0, r.hubR*.78, chrome, S(28)); }
      }
    } else if (child) {
      const t0 = hubTop(child) + .02*s, rh = child.pinR + .016*s, rb = rh + .035*s;
      annulus(m, D, t0, ri + .006*s, rh, rb, grey, S(32));
      annulus(m, D, t0, t0 + .02*s, rb - .005*s, rb + .025*s, chrome, S(32));
      if (k === 0) {   // outward drive boss facing the static side housing
        const o = r1 + V.bossOut;
        m.cylinder(mul(D, (r1 + o)/2), D, o - r1, r.hubR*1.15, dull, S(36), perpOf(D));
        annulus(m, D, o - .012*s, o, r.hubR*.5, r.hubR*.9, chrome, S(32));
        annulus(m, D, r1 + .006*s, r1 + .016*s, r.hubR*1.15 - .003*s, r.hubR*1.15 + .008*s, glow, S(32));
      }
    }
  }
  if (F.cage && Q < 3) {   // the far proxy keeps one band (SDK budget)
    // gimbal cage: second band crossing the first at +-c, one crossing hub (square armour cap with a lit cross) at each crossing
    const N2 = unit(F.cage), X2 = unit(cross(F.n, N2)), G = {n: N2, a: X2, c: cross(N2, X2)};
    band(m, V, r, G, glow);
    for (const th of [Math.PI/2, 3*Math.PI/2]) hubBlock(m, V, r, G, th);
    for (const sc of [-1, 1]) {
      const D = mul(X2, sc), W = cross(D, F.n), o = r.R + r.w/2 + r.tw - .004*s, size = r.d + 2*r.ta + .06*s;
      m.obox(mul(D, o - .02*s), [.05*s, size, size], .012*s, dull, D, F.n);
      m.obox(mul(D, o + .012*s), [.016*s, size*.72, size*.72], .006*s, shell, D, F.n);
      for (const U of [F.n, W]) m.box(mul(D, o + .021*s), [.004*s, size*.5, .012*s], glow, D, U);
      for (const [a, b] of corners) m.bolt(add(mul(D, o + .02*s), add(mul(F.n, a*size*.3), mul(W, b*size*.3))), D, .01*s);
    }
  }
}

// Plasma core: dense emissive body (egg-scaled on Standard) wrapped in wandering filament loops of a brighter emissive.
function buildCore(m, V) {
  const {s, coreR: r, coreZ: kz, zc} = V, c = [0, 0, zc];
  stage = 1;
  const n = S(22), rb = r*.9;
  m.profile(c, zAxis, Array.from({length: n+1}, (_, i) => { const p = Math.PI*(1 - i/n); return [rb*kz*Math.cos(p), Math.max(0, rb*Math.sin(p))]; }), core, S(32), 0, tau, xAxis);
  if (!mid()) return;
  let seed = 11;
  const rnd = () => (seed = (seed*16807) % 2147483647)/2147483647;
  const count = fine() ? 24 : 6;
  for (let f = 0; f < count; f++) {
    const ax = unit([rnd() - .5, rnd() - .5, rnd() - .5]), u = perpOf(ax), v = cross(ax, u), ph = rnd()*tau, arc = Math.PI*(.3 + rnd()*.5);
    const wob = 4 + Math.floor(rnd()*5), amp = .015 + rnd()*.025, pts = [];
    for (let i = 0; i <= 10; i++) {
      const t = ph + arc*i/10, rr = r*(.955 + amp*Math.sin(t*wob*3 + f*1.7) + .01*Math.sin(i*2.1 + f)), d = add(mul(u, Math.cos(t)), mul(v, Math.sin(t)));
      pts.push(add(c, [d[0]*rr, d[1]*rr, d[2]*rr*kz]));
    }
    m.tube(pts, (fine() ? .0042 : .007)*s, filament, -4, 1, null, false);
  }
  // hot spots where the filaments converge
  for (const p of [[.3, -.85, .42], [-.5, -.7, -.2], [.2, -.6, -.75]]) {
    const d = unit(p);
    m.cylinder(add(c, [d[0]*r*.86, d[1]*r*.86, d[2]*r*.86*kz]), d, .01*s, .028*s, filament, S(12), perpOf(d));
  }
}

// Static spindle housing on the z axis (sz +1 top, -1 bottom) from ring 1's bearing out to the frame surface at |z| = zFar (absolute).
function spindle(m, V, sz, zFar, hr) {
  const {s, zc} = V, r1 = V.rings[0], b0 = hubTop(r1) + .02*s, rh = r1.pinR + .016*s;
  V.bearing = {pinEnd: b0 + .02*s};
  const Z = [0, 0, sz], c = [0, 0, zc], far = sz*(zFar - zc);
  stage = 2;
  annulus(m, Z, b0, far + .01*s, rh, hr*.6, dull, S(32), c);
  annulus(m, Z, b0 + .018*s, far + .01*s, hr*.6, hr, shell, S(36), c);
  annulus(m, Z, b0, b0 + .018*s, hr*.6, hr*.78, chrome, S(36), c);
  annulus(m, Z, b0 + .03*s, b0 + .042*s, hr - .004*s, hr + .01*s, status, S(36), c);
  annulus(m, Z, far - .028*s, far + .01*s, hr, hr + .07*s, dull, S(36), c);
  annulus(m, Z, far - .06*s, far - .028*s, hr, hr + .035*s, shell, S(36), c);
  for (let i = 0; i < 10; i++) { const t = (i + .5)*tau/10; m.bolt(add(c, add(mul(Z, far - .028*s), [Math.cos(t)*(hr + .045*s), Math.sin(t)*(hr + .045*s), 0])), mul(Z, -1), .01*s); }
  assert(far >= V.bearing.pinEnd + .01*s, 'spindle bore shorter than the pin');
}
// Static side housings on the x axis at the pivot height: stepped motor drum, collar, light ring, bolted flange on the column.
function sideHousings(m, V) {
  const {s, zc} = V, c = [0, 0, zc];
  for (const sx of [-1, 1]) {
    stage = 2;
    const X = [sx, 0, 0];
    for (const [x0, x1, r, mat] of V.housing) annulus(m, X, x0, x1, 0, r, mat, S(40), c);
    const [, , rd] = V.housing[2], [xd0, xd1] = V.housing[2];
    annulus(m, X, xd0 - .004*s, xd0 + .01*s, rd*.8, rd*.84, status, S(40), c);
    for (const x of [xd0 + .02*s, xd1 - .02*s]) annulus(m, X, x - .006*s, x + .006*s, rd - .002*s, rd + .012*s, chrome, S(40), c);
    annulus(m, X, xd0 - .012*s, xd0, rd*.5, rd*.97, dull, S(40), c);
    for (let i = 0; i < 12; i++) { const t = (i + .5)*tau/12; m.bolt(add(c, [sx*xd0, Math.cos(t)*rd*.93, Math.sin(t)*rd*.93]), mul(X, -1), .011*s); }
    const [, , rh] = V.housing[1], [xh0, xh1] = V.housing[1];
    if (mid()) for (let i = 0; i < 3; i++) { const x = xh0 + (i + .5)*(xh1 - xh0)/3; annulus(m, X, x - .004*s, x + .004*s, rh - .002*s, rh + .012*s, black, S(36), c); }
  }
  const r1 = V.rings[0], rB = r1.hubR*1.15, gap = .01*s;
  V.bossOut = Math.sqrt((V.housing[0][0] - 1.5*gap)**2 - rB*rB) - (r1.R + r1.w/2 + r1.tw + .01*s);
  assert(V.bossOut > .01*s, 'side housing too close to ring 1');
}
// Conduit pipe with clamp bands.
function pipe(m, pts, r) {
  if (!mid()) return;   // a 7 cm conduit is gone at LOD2 distance
  m.tube(pts, r, grey, 10, fine() ? 3 : 2, null, false);
  if (fine()) for (let i = 1; i < pts.length - 1; i++) {
    const t = unit(sub(pts[i+1], pts[i-1]));
    m.cylinder(pts[i], t, .04*KS, r*1.3, black, 10, perpOf(t));
  }
}

// Underside of the plinth (surface at z = -H + t): corner pads, centre service plate, vents, panel seams.
function underside(m, V, t, dy) {
  const {s, H} = V, z = -H + t, D = [0, 0, -1];
  stage = 0;
  for (const [a, b] of corners) {
    m.obox([a*.8*H, b*.8*dy, -H + t/2], [.34*H, .3*dy, t], t*.4, shell);
    m.cylinder([a*.8*H, b*.8*dy, -H + t*.75], D, t*.5, .07*H, black, S(24), xAxis);
  }
  for (const sx of [-1, 1]) m.obox([sx*.42*H, 0, -H + t/2], [.08*H, 1.3*dy, t*.9], t*.3, grey);
  for (const sy of [-1, 1]) m.obox([0, sy*.42*dy, -H + t/2], [.76*H, .08*dy, t*.9], t*.3, grey);
  plate(m, [0, 0, z], D, xAxis, .6*H, .5*dy, t*.6, dull, false);
  m.box([0, 0, -H + t*.8 + .001*s], [.34*H, .3*dy, .004*s], black);
  for (const sy of [-1, 1]) louvre(m, [0, sy*.68*dy, z], D, xAxis, .7*H, .14*dy, 4, t*.6);
  for (const sx of [-1, 1]) louvre(m, [sx*.62*H, 0, z], D, yAxis, .16*H, .6*dy, 4, t*.6);
}

// ---------------------------------------------------------------- Standard frame (2.5 m): sheet "Standard Subspace Generator"
// Octagonal portal: heavy top beam with corner caps, 45-degree shoulder armour at the upper corners, side towers (armour pillar
// in front of a dark structural column), deep lower shoulders, a plinth with corner blocks, vents and a status strip.
// Depths follow the side view: top 1.0 m, pillar 0.86 m, lower body 1.24 m, plinth 1.86 m on a full-cell footing.
function frameStandard(m, V) {
  const {zc} = V;
  // ---- plinth
  stage = 0;
  m.obox([0, 0, -1.19], [2.44, 2.44, .08], .02, black);
  underside(m, V, .02, 1.22);
  m.obox([0, 0, -.975], [1.52, 1.80, .36], .03, dull);
  m.obox([0, 0, -.785], [1.62, 1.24, .03], .01, black);
  for (const [a, b] of corners) {
    const cx = a*.965, cy = b*.69;
    m.obox([cx, cy, -.965], [.52, .48, .38], .05, shell);
    annulus(m, up, -.79, -.768, .055, .085, chrome, S(24), [cx, cy, 0]);
    m.cylinder([cx, cy, -.772], up, .006, .056, black, S(20), xAxis);
    m.bolt([cx + a*.12, b*.93, -.9], [0, b, 0], .014);
    m.bolt([a*1.225, cy, -.9], [a, 0, 0], .014);
    m.box([cx, b*.932, -1.08], [.36, .006, .04], black);
  }
  for (const sx of [-1, 1]) {
    m.obox([sx*.98, 0, -.97], [.48, .9, .37], .03, grey);
    louvre(m, [sx*1.215, 0, -1.05], [sx, 0, 0], yAxis, .62, .13, 4, .02);
  }
  for (const sy of [-1, 1]) {
    const N = [0, sy, 0];
    plate(m, [0, sy*.90, -.835], N, xAxis, 1.38, .075, .025, shell, false);
    xz(m, [[-.46, -.875], [.46, -.875], [.30, -1.15], [-.30, -1.15]], sy*.90, sy*.945, shell, .012);
    if (sy < 0) slot(m, [0, -.945, -.94], N, xAxis, .5, .04, status);
    else louvre(m, [0, .945, -.95], N, xAxis, .44, .07, 2, .015);
    plate(m, [0, sy*.945, -1.07], N, xAxis, .34, .1, .012, grey);
    for (const sx of [-1, 1]) louvre(m, [sx*.50, sy*.902, -1.075], N, zAxis, .13, .3, 7, .03);
  }
  // ---- pedestal and bottom spindle, top spindle under the beam
  xy(m, oct(.40), -.80, -.71, shell, .02);
  xy(m, oct(.31), -.71, -.69, grey, .01);
  for (let i = 0; i < 8; i++) { const t = i*tau/8; m.bolt([Math.cos(t)*.35, Math.sin(t)*.35, -.71], up, .012); }
  spindle(m, V, -1, -.69, .17);
  spindle(m, V, 1, 1.03, .17);
  // ---- side towers
  for (const sx of [-1, 1]) {
    const X = [sx, 0, 0];
    stage = 1;
    // lower shoulder armour (front silhouette) and the deep lower body (side silhouette)
    xz(m, mirror([[.76, -.775], [1.22, -.775], [1.22, -.55], [1.06, -.38], [.84, -.38], [.76, -.48]], sx), -.60, .60, shell, .03);
    yz(m, [[-.62, -.775], [.62, -.775], [.62, -.32], [.46, -.10], [-.46, -.10], [-.62, -.32]], sx*1.0, sx*1.205, shell, .03);
    louvre(m, [sx*1.205, 0, -.55], X, yAxis, .5, .28, 6, .02);
    for (const sy of [-1, 1]) {
      plate(m, [sx*.96, sy*.60, -.58], [0, sy, 0], xAxis, .4, .3, .02, grey);
      m.bolt([sx*1.14, sy*.60, -.45], [0, sy, 0], .013);
    }
    // armour pillar in front of the dark structural column
    xz(m, mirror([[1.0, -.42], [1.20, -.42], [1.20, .95], [1.0, .95]], sx), -.43, .43, shell, .025);
    xz(m, mirror([[.92, -.78], [1.0, -.78], [1.0, 1.0], [.92, 1.0]], sx), -.30, .30, black, .015);
    xz(m, mirror([[.66, 1.03], [1.0, 1.03], [1.0, .62]], sx), -.2, .2, black, .01);
    for (const sy of [-1, 1]) {
      for (const z of [-.25, .62]) m.obox([sx*.94, sy*.31, z], [.04, .02, .22], .006, grey);
      plate(m, [sx*1.10, sy*.43, .17], [0, sy, 0], xAxis, .16, .9, .02, shell);
      m.box([sx*1.03, sy*.432, .17], [.012, .004, .7], black);
    }
    plate(m, [sx*1.20, 0, .17], X, yAxis, .74, .66, .035, shell);
    louvre(m, [sx*1.20, 0, .53], X, yAxis, .56, .06, 3, .02);
    if (sx > 0) {
      stage = 3;
      m.obox([1.241, 0, .26], [.012, .3, .24], .004, black);
      m.box([1.2475, 0, .27], [.005, .24, .17], terminal);
      stage = 1;
    } else m.box([-1.237, 0, .27], [.004, .3, .06], black);
    // 45-degree shoulder armour at the upper corner, layered face plates front and back
    xz(m, mirror([[.62, 1.25], [.70, 1.25], [1.22, .93], [1.22, .70], [1.08, .70], [.70, 1.03]], sx), -.46, .46, shell, .03);
    for (const sy of [-1, 1]) {
      xz(m, mirror([[.72, 1.21], [1.17, .93], [1.17, .74], [1.08, .74], [.72, 1.05]], sx), sy*.46, sy*.485, dull, .008);
      for (const [x, z] of [[.82, 1.11], [1.10, .91], [1.10, .79]]) m.bolt([sx*x, sy*.485, z], [0, sy, 0], .012);
    }
    // side armour of the upper tower: wider than the pillar, chamfered lower corners, slot
    yz(m, [[-.43, .60], [.43, .60], [.52, .70], [.52, .98], [-.52, .98], [-.52, .70]], sx*1.0, sx*1.225, shell, .02);
    louvre(m, [sx*1.225, 0, .86], X, yAxis, .34, .05, 1, .015);
    for (const [a, b] of corners) m.bolt([sx*1.225, a*.42, .79 + b*.13], X, .012);
    // top corner cap (chamfered side silhouette), sockets on top
    yz(m, [[-.50, 1.03], [.50, 1.03], [.50, 1.18], [.34, 1.24], [-.34, 1.24], [-.50, 1.18]], sx*.36, sx*.70, shell, .025);
    for (const sy of [-1, 1]) {
      annulus(m, up, 1.232, 1.25, .035, .055, chrome, S(20), [sx*.53, sy*.2, 0]);
      m.cylinder([sx*.53, sy*.2, 1.243], up, .006, .036, black, S(16), xAxis);
    }
    // conduits: upper corners (from the beam, round the window corner, down the column) and lower corners (into the deck)
    stage = 2;
    for (const sy of [-1, 1]) {
      const y = sy*.36;
      pipe(m, [[sx*.55, y, 1.03], [sx*.58, y, .93], [sx*.72, y, .84], [sx*.95, y, .74], [sx*.95, y, .50]], .034);
      pipe(m, [[sx*.95, y, -.14], [sx*.92, y, -.36], [sx*.76, y, -.44], [sx*.68, y, -.60], [sx*.58, y, -.77]], .034);
    }
  }
  // ---- top beam between the caps: front and back vent slots, underside housing
  stage = 2;
  xz(m, [[-.62, 1.03], [.62, 1.03], [.62, 1.20], [-.62, 1.20]], -.45, .45, dull, .025);
  m.obox([0, 0, 1.21], [.74, .64, .03], .012, shell);
  for (const sy of [-1, 1]) {
    louvre(m, [0, sy*.45, 1.115], [0, sy, 0], xAxis, .56, .06, 2, .02);
    for (const sx of [-1, 1]) m.bolt([sx*.45, sy*.45, 1.115], [0, sy, 0], .013);
  }
  sideHousings(m, V);
  void zc;
}

// ---------------------------------------------------------------- Capital frame (5 m): sheet "Capital Subspace Generator"
// Its own heavy architecture: raised emitter housing on a deep top beam, stepped outer towers with hexagonal shoulder armour,
// inner pillars kinked round the ring sweep, top and bottom diagonal braces, big corner blocks (access hatch left, fin grille
// right), 3D cooling fin stacks and inverted-V braces on the tower sides, a thick plinth with vents and a status strip.
// Depths follow the side view: tower 1.2 m, top and lower body 1.7-1.9 m, plinth 3.1 m on a full-cell footing.
function frameCapital(m, V) {
  const H = 2.5;
  // ---- plinth
  stage = 0;
  m.obox([0, 0, -2.39], [4.88, 4.88, .14], .03, black);
  underside(m, V, .04, 2.44);
  m.obox([0, 0, -1.99], [3.5, 2.9, .66], .05, dull);
  m.obox([0, 0, -1.675], [3.3, 2.1, .04], .015, black);
  for (const [a, b] of corners) {
    const cx = a*2.07, cy = b*1.17;
    m.obox([cx, cy, -1.96], [.74, .76, .72], .07, shell);
    m.bolt([cx + a*.22, b*1.55, -1.75], [0, b, 0], .025);
    m.box([cx, b*1.552, -2.15], [.5, .008, .06], black);
    annulus(m, up, -1.62, -1.59, .09, .14, chrome, S(24), [cx, cy, 0]);
    m.cylinder([cx, cy, -1.605], up, .01, .09, black, S(20), xAxis);
  }
  for (const sx of [-1, 1]) {
    m.obox([sx*2.0, 0, -1.98], [.88, 1.6, .7], .05, grey);
    louvre(m, [sx*2.44, 0, -2.08], [sx, 0, 0], yAxis, 1.0, .24, 5, .03);
  }
  for (const sy of [-1, 1]) {
    const N = [0, sy, 0];
    plate(m, [0, sy*1.45, -1.74], N, xAxis, 2.9, .14, .04, shell, false);
    xz(m, [[-.62, -1.84], [.62, -1.84], [.62, -2.36], [-.62, -2.36]], sy*1.45, sy*1.53, shell, .02);
    xz(m, [[-.98, -2.12], [.98, -2.12], [.86, -2.36], [-.86, -2.36]], sy*1.45, sy*1.50, grey, .015);
    if (sy < 0) slot(m, [0, -1.53, -2.02], N, xAxis, .55, .06, status);
    else louvre(m, [0, 1.53, -2.0], N, xAxis, .8, .14, 3, .02);
    plate(m, [0, sy*1.53, -2.24], N, xAxis, .7, .16, .02, grey);
    for (const sx of [-1, 1]) {
      louvre(m, [sx*1.38, sy*1.452, -2.2], N, zAxis, .26, .46, 8, .05);
    }
  }
  // ---- pedestal, spindles
  xy(m, oct(.66), -1.67, -1.60, shell, .03);
  xy(m, oct(.52), -1.60, -1.575, grey, .015);
  for (let i = 0; i < 8; i++) { const t = i*tau/8; m.bolt([Math.cos(t)*.59, Math.sin(t)*.59, -1.60], up, .022); }
  spindle(m, V, -1, -1.575, .32);
  for (const sx of [-1, 1]) for (const sy of [-1, 1]) xz(m, [[sx*.95, -1.66], [sx*1.35, -1.66], [sx*1.35, -1.50], [sx*.95, -1.50]], sy*.22, sy*.54, shell, .025);
  // ---- towers
  for (const sx of [-1, 1]) {
    const X = [sx, 0, 0];
    stage = 1;
    // outer tower: side silhouette in three depths, front armour plates, outer edge plates
    xz(m, mirror([[1.80, -1.67], [2.40, -1.67], [2.40, 1.70], [2.02, 2.22], [1.80, 2.22]], sx), -.60, .60, shell, .04);
    yz(m, [[-.95, -1.67], [.95, -1.67], [.95, -.95], [.75, -.70], [-.75, -.70], [-.95, -.95]], sx*1.80, sx*2.36, shell, .04);
    yz(m, [[-.75, 1.25], [.75, 1.25], [.85, 1.40], [.85, 2.10], [.62, 2.30], [-.62, 2.30], [-.85, 2.10], [-.85, 1.40]], sx*1.82, sx*2.30, dull, .04);
    for (const sy of [-1, 1]) {
      const F = [0, sy, 0];
      xz(m, mirror([[1.86, 1.36], [2.36, 1.36], [2.36, 1.66], [2.04, 2.10], [1.86, 2.10]], sx), sy*.85, sy*.90, dull, .015);
      xz(m, mirror([[1.86, -.62], [2.36, -.62], [2.36, 1.20], [1.86, 1.20]], sx), sy*.60, sy*.645, shell, .015);
      for (const z of [-.45, 1.05, 1.55, 2.0]) m.bolt([sx*2.25, sy*(z > 1.3 ? .90 : .645), z], F, .022);
      m.box([sx*2.11, sy*.647, .3], [.02, .006, 1.5], black);
    }
    for (const [z0, z1] of [[-.40, .45], [.55, 1.20]]) plate(m, [sx*2.40, 0, (z0 + z1)/2], X, yAxis, .9, z1 - z0, .04, shell);
    // access plate, slot and cooling fins on the tower side (side view)
    louvre(m, [sx*2.44, 0, .92], X, yAxis, .5, .1, 2, .02);
    fins(m, [sx*2.30, 0, 1.70], X, zAxis, .70, 1.0, 7, .13);
    fins(m, [sx*2.36, 0, -1.30], X, zAxis, .60, 1.0, 8, .12);
    for (const sy of [-1, 1]) yz(m, [[sy*.10, -.42], [sy*.32, -.42], [sy*.86, -.98], [sy*.64, -.98]], sx*2.36, sx*2.47, dull, .02);
    // inner pillars: kinked round the ring sweep (upper and lower parts, angled ends), lit strip
    xz(m, mirror([[1.47, .82], [1.80, .50], [1.80, 1.87], [1.47, 1.87]], sx), -.42, .42, shell, .03);
    xz(m, mirror([[1.47, -1.67], [1.80, -1.67], [1.80, -.30], [1.47, -.62]], sx), -.42, .42, shell, .03);
    for (const sy of [-1, 1]) {
      slot(m, [sx*1.62, sy*.42, -1.05], [0, sy, 0], zAxis, .5, .06, status);
      slot(m, [sx*1.62, sy*.42, 1.4], [0, sy, 0], zAxis, .4, .06, status);
      for (const z of [-1.5, -.8, 1.0, 1.75]) m.bolt([sx*1.53, sy*.42, z], [0, sy, 0], .02);
    }
    // corner blocks at the foot of the tower: access hatch (left), fin grille (right)
    for (const sy of [-1, 1]) {
      const F = [0, sy, 0];
      m.obox([sx*2.12, sy*.78, -1.30], [.62, .34, .74], .05, shell);
      if (sx < 0) plate(m, [sx*2.12, sy*.95, -1.30], F, xAxis, .4, .5, .03, grey);
      else fins(m, [sx*2.12, sy*.95, -1.30], F, zAxis, .54, .38, 6, .05);
    }
    // diagonal braces: lower A-frame to the plinth, upper to the top beam (front and back planes)
    for (const sy of [-1, 1]) {
      xz(m, mirror([[1.04, -1.67], [1.30, -1.67], [1.80, -.86], [1.80, -.62]], sx), sy*.30, sy*.46, grey, .025);
      xz(m, mirror([[1.28, 1.87], [1.50, 1.87], [1.80, 1.55], [1.80, 1.33]], sx), sy*.30, sy*.46, grey, .025);
    }
    // conduits along the inner pillars
    stage = 2;
    for (const sy of [-1, 1]) {
      const y = sy*.52;
      pipe(m, [[sx*1.40, y, 1.87], [sx*1.42, y, 1.60], [sx*1.62, y, 1.30], [sx*1.70, y, 1.0]], .05);
      pipe(m, [[sx*1.70, y, -.55], [sx*1.62, y, -.85], [sx*1.30, y, -1.40], [sx*1.20, y, -1.67]], .05);
    }
  }
  // ---- top: deep beam, upper corner blocks, raised emitter housing with violet strip, spindle housing under it
  stage = 2;
  xz(m, [[-1.80, 1.87], [1.80, 1.87], [1.80, 2.24], [-1.80, 2.24]], -.70, .70, dull, .04);
  for (const sy of [-1, 1]) {
    for (const sx of [-1, 1]) plate(m, [sx*1.28, sy*.70, 2.05], [0, sy, 0], xAxis, .7, .26, .03, shell);
  }
  for (const sx of [-1, 1]) {
    xz(m, mirror([[1.30, 1.87], [1.84, 1.87], [1.84, 2.18], [1.60, 2.46], [1.30, 2.46]], sx), -.80, .80, shell, .04);
    for (const sy of [-1, 1]) xz(m, mirror([[1.36, 1.93], [1.78, 1.93], [1.78, 2.15], [1.58, 2.39], [1.36, 2.39]], sx), sy*.80, sy*.83, dull, .01);
    for (const sy of [-1, 1]) m.bolt([sx*1.57, sy*.85, 2.15], [0, sy, 0], .022);
    annulus(m, up, 2.45, 2.475, .07, .11, chrome, S(24), [sx*1.57, .4, 0]);
    m.cylinder([sx*1.57, .4, 2.465], up, .02, .07, warn, S(16), xAxis);
  }
  xz(m, [[-.78, 1.95], [.78, 1.95], [.78, 2.36], [.62, 2.44], [-.62, 2.44], [-.78, 2.36]], -.80, .80, shell, .04);
  xz(m, [[-.56, 2.36], [.56, 2.36], [.56, 2.5], [-.56, 2.5]], -.55, .55, grey, .03);
  for (const sy of [-1, 1]) {
    slot(m, [0, sy*.80, 2.13], [0, sy, 0], xAxis, .62, .07, status);
    plate(m, [0, sy*.80, 2.31], [0, sy, 0], xAxis, 1.1, .08, .02, grey, false);
    louvre(m, [0, sy*.55, 2.415], [0, sy, 0], xAxis, .8, .05, 2, .02);
  }
  spindle(m, V, 1, 1.87, .32);
  sideHousings(m, V);
  void H;
}

// ---------------------------------------------------------------- impostors (last LOD, one material)
// plinth slab + portal block (24 triangles)
function impostorBox(m, H) { m.box([0,0,-.8*H], [2*H, 1.5*H, .4*H], shell); m.box([0,0,.2*H], [2*H, .8*H, 1.6*H], shell); }
function impostorRing(m, V, k) {
  const r = V.rings[k], F = V.FR[k], ro = r.R + r.w/2 + r.tw, ri = r.R - r.w/2, da = r.d/2;
  m.profile([0,0,0], F.n, [[-da,ri],[-da,ro]], shell, 8, 0, tau, F.a);
  m.profile([0,0,0], F.n, [[da,ro],[da,ri]], shell, 8, 0, tau, F.a);
}

// ================================================================ writers
const FBX_HEADER = `; FBX 7.4.0 project file
FBXHeaderExtension: { FBXHeaderVersion: 1003 FBXVersion: 7400 }
GlobalSettings: { Version: 1000 Properties70: {
 P: "UpAxis", "int", "Integer", "",1
 P: "UpAxisSign", "int", "Integer", "",1
 P: "FrontAxis", "int", "Integer", "",2
 P: "FrontAxisSign", "int", "Integer", "",-1
 P: "CoordAxis", "int", "Integer", "",0
 P: "CoordAxisSign", "int", "Integer", "",1
 P: "UnitScaleFactor", "double", "Number", "",1
} }
`;
function fbx(groups, single=false) {
  const mat = f => single ? shell : f.material;
  const materials = [...new Set(groups.flatMap(g=>g.faces.map(mat)))];
  const data = (key, values) => `${key}: *${values.length} { a: ${values.map(v=>Number(v.toFixed(7))).join(',')} }`;
  const objects=[], links=[];
  let triangles=0;
  groups.forEach(({name,group,section,faces,fracture},index)=>{
    const vertices=[], polygons=[], normals=[], uv=[], uvIndices=[], surface=[];
    for(const face of faces){
      const scale = uvScale[face.material.replace(/_Subpart$/,'')] ?? .25;
      for(let i=1;i<face.points.length-1;i++){
        const indices=[0,i,i+1], points=indices.map(k=>face.points[k]);
        const normal=cross(sub(points[1],points[0]),sub(points[2],points[0]));
        if(Math.hypot(...normal)<1e-9) continue;
        const start=vertices.length/3, n=unit(normal);
        const projection = n.map(Math.abs).indexOf(Math.max(...n.map(Math.abs)));
        points.forEach((point,j)=>{
          vertices.push(...toGame(point));
          normals.push(...toGame(face.normals?.[indices[j]]??n));
          uv.push(...(face.uv ? face.uv[indices[j]] : point.filter((_,k)=>k!==projection).map(v=>v*scale+.5)));
          uvIndices.push(start+j);
        });
        polygons.push(start,start+1,-start-3);
        surface.push(materials.indexOf(mat(face)));
        triangles++;
      }
    }
    const g=10+index, m=20+index;
    objects.push(`Geometry: ${g}, "Geometry::${name}", "Mesh" {
      ${data('Vertices',vertices)}
      ${data('PolygonVertexIndex',polygons)}
      LayerElementNormal: 0 { Version: 101 Name: "" MappingInformationType: "ByPolygonVertex" ReferenceInformationType: "Direct" ${data('Normals',normals)} }
      LayerElementUV: 0 { Version: 101 Name: "UVMap" MappingInformationType: "ByPolygonVertex" ReferenceInformationType: "IndexToDirect" ${data('UV',uv)} ${data('UVIndex',uvIndices)} }
      LayerElementMaterial: 0 { Version: 101 Name: "" MappingInformationType: "ByPolygon" ReferenceInformationType: "IndexToDirect" ${data('Materials',surface)} }
      Layer: 0 { Version: 100 LayerElement: { Type: "LayerElementNormal" TypedIndex: 0 } LayerElement: { Type: "LayerElementUV" TypedIndex: 0 } LayerElement: { Type: "LayerElementMaterial" TypedIndex: 0 } }
    }`);
    const sec=section?` P: "SECTION", "KString", "", "U", "${section}"`:'';
    const prop=fracture?`Properties70: { P: "GROUP", "KString", "", "U", "${group??name}"${sec} }`:(sec?`Properties70: {${sec} }`:'');
    objects.push(`Model: ${m}, "Model::${name}", "Mesh" { Version: 232 ${prop} Shading: T Culling: "CullingOff" }`);
    links.push(`C: "OO",${g},${m}`, ...materials.map((_,i)=>`C: "OO",${100+i},${m}`), `C: "OO",${m},0`);
  });
  materials.forEach((name,i)=>objects.push(`Material: ${100+i}, "Material::${name}", "" { Version: 102 ShadingModel: "phong" MultiLayer: 0 }`));
  return {materials, triangles, contents:`${FBX_HEADER}Objects: {\n${objects.join('\n')}\n}\nConnections: {\n${links.join('\n')}\n}\n`};
}
const md5 = file => createHash('md5').update(fs.readFileSync(file)).digest('base64');
function meta(file, id) {
  write(file + '.meta', {"$Bundles": {"Game2": "4.0.0.3169", "System.Runtime": "1.0.0.0", "VRage": "4.0.0.3169"},
    "$Type": "VRage:Keen.VRage.ContentPipeline.Metafiles.MetaData",
    "$Value": {"AssetID": id, "InternalItems": [
      {"$Type": "VRage:Keen.VRage.ContentPipeline.Project.Structure.FileInfoMetaDataItem", "FileHash": md5(file)},
      {"$Type": "VRage:Keen.VRage.ContentPipeline.Project.Features.AssetProcessing.AssetProcessingMetaDataItem",
       "ProcessorInfo": {"Version": 0, "Identifier": ""}, "ContentFiles": null, "Problems": [], "DependenciesHashes": [], "AssetHash": "",
       "OverrideDetachedState": false, "IgnoredErrors": "None"}]}});
}
function folderMeta(dir, id) {
  write(dir + '.meta', {"$Bundles": {"System.Runtime": "1.0.0.0", "VRage": "2.0.1.5907"}, "$Type": "VRage:Keen.VRage.ContentPipeline.Metafiles.MetaData",
    "$Value": {"AssetID": id, "InternalItems": []}});
}
function boxGltf(file, boxes) {   // boxes: [name, [cx,cy,cz], [sx,sy,sz]] in model space
  const r = v => Math.round(v*1e6)/1e6;
  write(file, {asset: {version: '2.0'}, extensionsUsed: ['MSFT_collision_primitives', 'MSFT_rigid_bodies'],
    extensions: {MSFT_collision_primitives: {colliders: boxes.map(([,, size]) => ({collisionSystems: ['System_0'], collideWithSystems: ['System_0'], box: {size: size.map(r)}}))},
                 MSFT_rigid_bodies: {physicsMaterials: [{staticFriction: .5, dynamicFriction: .5, restitution: 0}]}},
    scene: 0, scenes: [{nodes: boxes.map((_, i) => i)}],
    nodes: boxes.map(([name, c], i) => ({name, extensions: {MSFT_rigid_bodies: {rigidBody: {inverseMass: 1}, collider: i, physicsMaterial: 0}}, translation: c.map(r)}))});
}
const OFFSET = {Translation: {X: .125, Y: .125, Z: .125}, Rotation: {X: 0, Y: 0, Z: 0}, Scale: 1};   // the SDK's block model offset (vanilla, LPT)
const ZERO = {Translation: {X: 0, Y: 0, Z: 0}, Rotation: {X: 0, Y: 0, Z: 0}, Scale: 1};
function modelAsset(file, id, lods, collision, offset) {
  const all = [...new Set(lods.flatMap(l => l.materials))];
  write(file, {"$Bundles": {"System.Runtime": "1.0.0.0", "VRage": "2.0.1.4511"}, "$Type": "VRage:Keen.VRage.ContentPipeline.Models.ModelAssetData",
    "$Value": {MaterialAssignments: all.map(MaterialName => ({MaterialName, MaterialReference: materialRef(MaterialName)})), MaterialStateOverrides: [],
      GeometryAssets: lods.map((l, i) => ({AssetReference: '{G}' + l.id, UsedMaterials: l.materials, Transformations: i === 0 && offset ? OFFSET : ZERO})),
      SnapToGrid: false, SuggestedModelSize: null, CollisionShapesAsset: collision}});
  meta(file, id);
}
function writeLods(dir, stem, key, perLod, singleLast) {
  return perLod.map((groups, i) => {
    const geometry = fbx(groups.filter(g => g.faces.length), singleLast && i === perLod.length - 1);
    const file = path.join(dir, i ? `${stem}_LOD${i}.fbx` : `${stem}.fbx`), id = uuid5(`Model.${key}.LOD${i}`);
    fs.writeFileSync(file, geometry.contents);
    meta(file, id);
    return {...geometry, id, file};
  });
}

// ---------------------------------------------------------------- envelope checks (LOD0, author space, rest pose)
function samples(faces, step) {
  const pts = [];
  for (const f of faces) for (let i = 1; i < f.points.length - 1; i++) {
    const A = f.points[0], B = f.points[i], C = f.points[i+1];
    const n = Math.max(1, Math.ceil(Math.max(Math.hypot(...sub(B,A)), Math.hypot(...sub(C,B)), Math.hypot(...sub(A,C)))/step));
    for (let u = 0; u <= n; u++) for (let v = 0; v <= n - u; v++) pts.push(add(A, add(mul(sub(B,A), u/n), mul(sub(C,A), v/n))));
  }
  return pts;
}
const axial = (p, a) => { const t = dot(p, a); return [t, Math.hypot(...sub(p, mul(a, t)))]; };
// Solid of revolution of a part about its axis: per axial bin, the radius intervals its surface occupies.
function revolve(points, a, bin) {
  const m = new Map();
  for (const p of points) { const [t, r] = axial(p, a), k = Math.floor(t/bin); (m.get(k) ?? m.set(k, []).get(k)).push([t, r]); }
  for (const [k, tr] of m) {
    const rs = tr.map(x => x[1]).sort((x, y) => x - y), ts = tr.map(x => x[0]);
    const iv = []; let lo = rs[0], hi = rs[0];
    for (const r of rs.slice(1)) { if (r - hi > .02) { iv.push([lo, hi]); lo = r; } hi = r; }
    iv.push([lo, hi]);
    m.set(k, {tlo: ts.reduce((x, y) => Math.min(x, y)), thi: ts.reduce((x, y) => Math.max(x, y)), iv});
  }
  return m;
}
function clearance(staticPts, moving, a, descendants, label, minGap) {
  const bin = .01, prof = revolve(moving, a, bin);
  const shells = descendants.map(d => { const ds = d.map(p => Math.hypot(...p)); return [ds.reduce((x, y) => Math.min(x, y)), ds.reduce((x, y) => Math.max(x, y))]; });
  let worst = Infinity, at = null;
  for (const q of staticPts) {
    const [t, r] = axial(q, a);
    for (let k = Math.floor((t - minGap)/bin); k <= Math.floor((t + minGap)/bin); k++)
    { const b = prof.get(k); if (!b) continue; const ax = t < b.tlo ? b.tlo - t : t > b.thi ? t - b.thi : 0;
      for (const [lo, hi] of b.iv) { const g = Math.max(ax, r < lo ? lo - r : r > hi ? r - hi : -(Math.min(r - lo, hi - r))); if (g < worst) { worst = g; at = q; } } }
    const d = Math.hypot(...q);
    for (const [lo, hi] of shells) { const g = d < lo ? lo - d : d > hi ? d - hi : -1; if (g < worst) { worst = g; at = q; } }
  }
  assert(worst >= minGap, `${label}: clearance ${worst.toFixed(4)} m < ${minGap} at ${at?.map(v => v.toFixed(3))}`);
  return worst;
}

// ---------------------------------------------------------------- build and write
const LODS = [0, 1, 2, 3, 4];
const fold = {
  2: {[filament]: core, [dull]: grey, [stripes]: yellow, [brushed]: grey, [grille]: black, [charge(1)]: status, [charge(2)]: status, [charge(3)]: status, [charge(4)]: status},
  3: {[filament]: core, [dull]: grey, [stripes]: shell, [brushed]: grey, [grille]: black, [yellow]: shell, [chrome]: grey, [warn]: status, [terminal]: black,
      [charge(1)]: status, [charge(2)]: status, [charge(3)]: status, [charge(4)]: status},
};
const remap = (faces, q) => fold[q] ? faces.map(f => ({...f, material: fold[q][f.material] ?? f.material})) : faces;
const subpart = faces => faces.map(f => ({...f, material: f.material + '_Subpart'}));
const manifest = {};
fs.mkdirSync(ROOT, {recursive: true});
folderMeta(ROOT, uuid5('SubspaceDrive.folder.Generator.Models'));

for (const [variant, V] of Object.entries(VARIANTS)) {
  const Nm = variant === 'Standard' ? 'SubspaceFieldGenerator' : 'SubspaceFieldGeneratorCapital';
  const dir = path.join(ROOT, variant), H = V.H;
  fs.mkdirSync(dir, {recursive: true});
  for (const f of fs.readdirSync(dir)) fs.rmSync(path.join(dir, f));
  folderMeta(dir, uuid5(`SubspaceDrive.folder.Generator.Models.${variant}`));
  KS = V.s;
  const built = {};
  const src = V.source && read(V.source);
  if (src) V.zc = src.zc;
  // Blender game mesh: per material a flat list of triangle corners (position 3, normal 3, uv 2); Terminal faces form the terminal section,
  // and so do the faces of the terminal access cover (Phase 7A-2: src.terminal, its box in block space, replaces the old screen)
  const tb = src && src.terminal, inBox = p => tb && p.every((v, k) => v >= tb[0][k] - 1e-4 && v <= tb[1][k] + 1e-4);
  const imported = group => Object.entries(group || {}).flatMap(([material, a]) => {
    const faces = [];
    for (let i = 0; i < a.length; i += 24) {
      const c = [0, 8, 16].map(o => a.slice(i + o, i + o + 8));
      faces.push({points: c.map(v => v.slice(0, 3)), normals: c.map(v => v.slice(3, 6)), uv: c.map(v => v.slice(6, 8)), material,
                  stage: material === terminal || c.every(v => inBox(v.slice(0, 3))) ? 3 : 0});
    }
    return faces;
  });
  for (const q of LODS) {
    Q = q;
    const base = mesh();
    let rings;
    if (src && q < 4) {
      base.faces.push(...imported(src.lods[q].base));
      rings = V.rings.map((_, k) => imported(src.lods[q]['ring' + (k + 1)]));
    } else {
      if (q < 4) { V.frame(base, V); buildCore(base, V); } else impostorBox(base, H);   // frame() also sets V.bearing, which ring 1 uses
      rings = V.rings.map((_, k) => { const m = mesh(); if (q < 4) buildRing(m, V, k); else impostorRing(m, V, k); return m.faces; });
    }
    built[q] = {base: remap(base.faces, q), rings: rings.map(f => remap(f, q))};
    if (process.env.TRIS && q === +process.env.TRIS) { const c = {}; for (const f of base.faces) c[f.material] = (c[f.material] || 0) + f.points.length - 2; console.log(variant, JSON.stringify(c)); }
  }
  // ---- checks on LOD0
  const B = built[0];
  // rings are authored about the pivot (0, 0, zc); the base in block space
  const shift = (faces, dz) => faces.map(f => ({...f, points: f.points.map(p => [p[0], p[1], p[2] + dz])}));
  const all = [...B.base, ...B.rings.flatMap(f => shift(f, V.zc))];
  assert(all.every(f => f.points.every(p => p.every(Number.isFinite))), 'finite geometry');
  const extent = all.reduce((m, f) => f.points.reduce((n, p) => Math.max(n, ...p.map(Math.abs)), m), 0);
  const out = all.find(f => f.points.some(p => p.some(v => Math.abs(v) > H + 1e-6)));
  assert(extent <= H + 1e-6, `${variant} leaves its ${2*H} m cell: ${extent} (${out?.material} at ${out?.points[0].map(v => v.toFixed(3))})`);
  const step = .012*V.s, gap = .01*V.s;
  const pts = [samples(shift(B.base, -V.zc), step), ...B.rings.map(f => samples(f, step))];
  const gaps = [];
  for (let k = 0; k < V.rings.length; k++) {
    const parent = k === 0 ? pts[0] : pts[k];
    gaps.push(clearance(parent, pts[k+1], V.FR[k].a, pts.slice(k+2), `${variant} ring ${k+1} vs ${k ? 'ring ' + k : 'frame and core'}`, gap));
  }
  // ---- base model (frame + core), terminal section
  const terminalGroup = (faces, q) => [{name: Nm + '_Base', faces: faces.filter(f => f.stage !== 3)},
                                       {name: Nm + '_Terminal', section: q < 2 ? 'TerminalRight' : undefined, faces: faces.filter(f => f.stage === 3)}];
  const baseLods = writeLods(dir, Nm, `${Nm}.Base`, LODS.map(q => terminalGroup(built[q].base, q)), true);
  const collisionBase = path.join(dir, `${Nm}_collision.gltf`), t = .02*V.s;
  boxGltf(collisionBase, [['Block', [0,0,0], [2*H, 2*H, 2*H]],
    ...[[0,'x'],[1,'y'],[2,'z']].flatMap(([i, axis]) => [-1, 1].map(sg => {
      const c = [0,0,0], size = [2*H, 2*H, 2*H]; c[i] = sg*(H - t/2); size[i] = t;
      return [`mountpoints_${sg < 0 ? 'n' : 'p'}${axis}`, c, size];
    }))]);
  const collisionBaseId = uuid5(`Model.${Nm}.collision`);
  meta(collisionBase, collisionBaseId);
  const baseId = uuid5(`Model.${Nm}.Base.model`);
  modelAsset(path.join(dir, `${Nm}.model`), baseId, baseLods,
    {AssetReference: '{G}' + collisionBaseId, GroupsByFracture: [], GeneratePreciseCollider: true}, true);
  // ---- fractured (whole block, rings baked with _Subpart materials, two halves)
  const fracturedLods = writeLods(dir, `${Nm}_Fractured`, `${Nm}.Fractured`, LODS.map(q => {
    if (q === 4) return [false, true].map((right, i) => { const m = mesh(); Q = 4; m.box([(right ? 1 : -1)*H/2, 0, 0], [H, 2*H, 2*H], shell); return {name: `Fracture_0${i+1}`, group: `Fracture_0${i+1}`, faces: m.faces, fracture: true}; });
    // the debris carries the rings one detail level coarser (budget: base and rings together in one model)
    const whole = [...built[q].base, ...built[[0, 2, 3, 3][q]].rings.flatMap(f => subpart(shift(f, V.zc)))];
    return [false, true].flatMap((right, i) => { const h = half(whole, right), g = `Fracture_0${i+1}`;
      return [{name: g, group: g, faces: h.filter(f => f.stage !== 3), fracture: true},
              {name: g + '_T', group: g, section: q < 2 && right ? 'TerminalRight' : undefined, faces: h.filter(f => f.stage === 3), fracture: true}]; });
  }), true);
  const collisionFr = path.join(dir, `${Nm}_Fractured_collision.gltf`), collisionFrId = uuid5(`Model.${Nm}.Fractured.collision`);
  boxGltf(collisionFr, [['Fracture_01', [-H/2, 0, 0], [H, 2*H, 2*H]], ['Fracture_02', [H/2, 0, 0], [H, 2*H, 2*H]]]);
  meta(collisionFr, collisionFrId);
  const fracCollision = {AssetReference: '{G}' + collisionFrId, GroupsByFracture: ['Fracture_01', 'Fracture_02'].map(g => ({FractureId: g, ModelGroups: [g]})), GeneratePreciseCollider: true};
  const fracturedId = uuid5(`Model.${Nm}.Fractured.model`);
  modelAsset(path.join(dir, `${Nm}_Fractured.model`), fracturedId, fracturedLods, fracCollision, true);
  // ---- damaged: LOD0 of the fractured model bent and dented (LPT make-damaged), LOD1+ shared with the fractured model
  let text = fs.readFileSync(fracturedLods[0].file, 'utf8');
  const zs = [...text.matchAll(/Vertices: \*\d+ \{ a: ([^}]*) \}/g)].flatMap(m => m[1].split(',').map(Number).filter((_, i) => i % 3 === 2));
  const zLo = zs.reduce((a, b) => Math.min(a, b)), zHi = zs.reduce((a, b) => Math.max(a, b));
  const rnd = (x, y, z, k) => createHash('md5').update(`${k}:${x.toFixed(3)},${y.toFixed(3)},${z.toFixed(3)}`).digest()[0]/127.5 - 1;
  const deform = ([x, y, z]) => {
    const h = (z - zLo)/(zHi - zLo), lean = .02*V.s*h*h, tw = .015*h, c = Math.cos(tw), sn = Math.sin(tw);
    const a = .01*V.s*(.4 + Math.min(1, Math.hypot(x, y, z)/H));
    return [x*c - y*sn + lean + a*rnd(x,y,z,'x'), x*sn + y*c + a*rnd(x,y,z,'y'), z - .012*V.s*h*h + a*rnd(x,y,z,'z')];
  };
  text = text.replace(/Vertices: \*(\d+) \{ a: ([^}]*) \}/g, (_, count, list) => {
    const v = list.split(',').map(Number), out = [];
    for (let i = 0; i < v.length; i += 3) out.push(...deform(v.slice(i, i + 3)));
    return `Vertices: *${count} { a: ${out.map(x => Number(x.toFixed(7))).join(',')} }`;
  });
  const damagedFile = path.join(dir, `${Nm}_Damaged.fbx`), damagedFbxId = uuid5(`Model.${Nm}.Damaged.LOD0`);
  fs.writeFileSync(damagedFile, text); meta(damagedFile, damagedFbxId);
  const damagedId = uuid5(`Model.${Nm}.Damaged.model`);
  modelAsset(path.join(dir, `${Nm}_Damaged.model`), damagedId, [{...fracturedLods[0], id: damagedFbxId}, ...fracturedLods.slice(1)], fracCollision, true);
  // ---- ring subparts (centred on the block centre = their pivot; no collider, like the vanilla gyroscope rings)
  const ringIds = V.rings.map((_, k) => {
    // the SDK picks the LOD count from the bounding-box surface (ModelLimitsChecker.GetOptimalNumberOfLODs): 4 below ~13.7 m2
    // (past 25/74 of the way from the 0.5 m to the 2.5 m size row), 5 above. A flat ring is small; ring 3's gimbal cage is a cube.
    const pts = built[0].rings[k].flatMap(f => f.points), ext = [0, 1, 2].map(i => Math.max(...pts.map(p => p[i])) - Math.min(...pts.map(p => p[i])));
    const boxSurface = 2 * (ext[0] * ext[1] + ext[1] * ext[2] + ext[2] * ext[0]);
    const levels = boxSurface < 13.7 ? [0, 2, 3, 4] : LODS;
    const lods = writeLods(dir, `${Nm}_Ring${k+1}`, `${Nm}.Ring${k+1}`, levels.map(q => [{name: `${Nm}_Ring${k+1}`, faces: built[q].rings[k]}]), true);
    const id = uuid5(`Model.${Nm}.Ring${k+1}.model`);
    modelAsset(path.join(dir, `${Nm}_Ring${k+1}.model`), id, lods, {AssetReference: null, GroupsByFracture: []}, false);
    return {id, tris: lods.map(l => l.triangles), materials: lods.map(l => l.materials.length)};
  });
  // ---- manifest for make-generator-mod.py
  const parts = lods => [...new Set(lods.flatMap(l => [...l.contents.matchAll(/Model: \d+, "Model::(\w+)", "Mesh" \{ Version: 232 Properties70: \{ P: "GROUP", "KString", "", "U", "(\w+)"/g)].map(m => m[2])))];
  const fracturedParts = [...new Set(fracturedLods.slice(0, -1).flatMap(l => {
    const mats = [...l.contents.matchAll(/Material: \d+, "Material::(\w+)"/g)].map(m => m[1]);
    const groups = [...l.contents.matchAll(/Model: \d+, "Model::(\w+)", "Mesh" \{ Version: 232 Properties70: \{ P: "GROUP", "KString", "", "U", "(\w+)"/g)].map(m => [m[1], m[2]]);
    const geo = l.contents.split('Geometry: ').slice(1);
    return geo.flatMap((g, i) => [...new Set(g.match(/Materials: \*\d+ \{ a: ([\d,]*) \}/)[1].split(',').filter(Boolean))].map(j => `${groups[i][1]}-${mats[+j]}`));
  }))].sort();
  void parts;
  const terminalFace = built[0].base.filter(f => f.stage === 3 && f.material === terminal).flatMap(f => f.points);
  const tc = [0, 1, 2].map(i => (terminalFace.reduce((m, p) => Math.max(m, p[i]), -9) + terminalFace.reduce((m, p) => Math.min(m, p[i]), 9))/2);
  manifest[variant] = {
    name: Nm, sizeMetres: 2*H, cells: Math.round(2*H/.25),
    models: {base: baseId, fractured: fracturedId, damaged: damagedId, rings: ringIds.map(r => r.id)},
    ringAxes: V.FR.map(f => toGame(f.a)),
    pivot: toGame([0, 0, V.zc]).map(v => +(v + .125).toFixed(4)),
    terminal: toGame(tc).map(v => +(v + .125).toFixed(3)),
    fracturedParts, hideWhenActive: fracturedParts.filter(p => p.endsWith('_Subpart')),
    triangles: {base: baseLods.map(l => l.triangles), fractured: fracturedLods.map(l => l.triangles), rings: ringIds.map(r => r.tris)},
    materials: {base: baseLods.map(l => l.materials.length), fractured: fracturedLods.map(l => l.materials.length), rings: ringIds.map(r => r.materials)},
    clearance: gaps.map(g => +g.toFixed(4)),
  };
  console.log(variant, JSON.stringify({triangles: manifest[variant].triangles, materials: manifest[variant].materials, clearance: manifest[variant].clearance}));
}
write(path.join(__dirname, 'generator-models.json'), manifest);
