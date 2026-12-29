// The movement of a mechanical watch, seen through the back: mainspring barrel, wheels, balance and all. The plate lies in x and y and looks at +z.
import { Kit, V, PI, TAU, abs, max, min, sin, cos, hypot, sqrt, slab, region, rounded, through, circle, lathe, gear, box, bar, tube, put, ring, sphere, around, lerp, paint, metal, matte, grain, airy, loft, tint, rgb, mix, THREE } from './sculpt.js';

export default function build() {
  const kit = new Kit();
  const plate = grain(metal(0xb4b8be, 0.36), { kind: 'perlage', size: 0.17, depth: 0.045 }), bridge = grain(metal(0xc9cbd0, 0.32), { kind: 'stripes', size: 0.27, depth: 0.3 }), brass = metal(0xe2b04e, 0.26), rose = metal(0xdb9468, 0.24), steel = metal(0xc9ced4, 0.16), dull = metal(0x9a9fa6, 0.34), blue = metal(0x1d3fb8, 0.16), dark = metal(0x23252a, 0.4), ruby = paint(0xc4123f, { rough: 0.08 });
  const flat = (part, m, g, x, y, z, turn = 0) => kit.add(part, m, put(g, x, y, z, 0, 0, turn));
  const up = (part, m, profile, x, y, z, o = {}) => kit.add(part, m, put(lathe(profile, { sides: 40, soft: 0.005, ...o }), x, y, z, PI / 2));
  const arc = (r, a, b, n = 18) => Array.from({ length: n + 1 }, (_, i) => { const t = lerp(a, b, i / n) * PI / 180; return [cos(t) * r, sin(t) * r]; });
  const screw = (x, y, z, r = 0.075, a = 0.6) => { up('Blued screws', blue, [[0, 0], [r, 0], [r, 0.03], [r * 0.85, 0.042], [0, 0.046]], x, y, z, { sides: 26 }); flat('Blued screws', dark, box(r * 1.75, r * 0.26, 0.006, 0.001, 1), x, y, z + 0.045, a); };
  const jewel = (x, y, z, r = 0.085, gold = true) => { if (gold) up('Jewel bearings', brass, [[r * 0.92, 0], [r * 1.5, 0], [r * 1.45, 0.022], [r, 0.022]], x, y, z, { soft: 0.004 }); up('Jewel bearings', ruby, [[0.014, 0], [r, 0], [r, 0.016], [r * 0.7, 0.026], [r * 0.35, 0.014], [0.014, 0.004]], x, y, z, { soft: 0.003, sides: 28 }); up('Jewel bearings', steel, [[0, 0], [0.016, 0], [0.014, 0.018], [0, 0.02]], x, y, z, { soft: 0.002, sides: 12 }); };

  // Where the wheels turn.
  const BARREL = [-0.62, 0.78], CROWN = [0.3, 1.03], THIRD = [0.92, -0.12], FOURTH = [0.78, -0.95], ESCAPE = [0.16, -1.2], BALANCE = [-0.78, -0.82];

  kit.add('Main plate', plate, put(slab(circle(2, 128), 0.16, { edge: 0.03, steps: 2 }), 0, 0, -0.08)); kit.add('Main plate', dull, put(lathe([[1.99, 0], [2.06, 0], [2.06, 0.05], [1.99, 0.05]], { sides: 128, soft: 0.008 }), 0, 0, -0.16, PI / 2));
  up('Main plate', dull, [[0.72, 0], [0.75, 0], [0.75, 0.012], [0.72, 0.012]], ...BALANCE, 0, { sides: 72, soft: 0.003 });

  // The going train, in gold.
  flat('Mainspring barrel', brass, gear(0.98, 84, { hollow: 0, arms: 0, deep: 0.06, thick: 0.16 }), ...BARREL, 0.13);
  const wheel = (part, m, [x, y], r, n, z, turn, o) => { flat(part, m, gear(r, n, { deep: 0.045, thick: 0.035, ...o }), x, y, z, turn); up(part, steel, [[0, 0], [0.055, 0], [0.055, 0.2], [0.025, 0.21], [0.025, 0.28], [0, 0.28]], x, y, 0.01, { sides: 16 }); for (let i = 0; i < 9; i++) { const a = i / 9 * TAU; flat(part, steel, box(0.03, 0.022, 0.09, 0.004, 1), x + cos(a) * 0.065, y + sin(a) * 0.065, z + 0.07, a); } };
  wheel('Centre wheel', brass, [0, 0], 0.72, 80, 0.13, 0.1); wheel('Third wheel', brass, THIRD, 0.53, 66, 0.2, 0.3); wheel('Fourth wheel', brass, FOURTH, 0.46, 60, 0.13, 0.2, { arms: 4 });
  // The escape wheel has hooked teeth; the anchor lets them by one at a time.
  const hooks = []; for (let i = 0; i < 15; i++) { const a = i / 15 * TAU; for (const [t, r] of [[0, 0.2], [0.1, 0.275], [0.17, 0.3], [0.22, 0.3], [0.2, 0.24], [0.25, 0.205]]) hooks.push([cos(a + t) * r, sin(a + t) * r]); }
  flat('Escape wheel', steel, slab(hooks, 0.03, { edge: 0.004, steps: 1, holes: Array.from({ length: 4 }, (_, k) => { const a = k * PI / 2; return rounded([[0.05, 0.02], [0.16, 0.05], [0.16, -0.05], [0.05, -0.02]].map(([x, y]) => { const c = cos(a), s = sin(a); return [0.0 + x * c - y * s, x * s + y * c]; }), 0.012, 2); }), angle: 0.4 }), ...ESCAPE, 0.16);
  { const [ex, ey] = ESCAPE, [bx, by] = BALANCE, a = Math.atan2(by - ey, bx - ex), fork = [[0.03, 0.0], [0.12, 0.2], [0.05, 0.24], [-0.02, 0.09], [-0.24, 0.05], [-0.3, 0.075], [-0.34, 0.06], [-0.3, 0.02], [-0.3, -0.02], [-0.34, -0.06], [-0.3, -0.075], [-0.24, -0.05], [-0.02, -0.09], [0.05, -0.24], [0.12, -0.2]]; flat('Pallet fork', steel, slab(rounded(fork.map(([x, y]) => [-x, y]), 0.012, 2), 0.035, { edge: 0.006 }), ex + cos(a) * 0.36, ey + sin(a) * 0.36, 0.16, a); for (const s of [-1, 1]) flat('Pallet fork', ruby, box(0.05, 0.09, 0.04, 0.004), ex + cos(a) * 0.36 + cos(a + s * 1.95) * 0.225, ey + sin(a) * 0.36 + sin(a + s * 1.95) * 0.225, 0.16, a + s * 0.4); }

  // The bridges that hold them, striped, with polished edges.
  const TOP = 0.42, H = 0.13, bridges = (part, outline, holes = []) => { kit.add(part, bridge, put(slab(outline, H, { edge: 0.026, holes, steps: 2 }), 0, 0, TOP - H / 2)); };
  bridges('Barrel bridge', rounded([...arc(1.9, 11, 192, 40), [-1.3, -0.12], [-0.72, -0.06], [-0.42, 0.12], [0.1, 0.36], [0.9, 0.38]], [...Array(41).fill(0.02), 0.2, 0.2, 0.2, 0.2, 0.2], 5), [circle(0.2, 32, -1.35, 0.55), circle(0.24, 36, 0.98, 0.98)].map(h => h.reverse()));
  bridges('Train bridge', rounded([...arc(1.9, -66, 5, 24), [1.0, 0.18], [0.24, 0.17], [-0.2, 0.02], [-0.24, -0.22], [0.06, -0.3], [0.36, -0.52], [0.5, -0.96]], [...Array(25).fill(0.02), 0.2, 0.15, 0.15, 0.15, 0.15, 0.2, 0.25], 5), [rounded([[0.42, -0.02], [0.68, 0.0], [0.62, -0.36], [0.44, -0.32]], 0.07, 4), rounded([[1.18, 0.0], [1.45, -0.08], [1.4, -0.56], [1.06, -0.48]], 0.09, 4), rounded([[0.96, -0.72], [1.28, -0.78], [1.12, -1.18], [0.98, -1.2]], 0.07, 4)]);
  for (const [x, y] of [[1.5, 0.75], [-1.72, 0.18], [0.05, 1.72], [-1.55, 1.05]]) screw(x, y, TOP, 0.085, x * 2); for (const [x, y] of [[1.68, -0.2], [0.88, -1.52], [1.55, -0.85]]) screw(x, y, TOP, 0.085, y * 3);
  jewel(0, 0, TOP, 0.1); jewel(...THIRD, TOP); jewel(...FOURTH, TOP); jewel(-1.12, 1.35, TOP, 0.06, false);
  // A small bridge for the escape wheel.
  { const [x, y] = ESCAPE; flat('Escape bridge', bridge, slab(rounded([[-0.11, 0.12], [-0.13, -0.05], [-0.1, -0.62], [0.14, -0.62], [0.13, -0.05], [0.11, 0.12]], [0.1, 0.05, 0.04, 0.04, 0.05, 0.1], 5), 0.09, { edge: 0.02 }), x, y, 0.33); jewel(x, y, 0.375, 0.06); screw(x + 0.02, y - 0.46, 0.375, 0.065, 1.2); }

  // On top: the two winding wheels and the click that keeps the spring from running back.
  const ray = (part, r, n, [x, y], t) => { flat(part, dull, gear(r, n, { arms: 0, deep: 0.05, thick: 0.05, point: 0.5 }), x, y, TOP + 0.035, t); up(part, steel, [[r * 0.3, 0], [r - 0.06, 0], [r - 0.075, 0.012], [r * 0.3, 0.012]], x, y, TOP + 0.058, { sides: 72, soft: 0.003 }); up(part, dark, [[r * 0.62, 0], [r * 0.64, 0], [r * 0.64, 0.002], [r * 0.62, 0.002]], x, y, TOP + 0.07, { soft: 0, sides: 72 }); };
  ray('Ratchet wheel', 0.6, 56, BARREL, 0.02); ray('Crown wheel', 0.36, 34, CROWN, 0.06); screw(...BARREL, TOP + 0.06, 0.15, 0.5); up('Crown wheel', steel, [[0, 0], [0.15, 0], [0.13, 0.03], [0, 0.03]], ...CROWN, TOP + 0.06); for (const s of [-1, 1]) screw(CROWN[0] + s * 0.06, CROWN[1], TOP + 0.08, 0.028, 1);
  flat('Click', steel, slab(through([[-0.05, 0.1], [0.07, 0.07], [0.1, -0.05], [0.24, -0.17], [0.17, -0.2], [0.02, -0.1], [-0.09, -0.02]], 4, true), 0.045, { edge: 0.01 }), -1.31, 1.16, TOP + 0.03, 0.1); screw(-1.31, 1.18, TOP + 0.05, 0.055, 0.2); kit.add('Click', steel, tube([[-1.36, 1.24, TOP + 0.03], [-1.2, 1.42, TOP + 0.03], [-0.95, 1.52, TOP + 0.03], [-0.7, 1.54, TOP + 0.03]], 0.012, { sides: 6 }));

  // The balance: a golden wheel with little screws, swinging on a blue hairspring.
  const [bx, by] = BALANCE, Z = 0.27;
  up('Balance wheel', rose, [[0.56, -0.045], [0.635, -0.045], [0.635, 0.045], [0.56, 0.045]], bx, by, Z, { sides: 90, soft: 0.012 }); for (let i = 0; i < 3; i++) flat('Balance wheel', rose, put(box(0.58, 0.055, 0.035, 0.01), 0.3, 0, 0), bx, by, Z, 0.5 + i * TAU / 3); up('Balance wheel', rose, [[0, -0.03], [0.09, -0.03], [0.09, 0.03], [0, 0.03]], bx, by, Z);
  for (let i = 0; i < 18; i++) { const a = i / 18 * TAU + 0.1; kit.add('Balance wheel', brass, put(lathe([[0, 0], [0.02, 0], [0.02, 0.02], [0.034, 0.02], [0.034, 0.055], [0, 0.058]], { sides: 12, soft: 0.004 }), bx + cos(a) * 0.63, by + sin(a) * 0.63, Z, 0, 0, a - PI / 2)); }
  const coil = Array.from({ length: 440 }, (_, i) => { const t = i / 439, a = t * TAU * 11, r = 0.075 + 0.3 * t; return [bx + cos(a) * r, by + sin(a) * r, Z + 0.095]; }); coil.push([bx + 0.41, by + 0.08, Z + 0.1], [bx + 0.42, by + 0.18, Z + 0.12]);
  kit.add('Hairspring', blue, loft(coil.map((p, i) => { const q = coil[min(i + 1, coil.length - 1)], o = coil[max(i - 1, 0)], l = hypot(q[0] - o[0], q[1] - o[1]), nx = (q[1] - o[1]) / l * 0.004, ny = -(q[0] - o[0]) / l * 0.004; return [[p[0] - nx, p[1] - ny, p[2] - 0.018], [p[0] + nx, p[1] + ny, p[2] - 0.018], [p[0] + nx, p[1] + ny, p[2] + 0.018], [p[0] - nx, p[1] - ny, p[2] + 0.018]]; }), { angle: 0.6 })); up('Hairspring', brass, [[0, 0], [0.07, 0], [0.07, 0.05], [0, 0.05]], bx, by, Z + 0.07);
  // The cock that holds the balance from above, with the fine regulator.
  const CZ = 0.52; kit.add('Balance cock', bridge, put(slab(rounded([...arc(1.93, 212, 243, 8), [bx + 0.03, by - 0.24], [bx + 0.2, by - 0.1], [bx + 0.2, by + 0.1], [bx + 0.08, by + 0.2], [bx - 0.1, by + 0.2], [bx - 0.23, by + 0.05]], [...Array(9).fill(0.03), 0.1, 0.12, 0.12, 0.12, 0.12, 0.14], 5), 0.1, { edge: 0.022 }), 0, 0, CZ - 0.05)); kit.add('Balance cock', bridge, put(slab([...arc(1.93, 213, 242, 8), ...arc(1.76, 242, 213, 8)], CZ - 0.08, { edge: 0.01 }), 0, 0, (CZ - 0.08) / 2));
  jewel(bx, by, CZ + 0.012, 0.085); screw(-1.25, -1.3, CZ, 0.09, 0.9);
  up('Regulator', steel, [[0.135, 0], [0.185, 0], [0.185, 0.02], [0.135, 0.02]], bx, by, CZ, { sides: 48, soft: 0.004 }); flat('Regulator', steel, slab(rounded([[0.16, -0.03], [0.55, -0.01], [0.55, 0.01], [0.16, 0.03]], 0.008, 2), 0.02, { edge: 0.004 }), bx, by, CZ + 0.012, 2.5); flat('Regulator', steel, slab(rounded([[0.16, -0.05], [0.4, -0.03], [0.44, 0.03], [0.16, 0.05]], 0.02, 2), 0.022, { edge: 0.005 }), bx, by, CZ + 0.012, 0.42);
  kit.add('Regulator', steel, tube([[-1.62, -0.98, CZ + 0.03], [-1.6, -0.76, CZ + 0.03], [-1.48, -0.56, CZ + 0.03], [-1.3, -0.5, CZ + 0.03], [-1.2, -0.6, CZ + 0.03], [-1.24, -0.72, CZ + 0.03]], t => 0.03 - 0.018 * t, { sides: 8, steps: 6 })); screw(-1.6, -1.0, CZ, 0.05, 2);

  // The stem and the crown one winds it with.
  const dir = Math.atan2(CROWN[1], CROWN[0]) , c = cos(dir), s = sin(dir), along = (g, r) => put(g, c * r, s * r, 0.02, 0, 0, dir - PI / 2);
  kit.add('Winding stem', steel, along(lathe([[0, 0], [0.05, 0], [0.05, 1.0], [0, 1.0]], { sides: 18 }), 1.5)); const knurl = Array.from({ length: 72 }, (_, i) => { const a = i / 72 * TAU, r = i % 2 ? 0.235 : 0.215; return [cos(a) * r, sin(a) * r]; });
  kit.add('Winding crown', brass, along(put(slab(knurl, 0.2, { edge: 0.02, steps: 2, angle: 0.3 }), 0, 0.1, 0, -PI / 2), 2.18), along(lathe([[0, 0], [0.19, 0], [0.17, 0.025], [0, 0.05]], { soft: 0.01 }), 2.38), along(lathe([[0, 0], [0.11, 0], [0.11, 0.08], [0, 0.08]]), 2.1));
  return kit.at('Main plate', 1.9, -0.6, 0).at('Barrel bridge', -0.3, 1.6, TOP).at('Mainspring barrel', -1.35, 0.55, 0.2).at('Hairspring', bx + 0.2, by - 0.1, 0.4).at('Balance wheel', bx - 0.3, by + 0.52, 0.3).done({ reach: 0.07, detail: 150, strength: 0.75 });
}
