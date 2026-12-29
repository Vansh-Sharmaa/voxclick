// The human heart: its chambers, the great vessels and the coronary arteries on its surface. Seen from the front, the heart's own left is on the viewer's right.
import { Kit, V, PI, TAU, abs, max, min, sin, cos, pow, hypot, sqrt, carve, only, settle, facing, seam, tube, loft, lathe, reach, egg, ball, limb, vine, smin, smax, curve, lerp, clamp, smooth, bump, noise, dice, rgb, mix, tint, paint, matte, grain } from './sculpt.js';

// The two pumping chambers, one body with a groove between them; the tip points down, left and forward.
const cone = (x, y, z) => {
  // Along the axis from the base to the tip.
  const t = clamp(((x + 0.12) * 0.42 + (y - 0.42) * -0.86 + (z + 0.12) * 0.29) / 1.72), cx = -0.12 + 0.72 * t + 0.06 * sin(t * PI), cy = 0.42 - 1.48 * t, cz = -0.12 + 0.5 * t;
  const r = 0.84 * pow(max(0, 1 - pow(t, 2.5)), 0.62) * (0.87 + 0.13 * sin(min(1, t * 1.9) * PI)) + 0.02;
  return hypot(x - cx, (y - cy) * 1.0, (z - cz) * 1.13) - r;
};
const rightV = (x, y, z) => egg(x, y, z, -0.33, -0.12, 0.3, 0.6, 0.66, 0.44);
const sinus = (x, y, z) => limb(x, y, z, -0.18, 0.2, 0.42, 0.04, 0.72, 0.42, 0.36, 0.25);
const ventricles = (x, y, z) => smin(smin(cone(x, y, z), rightV(x, y, z), 0.24), sinus(x, y, z), 0.2);
const rightA = (x, y, z) => smin(egg(x, y, z, -0.78, 0.5, -0.08, 0.38, 0.52, 0.42), egg(x, y, z, -0.5, 0.74, 0.3, 0.3, 0.17, 0.18), 0.16);
const leftA = (x, y, z) => smin(egg(x, y, z, 0.2, 0.62, -0.58, 0.62, 0.42, 0.36), egg(x, y, z, 0.62, 0.62, 0.08, 0.17, 0.26, 0.22), 0.2);
const AORTA = [[-0.12, 0.42, 0.12, 0.27], [-0.2, 0.8, 0.14, 0.28], [-0.24, 1.18, 0.1, 0.26], [-0.12, 1.55, -0.02, 0.255], [0.14, 1.72, -0.2, 0.25], [0.4, 1.56, -0.42, 0.24], [0.46, 1.2, -0.58, 0.225], [0.44, 0.7, -0.78, 0.21], [0.42, 0.3, -0.92, 0.205]];
const LUNG = [[-0.02, 0.6, 0.42, 0.24], [0.1, 0.95, 0.36, 0.245], [0.2, 1.2, 0.16, 0.24], [0.2, 1.27, -0.05, 0.22]];

export default function build() {
  const kit = new Kit(), chance = dice(9);
  const wet = (o = {}) => grain(paint(0xffffff, { rough: 0.46, coat: 0.55, clearcoatRoughness: 0.22 }), { size: 0.055, depth: 0.1, stretch: [1, 1, 1], ...o });
  const muscle = wet({ size: 0.04, depth: 0.12, stretch: [0.7, 2.4, 0.7] }), wall = wet({ size: 0.03, depth: 0.06 });
  const meat = rgb(0x7c1d17), deep = rgb(0x4d0f10), pink = rgb(0x9a3f33), fat = rgb(0xb88a45), red = rgb(0xa02019), blue = rgb(0x37507f), vein = rgb(0x3d4a78);

  // The grooves: between the ventricles in front and behind, and all around under the atria. Fat lies in them.
  const FRONT = [[0.16, 0.72, 0.62], [0.24, 0.45, 0.68], [0.27, 0.15, 0.74], [0.29, -0.2, 0.76], [0.36, -0.55, 0.72], [0.46, -0.86, 0.62], [0.54, -1.06, 0.42]];
  const pull = (list, sdf, lift) => list.map(p => settle(sdf, p, lift, 10).toArray());
  const line = pull(FRONT, ventricles, 0), groove = vine(line.map(p => [...p, 0.02]), 4), crown = (x, y, z) => abs(y - 0.4 - (x < 0 ? 0.0 : 0.02) + (x + 0.1) * 0.12) ;
  const body = (x, y, z) => { const v = ventricles(x, y, z); return v > 0.3 ? v : v + 0.045 * smooth(0.14, 0, groove(x, y, z)); };
  const fatty = (x, y, z) => { const n = 0.5 + 0.5 * noise(x * 7, y * 7, z * 7), f = smooth(0.17 + n * 0.09, 0.02, groove(x, y, z)), c = smooth(0.1 + n * 0.22 + 0.05 * noise(x * 17, y * 9, z * 17), 0.02, crown(x, y, z)) * smooth(-0.6, 0.2, z + 0.3); return clamp(max(f, c * 0.9) * (0.55 + 0.6 * n)); };
  const flesh = (x, y, z) => { const n = noise(x * 3.1, y * 2.2, z * 3.1), m = noise(x * 13, y * 5, z * 13), c = mix(mix(meat, deep, clamp(0.45 + n * 0.5)), pink, clamp(0.12 + m * 0.3)); return mix(c, fat, fatty(x, y, z)); };
  // One skin for both ventricles, parted along the groove.
  const skin = carve(body, { from: [-1.1, -1.35, -1.1], to: [1.2, 1.05, 1.0], cell: 0.034, sharp: -1, color: flesh, drop: (x, y, z) => rightA(x, y, z) < -0.05 || leftA(x, y, z) < -0.05 });
  const front = curve([[-1.4, 0.62], [-1.06, 0.54], [-0.86, 0.46], [-0.55, 0.36], [-0.2, 0.29], [0.15, 0.27], [0.45, 0.24], [0.72, 0.16], [1.1, 0.2]]), behind = curve([[-1.4, 0.6], [-1.0, 0.5], [-0.5, 0.05], [0, -0.2], [1, -0.3]]);
  const isRight = (x, y, z) => x < lerp(behind(y), front(y), smooth(-0.35, 0.5, z));
  kit.add('Right ventricle', muscle, only(skin, isRight)); kit.add('Left ventricle', muscle, only(skin, (x, y, z) => !isRight(x, y, z)));

  // The atria, with their crinkled ears.
  const ear = (f, a) => (x, y, z) => { const d = f(x, y, z); return d > 0.2 ? d : d + 0.022 * sin(x * a[0] + y * a[1] + z * a[2]) * smooth(-0.25, 0.25, z) + 0.012 * noise(x * 9, y * 9, z * 9); };
  const tone = (x, y, z) => { const n = noise(x * 4, y * 4, z * 4), m = noise(x * 15, y * 15, z * 15); return mix(mix(rgb(0x7f2a26), rgb(0x55161a), clamp(0.5 + n * 0.6)), fat, clamp(smooth(0.42, 0.24, y + (x + 0.1) * 0.12 + m * 0.09 + n * 0.08) * 0.35)); };
  const RA = ear(rightA, [26, 10, 14]), LA = ear(leftA, [14, 30, 20]);
  kit.add('Right atrium', wall, carve(RA, { from: [-1.25, -0.12, -0.6], to: [-0.1, 1.12, 0.56], cell: 0.034, sharp: -1, color: tone, drop: (x, y, z) => body(x, y, z) < -0.05 }));
  kit.add('Left atrium', wall, carve(LA, { from: [-0.5, 0.1, -1.02], to: [0.92, 1.12, 0.4], cell: 0.036, sharp: -1, color: tone, drop: (x, y, z) => body(x, y, z) < -0.05 }));

  // The great vessels: hollow at their cut ends.
  const vessel = (part, points, color, { open = [0, 1], sides = 26, steps = 7, lip = 0.045 } = {}) => {
    const r = curve(points.map((p, i) => [i / (points.length - 1), p[3]])), path = points.map(p => p.slice(0, 3)), shadeOf = (x, y, z) => { const n = noise(x * 5, y * 5, z * 5), m = noise(x * 22, y * 9, z * 22); return mix(mix(color, rgb(0xb98a78), clamp(0.12 + m * 0.16)), deep, clamp(0.1 + n * 0.25)); };
    kit.add(part, wall, tint(tube(path, r, { sides, steps, caps: false }), shadeOf));
    open.forEach((yes, end) => {
      if (!yes) return;
      const a = V(...path[end ? path.length - 1 : 0]), b = V(...path[end ? path.length - 2 : 1]), d = a.clone().sub(b).normalize(), w = r(end);
      const to = a.clone().add(d).toArray(), cut = lathe([[w * 0.97, -0.03], [w * 1.03, 0.0], [w * 1.0, 0.018], [w - lip, 0.018], [w - lip - 0.01, -0.02], [w - lip - 0.012, -0.32]], { soft: 0.008, sides: 32 });
      kit.add(part, wall, tint(reach(cut, a.toArray(), to), () => mix(color, rgb(0xc79a86), 0.35)));
      kit.add(part, wall, tint(reach(lathe([[0, -0.3], [w - lip, -0.3], [w - lip, -0.29], [0, -0.29]], { soft: 0, sides: 24 }), a.toArray(), to), () => mix(color, [0.02, 0, 0], 0.88)));
    });
  };
  vessel('Aorta', AORTA, red, { open: [0, 1], sides: 32 });
  // Three branches from the arch, to the head and the arms.
  vessel('Aortic arch branches', [[-0.16, 1.66, -0.02, 0.13], [-0.24, 1.95, 0.0, 0.115], [-0.34, 2.2, 0.03, 0.11]], red, { lip: 0.026, sides: 18 });
  vessel('Aortic arch branches', [[0.06, 1.8, -0.16, 0.09], [0.06, 2.05, -0.17, 0.078], [0.04, 2.28, -0.16, 0.076]], red, { lip: 0.02, sides: 16 });
  vessel('Aortic arch branches', [[0.26, 1.74, -0.3, 0.1], [0.34, 1.98, -0.34, 0.086], [0.46, 2.18, -0.36, 0.084]], red, { lip: 0.022, sides: 16 });
  // The trunk to the lungs carries dark blood, so it's drawn blue; it forks under the arch.
  vessel('Pulmonary artery', LUNG, blue, { open: [0, 0], sides: 30 });
  vessel('Pulmonary artery', [[0.12, 1.24, -0.02, 0.19], [0.42, 1.3, -0.14, 0.18], [0.74, 1.33, -0.26, 0.165], [1.02, 1.3, -0.34, 0.155]], blue, { lip: 0.032 });
  vessel('Pulmonary artery', [[0.24, 1.24, -0.06, 0.19], [-0.1, 1.22, -0.22, 0.18], [-0.5, 1.2, -0.34, 0.165], [-0.98, 1.16, -0.4, 0.155]], blue, { lip: 0.032 });
  vessel('Superior vena cava', [[-0.72, 0.72, -0.08, 0.22], [-0.72, 1.1, -0.04, 0.205], [-0.7, 1.45, 0.0, 0.2], [-0.66, 1.84, 0.02, 0.2]], blue, { lip: 0.034 });
  vessel('Inferior vena cava', [[-0.72, 0.3, -0.2, 0.22], [-0.7, -0.05, -0.36, 0.21], [-0.66, -0.42, -0.42, 0.205]], blue, { lip: 0.034 });
  for (const [x, y, s] of [[0.86, 0.8, 1], [0.84, 0.5, 1], [-0.42, 0.82, -1], [-0.44, 0.5, -1]]) vessel('Pulmonary veins', [[s > 0 ? 0.5 : -0.12, y - 0.05, -0.62, 0.13], [lerp(s > 0 ? 0.5 : -0.12, x, 0.6), y - 0.01, -0.72, 0.118], [x + s * 0.16, y + 0.03, -0.78, 0.112]], rgb(0x9c2a22), { lip: 0.024, sides: 18, steps: 5 });

  // The heart's own arteries (red) and veins (blue), winding over the surface and getting thinner.
  const all = (x, y, z) => min(body(x, y, z), RA(x, y, z), LA(x, y, z));
  const wind = (points, amount) => points.map((p, i) => i && i < points.length - 1 ? [p[0] + (chance() - 0.5) * amount, p[1] + (chance() - 0.5) * amount * 0.6, p[2]] : p);
  const creep = (part, color, points, r0, r1, on = body) => { const p = wind(points, 0.05).map(q => settle(on, q, r0 * 0.35, 10).toArray()); kit.add(part, wall, tint(tube(p, t => lerp(r0, r1, pow(t, 0.8)) * (r0 > 0.025 ? smooth(-0.03, 0.06, t) : 1), { sides: 9, steps: 7 }), () => color)); return p; };
  const twigs = (part, color, trunk, list, r) => list.forEach(([i, dx, dy, dz, n = 4]) => { const a = trunk[i], pts = Array.from({ length: n }, (_, k) => { const t = k / (n - 1); return [a[0] + dx * t, a[1] + dy * t - 0.08 * t * t, a[2] + dz * t]; }); creep(part, color, pts, r, 0.006); });
  const art = rgb(0xb4231a), lad = creep('Left coronary artery', art, FRONT, 0.042, 0.012);
  twigs('Left coronary artery', art, lad, [[1, 0.42, -0.42, -0.12, 5], [2, 0.44, -0.45, -0.1, 5], [3, 0.38, -0.4, -0.12, 4], [4, 0.24, -0.26, -0.1, 4], [2, -0.3, -0.2, 0.0], [3, -0.32, -0.22, 0.0], [4, -0.24, -0.2, 0]], 0.022);
  const cx = creep('Left coronary artery', art, [[0.16, 0.72, 0.62], [0.42, 0.5, 0.56], [0.66, 0.4, 0.34], [0.82, 0.32, 0.02], [0.78, 0.28, -0.36], [0.5, 0.2, -0.75]], 0.036, 0.014, all);
  twigs('Left coronary artery', art, cx, [[2, 0.16, -0.62, -0.02, 5], [3, 0.02, -0.7, -0.06, 5], [4, -0.02, -0.6, -0.02, 5]], 0.021);
  const rca = creep('Right coronary artery', art, [[-0.3, 0.66, 0.56], [-0.52, 0.46, 0.55], [-0.74, 0.2, 0.44], [-0.86, -0.06, 0.24], [-0.8, -0.24, -0.06], [-0.5, -0.32, -0.42], [-0.1, -0.36, -0.68]], 0.042, 0.018, all);
  twigs('Right coronary artery', art, rca, [[1, 0.24, -0.32, 0.12, 4], [2, 0.3, -0.42, 0.14, 5], [3, 0.42, -0.42, 0.18, 5], [5, 0.22, -0.4, 0.04, 4]], 0.021);
  const gv = creep('Cardiac veins', vein, FRONT.map(([x, y, z]) => [x + 0.085, y, z]).slice(1), 0.032, 0.012); twigs('Cardiac veins', vein, gv, [[1, 0.34, -0.3, -0.12, 4], [2, 0.3, -0.36, -0.12, 4]], 0.016);
  creep('Cardiac veins', vein, [[0.86, 0.22, 0.02], [0.72, 0.2, -0.5], [0.36, 0.12, -0.86], [-0.05, 0.05, -0.9], [-0.4, 0.05, -0.75]], 0.05, 0.075, all); creep('Cardiac veins', vein, [[-0.05, 0.0, -0.9], [0.06, -0.35, -0.75], [0.25, -0.7, -0.4], [0.42, -0.95, -0.1]], 0.036, 0.012);
  return kit.at('Left ventricle', 0.62, -0.45, 0.55).at('Right ventricle', -0.3, -0.3, 0.75).at('Right atrium', -0.95, 0.5, 0.25).at('Left atrium', 0.72, 0.68, 0.2).at('Aorta', -0.2, 1.4, 0.25).at('Pulmonary artery', 0.15, 1.05, 0.5).at('Superior vena cava', -0.7, 1.5, 0.2).at('Left coronary artery', 0.27, 0.1, 0.8).at('Right coronary artery', -0.74, 0.2, 0.5).at('Pulmonary veins', 1, 0.83, -0.75).at('Inferior vena cava', -0.68, -0.3, -0.35).at('Cardiac veins', 0.36, 0, 0.75).done({ turn: 10, reach: 0.12, detail: 95 });
}
