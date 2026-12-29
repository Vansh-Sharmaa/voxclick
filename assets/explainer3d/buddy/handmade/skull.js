// A human skull: braincase with its seams, eye sockets, cheekbones that stand free, a jaw of its own and 32 teeth. The face looks at +z.
import { Kit, THREE, V, PI, TAU, abs, max, min, sin, cos, pow, hypot, sqrt, carve, region, rounded, settle, seam, put, egg, ball, limb, brick, vine, smin, smax, curve, lerp, clamp, smooth, bump, noise, dice, rgb, mix, tint, paint, matte, ink, grain } from './sculpt.js';

// The row of teeth follows this arch: `a` goes from the front (0) to the back (1).
const arch = a => { const t = a * 1.42; return [0.335 * sin(t), 0.41 + 0.45 * cos(t), t]; };
const cheek = vine([[0.3, -0.27, 0.74, 0.1], [0.45, -0.24, 0.66, 0.115], [0.58, -0.2, 0.5, 0.085], [0.675, -0.17, 0.26, 0.05], [0.7, -0.15, 0.02, 0.045], [0.66, -0.13, -0.18, 0.07]]);
const orbitRim = vine([[0.17, 0.12, 0.86, 0.05], [0.3, 0.2, 0.85, 0.06], [0.46, 0.15, 0.74, 0.06], [0.52, 0.0, 0.64, 0.055], [0.46, -0.16, 0.67, 0.05], [0.3, -0.2, 0.77, 0.05], [0.17, -0.12, 0.84, 0.045]]);
const gumsUp = vine(Array.from({ length: 8 }, (_, i) => { const [x, z] = arch(i / 7); return [x, -0.55 + 0.02 * i / 7, z - 0.015, 0.072]; }), 3);
const gumsDown = vine(Array.from({ length: 8 }, (_, i) => { const [x, z] = arch(i / 7); return [x * 1.0, -0.985 + 0.05 * i / 7, z - 0.03, 0.078]; }), 3);

function cranium(x, y, z) {
  x = abs(x);
  let d = egg(x, y, z, 0, 0.5, -0.22, 0.745, 0.7, 0.98);
  d = smin(d, egg(x, y, z, 0.32, 0.6, -0.42, 0.44, 0.46, 0.55), 0.3);
  d = smin(d, egg(x, y, z, 0, 0.4, 0.36, 0.55, 0.46, 0.52), 0.26);
  // The block behind the face that the eye sockets are cut into.
  d = smin(d, egg(x, y, z, 0, -0.06, 0.42, 0.42, 0.36, 0.42), 0.16);
  d = smin(d, egg(x, y, z, 0, 0.08, -0.72, 0.5, 0.36, 0.42), 0.25);
  // The hollow of the temple, behind the eye.
  d = smax(d, -egg(x, y, z, 0.74, 0.02, 0.32, 0.2, 0.36, 0.33), 0.16);
  d = smax(d, -0.2 - y + 0.18 * smooth(0.1, -0.7, z) - 0.02 * noise(x * 5, 1, z * 5) - 0.3 * smooth(0.0, 0.3, z), 0.18);
  // Face: upper jaw, nose, brow, the ring around the eye, cheekbone.
  d = smin(d, egg(x, y, z, 0, -0.3, 0.55, 0.33, 0.34, 0.29), 0.14);
  d = smin(d, limb(x, y, z, 0.1, 0.17, 0.86, 0.36, 0.23, 0.82, 0.075, 0.06), 0.1);
  d = smin(d, orbitRim(x, y, z), 0.09);
  d = smin(d, limb(x, y, z, 0.5, 0.02, 0.62, 0.44, 0.06, 0.3, 0.06, 0.1), 0.08);
  d = smin(d, limb(x, y, z, 0.03, 0.14, 0.85, 0.035, -0.05, 0.95, 0.06, 0.05), 0.07);
  d = smin(d, limb(x, y, z, 0.15, -0.1, 0.84, 0.17, -0.42, 0.79, 0.05, 0.08), 0.08);
  d = smin(d, gumsUp(x, y, z), 0.08);
  // Eye sockets run back and inwards.
  const s = clamp((0.95 - z) / 0.68), ex = x - lerp(0.335, 0.2, s), ey = y - lerp(0.0, 0.02, s);
  d = smax(d, -max((pow(pow(abs(ex) / lerp(0.185, 0.012, s ** 2.6), 2.4) + pow(abs(ey) / lerp(0.165, 0.012, s ** 2.6), 2.4), 1 / 2.4) - 1) * lerp(0.12, 0.012, s ** 2.6), 0.27 - z), 0.045);
  // The opening of the nose, like an upside-down heart, with its thin wall.
  const nose = smin(limb(x, y, z, 0.012, -0.125, 1.1, 0.02, -0.14, 0.5, 0.036, 0.036), limb(x, y, z, 0.066, -0.27, 1.1, 0.06, -0.26, 0.5, 0.07, 0.06), 0.1);
  d = smax(d, -max(nose, 0.46 - z), 0.022);
  d = min(d, brick(x, y, z, 0, -0.22, 0.64, 0.017, 0.16, 0.17, 0.012));
  d = smin(d, cheek(x, y, z), 0.05);
  // Behind the ear: the hole and the knob under it.
  d = smin(d, limb(x, y, z, 0.57, -0.1, -0.3, 0.52, -0.42, -0.22, 0.15, 0.07), 0.12);
  d = smax(d, -limb(x, y, z, 0.8, -0.15, -0.13, 0.45, -0.13, -0.15, 0.048), 0.03);
  // The roots of the teeth show as ripples.
  if (y < -0.36 && z > 0.4) { const t = Math.atan2(x / 0.335, (z - 0.41) / 0.45); d -= 0.007 * sin(t * 23 - 0.6) * smooth(-0.36, -0.52, y); }
  // Underneath: the palate and the hole for the spinal cord.
  d = smax(d, -egg(x, y, z, 0, -0.62, 0.5, 0.21, 0.13, 0.32), 0.05);
  d = smax(d, -egg(x, y, z, 0, -0.2, -0.36, 0.15, 0.3, 0.2), 0.04);
  return d - 0.004 * noise(x * 9, y * 9, z * 9);
}
function mandible(x, y, z) {
  x = abs(x);
  let d = smin(gumsDown(x, y, z), vine2(x, y, z), 0.1);
  d = smin(d, egg(x, y, z, 0, -1.15, 0.84, 0.14, 0.09, 0.07), 0.09);
  d = smin(d, ball(x, y, z, 0.11, -1.19, 0.8, 0.06), 0.06);
  // The branch that goes up: a flat plate with two horns, one of them the hinge.
  const lx = x - lerp(0.49, 0.59, smooth(-1.0, -0.25, y)), plate = smax(ramus(z, y), abs(lx) - 0.036 - 0.02 * smooth(-0.7, -1.0, y), 0.05);
  d = smin(d, plate, 0.08);
  d = smin(d, egg(x, y, z, 0.59, -0.235, -0.08, 0.1, 0.045, 0.05), 0.04);
  if (y > -1.06 && z > 0.4) { const t = Math.atan2(x / 0.335, (z - 0.38) / 0.45); d -= 0.007 * sin(t * 24 - 0.6) * smooth(-1.06, -0.96, y); }
  d = smax(d, -ball(x, y, z, 0.255, -1.09, 0.79, 0.022), 0.015);
  return d - 0.003 * noise(x * 9, y * 9, z * 9);
}
const ramus = region(rounded([[0.36, -0.98], [0.25, -0.62], [0.28, -0.3], [0.22, -0.17], [0.15, -0.26], [0.06, -0.38], [-0.03, -0.27], [-0.13, -0.24], [-0.13, -0.36], [-0.06, -0.62], [-0.03, -0.9], [0.05, -1.03], [0.2, -1.08], [0.4, -1.14]], 0.05, 4));
const vine2 = vine([[0, -1.13, 0.8, 0.095], [0.14, -1.13, 0.77, 0.09], [0.27, -1.1, 0.64, 0.08], [0.38, -1.05, 0.44, 0.075], [0.46, -0.98, 0.24, 0.07], [0.5, -0.9, 0.08, 0.06]]);

// One tooth: wide `w`, tall `h`, deep `d`; the chewing side points up (+y). Molars have four bumps, eyeteeth a point.
function tooth(w, h, d, kind) {
  const g = new THREE.SphereGeometry(1, 16, 12), p = g.attributes.position, q = (v, e) => Math.sign(v) * pow(abs(v), e);
  for (let i = 0; i < p.count; i++) {
    let x = q(p.getX(i), 0.62), y = q(p.getY(i), 0.5), z = q(p.getZ(i), 0.68);
    const up = clamp((y + 1) / 2);
    if (kind === 'molar') { y += up * 0.13 * (abs(sin(x * PI * 0.95)) * abs(sin(z * PI * 0.95)) - 0.6); x *= lerp(0.8, 1, up); z *= lerp(0.86, 1, up) * (1 - 0.1 * up * up); }
    else if (kind === 'eye') { y -= up * up * abs(x) * 0.3; x *= lerp(0.74, 0.95, sin(up * PI * 0.8)); z *= lerp(1, 0.5, up * up); }
    else { x *= lerp(0.74, 1, smooth(0, 0.8, up)); z = z * lerp(1, 0.25, pow(up, 1.3)) + 0.1 * up; }
    p.setXYZ(i, x * w / 2, y * h / 2, z * d / 2);
  }
  g.computeVertexNormals();
  return g;
}

export default function build() {
  const kit = new Kit(), chance = dice(4);
  const bone = grain(matte(0xffffff, 0.62), { kind: 'noise', size: 0.035, depth: 0.05, stain: 0xe6d3b4 }), enamel = paint(0xffffff, { rough: 0.35, coat: 0.6 }), line = ink(0x4a3520);
  const pale = rgb(0xb3a890), warm = rgb(0x9c875f), brown = rgb(0x5e4328);
  const tone = (f, depth = 0.09) => (x, y, z, nx, ny, nz) => { const n = noise(x * 2.4 + 3, y * 2.4, z * 2.4), m = noise(x * 11, y * 11, z * 11), pit = clamp((depth - f(x + nx * depth, y + ny * depth, z + nz * depth)) / depth); const eye = hypot((abs(x) - 0.29) / 0.17, y / 0.16), hole = max(smooth(1.05, 0.7, eye) * smooth(0.72, 0.4, z), smooth(0.13, 0.08, hypot(x, y + 0.23)) * smooth(0.78, 0.6, z)) * (z > 0.1 ? 1 : 0);
    return mix(mix(mix(pale, warm, clamp(0.3 + n * 0.45 + m * 0.18)), brown, clamp(pit * 0.9)), rgb(0x2a1c10), hole * 0.85); };
  kit.add('Cranium', bone, carve(cranium, { from: [-0.86, -0.72, -1.26], to: [0.86, 1.28, 1.08], cell: 0.0255, mirror: true, sharp: 0.3, color: tone(cranium) }));
  kit.add('Lower jaw', bone, carve(mandible, { from: [-0.74, -1.32, -0.2], to: [0.74, -0.08, 0.98], cell: 0.0235, mirror: true, sharp: 0.3, color: tone(mandible) }));

  // 32 teeth, from the middle outwards.
  const kinds = [['cut', 0.088, 0.17, 0.085], ['cut', 0.07, 0.15, 0.08], ['eye', 0.078, 0.175, 0.095], ['molar', 0.074, 0.13, 0.1], ['molar', 0.074, 0.125, 0.105], ['molar', 0.108, 0.12, 0.12], ['molar', 0.105, 0.115, 0.12], ['molar', 0.092, 0.105, 0.11]];
  const lay = (upper) => {
    let run = 0.001; const scale = upper ? 1 : 0.94, step = (a, l) => { for (let k = 0; k < 40; k++) { const p = arch(a), q = arch(a + 0.004); a += 0.004 * l / 40 / hypot(q[0] - p[0], q[1] - p[1]); } return a; };
    for (const [kind, w0, h, d] of kinds) {
      const w = w0 * scale * (upper || kind !== 'cut' ? 1 : 0.84), a = step(run, w / 2), [x, z, t] = arch(a); run = step(a, w / 2);
      for (const s of [-1, 1]) {
        const g = tooth(w * 0.985, h, d, kind), y = upper ? -0.675 + (0.175 - h) * 0.3 + a * 0.02 : -0.845 - (0.175 - h) * 0.3 + a * 0.02, turn = Math.atan2(x / (0.335 ** 2), (z - 0.41) / (0.45 ** 2));
        put(g, 0, 0, 0, upper ? PI - 0.06 : -0.03, upper ? PI : 0, 0); put(g, s * x * (upper ? 1 : 0.965), y + (chance() - 0.5) * 0.006, z - (upper ? 0 : 0.026), 0, s * turn + (chance() - 0.5) * 0.05, 0);
        kit.add(upper ? 'Upper teeth' : 'Lower teeth', enamel, tint(g, (px, py) => mix(rgb(0xb9ad93), rgb(0x9b7f52), clamp(upper ? smooth(-0.64, -0.57, py) : smooth(-0.9, -0.96, py)) * 0.8)));
      }
    }
  };
  lay(true); lay(false);

  // The seams where the plates of the braincase have grown together.
  const wiggle = (points, amount, many) => { const c = new THREE.CatmullRomCurve3(points.map(p => V(...p))), out = [], n = many; for (let i = 0; i <= n; i++) { const p = c.getPoint(i / n), t = c.getTangent(i / n), up = p.clone().sub(V(0, 0.4, -0.2)).normalize(), side = t.cross(up).normalize(), w = (i % 2 ? 1 : -1) * amount * (0.4 + chance() * 0.9) * sin(PI * clamp(i / n * 0.96 + 0.02)) ** 0.3; out.push(p.addScaledVector(side, w).toArray()); } return out; };
  const suture = (points, amount = 0.016, many = 60, wide = 0.0095) => kit.add('Skull seams', line, seam(cranium, wiggle(points, amount, many), wide, { steps: 2, lift: 0.002 }));
  suture([[-0.66, 0.3, 0.22], [-0.55, 0.8, 0.2], [-0.3, 1.1, 0.12], [0, 1.2, 0.08], [0.3, 1.1, 0.12], [0.55, 0.8, 0.2], [0.66, 0.3, 0.22]], 0.015, 90);
  suture([[0, 1.2, 0.08], [0, 1.22, -0.3], [0, 1.08, -0.75], [0, 0.78, -1.08]], 0.02, 70);
  for (const s of [-1, 1]) { suture([[0, 0.78, -1.08], [s * 0.25, 0.58, -1.08], [s * 0.48, 0.3, -0.92], [s * 0.62, 0.05, -0.62]], 0.024, 56); suture([[s * 0.66, 0.24, 0.16], [s * 0.74, 0.42, -0.02], [s * 0.76, 0.44, -0.28], [s * 0.72, 0.26, -0.5], [s * 0.64, 0.06, -0.6]], 0.006, 36); }
  return kit.at('Cranium', 0.3, 0.75, 0.6).at('Lower jaw', 0.35, -1.08, 0.6).at('Upper teeth', 0.1, -0.68, 0.87).at('Lower teeth', 0.1, -0.87, 0.85).at('Skull seams', 0.3, 1.1, 0.12).done({ turn: 6, reach: 0.17, detail: 95, strength: 0.95 });
}
