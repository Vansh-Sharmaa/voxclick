// A black and gold sewing machine from grandmother's time, on its wooden base, sewing a seam.
import { Kit, THREE, V, PI, abs, max, min, sin, cos, hypot, carve, panel, seam, smin, smax, brick, curve, region, rounded, through, slab, box, lathe, rod, bar, tube, put, loft, bolt, sphere, ring, circle, lerp, paint, metal, matte, ink, airy, grain, picture, project, bend, tint, rgb, mix } from './sculpt.js';

const wx = curve([[0.5, 0.63], [0.57, 0.615], [0.72, 0.47], [1.0, 0.37], [1.5, 0.33], [2.0, 0.4]]), wz = curve([[0.5, 0.58], [0.57, 0.565], [0.72, 0.42], [1.0, 0.33], [1.5, 0.3], [2.0, 0.34]]);
const ay = curve([[-1.5, 2.12], [0, 2.1], [1.2, 2.04]]), ah = curve([[-1.5, 0.25], [-0.6, 0.225], [0.3, 0.27], [1.2, 0.4]]), az = curve([[-1.5, 0.24], [-0.6, 0.21], [0.3, 0.24], [1.2, 0.34]]);
function body(x, y, z) {
  // The pillar, the arm and the head, run together like cast iron.
  const p = smax(max((hypot((x - 1.12) / wx(y), z / wz(y)) - 1) * 0.31, 0.47 - y), y - 1.92, 0.4);
  const u = (abs((y - ay(x)) / ah(x)) ** 2.6 + abs(z / az(x)) ** 2.6) ** (1 / 2.6), a = max(smax((u - 1) * 0.22, x - 1.42, 0.3), -1.35 - x);
  const end = hypot(max(x - 1.05, 0) / 0.45, (y - 2.04) / 0.4, z / 0.35), knee = (end - 1) * 0.35;
  const head = brick(x, y, z, -1.32, 1.9, 0, 0.235, 0.5, 0.25, 0.13);
  return smin(smin(smin(p, a, 0.32), knee, 0.2), head, 0.12);
}

export default function build() {
  const kit = new Kit(), black = paint(0x0b0b0d, { rough: 0.3 }), chrome = metal(0xe0e4e7, 0.12), steel = metal(0xa6abb0, 0.3), gold = airy(metal(0xe0a93c, 0.32, { polygonOffset: true, polygonOffsetFactor: -2, polygonOffsetUnits: -2, side: THREE.DoubleSide })), red = matte(0xb3161e, 0.55);
  const wood = grain(paint(0x6d3514, { rough: 0.45, coat: 0.6 }), { size: 0.09, depth: 0.03, stretch: [14, 0.7, 0.8], stain: 0x7a4a2a });

  // Wooden base and iron bed.
  const plate = (w, d, r) => rounded([[-w, -d], [w, -d], [w, d], [-w, d]], r, 6), flat = (g, y, x = 0, z = 0) => put(g, x, y, z, -PI / 2);
  kit.add('Wooden base', wood, flat(slab(plate(2.2, 1.0, 0.06), 0.34, { edge: 0.02 }), 0.2), flat(slab(plate(2.28, 1.08, 0.08), 0.09, { edge: 0.03 }), 0.045), flat(slab(plate(2.24, 1.04, 0.07), 0.05, { edge: 0.02 }), 0.385));
  kit.add('Bed', black, flat(slab(plate(2.06, 0.86, 0.22), 0.15, { edge: 0.045 }), 0.48));
  for (const k of [0.07, 0.1]) kit.add('Gold decoration', gold, flat(slab(plate(2.06 - k, 0.86 - k, 0.18), 0.003, { edge: 0, holes: [plate(2.06 - k - (k < 0.1 ? 0.016 : 0.006), 0.86 - k - (k < 0.1 ? 0.016 : 0.006), 0.175)] }), 0.5575));

  const skin = carve(body, { from: [-1.65, 0.44, -0.8], to: [1.95, 2.5, 0.8], cell: 0.037 });
  kit.add('Arm and pillar', black, skin);

  // Gold lines along the arm and the pillar, with scrolls, front and back.
  const line = (points, w = 0.012, o = {}) => { for (const s of [1, -1]) kit.add('Gold decoration', gold, seam(body, points.map(([x, y]) => [x, y, s * 0.3]), w, { lift: 0.003, steps: 5, tension: 0.5, ...o })); };
  line([[-1.0, 2.24], [-0.4, 2.23], [0.3, 2.25], [0.95, 2.3], [1.3, 2.2], [1.38, 1.95], [1.36, 1.5], [1.38, 1.1], [1.5, 0.8]]);
  line([[-1.0, 1.97], [-0.4, 1.965], [0.3, 1.92], [0.72, 1.8], [0.86, 1.5], [0.86, 1.15], [0.76, 0.82]]);
  line([[-1.0, 2.24], [-1.05, 2.1], [-1.0, 1.97]]);
  const scroll = (cx, cy, r, dir, from, turns = 1.4) => line(Array.from({ length: 16 }, (_, i) => { const t = i / 15, a = from + dir * t * turns * 2 * PI, q = r * (1 - t * 0.85); return [cx + cos(a) * q, cy + sin(a) * q]; }), 0.016, { steps: 3 });
  for (const s of [-1, 1]) { scroll(1.12 + s * 0.1, 1.5, 0.1, -s, s > 0 ? PI * 1.5 : PI * 1.5); scroll(1.12 + s * 0.08, 1.24, 0.08, s, PI / 2); scroll(1.12 + s * 0.11, 0.98, 0.08, -s, PI * 1.5); }
  line([[1.12, 1.72], [1.12, 1.4], [1.12, 1.1], [1.12, 0.86]], 0.014);
  scroll(-0.86, 2.1, 0.07, 1, 0); scroll(0.52, 2.08, 0.08, -1, PI);
  const word = picture(1024, 256, (c, w, h) => { c.fillStyle = '#e8b84a'; c.font = 'italic 700 190px Georgia, serif'; c.textAlign = 'center'; c.textBaseline = 'middle'; c.fillText('Buddy', w / 2, h / 2 + 6); });
  const name = airy(matte(0xffffff, 0.35, { map: word, transparent: true, metalness: 0.3, polygonOffset: true, polygonOffsetFactor: -3, polygonOffsetUnits: -3 }));
  kit.add('Name', name, project(panel(skin, (x, y, z) => z > 0 ? max(abs(x + 0.17) - 0.55, abs(y - 2.1) - 0.1375) : 1, { lift: 0.004, edge: 0, thick: 0 }), [-0.72, 1.9625], [0.38, 2.2375]));

  // The wheel, turned by hand, with its bright rim.
  const onX = (part, m, profile, x, y = 2.04, o = {}) => kit.add(part, m, put(lathe(profile, { sides: 64, ...o }), x, y, o.z ?? 0, 0, 0, -PI / 2));
  onX('Hand wheel', black, [[0, 0], [0.3, 0], [0.36, 0.04], [0.33, 0.09], [0.36, 0.13], [0.4, 0.16], [0.4, 0.3], [0.34, 0.31], [0.3, 0.25], [0.16, 0.24], [0.14, 0.3], [0, 0.3]], 1.5, 2.04, { soft: 0.015 });
  onX('Hand wheel', chrome, [[0.38, 0.15], [0.425, 0.17], [0.43, 0.23], [0.425, 0.29], [0.38, 0.31]], 1.5, 2.04, { soft: 0.02 }); onX('Hand wheel', chrome, [[0, 0.28], [0.12, 0.28], [0.12, 0.35], [0.1, 0.37], [0, 0.37]], 1.5);
  kit.add('Bobbin winder', steel, bar([1.42, 2.5, 0.12], [1.72, 2.5, 0.12], 0.03), put(lathe([[0, 0], [0.075, 0], [0.075, 0.05], [0, 0.05]]), 1.6, 2.5, 0.12, 0, 0, -PI / 2), put(box(0.08, 0.2, 0.06, 0.02), 1.42, 2.44, 0.12)); onX('Bobbin winder', matte(0x111111), [[0.05, 0], [0.09, 0.005], [0.09, 0.045], [0.05, 0.05]], 1.66, 2.5, { z: 0.12 });

  // The head: engraved cover, needle, presser foot, thread tension.
  onX('Face plate', chrome, [[0, 0], [0.17, 0], [0.17, 0.02], [0.15, 0.03], [0, 0.03]], -1.585, 2.1); kit.add('Face plate', chrome, put(slab(plate(0.17, 0.4, 0.1), 0.03, { edge: 0.01 }), -1.56, 1.9, 0, 0, PI / 2));
  for (let i = 1; i < 5; i++) kit.add('Face plate', steel, put(ring(0.032 * i, 0.004, 40, 6), -1.578, 1.94, 0, 0, PI / 2));
  for (const y of [1.56, 2.24]) kit.add('Face plate', steel, put(sphere(0.02, 10, 8), -1.575, y, 0));
  kit.add('Needle bar', chrome, bar([-1.36, 0.98, 0], [-1.36, 1.5, 0], 0.035, 16), bar([-1.36, 2.38, 0], [-1.36, 2.52, 0], 0.035, 16), put(lathe([[0, 0], [0.055, 0], [0.055, 0.1], [0, 0.1]], { soft: 0.01 }), -1.36, 0.98, 0), put(bolt(0.025, 0.05), -1.36, 1.03, 0.05, PI / 2));
  kit.add('Needle', steel, bar([-1.36, 0.6, 0], [-1.36, 1.0, 0], 0.006, 8, 0.013));
  kit.add('Presser foot', chrome, bar([-1.26, 0.72, -0.02], [-1.26, 1.5, -0.02], 0.028, 14), put(box(0.09, 0.14, 0.08, 0.02), -1.27, 0.76, -0.01), bar([-1.26, 2.38, -0.02], [-1.26, 2.46, -0.02], 0.026, 14));
  for (const s of [-1, 1]) kit.add('Presser foot', chrome, put(slab([[-0.045, 0], [0.05, 0], [0.22, 0.05], [0.22, 0.064], [0.04, 0.02], [-0.045, 0.02]], 0.045, { edge: 0.005 }), -1.36 + s * 0.038, 0.615, 0.02, 0, -PI / 2)); kit.add('Presser foot', chrome, put(box(0.13, 0.03, 0.06, 0.01), -1.345, 0.655, -0.03), bar([-1.3, 0.665, -0.02], [-1.26, 0.72, -0.02], 0.025, 10));
  kit.add('Tension dial', chrome, put(lathe([[0, 0], [0.1, 0], [0.11, 0.015], [0.07, 0.03], [0.11, 0.045], [0.1, 0.06], [0.045, 0.06], [0.045, 0.13], [0.065, 0.13], [0.065, 0.2], [0.04, 0.21], [0, 0.21]], { sides: 36, soft: 0.006 }), -1.32, 1.68, 0.245, PI / 2));
  kit.add('Take-up lever', chrome, tube([[-1.3, 2.05, 0.24], [-1.32, 2.08, 0.32], [-1.38, 2.16, 0.35], [-1.42, 2.24, 0.35]], 0.018, { sides: 8 }), put(ring(0.03, 0.012, 16, 6), -1.43, 2.26, 0.35)); kit.add('Take-up lever', matte(0x050505), put(box(0.045, 0.36, 0.01, 0.004), -1.3, 2.05, 0.249));

  // Stitch length lever and its plate; needle plate and slide on the bed.
  kit.add('Stitch length lever', chrome, put(slab(rounded([[-0.08, -0.17], [0.08, -0.17], [0.08, 0.17], [-0.08, 0.17]], 0.06, 4), 0.02, { edge: 0.006 }), 1.12, 1.55 - 0.05, 0.3 + 0.0), bar([1.12, 1.5, 0.3], [1.12, 1.55, 0.44], 0.014, 10), put(sphere(0.035, 16, 12), 1.12, 1.56, 0.46));
  kit.add('Needle plate', chrome, flat(slab(plate(0.26, 0.3, 0.05), 0.012, { edge: 0.004 }), 0.56, -1.36), flat(slab(plate(0.2, 0.3, 0.02), 0.012, { edge: 0.004 }), 0.56, -1.83)); for (const s of [-1, 1]) for (let i = 0; i < 6; i++) kit.add('Needle plate', steel, put(box(0.012, 0.012, 0.018, 0.003, 1), -1.36 + s * 0.05, 0.572, -0.05 + i * 0.024));

  // Thread: from the spool, through the guides and the tension dial, down to the needle.
  kit.add('Thread', red, put(lathe([[0.05, 0], [0.105, 0.01], [0.11, 0.05], [0.11, 0.25], [0.105, 0.29], [0.05, 0.3]], { soft: 0.02, sides: 32 }), 0.55, 2.42, 0), Array.from({ length: 9 }, (_, i) => put(ring(0.109, 0.006, 32, 5), 0.55, 2.47 + i * 0.026, 0, PI / 2 + 0.05)));
  const spool = grain(paint(0xb07a40, { coat: 0.2 }), { size: 0.02, stain: 0xa07a50, depth: 0.05, stretch: [1, 5, 1] }); for (const y of [2.39, 2.71]) kit.add('Spool', spool, put(lathe([[0, 0], [0.13, 0], [0.13, 0.03], [0.1, 0.045], [0, 0.045]], { soft: 0.008, sides: 32 }), 0.55, y, 0)); kit.add('Spool', chrome, bar([0.55, 2.3, 0], [0.55, 2.86, 0], 0.014, 10));
  kit.add('Thread', red, tube([[0.45, 2.6, 0.03], [0, 2.46, 0.05], [-0.62, 2.42, 0.08], [-1.02, 2.38, 0.16], [-1.22, 2.0, 0.3], [-1.24, 1.72, 0.31], [-1.32, 1.6, 0.29], [-1.41, 1.7, 0.3], [-1.43, 2.0, 0.35], [-1.43, 2.25, 0.35], [-1.44, 1.9, 0.33], [-1.4, 1.35, 0.14], [-1.365, 1.0, 0.045], [-1.36, 0.68, 0.02], [-1.36, 0.63, 0]], 0.0075, { sides: 6, steps: 5 })); kit.add('Thread guides', chrome, put(ring(0.022, 0.007, 14, 6), -0.62, 2.41, 0.08, 0, PI / 2), bar([-0.62, 2.28, 0.05], [-0.62, 2.39, 0.08], 0.01, 8), put(ring(0.022, 0.007, 14, 6), -1.39, 1.35, 0.14, PI / 2));

  // The cloth, with a seam in red.
  const wave = (x, z) => 0.572 + 0.05 * max(0, abs(x + 1.36) - 0.25) * (1 + sin(z * 5 + x * 6)) + (z > 0.78 ? -(z - 0.78) * 1.6 * min(1, (z - 0.78) * 6) : 0) + (z < -0.3 ? 0.03 * sin(z * 9 + x * 4) ** 2 * min(1, -z - 0.3) : 0), cloth = grain(matte(0x2f558f, 0.9), { kind: 'weave', size: 0.012, depth: 0.5, stain: 0x9aa8c8 });
  const sheet = new THREE.PlaneGeometry(1.15, 1.75, 44, 60).rotateX(-PI / 2), under = bend(sheet.clone(), (x, y, z) => [x - 1.33, wave(x - 1.33, z + 0.12), z + 0.12]); cloth.side = THREE.DoubleSide; kit.add('Cloth', cloth, under);
  for (let i = 0; i < 17; i++) { const z = -0.03 - i * 0.043; kit.add('Seam', red, bar([-1.36, wave(-1.36, z) + 0.006, z], [-1.36, wave(-1.36, z - 0.028) + 0.006, z - 0.028], 0.006, 6)); }
  return kit.at('Arm and pillar', 0, 2.3, 0.2).at('Thread', 0.55, 2.55, 0.12).done({ turn: 6, reach: 0.12, detail: 110 });
}
