// Tyrannosaurus rex, mid-stride, mouth open. It walks towards +z.
import { Kit, THREE, V, PI, TAU, abs, max, min, sin, cos, pow, hypot, sqrt, carve, settle, facing, tube, reach, put, sphere, lathe, egg, ball, limb, vine, smin, smax, curve, lerp, clamp, smooth, bump, noise, dice, rgb, mix, tint, paint, matte, glow, grain } from './sculpt.js';

// The upper head from the neck (z 1.72) to the snout (z 3.0): half width, top and bottom.
const HW = curve([[1.6, 0.2], [1.85, 0.3], [2.08, 0.29], [2.3, 0.2], [2.6, 0.165], [2.85, 0.14], [3.02, 0.06]]);
const HT = curve([[1.6, 2.68], [1.85, 2.8], [2.1, 2.83], [2.35, 2.76], [2.65, 2.69], [2.88, 2.62], [3.02, 2.48]]);
const HB = curve([[1.6, 2.3], [1.9, 2.3], [2.2, 2.38], [2.5, 2.33], [2.75, 2.345], [2.95, 2.36], [3.02, 2.4]]);
const slabby = (x, y, z, w, t, b, a, e, n = 2.8) => { const zz = clamp(z, a, e), W = w(zz), T = t(zz), B = b(zz), c = (T + B) / 2, h = (T - B) / 2; return smax((pow(pow(abs(x) / W, n) + pow(abs(y - c) / h, n), 1 / n) - 1) * min(W, h) * 0.9, max(z - e, a - z), 0.08); };
const EYE = [0.235, 2.665, 2.13];
function skull(x, y, z) {
  x = abs(x);
  let d = slabby(x, y, z, HW, HT, HB, 1.62, 3.0);
  // Brow horns, a ridge along each side of the snout, bumps on the nose.
  d = smin(d, limb(x, y, z, 0.2, 2.79, 2.2, 0.24, 2.8, 2.02, 0.05, 0.065), 0.06);
  d = smin(d, limb(x, y, z, 0.12, 2.73, 2.3, 0.07, 2.65, 2.85, 0.04, 0.03), 0.06);
  d -= 0.012 * max(0, noise(x * 16, y * 16, z * 16)) * smooth(2.6, 2.75, y);
  // Hollows in front of the eye and behind it, and the socket.
  d = smax(d, -egg(x, y, z, 0.29, 2.55, 2.45, 0.1, 0.085, 0.15), 0.08);
  d = smax(d, -egg(x, y, z, 0.38, 2.54, 1.93, 0.08, 0.13, 0.09), 0.08);
  d = smax(d, -ball(x, y, z, EYE[0] + 0.05, EYE[1], EYE[2] + 0.01, 0.075), 0.03);
  d = smax(d, -egg(x, y, z, 0.12, 2.545, 2.9, 0.035, 0.03, 0.05), 0.02);
  // Lips, and the roof of the mouth hollowed out.
  d = smax(d, -egg(x, y, z, 0, 2.26, 2.5, 0.135, 0.13, 0.52), 0.04);
  return d;
}
// The lower jaw turns around the hinge.
const HINGE = [2.36, 1.86], OPEN = 0.43, jc = cos(OPEN), js = sin(OPEN);
const inJaw = (y, z) => [HINGE[0] + (y - HINGE[0]) * jc + (z - HINGE[1]) * js, HINGE[1] + (z - HINGE[1]) * jc - (y - HINGE[0]) * js];
const outJaw = (y, z) => [HINGE[0] + (y - HINGE[0]) * jc - (z - HINGE[1]) * js, HINGE[1] + (z - HINGE[1]) * jc + (y - HINGE[0]) * js];
const JW = curve([[1.75, 0.22], [2.1, 0.215], [2.5, 0.145], [2.8, 0.125], [2.94, 0.06]]), JT = curve([[1.75, 2.42], [2.1, 2.33], [2.5, 2.29], [2.94, 2.32]]), JB = curve([[1.75, 2.15], [2.1, 2.06], [2.5, 2.12], [2.8, 2.13], [2.94, 2.2]]);
function jaw(x, y, z) {
  x = abs(x); const [v, w] = inJaw(y, z);
  let d = slabby(x, v, w, JW, JT, JB, 1.76, 2.92);
  d = smax(d, -egg(x, v, w, 0, 2.37, 2.5, 0.1, 0.12, 0.4), 0.04);
  return d;
}
const neck = vine([[0, 2.56, 1.84, 0.27], [0, 2.44, 1.5, 0.31], [0, 2.2, 1.16, 0.37], [0, 2.02, 0.75, 0.47]]), throat = vine([[0, 2.24, 1.98, 0.16], [0, 2.06, 1.62, 0.22], [0, 1.82, 1.2, 0.32]]);
const tail = vine([[0, 1.84, -0.45, 0.47], [0, 1.86, -1.05, 0.35], [0.01, 1.82, -1.75, 0.265], [0.06, 1.8, -2.45, 0.175], [0.16, 1.86, -3.1, 0.095], [0.3, 1.98, -3.65, 0.022]]);
// Each leg: hip, knee, ankle, ball of the foot.
const LEGS = [{ s: 1, hip: [0.26, 1.72, -0.18], knee: [0.43, 1.12, 0.36], ankle: [0.4, 0.62, -0.12], foot: [0.4, 0.15, 0.14] }, { s: -1, hip: [-0.26, 1.72, -0.18], knee: [-0.43, 1.02, -0.02], ankle: [-0.4, 0.6, -0.68], foot: [-0.4, 0.15, -0.5] }];
const TOES = [[-0.42, 0.36, 0.07], [0, 0.46, 0.08], [0.42, 0.36, 0.07]];
const ARMS = [1, -1].map(s => ({ s, a: [s * 0.36, 1.72, 0.98], b: [s * 0.46, 1.48, 0.9], c: [s * 0.42, 1.46, 1.14], tips: [[s * 0.36, 1.37, 1.26], [s * 0.47, 1.36, 1.25]] }));
const legs = LEGS.map(({ s, hip, knee, ankle, foot }) => {
  const calf = [lerp(knee[0], ankle[0], 0.3), lerp(knee[1], ankle[1], 0.3) + 0.0, lerp(knee[2], ankle[2], 0.3) - 0.07];
  return (x, y, z) => {
    if (x * s < -0.2) return 0.5;
    let d = limb(x, y, z, ...hip, ...knee, 0.38, 0.2);
    d = smin(d, egg(x, y, z, hip[0] + s * 0.06, 1.5, lerp(hip[2], knee[2], 0.35), 0.25, 0.44, 0.38), 0.15);
    d = smin(d, limb(x, y, z, ...knee, ...ankle, 0.19, 0.115), 0.09); d = smin(d, ball(x, y, z, ...calf, 0.18), 0.12);
    d = smin(d, limb(x, y, z, ...ankle, ...foot, 0.115, 0.115), 0.07);
    for (const [a, l, r] of TOES) { const tx = foot[0] + sin(a) * l, tz = foot[2] + cos(a) * l; d = smin(d, limb(x, y, z, foot[0] + sin(a) * 0.05, 0.13, foot[2], lerp(foot[0], tx, 0.6), 0.115, lerp(foot[2], tz, 0.6), 0.085, r), 0.05); d = smin(d, limb(x, y, z, lerp(foot[0], tx, 0.55), 0.105, lerp(foot[2], tz, 0.55), tx, 0.065, tz, r, 0.05), 0.03); }
    d = smin(d, limb(x, y, z, foot[0] - s * 0.08, 0.2, foot[2] - 0.08, foot[0] - s * 0.13, 0.12, foot[2] - 0.17, 0.04, 0.03), 0.03);
    return max(d, 0.012 - y);
  };
});
function body(x, y, z) {
  let d = egg(x, y, z, 0, 1.88, 0.42, 0.5, 0.56, 0.78);
  d = smin(d, egg(x, y, z, 0, 1.55, 0.35, 0.4, 0.33, 0.62), 0.25);
  d = smin(d, egg(x, y, z, 0, 1.92, -0.25, 0.42, 0.5, 0.6), 0.3);
  d = smin(d, neck(x, y, z), 0.28); d = smin(d, throat(x, y, z), 0.16); d = smin(d, tail(x, y, z), 0.3);
  for (const l of legs) d = smin(d, l(x, y, z), 0.13);
  for (const { a, b, c, tips } of ARMS) { let m = smin(limb(x, y, z, ...a, ...b, 0.12, 0.06), limb(x, y, z, ...b, ...c, 0.062, 0.045), 0.04); for (const t of tips) m = smin(m, limb(x, y, z, ...c, ...t, 0.038, 0.024), 0.02); d = smin(d, m, 0.07); }
  if (d > 0.12) return d;
  // Folds at the neck and behind the arms, ribs under the skin, bumps along the back.
  const r = smooth(1.0, 1.4, z) * smooth(1.95, 1.7, z), ribs = bump(z, 0.45, 0.4) * smooth(0.2, 0.42, abs(x)) * smooth(1.35, 1.6, y) * smooth(2.25, 2.0, y);
  d += 0.012 * r * sin((z * 1.0 + (y - 2.2) * 0.55) * 34 + noise(x * 4, y * 4, z * 4) * 1.8) + 0.009 * ribs * sin((z + (y - 1.8) * 0.3) * 30);
  d += 0.014 * noise(x * 5, y * 5, z * 5) * smooth(0.4, 1.0, y);
  return d;
}

export default function build() {
  const kit = new Kit(), chance = dice(8);
  const hide = grain(matte(0xffffff, 0.62), { kind: 'skin', size: 0.024, depth: 0.12, stain: 0xb8a88c }), face = grain(matte(0xffffff, 0.58), { kind: 'skin', size: 0.018, depth: 0.12, stain: 0xb8a88c }), claw = paint(0x1d1712, { rough: 0.35, coat: 0.7 }), ivory = paint(0xffffff, { rough: 0.35, coat: 0.6 }), wet = paint(0x8f3a3a, { rough: 0.35, coat: 0.8 });
  const back = rgb(0x3a3a20), flank = rgb(0x6f6236), belly = rgb(0xa8946a), stripe = rgb(0x1e1c12), rust = rgb(0x7a3d1c), gum = rgb(0x7a2c2e);
  const skinTone = (x, y, z, nx, ny) => {
    let n = noise(x * 3, y * 3, z * 3), m = noise(x * 9, y * 9, z * 9), mid = lerp(1.81, 2.42, smooth(0.8, 1.95, z)), up = clamp(0.5 + (y - mid) * 0.9 + ny * 0.35 + n * 0.16), leg = smooth(1.5, 0.95, y) * (z < 1.6 ? 1 : 0); up = lerp(up, 0.6 + n * 0.22, leg);
    let c = up > 0.5 ? mix(flank, back, smooth(0.5, 1.0, up)) : mix(belly, flank, smooth(0.08, 0.5, up));
    const s = sin(z * 11 + n * 1.6 + abs(x) * 2.5) * 0.5 + 0.5, where = smooth(0.42, 0.85, up) * (y > 1.0 ? 1 : 0.3);
    c = mix(c, stripe, smooth(0.62, 0.9, s) * where * 0.75);
    return mix(c, [c[0] * 0.75, c[1] * 0.75, c[2] * 0.75], clamp(m * 0.6));
  };
  kit.add('Body', hide, carve(body, { from: [-0.86, 0, -3.72], to: [0.86, 2.88, 2.1], cell: 0.041, sharp: -1, color: skinTone, drop: (x, y, z) => skull(x, y, z) < -0.05 }));

  // The head, finer.
  const headTone = (inside) => (x, y, z, nx, ny, nz) => { if (inside(x, y, z, nx, ny, nz)) return gum; let c = skinTone(x, y, z, nx, ny); const brow = bump(hypot(abs(x) - 0.22, y - 2.8, (z - 2.1) * 0.6), 0, 0.12); c = mix(c, rust, clamp(brow * 0.6 + smooth(2.62, 2.75, y) * 0.2)); return c; };
  kit.add('Head', face, carve(skull, { from: [-0.4, 2.16, 1.58], to: [0.4, 2.95, 3.06], cell: 0.022, mirror: true, sharp: -1, color: headTone((x, y, z, nx, ny) => ny < -0.35 && abs(x) < HW(clamp(z, 1.6, 3.02)) * 0.86 && z > 1.95 && y < 2.46), drop: (x, y, z) => z < 1.72 }));
  kit.add('Lower jaw', face, carve(jaw, { from: [-0.3, 1.5, 1.66], to: [0.3, 2.5, 2.95], cell: 0.022, mirror: true, sharp: -1, color: headTone((x, y, z, nx, ny, nz) => { const [v, w] = inJaw(y, z); return w > 1.95 && v > 2.2 && ny * jc + nz * js > 0.35 && abs(x) < JW(clamp(w, 1.76, 2.92)) * 0.88; }) }));
  // Muscle that joins the jaws at the corner of the mouth.
  for (const s of [-1, 1]) kit.add('Lower jaw', face, tint(tube([[s * 0.225, 2.46, 1.98], [s * 0.225, 2.34, 2.06], [s * 0.2, 2.2, 2.04]], 0.05, { sides: 10, flat: 0.6 }), () => mix(gum, flank, 0.35)));
  // The tongue.
  { const pts = [[1.98, 2.27], [2.25, 2.3], [2.5, 2.31], [2.7, 2.345]].map(([z, y]) => { const [a, b] = outJaw(y, z); return [0, a, b]; }); kit.add('Tongue', wet, tube(pts, t => 0.085 * pow(1 - t * 0.8, 0.5), { sides: 14, flat: 0.45, up: [0, 1, -0.4] })); }

  // Teeth like bananas: long in the middle, small in front and at the back.
  const fang = (base, tip, w) => { const a = V(...base), b = V(...tip), mid = a.clone().lerp(b, 0.55); mid.z += a.distanceTo(b) * 0.1; return tint(tube([a.toArray(), mid.toArray(), b.toArray()], t => w * pow(1 - t, 0.62) + 0.0015, { sides: 8, steps: 4 }), (x, y, z) => mix(rgb(0xb5a98a), rgb(0x7d6538), clamp(1 - V(x, y, z).distanceTo(a) / a.distanceTo(b) * 2.2) * 0.8)); };
  for (const s of [-1, 1]) {
    for (let i = 0; i < 13; i++) { const t = i / 12, z = lerp(2.955, 2.1, t), x = HW(z) * 0.84, y = HB(z) + 0.035, l = (0.075 + 0.105 * bump(t, 0.36, 0.3)) * (0.85 + chance() * 0.3); kit.add('Teeth', ivory, fang([s * x, y, z], [s * x * 0.96, y - 0.035 - l, z - l * 0.28], 0.026)); }
    for (let i = 0; i < 12; i++) { const t = i / 11, w = lerp(2.86, 2.12, t), x = JW(w) * 0.8, v = JT(w) - 0.03, l = (0.065 + 0.075 * bump(t, 0.3, 0.32)) * (0.85 + chance() * 0.3), [y, z] = outJaw(v, w), [y2, z2] = outJaw(v + 0.03 + l, w - l * 0.22); kit.add('Teeth', ivory, fang([s * x, y, z], [s * x * 1.0, y2, z2], 0.022)); }
    // Eyes: amber, with a slit, under heavy lids.
    kit.add('Eyes', paint(0xc07a12, { rough: 0.15 }), put(sphere(0.06, 20, 14), s * EYE[0], EYE[1], EYE[2])); const n = V(s * 0.93, 0.08, 0.36).normalize(), c = V(s * EYE[0], EYE[1], EYE[2]);
    kit.add('Eyes', claw, put(sphere(0.026, 12, 10), ...c.clone().addScaledVector(n, 0.044).toArray(), 0, s * 1.2, 0, [0.4, 1.3, 0.8]));
    for (const [h, r] of [[1, 0.02], [-1, 0.016]]) kit.add('Head', face, tint(tube([[-0.066, 0], [-0.03, 0.042], [0.03, 0.044], [0.07, 0.0]].map(([dz, dy]) => [c.x + s * (0.036 - abs(dz) * 0.25), c.y + dy * h, c.z + dz]), r, { sides: 8, steps: 4 }), () => mix(back, rust, 0.4)));
  }

  // Claws.
  const nail = (a, b, w, drop = 0.03) => { const A = V(...a), B = V(...b), M = A.clone().lerp(B, 0.5); M.y += drop; return tube([A.toArray(), M.toArray(), B.toArray()], t => w * pow(1 - t, 0.7) + 0.002, { sides: 9, steps: 4 }); };
  for (const { s, foot } of LEGS) {
    for (const [a, l] of TOES) { const p = q => [foot[0] + sin(a) * q, 0, foot[2] + cos(a) * q], A = p(l - 0.01), B = p(l + 0.17); A[1] = 0.078; B[1] = 0.016; kit.add('Foot claws', claw, nail(A, B, 0.042)); }
    kit.add('Foot claws', claw, nail([foot[0] - s * 0.13, 0.12, foot[2] - 0.17], [foot[0] - s * 0.16, 0.05, foot[2] - 0.26], 0.024, 0.01));
  }
  for (const { c, tips } of ARMS) for (const t of tips) { const d = V(...t).sub(V(...c)).normalize(); kit.add('Hand claws', claw, nail(t, [t[0] + d.x * 0.07, t[1] - 0.095, t[2] + 0.045], 0.024, 0.012)); }
  return kit.at('Body', 0.45, 1.75, 0.3).at('Head', 0.2, 2.6, 2.6).at('Lower jaw', 0.15, 2.0, 2.5).at('Teeth', 0.15, 2.28, 2.6).at('Eyes', 0.3, 2.66, 2.13).at('Foot claws', 0.4, 0.08, 0.7).at('Hand claws', 0.45, 1.33, 1.3).done({ turn: 52, reach: 0.12, detail: 130 });
}
