// An original design: the Owl, an armoured scout's helmet. Big round lenses, a pale face like a barn owl's, and a crown of steel feathers.
import { Kit, V, PI, TAU, abs, max, min, sin, cos, pow, hypot, sqrt, atan2, carve, panel, only, seam, settle, facing, sheet, loft, lathe, slab, region, through, rounded, tube, put, reach, both, other, bar, bolt, sphere, ring, egg, ball, limb, brick, smin, smax, vine, curve, lerp, smooth, circle, rgb, mix, tint, paint, metal, matte, glass, glow, ink, grain } from './sculpt.js';

const EYE = V(0.375, 0.14, 0.86), LOOK = V(0.2, 0.02, 1).normalize();
const ridge = vine([[0, 0.5, 0.95, 0.03], [0, 0.92, 0.68, 0.06], [0, 1.12, 0.15, 0.06], [0, 1.03, -0.45, 0.05], [0, 0.7, -0.95, 0.02]]);
function shell(x, y, z) {
  x = abs(x);
  let d = egg(x, y, z, 0, 0.16, -0.06, 0.9, 1.0, 1.06);
  // The face: two shallow bowls around the eyes, a narrow chin.
  d = smin(d, egg(x, y, z, 0.34, 0.12, 0.62, 0.5, 0.56, 0.4), 0.22);
  d = smin(d, egg(x, y, z, 0, -0.62, 0.42, 0.46, 0.42, 0.55), 0.3);
  d = smin(d, limb(x, y, z, 0.62, -0.5, -0.1, 0.36, -0.72, 0.5, 0.2, 0.14), 0.25);
  d = smin(d, ridge(x, y, z), 0.12);
  const ex = x - EYE.x, ey = y - EYE.y, ez = z - EYE.z, along = ex * LOOK.x + ey * LOOK.y + ez * LOOK.z, off = sqrt(max(0, ex * ex + ey * ey + ez * ez - along * along));
  d = smax(d, -max(off - 0.25 - max(0, along) * 0.75, -0.08 - along), 0.13);
  d = smin(d, max((hypot(x / 0.6, (z - 0.02) / 0.78) - 1) * 0.6, y + 0.4), 0.2);
  return max(d, -0.98 - y + 0.12 * z);
}
// The outline of the face, like a barn owl's.
const HEART = [[0, 0.5], [0.2, 0.7], [0.46, 0.7], [0.7, 0.46], [0.76, 0.1], [0.63, -0.26], [0.34, -0.55], [0, -0.7], [-0.34, -0.55], [-0.63, -0.26], [-0.76, 0.1], [-0.7, 0.46], [-0.46, 0.7], [-0.2, 0.7]];
const heart = region(through(HEART, 5, true));

export default function build() {
  const kit = new Kit(), teal = paint(0x0b3d46, { rough: 0.36, flake: 0.45 }), cream = paint(0xa89f8a, { rough: 0.5, coat: 0.5 }), copper = metal(0xc97a4a, 0.24), dark = metal(0x2b2f36, 0.42), rubber = grain(matte(0x111215, 0.85), { size: 0.02, depth: 0.25 }), amber = glow(0xff7a08, 0.85), feather = paint(0xffffff, { rough: 0.32, flake: 0.55 }), line = ink(0x10181a);
  const skin = carve(shell, { from: [-1.05, -1.1, -1.2], to: [1.05, 1.36, 1.2], cell: 0.036, mirror: true, sharp: -1 });
  kit.add('Shell', teal, only(skin, (x, y, z) => heart(x, y) > -0.06 || z < 0.3));

  // The pale face, cut in two along the middle, with fine rays running out from the eyes.
  const off = (x, y, z) => { const ex = abs(x) - EYE.x, ey = y - EYE.y, ez = z - EYE.z, k = ex * LOOK.x + ey * LOOK.y + ez * LOOK.z; return sqrt(max(0, ex * ex + ey * ey + ez * ez - k * k)); };
  const face = (x, y, z) => max(heart(x, y), 0.25 - z, 0.24 - off(x, y, z));
  kit.add('Face plate', cream, panel(skin, face, { lift: 0.022, thick: 0.05, edge: 0.014 }));
  kit.add('Face trim', copper, tube(through([...HEART.slice(8), ...HEART.slice(0, 7)], 4).map(([x, y]) => settle(shell, [x, y, 0.8], 0.018, 12).toArray()), 0.02, { sides: 8, steps: 2 }));
  for (const s of [-1, 1]) for (let i = 0; i < 26; i++) {
    const a = i / 26 * TAU, from = 0.43, to = 0.5 + 0.06 * (i % 2), p = q => [s * (EYE.x + 0.02 + cos(a) * q), EYE.y + sin(a) * q, 0.98 - abs(cos(a) * q) * 0.3], far = p(to);
    if (heart(far[0], far[1]) < -0.05 && abs(far[0]) > 0.2 && abs(p(from)[0]) > 0.2) kit.add('Face plate', line, seam(shell, [p(from), p((from + to) / 2), far], 0.011, { steps: 3, lift: 0.026 }));
  }

  // The eyes: stepped copper rings around a glowing amber lens.
  const eye = g => reach(g, EYE.clone().addScaledVector(LOOK, -0.06).toArray(), EYE.clone().add(LOOK).toArray());
  const turned = (part, m, profile, o) => kit.add(part, m, both(eye(lathe(profile, { sides: 56, soft: 0.006, ...o }))));
  turned('Lens rings', copper, [[0.255, 0.0], [0.335, 0.05], [0.335, 0.13], [0.3, 0.155], [0.262, 0.13], [0.25, 0.06]]);
  turned('Lens rings', dark, [[0.2, 0], [0.262, 0], [0.262, 0.1], [0.225, 0.11], [0.205, 0.07]]);
  turned('Eye lenses', amber, [[0, 0.005], [0.21, 0.005], [0.21, 0.02], [0, 0.03]]);
  turned('Eye lenses', dark, [[0.13, 0.03], [0.145, 0.03], [0.145, 0.042], [0.13, 0.042]], { soft: 0.002 });
  turned('Eye lenses', dark, [[0, 0.03], [0.075, 0.03], [0.07, 0.05], [0, 0.055]]);
  for (let i = 0; i < 12; i++) { const a = i / 12 * TAU; kit.add('Eye lenses', dark, both(eye(put(slab([[-0.004, 0], [0.004, 0], [0.004, 0.055], [-0.004, 0.055]], 0.012, { edge: 0 }), cos(a) * 0.147, 0.036, sin(a) * 0.147, 0, -a - PI / 2, 0, 1).rotateX(0)))); }
  kit.add('Eye lenses', glass(0xff9a2a, 0.12), both(eye(put(sphereCap(0.215), 0, 0.03, 0))));
  for (let i = 0; i < 8; i++) { const a = (i + 0.5) / 8 * TAU; kit.add('Lens rings', dark, both(eye(put(bolt(0.017, 0.012), cos(a) * 0.318, 0.14, sin(a) * 0.318)))); }

  // The beak is the air filter.
  const beak = (x, y, z) => { x = abs(x); let d = smin(limb(x, y, z, 0, 0.2, 1.0, 0, -0.12, 1.16, 0.06, 0.13), limb(x, y, z, 0, -0.12, 1.16, 0, -0.42, 1.08, 0.13, 0.02), 0.06); return smax(d, x - 0.105 - (z - 1.1) * -0.25, 0.04); };
  const horn = carve(beak, { from: [-0.2, -0.5, 0.88], to: [0.2, 0.32, 1.36], cell: 0.018, mirror: true, drop: (x, y, z) => z < 0.95 }); kit.add('Beak filter', copper, horn);
  for (let i = 0; i < 4; i++) for (const s of [-1, 1]) kit.add('Beak filter', line, seam(beak, [[s * 0.1, 0.02 - i * 0.07, 1.16], [s * 0.085, -0.02 - i * 0.07, 1.24]], 0.016, { steps: 5, lift: 0.002 }));

  // Steel feathers in rows, laid from the back to the front like roof tiles.
  const night = rgb(0x06222b), sea = rgb(0x14707a), glint = rgb(0x8a4c2c);
  for (let row = 6; row >= 0; row--) {
    const from = 0.95 + row * 0.29, span = [222, 226, 236, 262, 320, 360, 360][row], count = [17, 19, 20, 19, 18, 14, 8][row], wide = span / count * 1.12 * PI / 180;
    for (let k = 0; k < count; k++) {
      const a0 = ((k + 0.5) / count - 0.5) * span * PI / 180, long = 0.44;
      const at = (u, v) => { const w = sqrt(max(0, 1 - pow(max(0, (u - 0.45) / 0.55), 2.6))) * (0.75 + 0.25 * min(1, u * 3)), s = from + u * long, a = a0 + (v - 0.5) * wide * max(w, 0.04), r = 1.1; const p = settle(shell, [sin(a) * sin(s) * r * 0.95, 0.12 + cos(a) * sin(s) * r, cos(s) * r], 0.016 + u * 0.05 - 0.02 * (2 * v - 1) ** 2, 3); return [p.x, p.y, p.z]; };
      const g = sheet((u, v) => at(u, v), 7, 4, 0.014, { angle: 0.9 }), pos = g.attributes.position;
      const axis = at(0, 0.5), tip = at(1, 0.5), L = hypot(tip[0] - axis[0], tip[1] - axis[1], tip[2] - axis[2]);
      kit.add('Steel feathers', feather, tint(g, (x, y, z) => { const t = ((x - axis[0]) * (tip[0] - axis[0]) + (y - axis[1]) * (tip[1] - axis[1]) + (z - axis[2]) * (tip[2] - axis[2])) / L / L; return t > 0.86 ? glint : mix(night, sea, smooth(0.1, 0.85, t)); }));
    }
  }

  // Ear tufts: three swept blades on each side.
  [[0.0, 0.62, 0.1], [0.13, 0.5, 0.085], [0.25, 0.36, 0.07]].forEach(([back, long, wide], i) => {
    const o = [0.55 + back * 0.35, 0.86 - back * 0.45, 0.36 - back * 1.5], tip = [o[0] + long * 0.42, o[1] + long * 0.82, o[2] - long * 0.75], mid = [lerp(o[0], tip[0], 0.45) + 0.02, lerp(o[1], tip[1], 0.45) - 0.02, lerp(o[2], tip[2], 0.45) + 0.12];
    kit.add('Ear tufts', i === 0 ? copper : teal, both(tube([o, mid, tip], t => wide * pow(1 - t, 0.7) * (0.8 + 0.5 * sin(t * PI)) + 0.004, { sides: 14, steps: 10, flat: 0.35, up: [0.6, 0, 0.8] })));
  });

  // Hearing drums, chin guard and collar.
  const ear = (m, profile, part = 'Hearing drums') => kit.add(part, m, both(reach(lathe(profile, { sides: 48, soft: 0.008 }), [0.8, -0.22, 0.0], [1.8, -0.3, 0.1])));
  ear(dark, [[0, 0], [0.25, 0], [0.25, 0.09], [0.21, 0.12], [0, 0.12]]); ear(copper, [[0.17, 0.11], [0.21, 0.11], [0.21, 0.145], [0.17, 0.145]]); ear(cream, [[0, 0.1], [0.13, 0.1], [0.12, 0.15], [0.05, 0.165], [0, 0.165]]);
  for (let i = 0; i < 16; i++) { const a = i / 16 * TAU; kit.add('Hearing drums', copper, both(reach(put(rod2(0.009, 0.02), cos(a) * 0.232, 0.095, sin(a) * 0.232), [0.8, -0.22, 0.0], [1.8, -0.3, 0.1]))); }
  const plate = region(rounded([[-0.24, -0.86], [0.24, -0.86], [0.36, -0.62], [0.2, -0.56], [0, -0.62], [-0.2, -0.56], [-0.36, -0.62]], 0.05, 4)), chin = (x, y, z) => max(plate(x, y), 0.3 - z);
  kit.add('Chin guard', dark, panel(skin, chin, { lift: 0.05, thick: 0.07, edge: 0.014 }));
  for (const i of [-1.7, 0, 1.7]) kit.add('Chin guard', copper, panel(skin, (x, y, z) => max(brick(x, y, 0, i * 0.088, -0.735, 0, 0.02, 0.055, 1, 0.018), 0.4 - z), { lift: 0.062, thick: 0.03, edge: 0.006 }));
  const loop = (y, k) => Array.from({ length: 36 }, (_, i) => { const a = i / 36 * TAU; return [sin(a) * 0.6 * k, y + 0.1 * cos(a), 0.02 + cos(a) * 0.78 * k]; });
  [[-0.92, 1, 0.075], [-1.02, 1.02, 0.07], [-1.12, 1.05, 0.07]].forEach(([y, k, r]) => kit.add('Collar', rubber, tube(loop(y, k), r, { sides: 10, steps: 2, closed: true })));
  kit.add('Collar', copper, tube(loop(-1.2, 1.09), 0.045, { sides: 8, steps: 2, closed: true }));
  return kit.at('Shell', 0.86, -0.5, 0.3).at('Steel feathers', 0.4, 1.0, 0.4).at('Face plate', 0.55, -0.25, 0.8).at('Eye lenses', EYE.x, EYE.y, 1).at('Lens rings', EYE.x + 0.3, EYE.y + 0.1, 0.95).at('Ear tufts', 0.75, 1.25, 0.1).at('Hearing drums', 1, -0.25, 0).at('Collar', 0.2, -1.1, 0.85).done({ turn: -8, reach: 0.14, detail: 95 });
}
const rod2 = (r, h) => lathe([[0, 0], [r, 0], [r, h], [0, h]], { soft: 0.003, sides: 8 });
function sphereCap(r) { return lathe(Array.from({ length: 9 }, (_, i) => { const a = (1 - i / 8) * PI / 2; return [sin(a) * r, cos(a) * r * 0.42]; }), { soft: 0, sides: 40, angle: 1 }); }
