// A fifties toaster: enamel and chrome, two slices on their way up.
import { Kit, PI, abs, max, min, sin, cos, hypot, carve, brick, smax, region, through, rounded, slab, box, lathe, rod, tube, bend, put, sphere, ring, bar, circle, noise, mix, rgb, smooth, paint, metal, matte, glow, grain, lerp } from './sculpt.js';

export default function build() {
  const kit = new Kit(), enamel = paint(0x3f9d92, { rough: 0.35 }), chrome = metal(0xe4e8ea, 0.1), black = paint(0x17181a, { rough: 0.45, coat: 0.5 }), dark = matte(0x1a1512, 0.8), steel = metal(0x8b8f94, 0.4);
  const SLOTS = [-0.31, 0.31];

  kit.add('Body', enamel, carve((x, y, z) => {
    const lean = 1 + 0.05 * (1.2 - y);  // a little wider at the foot
    let d = brick(x / lean, y, z / lean, 0, 1.13, 0, 1.52, 0.87, 0.86, 0.42);
    for (const s of SLOTS) d = max(d, -brick(x, y, z, 0, 1.7, s, 1.12, 1.35, 0.135, 0.1));
    return max(d, -brick(x, y, z, 1.6, 1.12, 0, 0.16, 0.52, 0.055, 0.05));
  }, { from: [-1.7, 0.2, -1], to: [1.7, 2.05, 1], cell: 0.041, drop: (x, y, z) => y < 0.6 && abs(x) < 1.12 && abs(z) < 0.5 }));
  // Chrome around the slots, and the floor of the slots with its wires.
  const hole = (w, h, r) => rounded([[-w, -h], [w, -h], [w, h], [-w, h]], r, 6);
  for (const s of SLOTS) {
    kit.add('Slots', chrome, put(slab(hole(1.2, 0.205, 0.16), 0.05, { edge: 0.018, holes: [hole(1.1, 0.125, 0.09)] }), 0, 2.012, s, -PI / 2));
    kit.add('Slots', dark, put(box(2.3, 0.05, 0.3), 0, 0.5, s));
    for (const f of [-1, 1]) for (let i = 0; i < 7; i++) kit.add('Heating wires', glow(0xff5a14, 1), put(box(2.1, 0.022, 0.008, 0.002, 1), 0, 0.75 + i * 0.15, s + f * 0.128));
    for (const f of [-1, 1]) for (let i = 0; i < 8; i++) kit.add('Wire guard', steel, bar([-0.98 + i * 0.28, 0.55, s + f * 0.108], [-0.98 + i * 0.28, 1.97, s + f * 0.108], 0.009, 6));
  }

  // Toast.
  const LOAF = [[-0.72, 0], [-0.76, 0.5], [-0.75, 0.92], [-0.86, 1.08], [-0.86, 1.28], [-0.66, 1.43], [-0.3, 1.49], [0, 1.5], [0.3, 1.49], [0.66, 1.43], [0.86, 1.28], [0.86, 1.08], [0.75, 0.92], [0.76, 0.5], [0.72, 0]];
  const loaf = region(through(LOAF, 4, true)), crumb = grain(matte(0xffffff, 0.9), { kind: 'pits', size: 0.05, depth: 0.5, stain: 0xc08a50 });
  SLOTS.forEach((s, k) => kit.add('Toast', crumb, put(carve((x, y, z) => smax(loaf(x, y), abs(z) - 0.082 + 0.012 * noise(x * 6 + k * 9, y * 6, z * 3), 0.05), { from: [-0.95, -0.05, -0.12], to: [0.95, 1.56, 0.12], cell: 0.041, color: (x, y, z, nx, ny, nz) => {
    const e = -loaf(x, y), t = clampish(0.55 + 0.5 * noise(x * 2.3 + k * 5, y * 2.3, 1) + 0.25 * noise(x * 7, y * 7, k));
    return e < 0.05 || abs(nz) < 0.6 ? rgb(0x6e3a14) : mix(mix(rgb(0xc98a45), rgb(0x8f531f), t), rgb(0xd9ab6b), smooth(0.05, 0.16, e) * (1 - smooth(0.2, 0.34, e)) * 0.7);
  } }), 0.02 - k * 0.04, 0.98 + k * 0.05, s, 0, 0, 0.012 - k * 0.03)));

  // Chrome foot, black base, feet, and three lines along the side.
  const ringAt = (y, w, d, h, m, r = 0.42, e = 0.02) => kit.add(m === black ? 'Base' : 'Chrome trim', m, put(slab(hole(w, d, r), h, { edge: e }), 0, y, 0, -PI / 2));
  ringAt(0.3, 1.585, 0.925, 0.11, chrome); ringAt(0.18, 1.52, 0.86, 0.16, black, 0.38);
  for (const x of [-1.2, 1.2]) for (const z of [-0.6, 0.6]) kit.add('Base', black, put(lathe([[0, 0], [0.12, 0], [0.14, 0.04], [0.12, 0.12], [0, 0.12]]), x, 0, z));
  for (const s of [-1, 1]) for (let i = 0; i < 3; i++) kit.add('Chrome trim', chrome, put(box(2.1 - i * 0.34, 0.035, 0.05, 0.014), 0, 0.86 - i * 0.1, s * (0.872 + i * 0.004)));

  // The lever on the end, the browning dial and three buttons.
  kit.add('Lever', dark, put(box(0.02, 1.1, 0.16, 0.005), 1.45, 1.12, 0));
  kit.add('Lever', chrome, bend(put(slab(hole(0.115, 0.62, 0.1), 0.035, { edge: 0.01, holes: [hole(0.055, 0.525, 0.05)] }), 1.53, 1.12, 0, 0, PI / 2, 0), (x, y, z) => [x + 0.076 * (1.2 - y), y, z]), put(box(0.3, 0.06, 0.05, 0.02), 1.62, 1.48, 0));
  kit.add('Lever', black, put(carve((x, y, z) => brick(x, y, z, 0, 0, 0, 0.09, 0.075, 0.3, 0.07), { from: [-0.12, -0.1, -0.33], to: [0.12, 0.1, 0.33], cell: 0.02 }), 1.8, 1.49, 0));
  const face = (g, y, z, x = 1.525) => put(g, x, y, z, 0, 0, -PI / 2);
  kit.add('Browning dial', chrome, face(lathe([[0, 0], [0.21, 0], [0.21, 0.03], [0.17, 0.05], [0, 0.05]], { sides: 48 }), 0.98, -0.48), face(lathe([[0, 0], [0.13, 0], [0.12, 0.12], [0.1, 0.14], [0, 0.14]], { sides: 40 }), 0.98, -0.48));
  kit.add('Browning dial', black, put(box(0.02, 0.1, 0.022, 0.006), 1.668, 1.03, -0.48), Array.from({ length: 6 }, (_, i) => { const a = -2.2 + i * 0.88; return put(box(0.01, 0.035, 0.012, 0.003), 1.577, 0.98 + cos(a) * 0.19, -0.48 + sin(a) * 0.19, a); }));
  for (let i = 0; i < 3; i++) kit.add('Buttons', chrome, face(lathe([[0, 0], [0.075, 0], [0.075, 0.03], [0.055, 0.05], [0, 0.055]], { sides: 28 }), 1.2 - i * 0.22, 0.48));
  kit.add('Buttons', glow(0xff4a2a, 1), face(lathe([[0, 0], [0.028, 0], [0.026, 0.03], [0, 0.034]], { sides: 16, soft: 0.006 }), 0.98, 0.48, 1.562));

  // The cord.
  kit.add('Cord and plug', black, tube([[-1.45, 0.2, -0.4], [-1.75, 0.16, -0.5], [-2.05, 0.06, -0.35], [-2.15, 0.05, 0.1], [-2.0, 0.05, 0.6], [-1.6, 0.05, 1.0], [-1.0, 0.05, 1.25]], 0.045, { sides: 10, steps: 7 }), put(lathe([[0, 0], [0.06, 0], [0.13, 0.16], [0.14, 0.34], [0, 0.34]], { soft: 0.02 }), -1.02, 0.14, 1.23, 0, -0.35, -PI / 2));
  kit.add('Cord and plug', chrome, bar([-0.7, 0.14, 1.29], [-0.5, 0.14, 1.36], 0.022, 10), bar([-0.67, 0.14, 1.41 - 0.18], [-0.47, 0.14, 1.48 - 0.18], 0.022, 10));
  return kit.at('Body', 0, 1.3, 0.9).at('Heating wires', 0, 1.3, 0.3).done({ turn: -48, reach: 0.18 });
}
const clampish = x => x < 0 ? 0 : x > 1 ? 1 : x;
