// An original design: the Pelican, a deep-bellied star freighter with two ring engines on short gull wings.
import { Kit, V, PI, TAU, abs, max, min, sin, cos, pow, hypot, sqrt, carve, panel, seam, settle, facing, sheet, loft, lathe, slab, region, through, rounded, tube, put, reach, both, other, bar, box, beams, bolt, sphere, ring, egg, ball, limb, brick, smin, smax, curve, lerp, smooth, circle, dice, rgb, mix, tint, paint, metal, matte, glass, glow, ink, airy, grain, picture, project, THREE } from './sculpt.js';

// The hull: half its width, its back and its belly along the way from tail (-2) to nose (2).
const W = curve([[-2.1, 0.2], [-1.7, 0.36], [-0.9, 0.56], [0.2, 0.66], [1.1, 0.6], [1.7, 0.42], [2.12, 0.12]]);
const T = curve([[-2.1, 0.5], [-1.5, 0.56], [-0.6, 0.55], [0.4, 0.56], [1.05, 0.6], [1.45, 0.5], [1.85, 0.2], [2.12, -0.02]]);
const B = curve([[-2.1, 0.16], [-1.5, -0.02], [-0.7, -0.38], [0.2, -0.68], [0.95, -0.7], [1.55, -0.5], [1.95, -0.24], [2.12, -0.12]]);
function hull(x, y, z) {
  const zz = max(-2.1, min(2.12, z)), w = W(zz), t = T(zz), b = B(zz), c = (t + b) / 2, h = (t - b) / 2;
  const u = pow(pow(abs(x) / w, 2.7) + pow(abs(y - c) / h, 2.7), 1 / 2.7), d = (u - 1) * min(w, h) * 0.9;
  return smax(d, max(z - 2.08, -2.02 - z), 0.12);
}
const ENGINE = [1.86, 0.12, -0.62];

export default function build() {
  const kit = new Kit(), chance = dice(11);
  const white = grain(paint(0x9c9a92, { rough: 0.5, coat: 0.35 }), { size: 0.25, depth: 0.03, stain: 0xb8b2a4 }), navy = paint(0x142a4d, { rough: 0.42, coat: 0.6 }), orange = paint(0xc4500e, { rough: 0.4, coat: 0.6 }), steel = metal(0x8d9298, 0.38), dark = metal(0x2a2d33, 0.45), copper = metal(0xc47a48, 0.28), pane = paint(0x07131f, { rough: 0.08 }), warm = glow(0xffd58a, 1), hot = glow(0x59d8ff, 1), line = ink(0x2a2a2c);
  const skin = carve(hull, { from: [-0.72, -0.76, -2.15], to: [0.72, 0.68, 2.2], cell: 0.039, mirror: true });
  kit.add('Hull', white, skin);

  // The belly door: a navy pouch with ribs, opening at the front like a beak.
  const keel = curve([[-2.1, -0.3], [-1.2, -0.12], [0, -0.16], [1.0, -0.14], [2.1, -0.06]]);
  kit.add('Cargo pouch', navy, panel(skin, (x, y, z) => max(y - keel(z), -1.35 - z), { lift: 0.022, thick: 0.05, edge: 0.012 }));
  for (let i = 0; i < 8; i++) { const z0 = -0.95 + i * 0.33; kit.add('Cargo pouch', steel, panel(skin, (x, y, z) => max(abs(z - z0 + (y + 0.4) * 0.12) - 0.026, y - keel(z) + 0.05), { lift: 0.05, thick: 0.05, edge: 0.008 })); }
  kit.add('Cargo pouch', orange, panel(skin, (x, y, z) => max(abs(y - keel(z) - 0.035) - 0.025, -1.35 - z), { lift: 0.03, thick: 0.05, edge: 0.008 }));

  // The bridge: a wrap-around window under a brow.
  const band = (x, y, z) => { const mid = 0.33 - max(0, z - 1.35) * 0.42; return max(abs(y - mid) - 0.105, 1.12 - z); };
  const struts = (x, y, z) => { let d = 9; for (const s of [0, 0.17, 0.32]) d = min(d, abs(abs(x) - s) - 0.012); return min(d, max(abs(z - 1.42) - 0.012, 0.3 - abs(x))); };
  kit.add('Bridge windows', dark, panel(skin, (x, y, z) => band(x, y, z) - 0.035, { lift: 0.018, thick: 0.05, edge: 0.012 }));
  kit.add('Bridge windows', pane, panel(skin, (x, y, z) => max(band(x, y, z), -struts(x, y, z)), { lift: 0.028, thick: 0.02, edge: 0.006 }));
  kit.add('Stripes', orange, panel(skin, (x, y, z) => { const top = 0.33 - max(0, z - 1.35) * 0.42 + 0.16; return max(top - y, 0.92 - z, z - 1.62); }, { lift: 0.014, thick: 0.03, edge: 0.01 }));
  for (const [a, b] of [[-0.42, 0.07], [-0.62, 0.035]]) kit.add('Stripes', orange, panel(skin, (x, y, z) => max(abs(z - 0.95 - a + y * 0.35) - b, keel(z) + 0.09 - y), { lift: 0.008, thick: 0.02, edge: 0.006 }));
  // Lit portholes along the side, and a crew door.
  for (let i = 0; i < 5; i++) for (const s of [-1, 1]) { const z = 0.02 - i * 0.2 - (i > 0 ? 0 : 0), p = settle(hull, [s * 0.6, 0.13, z - 0.05], 0.004), n = facing(hull, p.x, p.y, p.z), g = (part, m, prof) => kit.add(part, m, reach(lathe(prof, { sides: 20, soft: 0.004 }), p.toArray(), p.clone().add(n).toArray())); g('Portholes', dark, [[0.038, 0], [0.058, 0], [0.055, 0.018], [0.038, 0.018]]); g('Portholes', warm, [[0, 0], [0.04, 0], [0.04, 0.008], [0, 0.01]]); }
  // Joints between the hull plates.
  for (const z0 of [-1.75, -1.3, -0.85, -0.1, 0.75]) kit.add('Hull', line, seam(hull, Array.from({ length: 15 }, (_, i) => { const a = lerp(-0.12, PI + 0.12, i / 14); return [cos(a) * W(z0), 0.06 + sin(a) * 0.52, z0 + 0.05 * sin(a)]; }), 0.009, { steps: 4, lift: 0.004 }));
  for (const s of [-1, 1]) for (const [x, a, b] of [[0.26, -1.7, 0.75]]) kit.add('Hull', line, seam(hull, Array.from({ length: 12 }, (_, i) => [s * x * W(lerp(a, b, i / 11)) / 0.6, 0.6, lerp(a, b, i / 11)]), 0.008, { steps: 4, lift: 0.004 }));

  // The spine: machinery in a trench along the back.
  for (let i = 0; i < 70; i++) { const z = lerp(-1.75, 0.62, chance()), x = (chance() - 0.5) * 0.24, h = 0.02 + chance() ** 2 * 0.075; kit.add('Spine machinery', [steel, dark, steel, copper][i % 4], put(box(0.03 + chance() * 0.07, h * 2, 0.04 + chance() * 0.13, 0.006, 1), x, T(z) + h * 0.5 - 0.01, z)); }
  for (const x of [-0.16, -0.115, 0.14]) kit.add('Spine machinery', copper, tube(Array.from({ length: 9 }, (_, i) => { const z = lerp(-1.8, 0.75, i / 8); return [x, T(z) + 0.022, z]; }), 0.016, { sides: 8, steps: 3 }));
  for (const [z, r] of [[-0.35, 0.13], [-1.05, 0.1]]) { const y = T(z); kit.add('Spine machinery', dark, put(lathe([[0, 0], [r, 0], [r, 0.07], [r * 0.8, 0.09], [r * 0.75, 0.06], [0, 0.05]], { sides: 32 }), 0, y - 0.01, z)); for (let i = 0; i < 7; i++) kit.add('Spine machinery', steel, put(box(0.012, 0.015, r * 1.5, 0.002, 1), 0, y + 0.06, z, 0, i / 7 * PI)); }
  // The mast, with its rings and a red light.
  { const z = 0.42, y = T(z); kit.add('Antenna mast', steel, bar([0, y, z], [0, y + 0.42, z - 0.1], 0.022, 10, 0.01)); [[0.17, 0.09], [0.26, 0.065], [0.34, 0.045]].forEach(([h, r]) => kit.add('Antenna mast', copper, put(ring(r, 0.007, 28, 6), 0, y + h, z - h * 0.24, PI / 2 - 0.2))); kit.add('Antenna mast', glow(0xff4a2a), put(sphere(0.02, 12, 8), 0, y + 0.43, z - 0.103)); }

  // Gull wings: up, then down to the engines.
  const wing = t => { return [lerp(0.45, 1.72, t), 0.18 + 0.3 * sin(t * PI) ** 1.3, lerp(-0.35, -0.62, t)]; };
  const foil = (t, grow = 0) => { const [x, y, z] = wing(t), c = lerp(0.62, 0.4, t) + grow, h = lerp(0.1, 0.075, t) + grow; return Array.from({ length: 28 }, (_, i) => { const a = i / 28 * TAU, q = cos(a); return [x, y + sin(a) * h * (0.75 + 0.35 * q), z + q * c]; }); };
  const cut = (a, b, n = 10, g = 0) => loft(Array.from({ length: n + 1 }, (_, i) => foil(lerp(a, b, i / n), g)));
  kit.add('Gull wings', white, both(cut(0, 1, 26))); kit.add('Gull wings', orange, both(cut(0.62, 0.7, 3, 0.008))); kit.add('Gull wings', orange, both(cut(0.735, 0.755, 2, 0.008))); kit.add('Gull wings', dark, both(cut(0.02, 0.16, 4, 0.03)));
  for (const t of [0.3, 0.48, 0.86]) kit.add('Gull wings', dark, both(cut(t, t + 0.006, 1, 0.002)));

  // The ring engines.
  const eng = (part, m, profile, o) => kit.add(part, m, both(put(lathe(profile, { sides: 56, soft: 0.012, ...o }), ...ENGINE, PI / 2)));
  eng('Ring engines', white, [[0.34, -0.5], [0.4, -0.42], [0.47, -0.1], [0.48, 0.25], [0.45, 0.46], [0.41, 0.52]]);
  eng('Ring engines', copper, [[0.41, 0.5], [0.43, 0.55], [0.39, 0.58], [0.355, 0.5], [0.35, 0.3]]);
  eng('Ring engines', dark, [[0.35, 0.32], [0.345, -0.1], [0.3, -0.52], [0.345, -0.52]]);
  eng('Ring engines', orange, [[0.478, 0.02], [0.49, 0.03], [0.492, 0.12], [0.482, 0.13]], { soft: 0.004 });
  eng('Ring engines', steel, [[0, 0.44], [0.05, 0.4], [0.1, 0.28], [0.11, 0.1], [0.11, -0.3], [0.05, -0.62], [0, -0.66]]);
  for (let i = 0; i < 18; i++) { const a = i / 18 * TAU; kit.add('Ring engines', steel, both(put(put(box(0.25, 0.012, 0.12, 0.004, 1), 0.225, 0, 0, 0.7), ENGINE[0], ENGINE[1], ENGINE[2] + 0.22, 0, 0, a))); }
  eng('Engine glow', hot, [[0.11, -0.4], [0.31, -0.4], [0.31, -0.39], [0.11, -0.39]], { soft: 0 }); eng('Engine glow', hot, [[0.18, -0.46], [0.2, -0.46], [0.2, -0.42], [0.18, -0.42]], { soft: 0 });
  for (let i = 0; i < 12; i++) { const a = i / 12 * TAU, c = cos(a), s = sin(a); kit.add('Ring engines', dark, both(put(box(0.03, 0.02, 0.26, 0.006, 1), ENGINE[0] + c * 0.425, ENGINE[1] + s * 0.425, ENGINE[2] - 0.3, 0, 0, a + PI / 2))); }
  // Tail: a V of two fins, and three small thrusters.
  const fin = slab(rounded([[0, 0], [0.62, 0], [0.2, 0.72], [-0.08, 0.72]], 0.06, 4), 0.055, { edge: 0.022 }), tip = slab(rounded([[0.262, 0.6], [0.2, 0.72], [-0.08, 0.72], [-0.066, 0.6]], 0.02, 3), 0.063, { edge: 0.022 });
  const lay = g => both(put(put(g, 0, 0, 0, 0, -PI / 2), 0.16, 0.42, -2.0, 0, 0, -0.62)); kit.add('Tail fins', white, lay(fin)); kit.add('Tail fins', orange, lay(tip));
  for (const [x, y, r] of [[0, 0.33, 0.13], [-0.2, 0.33, 0.075], [0.2, 0.33, 0.075]]) { const g = (part, m, p) => kit.add(part, m, put(lathe(p, { sides: 32, soft: 0.006 }), x, y, -2.0, -PI / 2)); g('Thrusters', dark, [[r * 0.7, 0], [r * 0.8, 0], [r, 0.16], [r * 0.9, 0.16], [r * 0.65, 0.02]]); g('Engine glow', hot, [[0, 0.03], [r * 0.7, 0.03], [r * 0.7, 0.04], [0, 0.04]]); }

  // Landing skids, folded under the belly.
  for (const s of [-1, 1]) { kit.add('Landing skids', steel, tube([[s * 0.34, -0.8, 0.95], [s * 0.36, -0.88, 0.75], [s * 0.36, -0.88, 0], [s * 0.36, -0.86, -0.75], [s * 0.34, -0.78, -0.92]], 0.034, { sides: 10, steps: 6 })); for (const z of [0.6, 0, -0.55]) kit.add('Landing skids', dark, bar([s * 0.36, -0.88, z], [s * 0.26, B(z) + 0.06, z], 0.026, 10)); }
  // The ship's name on both sides.
  const art = picture(512, 128, (c, w, h) => { c.clearRect(0, 0, w, h); c.fillStyle = '#142a4d'; c.font = 'bold 92px Avenir Next, Helvetica, sans-serif'; c.textAlign = 'center'; c.textBaseline = 'middle'; c.fillText('PELICAN', w / 2, h / 2, w - 20); });
  if (art) for (const s of [-1, 1]) {
    const m = airy(new THREE.MeshStandardMaterial({ map: art, transparent: true, roughness: 0.5, vertexColors: true, polygonOffset: true, polygonOffsetFactor: -2, polygonOffsetUnits: -2 })), n = 16, rows = [];
    for (let j = 0; j <= 4; j++) rows.push(Array.from({ length: n + 1 }, (_, i) => settle(hull, [s * 0.66, lerp(0.22, 0.385, j / 4), (s > 0 ? 1 : -1) * lerp(0.33, -0.33, i / n) - 1.42], 0.006).toArray()));
    kit.add('Hull', m, loft(rows, { closed: false, caps: false }));
  }
  return kit.at('Hull', 0.5, 0.35, 0.3).at('Cargo pouch', 0.6, -0.35, 0.5).at('Bridge windows', 0.25, 0.25, 1.6).at('Gull wings', 1.1, 0.55, -0.4).at('Ring engines', 2.2, 0.35, -0.3).at('Engine glow', 1.9, 0.1, -1.0).at('Tail fins', 0.5, 0.9, -1.8).at('Spine machinery', 0, 0.62, -0.5).at('Portholes', 0.66, 0.13, -0.2).done({ turn: 32, reach: 0.12, detail: 110 });
}
