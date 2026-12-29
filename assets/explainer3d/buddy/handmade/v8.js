// A classic V8 car engine, seen as it stands on a stand. The crankshaft runs along z; the front, with the belt, looks at +z.
import { Kit, V, PI, TAU, sin, cos, min, max, hypot, slab, rounded, box, lathe, rod, bar, tube, put, loft, bolt, band, hull, circle, ring, sphere, around, tint, rgb, mix, smooth, lerp, paint, metal, matte, grain, crease, through } from './sculpt.js';

const A = PI / 4, S = Math.SQRT1_2;
// In a bank's own space: across, out from the crank, along. `side` is -1 or 1.
const bank = (g, side) => put(g, 0, 0, 0, 0, 0, -side * A);
const spot = (side, u, v, z) => [side * (v * S) + u * S * 1, v * S - side * u * S, z];

export default function build() {
  const kit = new Kit();
  const cast = grain(paint(0xb8330a, { rough: 0.5, coat: 0.3 }), { size: 0.016, depth: 0.1 }), alloy = grain(metal(0xb4b8bc, 0.45), { size: 0.014, depth: 0.09 }), chrome = metal(0xe2e6ea, 0.12), steel = metal(0x8f959b, 0.35), dark = metal(0x35383c, 0.45);
  const black = grain(matte(0x17181a, 0.5), { size: 0.016, depth: 0.22 }), rubber = matte(0x141414, 0.85), lead = paint(0xc21414, { rough: 0.45, coat: 0.5 }), pipes = metal(0xffffff, 0.3), paper = matte(0xe8dcb8, 0.9);

  // Block, sump, front cover.
  kit.add('Engine block', cast, slab(rounded([[-0.5, -0.36], [0.5, -0.36], [0.56, 0], [1.0, 0.46], [0.46, 1.0], [0.14, 0.7], [-0.14, 0.7], [-0.46, 1.0], [-1.0, 0.46], [-0.56, 0]], 0.05, 3), 2.0, { edge: 0.03 }));
  for (const s of [-1, 1]) for (let i = 0; i < 4; i++) kit.add('Engine block', cast, put(lathe([[0, 0], [0.225, 0], [0.225, 0.42], [0, 0.42]], { sides: 24, soft: 0.02 }), s * 0.6, 0.16, -0.72 + i * 0.48 + (s > 0 ? 0.05 : 0), 0, 0, -s * A));
  for (const s of [-1, 1]) for (let i = 0; i < 3; i++) kit.add('Freeze plugs', alloy, put(lathe([[0, 0], [0.085, 0], [0.085, 0.03], [0.065, 0.03], [0.06, 0.012], [0, 0.012]], { sides: 24, soft: 0.004 }), s * 0.545, -0.12, -0.6 + i * 0.6, 0, 0, -s * (PI / 2 + 0.16)));
  kit.add('Oil pan', black, put(box(1.16, 0.05, 2.02, 0.02), 0, -0.38, 0), loft([[1.0, -0.4, 0.98], [0.94, -0.62, 0.9], [0.86, -0.66, 0.86]].map(([w, y, l]) => rounded([[-w / 2, l], [w / 2, l], [w / 2, -l], [-w / 2, -l]], 0.12, 5).map(([x, z]) => [x, y, z])), { angle: 0.6 }));
  kit.add('Oil pan', black, loft([[0.86, -0.62, 0.02], [0.8, -0.95, -0.08], [0.72, -0.99, -0.12]].map(([w, y, f]) => rounded([[-w / 2, f], [w / 2, f], [w / 2, -0.88], [-w / 2, -0.88]], 0.12, 5).map(([x, z]) => [x, y, z])), { angle: 0.6 }));
  for (const s of [-1, 1]) for (let i = 0; i < 8; i++) kit.add('Oil pan', steel, put(bolt(0.028), s * 0.54, -0.405, -0.9 + i * 0.257, PI));
  kit.add('Oil filter', paint(0xf4f4f0, { rough: 0.4 }), put(lathe([[0, 0], [0.13, 0], [0.16, 0.04], [0.165, 0.34], [0.15, 0.38], [0, 0.38]], { soft: 0.03 }), -0.5, -0.34, -0.72, PI, 0, 0.25));

  for (const s of [-1, 1]) {
    const B = g => bank(g, s);
    kit.add('Cylinder heads', alloy, B(put(slab(rounded([[-0.36, 1.04], [0.36, 1.04], [0.36, 1.26], [0.27, 1.38], [-0.27, 1.38], [-0.36, 1.26]], 0.04, 3), 1.96, { edge: 0.02 }), 0, 0, 0)));
    kit.add('Head gaskets', matte(0x3a2a20), B(put(box(0.77, 0.022, 1.99, 0.005), 0, 1.035, 0)));
    // The rocker cover: wrinkled black with polished ribs.
    kit.add('Rocker covers', black, B(loft([[0.62, 1.37, 1.86], [0.62, 1.4, 1.86], [0.56, 1.43, 1.8], [0.52, 1.6, 1.76], [0.44, 1.66, 1.68], [0.3, 1.67, 1.54]].map(([w, y, l]) => rounded([[-w / 2, l / 2], [w / 2, l / 2], [w / 2, -l / 2], [-w / 2, -l / 2]], 0.09, 5).map(([x, z]) => [x, y, z])), { angle: 0.5 })));
    for (let i = 0; i < 7; i++) kit.add('Rocker covers', chrome, B(put(box(0.022, 0.05, 1.5, 0.008), -0.18 + i * 0.06, 1.675, 0)));
    for (const z of [-0.88, -0.3, 0.3, 0.88]) for (const x of [-0.285, 0.285]) kit.add('Rocker covers', chrome, B(put(bolt(0.026), x, 1.41, z)));
    if (s > 0) kit.add('Oil filler cap', chrome, B(put(lathe([[0, 0], [0.09, 0], [0.09, 0.07], [0.115, 0.08], [0.115, 0.14], [0.09, 0.16], [0, 0.165]], { soft: 0.012 }), 0, 1.67, 0.55)));
    // Exhaust: four pipes on each side sweep down into one.
    for (let i = 0; i < 4; i++) {
      const z = -0.72 + i * 0.48 + s * 0.03, k = i - 1.5, out = s * 1.0;
      const p = [[...spot(s, s * 0.34, 1.2, z)], [...spot(s, s * 0.52, 1.2, z)], [out + s * 0.32, 0.38, z - 0.03], [out + s * 0.27, 0.0, lerp(z, -0.35, 0.35)], [out + s * (0.1 + (i % 2) * 0.09), -0.38, lerp(z, -0.62, 0.8)], [s * (0.92 + (i % 2) * 0.1), -0.6, -0.78 + (i > 1 ? 0.09 : 0)], [s * (0.93 + (i % 2) * 0.07), -0.7, -1.0]];
      const g = tube(p, 0.075, { sides: 12, steps: 5 });
      kit.add('Exhaust headers', pipes, tint(g, (x, y) => { const t = smooth(-0.7, 0.65, y); return t > 0.85 ? mix(rgb(0x8a6a9a), rgb(0xb08a50), (t - 0.85) * 6) : t > 0.6 ? mix(rgb(0xc2a878), rgb(0x7a78a8), (t - 0.6) * 4) : mix(rgb(0xb9bcbf), rgb(0xc2a878), t / 0.6); }));
      kit.add('Exhaust headers', steel, bank(put(slab(rounded([[-0.11, -0.13], [0.11, -0.13], [0.11, 0.13], [-0.11, 0.13]], 0.05, 3), 0.035, { edge: 0.008 }), s * 0.375, 1.2, z, 0, PI / 2), s));
      // Spark plugs between the pipes, wired to the distributor.
      const q = z + 0.2 * (i < 3 ? 1 : -1) * 0.9, a = spot(s, s * 0.3, 1.1, q), b = spot(s, s * 0.5, 1.06, q);
      kit.add('Spark plugs', paint(0xf4f4f4), bar(a, b, 0.035, 12)); kit.add('Spark plugs', steel, bar(a, [lerp(a[0], b[0], 0.35), lerp(a[1], b[1], 0.35), q], 0.055, 6));
      const cap = [cos((i + (s > 0 ? 0 : 4)) / 8 * TAU + 0.4) * 0.1, 1.42, -1.02 + sin((i + (s > 0 ? 0 : 4)) / 8 * TAU + 0.4) * 0.1], over = 0.055 * k;
      kit.add('Spark plug wires', lead, tube([b, [b[0] + s * 0.1, b[1] + 0.05, q - 0.02], [b[0] + s * 0.05, b[1] + 0.35, q - 0.1], [s * 1.02, 1.42 + over * 0.3, lerp(q, -0.9, 0.35)], [s * 0.62, 1.52 + over * 0.3, -0.98 + over * 0.6], [cap[0] * 2, 1.62, cap[2]], cap], 0.022, { sides: 6, steps: 6 }));
    }
    kit.add('Exhaust headers', pipes, tint(lathe([[0, 0], [0.17, 0], [0.17, 0.12], [0.11, 0.32], [0.11, 0.46], [0, 0.46]], { soft: 0.02 }), () => rgb(0xb9bcbf)));
    const last = kit.parts.get(`Exhaust headers|${pipes.uuid}`).shapes; put(last.at(-1), s * 0.965, -0.68, -0.96, -PI / 2);
  }

  // Intake: eight runners from the middle to the heads, a carburettor and the air filter on top.
  kit.add('Intake manifold', alloy, put(box(0.62, 0.16, 1.7, 0.05), 0, 0.84, 0), put(box(0.46, 0.2, 0.62, 0.05), 0, 1.16, 0.02));
  for (const s of [-1, 1]) for (let i = 0; i < 4; i++) { const z = -0.72 + i * 0.48, e = spot(s, -s * 0.33, 1.2, z); kit.add('Intake manifold', alloy, tube([[s * 0.1, 1.14, z * 0.3], [s * 0.3, 1.13, z * 0.62], [e[0] - s * 0.12, e[1] + 0.02, z * 0.95], [e[0] + s * 0.04, e[1] - 0.05, z]], 0.095, { sides: 14, steps: 6 })); }
  kit.add('Carburettor', metal(0xc9b27a, 0.38), put(box(0.36, 0.07, 0.46, 0.02), 0, 1.29, 0.02), put(box(0.32, 0.17, 0.2, 0.03), 0, 1.4, 0.02), put(box(0.26, 0.15, 0.13, 0.03), 0, 1.39, 0.2), put(box(0.26, 0.15, 0.13, 0.03), 0, 1.39, -0.16));
  kit.add('Air filter', chrome, put(lathe([[0, 0], [0.3, 0], [0.58, 0.04], [0.6, 0.075], [0.55, 0.085], [0, 0.085]], { soft: 0.012, sides: 72 }), 0, 1.48, 0.02), put(lathe([[0.5, 0], [0.6, 0], [0.605, 0.04], [0.55, 0.075], [0.16, 0.13], [0.05, 0.13], [0, 0.13]], { soft: 0.015, sides: 72 }), 0, 1.74, 0.02), put(lathe([[0, 0], [0.05, 0], [0.05, 0.03], [0.02, 0.05], [0.02, 0.1], [0, 0.1]], { soft: 0.006 }), 0, 1.865, 0.02), put(box(0.14, 0.035, 0.03, 0.01), 0, 1.94, 0.02));
  const folds = Array.from({ length: 110 }, (_, k) => { const a = k / 110 * TAU, r = k % 2 ? 0.55 : 0.525; return [cos(a) * r, sin(a) * r]; });
  kit.add('Air filter', paper, put(slab(folds, 0.19, { edge: 0, angle: 0.1 }), 0, 1.655, 0.02, PI / 2));

  // Distributor at the back.
  kit.add('Distributor', steel, put(rod(0.08, 0.5), 0, 0.8, -1.02), put(lathe([[0, 0], [0.13, 0], [0.13, 0.12], [0, 0.12]]), 0, 1.16, -1.02));
  kit.add('Distributor', matte(0x2a1a14, 0.35), put(lathe([[0, 0], [0.15, 0], [0.15, 0.06], [0.13, 0.14], [0, 0.15]], { soft: 0.02 }), 0, 1.27, -1.02), Array.from({ length: 8 }, (_, i) => put(rod(0.028, 0.1, 10), cos(i / 8 * TAU + 0.4) * 0.1, 1.36, -1.02 + sin(i / 8 * TAU + 0.4) * 0.1)));

  // The front: cover, water pump, pulleys, belt, fan, alternator.
  kit.add('Timing cover', alloy, put(slab(rounded([[-0.36, -0.34], [0.36, -0.34], [0.4, 0.1], [0.24, 0.55], [-0.24, 0.55], [-0.4, 0.1]], 0.09, 4), 0.1, { edge: 0.025 }), 0, 0, 1.05));
  for (const [x, y] of [[-0.31, -0.28], [0.31, -0.28], [-0.34, 0.08], [0.34, 0.08], [-0.21, 0.48], [0.21, 0.48]]) kit.add('Timing cover', steel, put(bolt(0.028), x, y, 1.1, PI / 2));
  kit.add('Water pump', alloy, put(lathe([[0, 0], [0.24, 0], [0.24, 0.06], [0.16, 0.12], [0.1, 0.24], [0, 0.24]], { soft: 0.02 }), 0, 0.62, 1.02, PI / 2), tube([[0.12, 0.62, 1.1], [0.32, 0.66, 1.12], [0.42, 0.84, 1.08], [0.4, 0.98, 1.0]], 0.075, { sides: 14 }), tube([[-0.12, 0.62, 1.1], [-0.3, 0.6, 1.12], [-0.44, 0.72, 1.12], [-0.55, 0.74, 1.28]], 0.08, { sides: 14 }));
  const pulley = (part, x, y, r, z = 1.34, m = steel) => kit.add(part, m, put(lathe([[0, 0], [r * 0.95, 0], [r + 0.02, 0.015], [r + 0.02, 0.03], [r - 0.035, 0.06], [r + 0.02, 0.09], [r + 0.02, 0.105], [r * 0.92, 0.12], [r * 0.82, 0.06], [r * 0.4, 0.05], [r * 0.32, 0.1], [0, 0.1]], { soft: 0.008, sides: 56 }), x, y, z - 0.06, PI / 2));
  pulley('Crankshaft pulley', 0, 0, 0.3, 1.34, dark); pulley('Water pump pulley', 0, 0.62, 0.23); pulley('Alternator', 0.86, 0.62 + 0.36, 0.12);
  kit.add('Crankshaft pulley', dark, put(lathe([[0, 0], [0.33, 0], [0.33, 0.12], [0, 0.12]], { sides: 56 }), 0, 0, 1.12, PI / 2)); kit.add('Crankshaft pulley', steel, put(bolt(0.07, 0.06), 0, 0, 1.38, PI / 2));
  kit.add('Belt', rubber, put(band(hull([...circle(0.285, 40), ...circle(0.215, 32, 0, 0.62), ...circle(0.105, 20, 0.86, 0.98)]), 0.05, 0.022), 0, 0, 1.34));
  kit.add('Alternator', alloy, put(lathe([[0, 0], [0.13, 0], [0.18, 0.04], [0.19, 0.12], [0.19, 0.28], [0.17, 0.33], [0.06, 0.36], [0, 0.36]], { soft: 0.02 }), 0.86, 0.98, 0.9, PI / 2), bar([0.5, 0.72, 1.06], [0.86, 0.84, 1.06], 0.035));
  kit.add('Alternator', dark, Array.from({ length: 12 }, (_, i) => put(box(0.03, 0.07, 0.02, 0.005), 0.86 + cos(i / 12 * TAU) * 0.13, 0.98 + sin(i / 12 * TAU) * 0.13, 1.225, 0, 0, i / 12 * TAU - PI / 2)));
  // Fan: six twisted blades on a hub.
  const blade = () => loft([0, 0.25, 0.5, 0.75, 1].map(t => { const r = lerp(0.12, 0.52, t), w = lerp(0.075, 0.12, t), a = lerp(0.7, 0.42, t); return [[-w, r, 0.006], [0, r + 0.01, 0.022], [w, r, 0.006], [w, r, -0.006], [0, r + 0.01, 0.01], [-w, r, -0.006]].map(([x, y, z]) => [x * cos(a) - z * sin(a), y, x * sin(a) + z * cos(a) - x * x]); }), { angle: 0.5 });
  kit.add('Cooling fan', chrome, around(blade(), 6, 'z').map(g => put(g, 0, 0.62, 1.52)), put(lathe([[0, 0], [0.15, 0], [0.15, 0.03], [0.07, 0.05], [0.07, 0.09], [0, 0.1]], { soft: 0.01 }), 0, 0.62, 1.5, PI / 2), put(rod(0.06, 0.2), 0, 0.62, 1.34, PI / 2));

  // The back: the flywheel with its teeth.
  const teeth = Array.from({ length: 200 }, (_, k) => { const a = k / 200 * TAU, r = k % 4 < 2 ? 0.62 : 0.6; return [cos(a) * r, sin(a) * r]; });
  kit.add('Flywheel', steel, put(slab(teeth, 0.07, { edge: 0.005, steps: 1, angle: 0.3 }), 0, 0, -1.16), put(lathe([[0, 0], [0.5, 0], [0.5, 0.04], [0.36, 0.05], [0.34, 0.03], [0.12, 0.03], [0.1, 0.06], [0, 0.06]], { soft: 0.008, sides: 64 }), 0, 0, -1.19, -PI / 2));
  for (let i = 0; i < 6; i++) kit.add('Flywheel', dark, put(bolt(0.035), cos(i / 6 * TAU) * 0.22, sin(i / 6 * TAU) * 0.22, -1.215, -PI / 2));
  kit.add('Starter motor', dark, put(lathe([[0, 0], [0.13, 0], [0.13, 0.55], [0.09, 0.6], [0, 0.6]], { soft: 0.02 }), 0.62, -0.42, -1.05, PI / 2), put(rod(0.065, 0.36), 0.74, -0.27, -0.95, PI / 2));
  return kit.at('Engine block', 0.8, 0.2, 0.5).at('Intake manifold', 0.3, 1.1, 0.5).done({ turn: -12, reach: 0.16, detail: 80 });
}
