// An electric guitar in the Stratocaster shape. In centimetres: the body's bottom is at y = 0, the headstock ends at 98.
import { Kit, V, PI, abs, max, min, hypot, sin, cos, pow, carve, region, through, rounded, slab, box, lathe, rod, bar, tube, put, loft, bolt, sphere, ring, smax, smooth, mix, rgb, paint, metal, matte, grain, circle, lerp, dice } from './sculpt.js';

const BODY = [[0, 0], [8, 0.9], [13.5, 4.4], [16.2, 10.5], [15.4, 16.5], [12.7, 21.5], [11.8, 25.8], [12.7, 30.5], [14, 35], [13.8, 38.6], [12.3, 40.4], [10.6, 39.7], [9.3, 37.2], [7.8, 34], [5.6, 32.7], [3.6, 34], [2.7, 37], [-2.6, 38], [-3.4, 36], [-5.4, 34.9], [-7.6, 36.3], [-9, 39.6], [-10.2, 43.4], [-12, 45.7], [-14, 44.6], [-14.7, 41], [-14.2, 36.4], [-12.7, 31], [-11.4, 25.4], [-11.9, 20.5], [-14.7, 15.5], [-16.3, 9.5], [-13.6, 3.9], [-8, 0.9]];
const GUARD = [[2.9, 33.4], [4, 32.4], [5.8, 31.6], [8, 32.6], [9.6, 35.2], [10.8, 37.6], [12.2, 37.8], [12.7, 35.4], [11.6, 31], [10.5, 26.6], [10.8, 22.6], [12.8, 18], [13.4, 13.6], [12.2, 9.4], [9.6, 8.6], [7.2, 11], [5.6, 14.6], [4.4, 16.2], [-4.2, 16.4], [-5.6, 18.2], [-7.6, 21.4], [-9.6, 25.6], [-10.4, 30], [-10, 33], [-8, 34.2], [-5.4, 33.6], [-2.9, 34.4]];
const HEAD = [[-2.1, 79], [-2.3, 80.4], [-3.2, 82], [-3.4, 84.4], [-3, 90], [-2.5, 95.4], [-1.3, 97.7], [1, 98.3], [3, 97], [3.3, 94.5], [2.5, 92.4], [2.2, 90.2], [2.8, 87.8], [4.4, 85.8], [5, 83.6], [4.2, 81.8], [2.7, 80.7], [2.1, 79]];
const NUT = 79, BRIDGE = NUT - 64.8, TOP = 2.25;
const fret = n => NUT - 64.8 * (1 - pow(2, -n / 12)), wide = y => lerp(2.8, 2.1, (y - 31) / 48);

export default function build() {
  const kit = new Kit(), chance = dice(4);
  const chrome = metal(0xd9dde2, 0.14), dull = metal(0xb9bcc0, 0.35), cream = paint(0xc9c3b2, { rough: 0.4, coat: 0.5 }), black = paint(0x141414, { rough: 0.4, coat: 0.4 });
  const finish = grain(paint(0xffffff, { rough: 0.4 }), { size: 1.6, depth: 0, stretch: [0.35, 9, 1], stain: 0xb98a5a });
  const maple = grain(paint(0xe2ae66, { rough: 0.45, coat: 0.5 }), { size: 1.2, depth: 0, stretch: [0.3, 9, 0.6], stain: 0xc79a62 }), rosewood = grain(matte(0x5a3422, 0.5), { size: 0.7, depth: 0.05, stretch: [0.3, 12, 1], stain: 0x7a5a4a }), pearl = paint(0xc8c6be, { rough: 0.25 });

  // The body: rounded all around, with a slope for the arm in front and a hollow for the belly behind.
  const edge = region(through(BODY, 5, true)), [amber, red, dark] = [rgb(0xf0a02c), rgb(0x8f1d08), rgb(0x100605)];
  const body = (x, y, z) => {
    const a = edge(x, y), b = abs(z) - TOP, r = 0.95, d = hypot(max(a + r, 0), max(b + r, 0)) + min(max(a, b) + r, 0) - r;
    const arm = ((-x - 8.2) * 0.3 - (y - 10) * 0.05 + z - TOP) * 0.95, belly = 2.3 - hypot((x + 17.5) * 0.28, (y - 27) * 0.15, (z + TOP + 0.6));
    return smax(smax(d, arm, 1.2), belly, 0.8);
  };
  kit.add('Body', finish, carve(body, { from: [-17, -0.8, -2.8], to: [17, 47.2, 2.8], cell: 0.55, color: (x, y, z) => {
    const e = -edge(x, y) - 2.2 * (1 - smooth(0.6, 2, abs(z))) + 0.3 * sin(y * 0.5 + x);
    return e < 2.6 ? mix(dark, red, smooth(0.4, 2.8, e)) : mix(red, amber, smooth(2.4, 6.4, e));
  } }));
  kit.add('Pickguard', cream, put(slab(through(GUARD, 5, true), 0.26, { edge: 0.1, steps: 2 }), 0, 0, TOP + 0.13));
  for (const [x, y] of [[3.6, 33.4], [11.7, 36.8], [11, 32], [9.9, 25], [12.4, 17], [11.9, 10.2], [8.4, 10.4], [-3.4, 17], [-7.4, 22.4], [-9.6, 28], [-9, 33.2]]) kit.add('Pickguard', chrome, put(lathe([[0, 0], [0.24, 0], [0.16, 0.09], [0, 0.11]], { sides: 12 }), x, y, TOP + 0.24, PI / 2));

  // The neck: a rounded back, a flat top with a dark fingerboard on it.
  const rows = []; for (let i = 0; i <= 24; i++) {
    const y = lerp(29.5, 79, i / 24), w = wide(y), deep = lerp(2, 1.55, i / 24) * (y < 37 ? 1.1 : 1);
    rows.push(Array.from({ length: 24 }, (_, j) => { const a = PI * j / 23; return [cos(a) * w, y, 2.9 - pow(sin(a), 0.75) * deep - 0.01]; }));
  }
  kit.add('Neck', maple, loft(rows, { angle: 0.7 }));
  const board = (y, z) => Array.from({ length: 9 }, (_, j) => { const x = lerp(-wide(y), wide(y), j / 8); return [x, y, z - (x / wide(y)) ** 2 * 0.16]; });
  kit.add('Fingerboard', rosewood, loft(Array.from({ length: 13 }, (_, i) => { const y = lerp(28.8, 79, i / 12); return [[-wide(y), y, 2.85], [wide(y), y, 2.85], ...board(y, 3.5).reverse()]; }), { angle: 0.7 }));
  for (let n = 1; n <= 22; n++) { const y = fret(n); kit.add('Frets', chrome, tube(board(y, 3.52), 0.11, { sides: 6, steps: 1 })); }
  for (const n of [3, 5, 7, 9, 12, 15, 17, 19, 21]) { const y = (fret(n) + fret(n - 1)) / 2; for (const x of n === 12 ? [-1.1, 1.1] : [0]) kit.add('Fingerboard', pearl, put(lathe([[0, 0], [0.32, 0], [0.3, 0.03], [0, 0.03]], { sides: 20, soft: 0 }), x, y, 3.5 - (x / 2.5) ** 2 * 0.16, PI / 2)); }
  kit.add('Nut', pearl, put(box(4.3, 0.4, 0.75, 0.08), 0, 79.15, 3.3));

  kit.add('Headstock', maple, put(slab(through(HEAD, 5, true), 1.35, { edge: 0.22 }), 0, 0, 2.15), loft([78.4, 79.4, 80.4, 81.6].map((y, i) => [[-2.1, y, 1.5], [2.1, y, 1.5], [2.1, y, [2.95, 2.95, 2.85, 2.75][i]], [-2.1, y, [2.95, 2.95, 2.85, 2.75][i]]]), { angle: 0.5 }));
  const pegs = Array.from({ length: 6 }, (_, i) => [lerp(-2.15, -1.3, i / 5), 82.7 + i * 2.35]);
  for (const [x, y] of pegs) {
    kit.add('Tuning pegs', chrome, put(lathe([[0, 0], [0.52, 0], [0.5, 0.14], [0.32, 0.2], [0.3, 0.7], [0.25, 0.85], [0.3, 1.25], [0, 1.25]], { soft: 0.05, sides: 18 }), x, y, 2.82, PI / 2));
    kit.add('Tuning pegs', chrome, put(box(1.7, 1.5, 0.95, 0.2), x - 0.1, y, 1.05), bar([x - 0.5, y, 1.05], [x - 3.2, y, 1.05], 0.2, 10));
    kit.add('Tuning pegs', chrome, put(sphere(1, 16, 12), x - 3.7, y, 1.05, 0, 0, 0, [0.75, 0.85, 0.32]));
  }

  // Pickups, bridge, knobs.
  const pick = (y, lean, part) => {
    const g = [put(slab(rounded([[-4.2, -0.95], [4.2, -0.95], [4.2, 0.95], [-4.2, 0.95]], 0.9, 6), 0.62, { edge: 0.16 }), 0, 0, 0.3)];
    const poles = Array.from({ length: 6 }, (_, i) => put(lathe([[0, 0], [0.24, 0], [0.24, 0.72], [0, 0.72]], { soft: 0.04, sides: 14 }), -2.6 + i * 1.04, 0, 0, PI / 2));
    kit.add(part, black, g.map(s => put(s, 0, y, TOP + 0.2, 0, 0, lean))); kit.add(part, dull, poles.map(s => put(s, 0, y, TOP + 0.2, 0, 0, lean)));
  };
  pick(29.4 - 1, 0, 'Neck pickup'); pick(23.4, 0, 'Middle pickup'); pick(18, 0.16, 'Bridge pickup');
  kit.add('Bridge', chrome, put(box(7.6, 4.1, 0.3, 0.12), 0, BRIDGE - 0.4, TOP + 0.15), put(box(7.6, 0.3, 1.1, 0.1), 0, BRIDGE - 2.3, TOP + 0.55));
  for (let i = 0; i < 6; i++) {
    const x = -2.6 + i * 1.04, y = BRIDGE + (i - 2) * 0.05;
    kit.add('Bridge', dull, put(box(0.95, 2, 0.5, 0.1), x, y - 0.6, TOP + 0.75), put(box(0.95, 0.35, 0.8, 0.1), x, y + 0.25, TOP + 0.8), put(bolt(0.22), x, BRIDGE + 1.35, TOP + 0.3, PI / 2));
  }
  kit.add('Tremolo arm', chrome, tube([[3.4, 12.6, TOP + 0.3], [3.45, 12.6, TOP + 1.6], [4.1, 13.4, TOP + 2.7], [5.6, 16.4, TOP + 3.2], [7, 20, TOP + 3.5], [7.9, 23.4, TOP + 3.9]], 0.24, { sides: 10 }));
  kit.add('Tremolo arm', black, put(lathe([[0, 0], [0.3, 0], [0.46, 0.6], [0.42, 1.7], [0.2, 2], [0, 2.03]], { soft: 0.1, sides: 18 }), 7.8, 23.1, TOP + 3.87, 0.1, 0, -0.26));
  for (const [i, [x, y]] of [[7.9, 21], [9.4, 16.9], [10.7, 12.6]].entries()) {
    const ribs = Array.from({ length: 48 }, (_, k) => { const a = k / 48 * PI * 2, r = 0.85 + (k % 2 ? 0.05 : 0); return [cos(a) * r, sin(a) * r]; });
    kit.add(i ? 'Tone knobs' : 'Volume knob', black, put(lathe([[0, 0], [1.35, 0], [1.3, 0.16], [0.95, 0.45], [0.88, 0.5], [0, 0.5]], { soft: 0.06, sides: 40 }), x, y, TOP + 0.27, PI / 2), put(slab(ribs, 1, { edge: 0.08, steps: 2, angle: 0.3 }), x, y, TOP + 1.2));
  }
  kit.add('Pickup switch', black, put(box(0.35, 2.6, 0.06, 0.03), 5.4, 19.9 + 1, TOP + 0.27, 0, 0, 0.35));
  kit.add('Pickup switch', dull, bar([5.4, 20.9, TOP + 0.2], [5.55, 20.4, TOP + 1.2], 0.12)); kit.add('Pickup switch', black, put(box(0.45, 0.9, 0.9, 0.18), 5.6, 20.3, TOP + 1.45, 0.3));
  kit.add('Jack', chrome, put(slab(through([[0, 2.9], [1.15, 1.6], [1.35, -0.6], [0, -2.1], [-1.35, -0.6], [-1.15, 1.6]], 6, true), 0.3, { edge: 0.12 }), 12.4, 6.9, TOP - 0.02, 0.05, 0.12, -0.75));
  kit.add('Jack', black, put(lathe([[0, 0], [0.72, 0], [0.72, 0.1], [0, 0.1]], { soft: 0.02 }), 12.3, 6.9, TOP + 0.08, PI / 2)); kit.add('Jack', dull, put(ring(0.5, 0.14, 24, 8), 12.3, 6.9, TOP + 0.24));
  for (const [x, y, a] of [[0, 0, PI], [-13.2, 45.9, 0.35]]) kit.add('Strap buttons', chrome, put(lathe([[0, -0.2], [0.35, -0.2], [0.3, 0.6], [0.7, 1], [0.6, 1.2], [0, 1.25]], { soft: 0.08, sides: 20 }), x, y, 0, 0, 0, a));

  // Six strings from the bridge over the nut to their pegs.
  for (let i = 0; i < 6; i++) {
    const x0 = -2.6 + i * 1.04, x1 = -1.75 + i * 0.7, r = lerp(0.085, 0.045, i / 5), [px, py] = pegs[i], z0 = TOP + 1.24, z1 = 3.75;
    kit.add('Strings', i < 3 ? dull : chrome, bar([x0, BRIDGE - 1.6, TOP + 1.0], [x0, BRIDGE + 0.25, z0], r, 6), bar([x0, BRIDGE + 0.25, z0], [x1, 79.15, z1], r, 6), bar([x1, 79.15, z1], [px + 0.28, py, 3.62], r, 6), put(ring(0.29, r, 14, 5), px, py, 3.62));
  }
  kit.add('String tree', chrome, put(box(1.4, 0.4, 0.15, 0.05), 1.05, 88.6, 3.3), put(rod(0.14, 0.5), 1.05, 88.6, 2.8, PI / 2));
  return kit.at('Body', 0, 6, 2.3).at('Neck', 0, 50, 3).at('Strings', 0, 45, 4).at('Fingerboard', 0, 58, 4).done({ reach: 0.06, detail: 160 });
}
