// The Eiffel Tower, in metres: 330 high, 125 wide at the foot. Real lattice: every beam is there.
import { Kit, V, PI, sin, cos, abs, max, min, hypot, curve, beams, box, put, slab, rounded, lathe, lerp, matte, metal, glass, tint, rgb, mix, loft, bar } from './sculpt.js';

const wide = curve([[0, 62.5], [20, 51.5], [40, 41.5], [57, 34.2], [80, 26.4], [100, 21.4], [116, 18.2], [140, 13.9], [170, 10.3], [200, 7.9], [240, 5.9], [276, 4.9]]);  // from the middle to the outer edge
const thick = curve([[0, 25], [30, 20], [57, 15.6], [90, 11.6], [116, 9.4], [150, 7.6], [185, 7.2], [276, 4.9]]);  // of one leg
const JOIN = 186;

export default function build() {
  const kit = new Kit(), iron = metal(0xffffff, 0.62, { metalness: 0.35 }), stone = matte(0x6f685c, 0.95), light = metal(0x8a7a64, 0.5, { metalness: 0.3 });
  const colour = g => tint(g, (x, y) => mix(rgb(0x4a3425), rgb(0x7a5f45), min(1, y / 300)));
  const add = (part, list) => kit.add(part, iron, colour(beams(list)));
  const four = f => [0, 1, 2, 3].flatMap(q => { const c = [1, 0, -1, 0][q], s = [0, 1, 0, -1][q]; return f((x, y, z) => [x * c - z * s, y, x * s + z * c]); });
  const at = (a, b, t) => [0, 1, 2].map(i => lerp(a[i], b[i], t));

  // The four legs: each a square tube of lattice, up to where they join.
  const legs = (part, levels, t, fine) => add(part, four(turn => {
    const out = [];
    levels.slice(0, -1).forEach((y0, i) => {
      const y1 = levels[i + 1], corner = (k, y) => { const w = wide(y), t = min(thick(y), w); return turn(...[[w, y, w], [w - t, y, w], [w - t, y, w - t], [w, y, w - t]][k]); };
      for (let k = 0; k < 4; k++) {
        const a = corner(k, y0), b = corner((k + 1) % 4, y0), c = corner(k, y1), d = corner((k + 1) % 4, y1), m = at(at(a, b, 0.5), at(c, d, 0.5), 0.5);
        out.push([a, c, t * 1.9], [c, d, t * 1.1], [a, d, t], [b, c, t]);
        // Smaller beams in between.
        if (fine) { const l = at(a, c, 0.5), r = at(b, d, 0.5), u = at(c, d, 0.5), n = at(a, b, 0.5); out.push([l, r, t * 0.6], [l, n, t * 0.5], [n, r, t * 0.5], [l, u, t * 0.5], [u, r, t * 0.5], [n, u, t * 0.45]); }
        if (fine) out.push([at(a, c, 0.25), at(a, d, 0.25), t * 0.4], [at(b, d, 0.25), at(b, c, 0.25), t * 0.4], [at(a, c, 0.75), at(b, c, 0.75), t * 0.4], [at(b, d, 0.75), at(a, d, 0.75), t * 0.4]);
      }
    });
    return out;
  }));
  const levels = (a, b, n, pull = 1) => Array.from({ length: n + 1 }, (_, i) => lerp(a, b, 1 - (1 - i / n) ** pull));
  legs('Legs', levels(3, 53, 5, 1.15), 0.95, true);
  legs('Middle section', levels(61, 112, 7, 1.1), 0.72, true);
  legs('Upper shaft', levels(121, JOIN, 11, 1.1), 0.56, false);

  // Above that, one shaft; between the legs, beams that tie them together.
  add('Upper shaft', four(turn => {
    const out = [], up = levels(JOIN, 272, 17, 1.05);
    up.slice(0, -1).forEach((y0, i) => {
      const y1 = up[i + 1], a = wide(y0), b = wide(y1), p = [turn(-a, y0, a), turn(0, y0, a), turn(a, y0, a)], q = [turn(-b, y1, b), turn(0, y1, b), turn(b, y1, b)];
      out.push([p[0], q[0], 0.95], [p[1], q[1], 0.45], [q[0], q[2], 0.55]);
      for (const k of [0, 1]) out.push([p[k], q[k + 1], 0.42], [p[k + 1], q[k], 0.42]);
    });
    levels(121, JOIN, 11, 1.1).forEach((y, i, all) => {
      const w = wide(y), g = w - thick(y); if (g < 0.4) return;
      out.push([turn(-g, y, w), turn(g, y, w), 0.5]);
      const n = all[i + 1]; if (n && i % 2 === 0) { const w1 = wide(n), g1 = max(0, w1 - thick(n)); out.push([turn(-g, y, w), turn(g1, n, w1), 0.4], [turn(g, y, w), turn(-g1, n, w1), 0.4]); }
    });
    return out;
  }));
  // The lift shaft up the middle.
  add('Lift shaft', four(turn => { const o = []; for (let y = 118; y < 270; y += 8) { o.push([turn(1.6, y, 1.6), turn(1.6, y + 8, 1.6), 0.35], [turn(-1.6, y, 1.6), turn(1.6, y + 8, 1.6), 0.25], [turn(-1.6, y, 1.6), turn(1.6, y, 1.6), 0.25]); } return o; }));

  // The great arches, with their lattice, one on every side.
  add('Arches', four(turn => {
    const out = [], n = 44, tilt = y => wide(y) - 0.6, R = 37.2, Y = 12.2;
    const p = (r, i) => { const a = PI * (0.02 + 0.96 * i / n), y = Y + r * sin(a) * 1.02; return turn(r * cos(a), y, tilt(y)); };
    for (let i = 0; i < n; i++) {
      out.push([p(R, i), p(R, i + 1), 1], [p(R + 3.4, i), p(R + 3.4, i + 1), 0.8], [p(R + 1.7, i), p(R + 1.7, i + 1), 0.35]);
      out.push([p(R, i), p(R + 3.4, i), 0.4], [p(R, i), p(R + 3.4, i + 1), 0.32], [p(R, i + 1), p(R + 3.4, i), 0.32]);
      // Spokes from the arch up to the floor.
      const q = p(R + 3.4, i); if (q[1] < 50.5 && i % 2 === 0) { const s = turn(...[0, 0, 0]); const a = PI * (0.02 + 0.96 * i / n), x = (R + 3.4) * cos(a); if (abs(x) < wide(50) - thick(50) + 1) out.push([q, turn(x, 52, tilt(52)), 0.4]); }
    }
    // The girder under the first floor.
    const w = 34.5; for (let i = 0; i < 24; i++) { const x0 = lerp(-w, w, i / 24), x1 = lerp(-w, w, (i + 1) / 24); out.push([turn(x0, 50.6, 36), turn(x1, 50.6, 36), 0.8], [turn(x0, 56, 35), turn(x1, 56, 35), 0.8], [turn(x0, 50.6, 36), turn(x1, 56, 35), 0.4], [turn(x1, 50.6, 36), turn(x0, 56, 35), 0.4], [turn(x0, 50.6, 36), turn(x0, 56, 35), 0.45]); }
    return out;
  }));

  // The floors: a frieze, a deck with a hole in the middle, a railing.
  const frame = (r, hole, h) => { const s = q => rounded([[-q, -q], [q, -q], [q, q], [-q, q]], 1, 2); return put(slab(s(r), h, { edge: 0.25, steps: 1, holes: hole ? [s(hole)] : [] }), 0, 0, 0, -PI / 2); };
  const rail = (part, r, y, high, step) => add(part, four(turn => { const o = [[turn(-r, y + high, r), turn(r, y + high, r), 0.4], [turn(-r, y + high * 0.5, r), turn(r, y + high * 0.5, r), 0.25]]; for (let x = -r; x < r; x += step) o.push([turn(x, y, r), turn(x, y + high, r), 0.28]); return o; }));
  kit.add('First floor', iron, colour(put(frame(37.4, 16, 1.6), 0, 58, 0)), colour(put(frame(36.6, 24, 3), 0, 55.4, 0)));
  add('First floor', four(turn => { const o = []; for (let i = 0; i < 36; i++) { const x = lerp(-37, 37, i / 36), y = 53.9; o.push([turn(x, y - 1.8, 36.9), turn(x, y + 3.4, 37.5), 0.55], [turn(x, y + 0.2, 37.2), turn(x + 1.03, y + 1.6, 37.3), 0.3], [turn(x + 1.03, y + 1.6, 37.3), turn(x + 2.06, y + 0.2, 37.2), 0.3]); } o.push([turn(-37, 52, 36.9), turn(37, 52, 36.9), 0.7]); return o; }));
  rail('First floor', 37.2, 58.8, 2.4, 1.6);
  for (const [x, z, w, d] of [[0, 24, 26, 10], [0, -24, 26, 10], [24, 0, 10, 26], [-24, 0, 10, 26]]) { kit.add('First floor', glass(0x9fc4d0, 0.45), put(box(w, 4.4, d, 0.4), x, 61, z)); kit.add('First floor', light, put(box(w + 1, 0.7, d + 1, 0.2), x, 63.5, z)); }
  kit.add('Second floor', iron, colour(put(frame(21.6, 7, 1.4), 0, 116.4, 0)), colour(put(frame(20.4, 9, 3), 0, 114, 0)), colour(put(frame(17.6, 6, 0.9), 0, 121, 0)));
  add('Second floor', four(turn => { const o = []; for (let i = 0; i < 26; i++) { const x = lerp(-21.2, 21.2, i / 26); o.push([turn(x, 112.4, 20.6), turn(x, 115.8, 21.5), 0.4]); } for (const x of [-16.5, -8, 0, 8, 16.5]) o.push([turn(x, 117, 16.8), turn(x, 120.8, 16.8), 0.6]); o.push([turn(-20.6, 112.4, 20.6), turn(20.6, 112.4, 20.6), 0.6]); return o; }));
  rail('Second floor', 21.4, 117.1, 2.2, 1.3); rail('Second floor', 17.4, 121.4, 1.9, 1.3);
  kit.add('Second floor', light, put(box(16, 3.2, 16, 0.4), 0, 118.8, 0));

  // The top: the third floor, the lantern and the antenna.
  kit.add('Third floor', iron, colour(loft([[5, 270], [8.4, 274], [8.6, 275.6], [8.6, 276.4]].map(([r, y]) => rounded([[-r, -r], [r, -r], [r, r], [-r, r]], 1.2, 3).map(([x, z]) => [x, y, z])), { angle: 0.5 })), colour(put(frame(8.4, 0, 0.8), 0, 280.4, 0)), colour(put(frame(6.4, 0, 0.7), 0, 285, 0)));
  kit.add('Third floor', glass(0x9fc4d0, 0.5), put(box(15, 3.6, 15, 0.6), 0, 278.4, 0)); kit.add('Third floor', light, put(box(9, 4, 9, 0.5), 0, 282.8, 0));
  add('Third floor', four(turn => { const o = []; for (let i = 0; i <= 8; i++) { const x = lerp(-7.9, 7.9, i / 8); o.push([turn(x, 276.4, 7.9), turn(x, 280.2, 7.9), 0.4]); } return o; }));
  rail('Third floor', 8, 280.8, 1.8, 1.1);
  add('Top and antenna', four(turn => { const o = []; for (let i = 0; i < 8; i++) { const a = i / 8 * PI / 2, b = (i + 1) / 8 * PI / 2; o.push([turn(5 * cos(a), 285.3 + 9 * sin(a), 5 * cos(a)), turn(5 * cos(b), 285.3 + 9 * sin(b), 5 * cos(b)), 0.6]); } return o; }));
  kit.add('Top and antenna', iron, colour(put(lathe([[0, 0], [3, 0], [3, 3], [2.2, 4.4], [2.2, 6.6], [1.4, 8], [0, 8.2]], { soft: 0.3, sides: 24 }), 0, 292.5, 0)), colour(put(lathe([[0, 0], [1.1, 0], [1, 9], [0.7, 9.5], [0.6, 18], [0.35, 18.4], [0.25, 30], [0, 30]], { soft: 0.1, sides: 12 }), 0, 300, 0)));
  add('Top and antenna', four(turn => [303, 306, 309, 312, 315, 319].map(y => [turn(0, y, 0), turn(0, y, 2.4), 0.5])));

  // Stone feet.
  for (const x of [-1, 1]) for (const z of [-1, 1]) {
    for (const [u, v] of [[62.5, 62.5], [37.5, 62.5], [62.5, 37.5], [37.5, 37.5]]) kit.add('Stone feet', stone, put(loft([[5.2, 0], [5, 1], [3.4, 1.2], [2.6, 4.6]].map(([r, y]) => [[-r, y, -r], [r, y, -r], [r, y, r], [-r, y, r]]), { angle: 0.4 }), x * (u - (u > 50 ? 1.2 : -1.2)), -1, z * (v - (v > 50 ? 1.2 : -1.2))));
    kit.add('Stone feet', stone, put(box(33, 1.4, 33, 0.3), x * 50, -1.6, z * 50));
  }
  return kit.at('Legs', 55, 25, 55).at('Arches', 0, 50, 45).at('First floor', 0, 58, 38).done({ turn: -14, reach: 0.08, detail: 130, strength: 0.7 });
}
