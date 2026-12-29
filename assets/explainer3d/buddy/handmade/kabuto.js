// A samurai's helmet (kabuto) with its golden horns, neck guard and iron mask.
import { Kit, V, PI, TAU, abs, max, min, sin, cos, pow, hypot, sqrt, carve, sheet, loft, lathe, slab, region, through, rounded, tube, put, both, other, beams, bar, sphere, ring, egg, ball, limb, smin, smax, vine, curve, lerp, smooth, circle, dice, noise, rgb, mix, tint, paint, metal, matte, grain, settle } from './sculpt.js';

const deg = PI / 180, WX = 1.0, WZ = 1.14, TALL = 0.95;
// The bowl: `a` around from the front, `t` from the rim to the top.
const dome = (a, t, out = 0) => { const s = pow(1 - pow(min(t, 0.9999), 2.3), 1 / 2.1); return [sin(a) * (WX * s + out), TALL * t + out * t * 0.6, cos(a) * (WZ * s + out)]; };

export default function build() {
  const kit = new Kit(), chance = dice(5);
  const lacquer = paint(0x14100f, { rough: 0.35 }), gold = metal(0xe3ad42, 0.24), goldDark = grain(metal(0xb9832b, 0.38), { size: 0.03, depth: 0.12 }), red = paint(0x5c0a0a, { rough: 0.38, coat: 0.7 }), silk = grain(matte(0x94180f, 0.7), { size: 0.012, depth: 0.5, stretch: [1, 3, 1] }), indigo = grain(matte(0x26357a, 0.75), { size: 0.012, depth: 0.5 }), dark = matte(0x0a0909, 0.95), hair = matte(0xcfc8ba, 0.6);

  // The bowl of 24 plates: every joint is a raised golden rib, with rows of rivets.
  const N = 24, wide = N * 6, rows = Array.from({ length: 19 }, (_, j) => { const t = 0.985 * sin(j / 18 * PI / 2); return Array.from({ length: wide }, (_, i) => dome(i / wide * TAU, t, 0.012 * sin(i % 6 / 6 * PI))); });
  kit.add('Helmet bowl', lacquer, loft(rows, { caps: false }));
  for (let k = 0; k < N; k++) { const a = (k + 0) / N * TAU; kit.add('Ribs', gold, tube(Array.from({ length: 9 }, (_, i) => dome(a, 0.02 + 0.93 * i / 8, 0.006)), 0.0135, { sides: 6, steps: 2 })); }
  for (let k = 0; k < N; k++) for (let j = 0; j < 6; j++) { const a = (k + 0.5) / N * TAU, p = dome(a, 0.1 + j * 0.13, 0.014); kit.add('Rivets', goldDark, put(sphere(0.021 - j * 0.0012, 7, 5), ...p)); }
  kit.add('Rim', gold, tube(Array.from({ length: 32 }, (_, i) => dome(i / 32 * TAU, 0.0, 0.012)), 0.026, { sides: 8, steps: 3, closed: true }));
  // The flower on top.
  const petals = (r, n) => { const o = []; for (let i = 0; i < n * 8; i++) { const a = i / n / 8 * TAU, q = r * (0.86 + 0.14 * sqrt(abs(sin(i / 8 * PI)))); o.push([cos(a) * q, sin(a) * q]); } return o; };
  [[0.24, 16, 0.94], [0.18, 16, 0.985], [0.125, 12, 1.025]].forEach(([r, n, y], i) => kit.add('Crown flower', i % 2 ? goldDark : gold, put(slab(petals(r, n), 0.045, { edge: 0.014, steps: 2, angle: 0.5 }), 0, y, 0, PI / 2))); kit.add('Crown flower', gold, put(lathe([[0.05, 0], [0.085, 0.01], [0.085, 0.06], [0.06, 0.08], [0.05, 0.05]], { soft: 0.01, sides: 32 }), 0, 1.03, 0)); kit.add('Crown flower', dark, put(circleDisc(0.055), 0, 1.06, 0));

  // The visor over the eyes.
  const visor = (u, v) => { const a = (u - 0.5) * 128 * deg, p = dome(a, 0.04, 0.02), k = pow(max(0, cos((u - 0.5) * PI)), 0.55) * 0.4 + 0.03; return [p[0] * (1 + v * k * 0.35), p[1] - v * k * 0.2 - v * v * 0.03, p[2] + v * k * 0.8]; };
  kit.add('Visor', red, sheet(visor, 48, 8, 0.03)); kit.add('Visor', gold, tube(Array.from({ length: 25 }, (_, i) => { const p = visor(i / 24, 1); return [p[0], p[1] - 0.012, p[2]]; }), 0.021, { sides: 8, steps: 3 }));
  for (let i = 1; i < 12; i++) { const p = visor(0.06 + i * 0.0733, 0.1), q = [p[0], p[1] + 0.012, p[2]]; kit.add('Visor', gold, put(sphere(0.022, 10, 7), ...q)); }

  // The horns, and the sun between them.
  const HORN = through([[0.07, -0.1], [0.2, -0.05], [0.42, 0.12], [0.62, 0.42], [0.72, 0.8], [0.73, 1.2], [0.67, 1.62], [0.82, 1.5], [0.98, 1.74], [1.03, 1.3], [0.98, 0.84], [0.84, 0.4], [0.6, 0.02], [0.32, -0.2], [0.08, -0.24]], 5, true, 0.6);
  const horn = put(slab(HORN, 0.034, { edge: 0.012 }), 0, 0, 0); const h = horn.attributes.position; for (let i = 0; i < h.count; i++) h.setZ(i, h.getZ(i) + 0.05 * h.getX(i) ** 2 * 1.6 - 0.09 * h.getY(i)); horn.computeVertexNormals();
  kit.add('Golden horns', gold, both(put(horn, 0, 0.5, 1.2)));
  kit.add('Horn holder', goldDark, put(slab(rounded([[-0.3, 0.04], [-0.12, -0.2], [0.12, -0.2], [0.3, 0.04], [0.16, 0.14], [0, 0.2], [-0.16, 0.14]], 0.05, 4), 0.07, { edge: 0.02 }), 0, 0.42, 1.2, -0.25)); for (const x of [-0.17, 0, 0.17]) kit.add('Horn holder', gold, put(sphere(0.026, 12, 8), x, 0.41, 1.235));
  const rays = []; for (let i = 0; i < 64; i++) { const a = i / 64 * TAU, r = i % 4 < 2 ? 0.265 : 0.245; rays.push([cos(a) * r, sin(a) * r]); }
  kit.add('Sun crest', gold, put(lathe([[0, 0], [0.235, 0], [0.235, 0.025], [0.19, 0.03], [0, 0.055]], { soft: 0.008, sides: 64 }), 0, 0.92, 1.16, PI / 2)); kit.add('Sun crest', goldDark, put(slab(rays, 0.025, { edge: 0.005, steps: 1, angle: 0.4 }), 0, 0.92, 1.155), bar([0, 0.5, 1.16], [0, 0.72, 1.155], 0.02));

  // The neck guard: five rows, each hung on the one above with silk cords.
  const lame = (i, u, v) => { const from = lerp(52, 60, i / 4), a = lerp(from, 360 - from, u) * deg, r = 0.05 + i * 0.105 + v * 0.17 + 0.02 * v * v; return [sin(a) * (WX + r), 0.07 - i * 0.185 - v * 0.215, cos(a) * (WZ + r * 0.9)]; };
  for (let i = 0; i < 5; i++) {
    kit.add('Neck guard', lacquer, sheet((u, v) => lame(i, 1 - u, v), 72, 3, 0.022)); kit.add('Neck guard', gold, tube(Array.from({ length: 37 }, (_, k) => lame(i, k / 36, 1)), 0.0125, { sides: 6, steps: 2 }));
    const count = 50 + i * 5, cords = [[], []], out = p => [p[0] * 1.012, p[1], p[2] * 1.012];
    for (let k = 0; k < count; k++) { const u = (k + 0.5) / count; cords[k % 8 === 3 ? 1 : 0].push([out(lame(i, u, 0.18)), out(lame(i, u, 0.86)), 0.03]); }
    kit.add('Silk lacing', silk, beams(cords[0])); kit.add('Silk lacing', indigo, beams(cords[1]));
  }
  // Its front corners, turned back like wings, with a family crest.
  const wing = (u, v) => { const path = [[0.84, 0.72], [1.0, 0.9], [1.2, 0.95], [1.36, 0.82], [1.44, 0.62]], c = u * 4, i = min(3, Math.floor(c)), t = c - i, g = k => { const p = path[max(0, min(4, i - 1))][k], q = path[i][k], r = path[i + 1][k], s = path[min(4, i + 2)][k]; return 0.5 * (2 * q + (r - p) * t + (2 * p - 5 * q + 4 * r - s) * t * t + (3 * q - p - 3 * r + s) * t * t * t); }; return [g(0) + v * 0.07, 0.1 - v * lerp(0.36, 0.46, u) + u * 0.02, g(1) + v * 0.03]; };
  const flap = sheet((u, v) => wing(u, v), 20, 6, 0.03); kit.add('Turned-back wings', red, both(flap)); kit.add('Turned-back wings', gold, both(tube([...Array.from({ length: 9 }, (_, i) => wing(i / 8, 0)), ...Array.from({ length: 4 }, (_, i) => wing(1, (i + 1) / 4)), ...Array.from({ length: 8 }, (_, i) => wing(1 - (i + 1) / 8, 1))], 0.017, { sides: 6, steps: 3 })));
  { const p = wing(0.56, 0.5); kit.add('Family crest', gold, both(put(slab(petals(0.115, 5), 0.03, { edge: 0.01, steps: 2 }), p[0] + 0.015, p[1], p[2] + 0.02, 0, 0.62, 0))); }

  // The iron mask: cheeks, nose, a snarling mouth, whiskers.
  const crease1 = vine([[0.13, -0.2, 1.13, 0.012], [0.27, -0.36, 1.05, 0.026], [0.36, -0.56, 0.93, 0.024], [0.33, -0.76, 0.86, 0.008]]), crease2 = vine([[0.3, -0.12, 1.02, 0.008], [0.43, -0.3, 0.93, 0.02], [0.52, -0.54, 0.76, 0.018], [0.47, -0.8, 0.66, 0.006]]);
  const mask = (x, y, z) => {
    x = abs(x);
    let d = egg(x, y, z, 0, -0.38, 0.3, 0.69, 0.8, 0.72);
    d = smin(d, ball(x, y, z, 0.35, -0.24, 0.72, 0.2), 0.16);
    d = smin(d, limb(x, y, z, 0, 0.05, 0.98, 0, -0.26, 1.13, 0.065, 0.1), 0.09);
    d = smin(d, ball(x, y, z, 0.095, -0.29, 1.07, 0.062), 0.05);
    d = smin(d, egg(x, y, z, 0, -0.97, 0.72, 0.24, 0.16, 0.2), 0.12);
    d = smin(d, egg(x, y, z, 0, -0.44, 1.0, 0.27, 0.07, 0.09), 0.07);
    d = smin(d, egg(x, y, z, 0, -0.78, 0.92, 0.24, 0.065, 0.1), 0.07);
    d = smax(d, -egg(x, y, z, 0, -0.6 - x * x * 0.7, 1.0, 0.29, 0.115, 0.3), 0.04);
    d = smax(d, -ball(x, y, z, 0.06, -0.345, 1.13, 0.034), 0.02);
    d = smax(d, -crease1(x, y, z), 0.05); d = smax(d, -crease2(x, y, z), 0.05);
    // Open for the eyes; nothing behind the ears.
    return max(d, y - 0.02 - 0.18 * max(0, x - 0.2) - (x < 0.13 ? 0.05 : 0), 0.18 - z);
  };
  kit.add('Iron mask', red, carve(mask, { from: [-0.75, -1.22, 0.16], to: [0.75, 0.16, 1.26], cell: 0.026, mirror: true, drop: (x, y, z) => z < 0.2 }));
  kit.add('Teeth', gold, Array.from({ length: 8 }, (_, i) => { const x = -0.21 + i * 0.06; return [-0.535, -0.7].map((y, k) => put(slab(rounded([[-0.026, -0.045], [0.026, -0.045], [0.026, 0.045], [-0.026, 0.045]], 0.018, 3), 0.05, { edge: 0.012, steps: 1 }), x, y - x * x * 0.6, 0.905 - x * x * 1.4)); }));
  const whisker = (a, b, c, w) => kit.add('Moustache', hair, tube([a, b, c].map(p => [p[0], p[1], p[2]]), t => w * 0.8 * (1 - t * 0.85), { sides: 5, steps: 4 }));
  for (const s of [-1, 1]) for (let i = 0; i < 46; i++) { const t = i / 45, x = lerp(0.03, 0.27, t), j = () => (chance() - 0.5), r = settle(mask, [x, -0.42 + j() * 0.03, 1.1 - t * 0.12]), out = lerp(0.08, 0.2, chance()), dy = lerp(0.06, 0.15, chance()); whisker([s * r.x, r.y, r.z - 0.01], [s * (r.x + out * 0.6), r.y - 0.02 + j() * 0.04, r.z + 0.07], [s * (r.x + out * 1.1 + 0.05), r.y - dy, r.z + 0.02 + j() * 0.05], 0.0085); }
  for (let i = 0; i < 60; i++) { const x = (chance() - 0.5) * 0.24, r = settle(mask, [x, -0.98 + (chance() - 0.5) * 0.08, 0.95]), l = 0.2 + chance() * 0.2; whisker([r.x, r.y, r.z - 0.01], [r.x * 1.1, r.y - l * 0.4, r.z + 0.07], [r.x * 0.7, r.y - l, r.z + 0.03 + chance() * 0.04], 0.0085); }

  // The throat guard under it, cords, and a dark head inside so that one can't see through.
  const throat = (i, u, v) => { const a = lerp(-62, 62, u) * deg, r = 0.7 + i * 0.05 + v * 0.1; return [sin(a) * r * 0.98, -0.88 - i * 0.16 - v * 0.17 - cos(a) * 0.12, 0.16 + cos(a) * r * 0.86]; };
  for (let i = 0; i < 3; i++) { kit.add('Throat guard', lacquer, sheet((u, v) => throat(i, u, v), 30, 2, 0.02)); kit.add('Throat guard', gold, tube(Array.from({ length: 17 }, (_, k) => throat(i, k / 16, 1)), 0.011, { sides: 6, steps: 2 })); const c = []; for (let k = 0; k < 26; k++) c.push([throat(i, (k + 0.5) / 26, 0.15), throat(i, (k + 0.5) / 26, 0.85), 0.03].map(p => Array.isArray(p) ? [p[0] * 1.015, p[1], p[2] + 0.012] : p)); kit.add('Silk lacing', silk, beams(c)); }
  const rope = (points, r = 0.026) => kit.add('Chin cords', silk, tube(points, r, { sides: 8, steps: 6 }));
  for (const s of [-1, 1]) { rope([[s * 0.74, 0.02, 0.82], [s * 0.66, -0.35, 0.86], [s * 0.48, -0.78, 0.86], [s * 0.2, -1.12, 0.92], [0, -1.18, 0.96]]); rope([[0, -1.18, 0.98], [s * 0.16, -1.08, 1.06], [s * 0.3, -1.18, 1.06], [s * 0.18, -1.28, 1.02], [0, -1.19, 0.99]]); rope([[0, -1.19, 0.99], [s * 0.06, -1.36, 1.06], [s * 0.1, -1.6, 1.05]]); kit.add('Chin cords', silk, put(lathe([[0, 0], [0.05, 0], [0.065, 0.02], [0.03, 0.16], [0, 0.17]], { soft: 0.01, sides: 14 }), s * 0.1, -1.74, 1.05)); } kit.add('Chin cords', silk, put(sphere(0.05, 14, 10), 0, -1.18, 1.0));
  kit.add('Lining', dark, carve((x, y, z) => smin(egg(x, y, z, 0, 0.1, 0.05, 0.9, 0.8, 1.02), egg(x, y, z, 0, -0.45, 0.2, 0.62, 0.75, 0.62), 0.2), { from: [-1, -1.25, -1.1], to: [1, 1, 1.15], cell: 0.08, mirror: true }));
  return kit.at('Helmet bowl', 0.5, 0.6, 0.8).at('Neck guard', 1.3, -0.5, 0.2).at('Golden horns', 0.85, 1.4, 1.2).at('Turned-back wings', 1.3, -0.1, 0.9).at('Iron mask', 0.4, -0.25, 0.95).done({ reach: 0.12, detail: 100 });
}
const circleDisc = r => lathe([[0, 0], [r, 0], [r, 0.004], [0, 0.004]], { soft: 0, sides: 24 });
