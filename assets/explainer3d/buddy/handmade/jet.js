// A turbofan jet engine, cut open: a quarter of the shells is gone, so that one can follow the air. The front is at +z.
import { Kit, V, PI, TAU, sin, cos, min, max, lerp, smooth, opened, lathe, loft, put, around, tube, bar, bolt, box, ring, rod, circle, tint, rgb, mix, paint, metal, matte, glow, grain, through, curve } from './sculpt.js';

const FROM = PI, TURN = PI * 1.5;
/// A blade standing on radius r0, reaching r1: `w` is its length along the air's way, `a` how much it's turned, each from root to tip.
function blade(r0, r1, [w0, w1], [a0, a1], { rows = 3, bend = 0.12, thick = 0.09, sweep = 0 } = {}) {
  const wing = [[-0.5, 0], [-0.3, 0.55], [0, 0.9], [0.3, 0.6], [0.5, 0], [0.25, -0.25], [-0.25, -0.35]];
  return loft(Array.from({ length: rows }, (_, i) => {
    const t = i / (rows - 1), r = lerp(r0, r1, t), w = lerp(w0, w1, t), a = lerp(a0, a1, t);
    return wing.map(([u, v]) => { const x = u * w, y = (v * thick * (1 - t * 0.5) + bend * (0.25 - u * u) * 2) * w; const X = x * sin(a) + y * cos(a), Z = x * cos(a) - y * sin(a); return [X, Math.sqrt(max(r * r - X * X, 0.0001)), Z + sweep * sin(t * PI)]; });
  }), { angle: 0.9 });
}
const wheel = (g, n, z) => around(g, n, 'z').map(b => put(b, 0, 0, z));

export default function build() {
  const kit = new Kit();
  const white = paint(0xb9bec4, { rough: 0.35 }), lip = metal(0xdfe3e7, 0.12), titan = metal(0x767d86, 0.28), steel = metal(0xa3abb3, 0.3), blue = metal(0x7f9fc4, 0.3), hot = metal(0xffffff, 0.32), dark = metal(0x2c2f34, 0.45), inside = matte(0x8a8f94, 0.6), cutFace = matte(0xb5231a, 0.55), gold = metal(0xb98a4a, 0.4);
  const shell = (part, outer, profile, faces = cutFace) => { const o = opened(profile, FROM, TURN, 72); kit.add(part, outer, put(o.skin, 0, 0, 0, PI / 2)); kit.add(part, faces, o.faces.map(f => put(f, 0, 0, 0, PI / 2))); };
  const turned = (part, material, profile, o) => kit.add(part, material, put(lathe(profile, { sides: 64, ...o }), 0, 0, 0, PI / 2));

  // The outside: a polished lip, a white cowl, its lining.
  const outer = through([[1.06, 1.62], [1.13, 1.68], [1.21, 1.6], [1.28, 1.3], [1.31, 0.9], [1.3, 0.4], [1.24, -0.1], [1.13, -0.55], [1.09, -0.66]], 5), inner = through([[1.07, -0.66], [1.06, -0.4], [1.1, 0], [1.08, 0.5], [1.045, 0.9], [1.04, 1.3], [1.06, 1.62]], 4);
  shell('Cowl', white, [...outer.filter(p => p[1] <= 1.45 || p[0] < 1.08), [1.07, -0.66], ...inner.slice(1)].filter((p, i, a) => i === 0 || p !== a[0]).filter(p => p[1] <= 1.45).concat([[1.05, 1.44], [1.262, 1.44]]).sort((p, q) => 0));
  shell('Air inlet', lip, [[1.265, 1.45], ...outer.filter(p => p[1] > 1.45).reverse(), [1.045, 1.45]], cutFace);
  for (const z of [0.98, 0.02]) kit.add('Cowl', dark, put(opened([[1.313 - (z < 0.5 ? 0.055 : 0), z], [1.316 - (z < 0.5 ? 0.055 : 0), z], [1.316 - (z < 0.5 ? 0.055 : 0), z + 0.012], [1.313 - (z < 0.5 ? 0.055 : 0), z + 0.012]], FROM, TURN, 72).skin, 0, 0, 0, PI / 2));

  // The fan and its spinner with the white swirl.
  kit.add('Fan', titan, wheel(blade(0.3, 1.02, [0.26, 0.36], [0.35, 1.05], { rows: 8, bend: 0.1, thick: 0.05, sweep: 0.06 }), 22, 1.12));
  turned('Fan', dark, [[0, 0.95], [0.3, 0.95], [0.32, 1.0], [0.31, 1.26], [0, 1.26]]);
  const cone = curve([[1.26, 0.31], [1.4, 0.25], [1.55, 0.155], [1.66, 0.06], [1.69, 0]]);
  turned('Spinner', dark, Array.from({ length: 18 }, (_, i) => { const z = lerp(1.26, 1.69, (i / 17) ** 0.8); return [cone(z), z]; }), { soft: 0 , angle: 1 });
  kit.add('Spinner', paint(0xd8d8d4), tube(Array.from({ length: 22 }, (_, i) => { const t = i / 21, z = lerp(1.6, 1.36, t), r = cone(z) + 0.002, a = t * 5; return [cos(a) * r, sin(a) * r, z]; }), t => 0.02 * Math.sqrt(sin(PI * min(1, t + 0.03))) + 0.002, { sides: 8, steps: 3, flat: 0.3 }));
  // Behind it, still vanes that straighten the air, and struts.
  const from = i => { const a = i / 40 * TAU; return a; };
  const still = (g, n, z, part, m) => kit.add(part, m, Array.from({ length: n }, (_, i) => i / n * TAU).filter(a => { const x = -sin(a), y = cos(a); return !(x > 0.02 && y > 0.02); }).map(a => put(g.clone(), 0, 0, z, 0, 0, a)));
  still(blade(0.55, 1.08, [0.2, 0.2], [-0.35, -0.1], { bend: -0.1, thick: 0.08 }), 40, 0.66, 'Guide vanes', steel);

  // The core's casing.
  const core = [[0.52, 0.86], [0.56, 0.8], [0.585, 0.5], [0.57, 0.1], [0.54, -0.4], [0.57, -0.85], [0.56, -1.2], [0.5, -1.45]];
  shell('Core casing', inside, [...through(core, 4), ...through(core.map(([r, z]) => [r - 0.03, z]), 4).reverse()]);
  const bore = [[0.5, 0.84], [0.47, 0.5], [0.44, 0.3], [0.395, 0.0], [0.345, -0.3], [0.335, -0.36]];
  shell('Compressor casing', blue, [...bore, ...bore.map(([r, z]) => [r + 0.025, z]).reverse()]);

  // Compressor: ten wheels of blades, each smaller than the last, with still ones between them.
  const roof = curve(bore.slice().reverse().map(p => [p[1], p[0]])), hub = curve([[-0.4, 0.27], [-0.1, 0.262], [0.3, 0.24], [0.5, 0.28], [0.85, 0.3]]);
  for (let i = 0; i < 11; i++) {
    const t = i / 10, z = lerp(0.72, -0.3, t ** 0.92), w = lerp(0.075, 0.036, t), n = Math.round(lerp(30, 52, t));
    kit.add('Compressor', blue, wheel(blade(hub(z) - 0.01, roof(z) - 0.008, [w, w], [0.6, 0.95], { rows: 2, thick: 0.1 }), n, z));
    const s = z - lerp(0.052, 0.036, t); if (i < 10) still(blade(hub(s) + 0.006, roof(s) + 0.005, [w * 0.8, w * 0.8], [-0.5, -0.4], { rows: 2, bend: -0.1 }), n, s, 'Compressor vanes', steel);
  }
  turned('Compressor', steel, Array.from({ length: 30 }, (_, i) => { const z = lerp(-0.38, 0.86, i / 29); return [hub(z), z]; }), { soft: 0, angle: 1 });

  // Combustion chamber: a ring with holes, and fire inside.
  const can = [[0.33, -0.4], [0.36, -0.44], [0.475, -0.5], [0.49, -0.6], [0.47, -0.76], [0.42, -0.84]], floor = [[0.36, -0.84], [0.33, -0.76], [0.29, -0.62], [0.28, -0.5], [0.3, -0.42]];
  shell('Combustion chamber', gold, [...through(can, 3), [0.408, -0.84], ...through(can.map(([r, z]) => [r - 0.014, z]).reverse(), 3)]);
  shell('Combustion chamber', gold, [...through(floor, 3), ...through(floor.map(([r, z]) => [r + 0.012, z]).reverse(), 3)]);
  const flame = through([[0.33, -0.46], [0.43, -0.53], [0.455, -0.62], [0.43, -0.76], [0.395, -0.86], [0.375, -0.86], [0.345, -0.74], [0.31, -0.6], [0.31, -0.5]], 4, true), fire = put(opened(flame, FROM + 0.03, TURN - 0.06, 72).skin, 0, 0, 0, PI / 2), ends = opened(flame, FROM + 0.03, TURN - 0.06).faces.map(f => put(f, 0, 0, 0, PI / 2));
  kit.add('Fire', glow(0xff7a1c, 1), fire, ends);
  const holes = []; for (let i = 0; i < 44; i++) for (const [z, r] of [[-0.56, 0.49], [-0.66, 0.487], [-0.74, 0.476]]) { const a = i / 44 * TAU + z * 3; if (cos(a) > -0.02 && sin(a) > -0.02) continue; holes.push(put(rod(0.011, 0.004, 8), cos(a) * r, sin(a) * r, z, 0, 0, a - PI / 2)); }
  kit.add('Combustion chamber', dark, holes);
  for (let i = 0; i < 14; i++) { const a = PI / 2 + 0.12 + i / 14 * TAU * 0.76, c = cos(a), s = sin(a); kit.add('Fuel nozzles', steel, tube([[c * 0.63, s * 0.63, -0.36], [c * 0.52, s * 0.52, -0.37], [c * 0.4, s * 0.4, -0.38], [c * 0.38, s * 0.38, -0.47]], 0.012, { sides: 7, steps: 4 }), put(lathe([[0, 0], [0.022, 0], [0.03, 0.03], [0, 0.03]], { soft: 0.003, sides: 12 }), c * 0.38, s * 0.38, -0.5, PI / 2)); }
  kit.add('Fuel nozzles', steel, put(new (ring(1, 0.1).constructor)(0.63, 0.014, 8, 64, TAU * 0.75), 0, 0, -0.36, 0, 0, PI / 2));

  // Turbine: the hot gas turns these wheels, and they turn the fan and the compressor.
  const heat = (g, t) => tint(g, () => mix(rgb(0xd07a35), rgb(0x8d8fa6), t));
  const wide = curve([[-1.32, 0.52], [-1.1, 0.49], [-0.95, 0.44], [-0.86, 0.42]]);
  for (let i = 0; i < 6; i++) {
    const z = -0.92 - i * 0.078, t = i / 5, n = Math.round(lerp(50, 40, t));
    kit.add('Turbine', hot, wheel(heat(blade(0.31 - t * 0.02, wide(z), [0.045, 0.05], [-0.75, -1], { rows: 2, bend: -0.22, thick: 0.18 }), t), n, z), heat(put(lathe([[0.1, 0], [0.31 - t * 0.02, 0], [0.31 - t * 0.02, 0.045], [0.24, 0.045], [0.2, 0.028], [0.1, 0.028]], { soft: 0.004, sides: 56 }), 0, 0, z - 0.022, PI / 2), t));
    still(heat(blade(0.31 - t * 0.02, wide(z + 0.039) + 0.004, [0.034, 0.034], [0.6, 0.6], { rows: 2, bend: 0.2 }), min(1, t + 0.3)), n, z + 0.039, 'Turbine', hot);
  }
  shell('Turbine casing', gold, [...[-0.86, -0.95, -1.1, -1.2, -1.34].map(z => [wide(z) + 0.006, z]), ...[-1.34, -1.2, -1.1, -0.95, -0.86].map(z => [wide(z) + 0.028, z])]);

  // The way out: a cone inside a nozzle. And the shaft through everything.
  shell('Exhaust nozzle', dark, [[0.5, -1.4], [0.47, -1.62], [0.41, -1.82], [0.395, -1.82], [0.455, -1.62], [0.485, -1.4]]);
  turned('Exhaust cone', titan, through([[0, -2.02], [0.05, -1.95], [0.14, -1.75], [0.23, -1.55], [0.27, -1.4], [0.27, -1.34]], 5), { soft: 0, angle: 1 });
  turned('Shaft', steel, [[0, -1.36], [0.09, -1.36], [0.09, -0.9], [0.06, -0.86], [0.06, 0.2], [0.09, 0.3], [0.09, 0.96], [0, 0.96]]);
  turned('Shaft', metal(0xc7a35a, 0.3), [[0.07, -0.88], [0.15, -0.88], [0.15, -0.8], [0.11, -0.76], [0.11, -0.42], [0.2, -0.38], [0.2, -0.36], [0.07, -0.36]]);

  // Pipes and boxes on the core, and the strut the engine hangs from.
  for (const [a, z0, z1, r] of [[2.4, 0.4, -0.9, 0.018], [2.6, 0.45, -0.7, 0.014], [3.4, 0.3, -1.1, 0.02], [4.1, 0.5, -0.6, 0.014], [4.4, 0.2, -1.0, 0.018], [5.2, 0.45, -0.95, 0.014]]) { const p = z => [cos(a + z * 0.25) * 0.625, sin(a + z * 0.25) * 0.625, z]; kit.add('Pipes', a > 4 ? gold : steel, tube([p(z0), p(lerp(z0, z1, 0.3)), p(lerp(z0, z1, 0.65)), p(z1)], r, { sides: 7, steps: 5 })); }
  for (const [a, z] of [[2.9, 0.1], [3.8, -0.15], [4.8, 0.2]]) kit.add('Control units', dark, put(box(0.2, 0.08, 0.28, 0.02), cos(a) * 0.61, sin(a) * 0.61, z, 0, 0, a - PI / 2));
  return kit.at('Fan', 0.6, 0.35, 1.2).at('Cowl', 1.28, -0.1, 0.8).at('Fire', 0.38, 0.02, -0.65).at('Shaft', 0.08, 0.05, -0.6).at('Compressor', 0.3, 0.25, 0.3).at('Turbine', 0.35, 0.3, -1).at('Combustion chamber', 0.47, 0, -0.6).done({ turn: -40, reach: 0.1, detail: 90 });
}
