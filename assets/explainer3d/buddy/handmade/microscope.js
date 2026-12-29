// A laboratory microscope with two eyepieces. The person looking sits at +z.
import { Kit, V, PI, TAU, abs, max, min, sin, cos, hypot, carve, region, rounded, through, slab, box, lathe, rod, bar, tube, put, ring, circle, bolt, sphere, smax, smin, brick, noise, mix, rgb, paint, metal, matte, glass, glow, grain, lerp, tint } from './sculpt.js';

export default function build() {
  const kit = new Kit(), white = paint(0xb6b4ac, { rough: 0.42, coat: 0.5 }), grey = paint(0x2b2e33, { rough: 0.45, coat: 0.3 }), chrome = metal(0xe2e6ea, 0.13), black = matte(0x141518, 0.6), rubber = matte(0x0f0f10, 0.9), steel = metal(0x9ca2a8, 0.32);
  const AXIS = 0.12;  // where the light goes up

  // Base and arm, seen from the side: [z, y].
  const ARM = through([[-1.12, 0.1], [-1.22, 0.7], [-1.24, 1.4], [-1.16, 2.0], [-0.9, 2.44], [-0.45, 2.66], [0.1, 2.7], [0.42, 2.68], [0.44, 2.46], [0.1, 2.4], [-0.3, 2.3], [-0.58, 2.02], [-0.68, 1.6], [-0.68, 1.1], [-0.6, 0.6], [-0.38, 0.1]], 5, true), side = region(ARM);
  const foot = region(rounded([[-0.62, -1.25], [0.62, -1.25], [0.78, 0.4], [0.78, 0.95], [-0.78, 0.95], [-0.78, 0.4]], [0.25, 0.25, 0.4, 0.3, 0.3, 0.4], 6));
  const soft = (a, b, r) => hypot(max(a + r, 0), max(b + r, 0)) + min(max(a, b) + r, 0) - r;
  kit.add('Arm and base', white, carve((x, y, z) => {
    const arm = soft(side(z, y), abs(x) - 0.27 - 0.05 * max(0, 1 - y), 0.1), base = soft(foot(x, z), abs(y - 0.17) - 0.13 - 0.05 * max(0, -z), 0.09), lamp = max(hypot(x, z - AXIS) - 0.36, abs(y - 0.3) - 0.12);
    return smin(smin(arm, base, 0.12), lamp, 0.1);
  }, { from: [-0.86, 0, -1.36], to: [0.86, 2.8, 1.04], cell: 0.037, mirror: true }));
  kit.add('Arm and base', grey, put(slab(rounded([[-0.6, -1.22], [0.6, -1.22], [0.75, 0.4], [0.75, 0.92], [-0.75, 0.92], [-0.75, 0.4]], 0.25, 5), 0.06, { edge: 0.015 }), 0, 0.03, 0, PI / 2), put(box(0.03, 1.1, 0.16, 0.012), 0.278, 1.7, -0.93), put(box(0.03, 1.1, 0.16, 0.012), -0.278, 1.7, -0.93));

  // The lamp and the condenser that gathers its light.
  const up = (part, m, profile, y, o = {}) => kit.add(part, m, put(lathe(profile, { sides: 48, soft: 0.01, ...o }), o.x ?? 0, y, o.z ?? AXIS));
  up('Lamp', grey, [[0, 0], [0.31, 0], [0.31, 0.05], [0.25, 0.12], [0.215, 0.12], [0.2, 0.09], [0, 0.09]], 0.4); up('Lamp', glow(0xfff1c4, 1), [[0, 0], [0.2, 0], [0.16, 0.045], [0, 0.07]], 0.485, { soft: 0.004 });
  up('Condenser', steel, [[0, 0], [0.13, 0], [0.15, 0.05], [0.24, 0.07], [0.24, 0.2], [0.2, 0.22], [0.2, 0.33], [0.13, 0.4], [0, 0.4]], 0.92); up('Condenser', grey, [[0.24, 0], [0.265, 0], [0.265, 0.06], [0.24, 0.06]], 1.02); kit.add('Condenser', chrome, bar([0.2, 1.05, AXIS], [0.42, 1.03, AXIS + 0.12], 0.012, 8), put(sphere(0.03, 12, 10), 0.43, 1.03, AXIS + 0.125), put(box(0.12, 0.16, 0.6, 0.03), 0, 1.1, -0.35));

  // The stage with a glass slide held by clips, and the knobs that move it.
  const top = 1.42; kit.add('Stage', grey, put(slab(rounded([[-0.8, -0.62], [0.8, -0.62], [0.8, 0.6], [-0.8, 0.6]], 0.08, 4), 0.07, { edge: 0.018, holes: [circle(0.12, 32, 0, 0)] }), 0, top - 0.035, AXIS, -PI / 2), put(box(0.36, 0.2, 0.4, 0.04), 0, top - 0.17, -0.55));
  kit.add('Stage', black, put(box(1.62, 0.035, 0.12, 0.012), 0, top + 0.02, AXIS - 0.36), put(box(0.14, 0.05, 0.3, 0.012), 0.52, top + 0.03, AXIS - 0.25)); for (const x of [-1, 1]) kit.add('Slide clips', chrome, tube([[x * 0.5, top + 0.035, AXIS - 0.3], [x * 0.48, top + 0.05, AXIS - 0.1], [x * 0.4, top + 0.045, AXIS + 0.05], [x * 0.34, top + 0.04, AXIS + 0.13]], 0.018, { sides: 8, flat: 0.5 }), put(rod(0.035, 0.05, 14), x * 0.5, top + 0.02, AXIS - 0.3));
  kit.add('Glass slide', glass(0xcfeef2, 0.4), put(box(0.92, 0.022, 0.3, 0.004), 0, top + 0.012, AXIS)); kit.add('Specimen', matte(0xb8336a, 0.6), put(slab(through([[-0.07, -0.05], [0.02, -0.075], [0.08, -0.02], [0.06, 0.05], [-0.02, 0.07], [-0.08, 0.03]], 5, true), 0.006, { edge: 0.001 }), 0, top + 0.026, AXIS, -PI / 2)); kit.add('Glass slide', paint(0xb7c7d8), put(box(0.2, 0.0235, 0.3, 0.003), -0.36, top + 0.0125, AXIS));
  for (const [r, y] of [[0.085, 1.12], [0.065, 0.95]]) up('Stage knobs', black, [[0, 0], [r, 0], [r, 0.13], [0, 0.13]], y, { x: 0.68, z: AXIS - 0.3, sides: 28 }); up('Stage knobs', steel, [[0, 0], [0.025, 0], [0.025, 0.45], [0, 0.45]], 0.95, { x: 0.68, z: AXIS - 0.3, sides: 12, soft: 0 });

  // The turret and its four lenses. The one in use points straight down.
  const lean = 0.3, turret = V(0, 2.4, AXIS), axis = V(0, -cos(lean), -sin(lean));
  const hang = g => put(g, turret.x, turret.y - 0.02, turret.z - 0.2, PI + lean);
  kit.add('Turret', steel, hang(lathe([[0, -0.06], [0.33, -0.06], [0.34, 0], [0.34, 0.06], [0.3, 0.13], [0.16, 0.17], [0, 0.17]], { soft: 0.02, sides: 56 }))); kit.add('Turret', grey, hang(lathe([[0.338, -0.01], [0.352, 0], [0.352, 0.05], [0.338, 0.06]], { soft: 0.004, sides: 56 })));
  [[0.6, 0xd8332a, 1.0], [0.42, 0xe9c22a, 0.9], [0.36, 0x3a7fd0, 0.8], [0.52, 0xeeeeea, 0.95]].forEach(([l, c, s], i) => {
    const place = g => { put(g, 0, 0, 0, i ? 0.42 : lean); put(g, 0, 0.08, 0.21); put(g, 0, 0, 0, 0, i * PI / 2 + PI, 0); return hang(g); };
    const L = i ? l : 0.8;
    kit.add('Objective lenses', chrome, place(lathe([[0, 0], [0.105 * s, 0], [0.105 * s, L * 0.12], [0.095 * s, L * 0.14], [0.095 * s, L * 0.62], [0.075 * s, L * 0.72], [0.045, L * 0.94], [0.04, L], [0, L]], { soft: 0.008, sides: 32 })), place(put(lathe([[0.096 * s, 0], [0.1 * s, 0.006], [0.1 * s, 0.05], [0.096 * s, 0.056]], { soft: 0.003, sides: 32 }), 0, L * 0.22, 0)));
    kit.add('Objective lenses', paint(c), place(put(lathe([[0.094 * s, 0], [0.0985 * s, 0.002], [0.0985 * s, 0.032], [0.094 * s, 0.034]], { soft: 0, sides: 32 }), 0, L * 0.45, 0)));
  });

  // The head: a prism house with two tubes leaning towards the person.
  up('Head', grey, [[0, 0], [0.3, 0], [0.3, 0.06], [0.27, 0.08], [0, 0.08]], 2.7);
  kit.add('Head', white, carve((x, y, z) => { const Y = y - 2.98, Z = z - AXIS - 0.02, c = cos(0.62), s = sin(0.62), v = Y * c - Z * s, w = Y * s + Z * c; return smin(brick(x, v, w, 0, 0.0, 0.03, 0.42, 0.17, 0.3, 0.1), max(hypot(x, z - AXIS) - 0.27, abs(y - 2.86) - 0.1), 0.12); }, { from: [-0.5, 2.68, -0.5], to: [0.5, 3.5, 0.75], cell: 0.034, mirror: true }));
  const a = V(0, sin(0.62), cos(0.62)), at = V(0, 2.98, AXIS + 0.02).addScaledVector(a, 0.3);
  for (const x of [-0.21, 0.21]) {
    const tubeAt = (part, m, profile, o) => kit.add(part, m, put(lathe(profile, { sides: 40, soft: 0.01, ...o }), x, at.y, at.z, PI / 2 - 0.62));
    tubeAt('Eyepiece tubes', grey, [[0, -0.05], [0.16, -0.05], [0.16, 0.05], [0.125, 0.07], [0.125, 0.42], [0, 0.42]]); tubeAt('Eyepiece tubes', chrome, [[0.12, 0.36], [0.132, 0.37], [0.132, 0.41], [0.12, 0.42]]);
    tubeAt('Eyepieces', black, [[0, 0.42], [0.145, 0.42], [0.155, 0.45], [0.155, 0.56], [0.14, 0.6], [0, 0.6]]); tubeAt('Eyepieces', rubber, [[0.1, 0.6], [0.15, 0.6], [0.165, 0.7], [0.155, 0.71], [0.12, 0.64], [0.1, 0.63]]); tubeAt('Eyepieces', metal(0x4a5a8a, 0.05), [[0, 0.612], [0.06, 0.61], [0.1, 0.602], [0, 0.6]], { soft: 0 });
  }

  // Focus: a big knob with a small one on it, on both sides.
  for (const s of [-1, 1]) {
    const knob = (part, m, profile, y, z, x) => kit.add(part, m, put(lathe(profile, { sides: 56, soft: 0.012 }), s * x, y, z, 0, 0, -s * PI / 2)), ribs = (r, n, l, x, y, z) => Array.from({ length: n }, (_, i) => put(box(l, 0.012, 0.018, 0.004, 1), s * (x + l / 2), y + cos(i / n * TAU) * r, z + sin(i / n * TAU) * r, i / n * TAU));
    knob('Coarse focus', grey, [[0, 0], [0.2, 0], [0.27, 0.03], [0.27, 0.17], [0.24, 0.2], [0, 0.2]], 0.86, -0.92, 0.31); kit.add('Coarse focus', grey, ribs(0.27, 44, 0.13, 0.345, 0.86, -0.92));
    knob('Fine focus', steel, [[0, 0], [0.13, 0], [0.13, 0.12], [0.11, 0.14], [0, 0.14]], 0.86, -0.92, 0.51); kit.add('Fine focus', steel, ribs(0.13, 30, 0.1, 0.52, 0.86, -0.92));
  }
  kit.add('Light dial', grey, put(lathe([[0, 0], [0.09, 0], [0.09, 0.06], [0, 0.06]], { sides: 28 }), 0.72, 0.2, 0.5, 0, 0, -PI / 2)); kit.add('Light dial', glow(0x5ee07a, 1), put(sphere(0.02, 10, 8), 0.785, 0.2, 0.25));
  return kit.at('Arm and base', 0.27, 1.8, -0.95).at('Eyepieces', 0.21, 3.6, 0.9).done({ turn: -52, reach: 0.14, detail: 100 });
}
