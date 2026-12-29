// A running shoe from the street: leather panels on mesh, a thick cushioned sole, laces tied in a bow. The toe looks at +z.
import { Kit, V, PI, TAU, abs, max, min, sin, cos, pow, hypot, sqrt, carve, panel, only, seam, settle, facing, loft, slab, region, near, through, rounded, tube, put, reach, lathe, ring, sphere, beams, brick, egg, smin, smax, curve, lerp, clamp, smooth, dice, rgb, mix, tint, metal, matte, paint, ink, grain } from './sculpt.js';

// Sizes along the foot, from the heel (-1.55) to the toe (1.6).
const SOLE = 0.36;
const middle = curve([[-1.0, 0.5], [-0.3, 0.47], [0.4, 0.56], [0.85, 0.6]]), end = t => pow(max(0, 1 - pow(min(1, t), 2.3)), 1 / 2.3);
const wide = z => middle(clamp(z, -1, 0.85)) * (z > 0.85 ? end((z - 0.85) / 0.78) : z < -1 ? end((-1 - z) / 0.57) : 1);
const lean = curve([[-1.6, 0], [-0.4, -0.02], [0.5, 0.04], [1.2, 0.02], [1.6, -0.06]]);
const TOP = curve([[-1.56, 1.36], [-1.45, 1.5], [-1.2, 1.42], [-0.85, 1.32], [-0.5, 1.42], [-0.28, 1.46], [0.1, 1.24], [0.6, 0.94], [1.0, 0.77], [1.35, 0.68], [1.6, 0.5]]);
const rise = curve([[-1.6, 0.06], [-0.8, 0.02], [0.6, 0.0], [1.1, 0.03], [1.6, 0.17]]);
const back = curve([[0, -1.46], [0.36, -1.52], [0.7, -1.5], [1.1, -1.41], [1.5, -1.5]]);
function last(x, y, z) {
  // One section across the foot: straight walls low down, a round instep above.
  const zz = clamp(z, -1.5, 1.52), t = TOP(zz), w = wide(zz), h = t - 0.1, v = clamp((y - 0.1) / h, 0, 1.2), slim = 1 - 0.36 * smooth(0.35, 1.0, v) * (1 - 0.62 * smooth(0.3, 1.1, zz));
  const k = pow(abs((x - lean(zz)) / (w * slim)), 2.4) + pow(max(0, (y - 0.1) / h), zz > 0.2 ? 2.4 : 3.2 - smooth(-0.4, 0.2, zz) * 0.8);
  let d = (pow(k, 1 / 2.4) - 1) * min(w * slim, h) * 0.85;
  d = smax(d, back(y) - z, 0.2);
  // The toe comes down round.
  d = smax(d, hypot(max(0, z - 0.95) / 0.64, (x - lean(zz)) / 0.72, max(0, y - 0.1) / (0.74 + 0.9 * max(0, 0.95 - z))) * 0.6 - 0.6, 0.12);
  return max(d, 0.2 - y);
}
const COLLAR = curve([[-1.7, 1.4], [-1.45, 1.38], [-1.15, 1.18], [-0.85, 1.08], [-0.55, 1.13], [-0.3, 1.26], [0, 1.3]]);
const hollow = (x, y, z) => max(last(x, y, z) + 0.085, 0.4 - y);
// The throat, where the laces go: how far the two sides are from each other.
const gap = z => 0.075 + 0.05 * smooth(0.45, -0.25, z);
const open = (x, y, z) => { const throat = max(abs(x - lean(z)) - gap(z), z - 0.52, -0.6 - z, 0.62 - y), mouth = max(COLLAR(z) - y, z + 0.32 + (y - 1.26) * 0.25); return min(throat, mouth); };
const upper = (x, y, z) => smax(smax(last(x, y, z), -hollow(x, y, z), 0.05), -open(x, y, z), 0.045);

export default function build() {
  const kit = new Kit(), chance = dice(3);
  const mesh = grain(matte(0x9ba3ab, 0.85), { kind: 'weave', size: 0.021, depth: 0.7, stain: 0x59626c }), leather = c => grain(matte(c, 0.5), { kind: 'leather', size: 0.013, depth: 0.09 }), white = leather(0xb4b1a9), navy = leather(0x16294f), red = leather(0xb3260f), foam = grain(matte(0xb3afa5, 0.7), { kind: 'pits', size: 0.03, depth: 0.06 }), rubber = matte(0x23252b, 0.7), gum = matte(0x8f4f22, 0.6), cloth = grain(matte(0x1b2a4a, 0.95), { kind: 'weave', size: 0.02, depth: 0.5 }), lace = grain(matte(0xbab7ae, 0.8), { kind: 'weave', size: 0.014, depth: 0.6 }), thread = matte(0xc9c5b8, 0.7), threadDark = matte(0x33456f, 0.7), pull = metal(0xc8ccd0, 0.3);
  const skin = carve(upper, { from: [-0.68, 0.18, -1.66], to: [0.72, 1.62, 1.7], cell: 0.031, sharp: -1, drop: (x, y, z) => y < 0.24 });
  // Outside and lining are one piece: colored by which side of the wall it is.
  const inner = (x, y, z) => last(x, y, z) + 0.045;
  const outside = panel(skin, (x, y, z) => -inner(x, y, z), { thick: 0.001, edge: 0.0005 }); kit.add('Mesh upper', mesh, outside); kit.add('Lining', cloth, only(skin, (x, y, z) => inner(x, y, z) <= 0));

  // Panels sewn on: outlines seen from the side ([z, y]) or from above ([x, z]).
  const side = points => region(points), sew = (part, m, f, o = {}) => kit.add(part, m, panel(skin, (x, y, z) => max(f(x, y, z), 0.008 - inner(x, y, z)), { lift: 0.022, thick: 0.04, edge: 0.012, ...o }));
  const stitch = (m, points, both = true) => {
    for (const s of both ? [1, -1] : [1]) {
      const line = through(points, 14, false).map(([z, y]) => { let a = 0, b = 0.8; for (let i = 0; i < 16; i++) { const m = (a + b) / 2; if (last(lean(z) + s * m, y, z) < 0) a = m; else b = m; } return settle(last, [lean(z) + s * a, y, z], 0.025, 2); }), n = V(); let run = 0, from = line[0]; const list = [];
      for (let i = 1; i < line.length; i++) { run += line[i].distanceTo(line[i - 1]); if (run > 0.034) { const a = from.clone().lerp(line[i], 0.12), b = from.clone().lerp(line[i], 0.72); if (upper(a.x, a.y, a.z) < 0.06) list.push([a.toArray(), b.toArray(), 0.0085]); from = line[i]; run = 0; } }
      kit.add('Stitching', m, beams(list));
    }
  };
  const mud = side(rounded([[1.75, 0], [1.75, 0.62], [1.42, 0.6], [1.05, 0.6], [0.6, 0.62], [0.2, 0.5], [-0.05, 0.36], [-0.05, 0]], 0.1, 5));
  sew('Toe guard', navy, (x, y, z) => mud(z, y));
  stitch(threadDark, [[1.3, 0.57], [1.05, 0.56], [0.6, 0.575], [0.22, 0.465], [0.02, 0.38]]);
  const heel = side(rounded([[-1.8, 0], [-1.8, 1.06], [-1.36, 1.0], [-1.16, 0.84], [-0.92, 0.6], [-0.5, 0.4], [-0.5, 0]], [0, 0, 0.12, 0.15, 0.2, 0.15, 0], 6));
  sew('Heel counter', navy, (x, y, z) => heel(z, y)); stitch(threadDark, [[-1.35, 0.955], [-1.19, 0.81], [-0.95, 0.565], [-0.62, 0.42]]);
  // The lace stay goes round the throat; its eyelets are punched through it.
  const stay = side(rounded([[0.62, 0.9], [0.62, 0.72], [0.4, 0.76], [0.1, 0.86], [-0.2, 0.92], [-0.38, 1.02], [-0.42, 1.6], [0.4, 1.6]], [0, 0.12, 0.1, 0.2, 0.2, 0.1, 0, 0], 5));
  sew('Lace stay', white, (x, y, z) => stay(z, y)); stitch(thread, [[0.52, 0.775], [0.4, 0.795], [0.1, 0.895], [-0.2, 0.955], [-0.34, 1.05], [-0.36, 1.2]]);
  // Two slanted stripes on each side, from the stay down to the sole.
  for (const [a, m] of [[-0.02, red], [0.24, white], [-0.28, navy]]) { const f = side(rounded([[a, 0.98], [a - 0.13, 1.0], [a - 0.42, 0.2], [a - 0.25, 0.2]], 0.03, 3)); sew('Side stripes', m, (x, y, z) => f(z, y), { lift: 0.014, thick: 0.03 }); }
  // Toe holes for air.
  for (const [z, n] of [[0.78, 3], [0.88, 4], [0.98, 5], [1.08, 4], [1.18, 3]]) for (let i = 0; i < n; i++) { const p = settle(last, [lean(z) + (i - (n - 1) / 2) * 0.1, 1.0, z], 0.001, 10), nn = facing(last, p.x, p.y, p.z); kit.add('Air holes', rubber, reach(lathe([[0, 0], [0.018, 0], [0.018, 0.002], [0, 0.002]], { soft: 0, sides: 12 }), p.toArray(), p.clone().add(nn).toArray())); }
  // A soft padded collar, and the pull tab at the heel.
  const rim = s => Array.from({ length: 9 }, (_, i) => { const z = lerp(-0.4, -1.12, i / 8), y = COLLAR(z) - 0.012; const p = settle((x, y2, z2) => last(x, y, z), [s * 0.6, y, z], -0.045, 8); return [p.x, y, z]; });
  const horn = s => [1.44, 1.38, 1.31].map((y, i) => { const z = -0.36 - i * 0.012; let a = 0, b = 0.8; for (let k = 0; k < 16; k++) { const m = (a + b) / 2; if (last(lean(z) + s * m, y, z) < -0.04) a = m; else b = m; } return [lean(z) + s * a, y, z]; });
  const r1 = [...horn(1), ...rim(1)], r2 = [...horn(-1), ...rim(-1)], side1 = r1.at(-1)[0], around = [...r1, ...[25, 50, 75, 90, 105, 130, 155].map(a => { const z = -1.12 - 0.35 * sin(a * PI / 180); return [side1 * cos(a * PI / 180), COLLAR(z) - 0.012, z]; }), ...r2.reverse()];
  kit.add('Padded collar', cloth, tube(around, t => 0.062 * smooth(-0.03, 0.05, min(t, 1 - t)), { sides: 14, steps: 4 }));
  kit.add('Heel tab', red, put(slab(rounded([[-0.1, -0.3], [0.1, -0.3], [0.085, 0.26], [-0.085, 0.26]], 0.05, 5), 0.045, { edge: 0.016 }), 0, 1.27, -1.5, 0.06, 0, 0));
  kit.add('Heel tab', navy, tube([[0.055, 1.42, -1.5], [0.055, 1.6, -1.53], [0, 1.655, -1.54], [-0.055, 1.6, -1.53], [-0.055, 1.42, -1.5]], 0.018, { sides: 8, steps: 5 }));

  // The tongue, padded, standing up out of the throat.
  const rows = Array.from({ length: 15 }, (_, i) => { const t = i / 14, z = lerp(0.58, -0.44, t), y = TOP(z) - 0.075 + smooth(0.62, 1, t) * 0.32 + 0.0, zz = z + smooth(0.7, 1, t) * 0.1, w = lerp(0.17, 0.27, t) * (i === 14 ? 0.86 : 1), h = (i === 14 || i === 0 ? 0.02 : 0.05); return Array.from({ length: 28 }, (_, j) => { const a = j / 28 * TAU, c = cos(a), s = sin(a), px = Math.sign(c) * pow(abs(c), 0.6) * w; return [lean(z) + px, y + Math.sign(s) * pow(abs(s), 0.7) * h - px * px * 1.3, zz + s * h * 0.6]; }); });
  kit.add('Tongue', navy, loft(rows)); { const y = TOP(-0.4) + 0.2; kit.add('Tongue', red, put(slab(rounded([[-0.13, -0.07], [0.13, -0.07], [0.13, 0.07], [-0.13, 0.07]], 0.03, 4), 0.02, { edge: 0.008 }), lean(-0.4), y - 0.02, -0.245, -0.72)); }

  // Laces: flat bands across six rows of eyelets, crossing over, and a bow on top.
  const holes = Array.from({ length: 6 }, (_, i) => { const z = lerp(0.42, -0.2, i / 5); return [-1, 1].map(s => { const x = lean(z) + s * (gap(z) + 0.075), p = settle(last, [x, TOP(z), z], 0.024, 12); return p; }); });
  holes.flat().forEach(p => { const n = facing(last, p.x, p.y, p.z), a = p.toArray(), b = p.clone().add(n).toArray(); kit.add('Eyelets', pull, reach(lathe([[0.022, 0], [0.038, 0], [0.036, 0.01], [0.022, 0.01]], { soft: 0.003, sides: 18 }), a, b)); kit.add('Eyelets', rubber, reach(lathe([[0, 0], [0.023, 0], [0.023, 0.003], [0, 0.003]], { soft: 0, sides: 14 }), a, b)); });
  const strap = (points, r = 0.036, o = {}) => kit.add('Laces', lace, tube(points, r, { sides: 10, steps: 6, flat: 0.36, up: [0, 0.75, 0.66], ...o }));
  const over = (p, h) => [p.x, p.y + h, p.z + h * 0.6];
  holes.forEach(([l, r], i) => {
    if (i === 0) return strap([over(l, 0.0), over(l, 0.035), [(l.x + r.x) / 2, (l.y + r.y) / 2 + 0.07, (l.z + r.z) / 2 + 0.04], over(r, 0.035), over(r, 0.0)]);
    const [pl, pr] = holes[i - 1], cross = (a, b, h) => strap([over(a, 0.0), over(a, 0.03), [(a.x + b.x) / 2, (a.y + b.y) / 2 + h, (a.z + b.z) / 2 + h * 0.6], over(b, 0.03), over(b, 0.0)]);
    cross(pl, r, 0.062); cross(pr, l, 0.094);
  });
  const [kl, kr] = holes[5], K = [lean(-0.2), max(kl.y, kr.y) + 0.12, kl.z + 0.1];
  for (const [s, p] of [[-1, kl], [1, kr]]) {
    strap([over(p, 0), over(p, 0.05), K]);
    strap([K, [K[0] + s * 0.17, K[1] + 0.1, K[2] + 0.03], [K[0] + s * 0.36, K[1] + 0.03, K[2] + 0.1], [K[0] + s * 0.4, K[1] - 0.08, K[2] + 0.14], [K[0] + s * 0.26, K[1] - 0.05, K[2] + 0.13], K], 0.034, { up: [0.2 * s, 0.6, 0.7] });
    const end = [[K[0], K[1], K[2]], [K[0] + s * 0.1, K[1] - 0.03, K[2] + 0.14], [K[0] + s * 0.24, K[1] - 0.2, K[2] + 0.28], [K[0] + s * 0.36, K[1] - 0.42, K[2] + 0.36]].map((q, i) => i > 1 ? settle(last, q, 0.05, 10).toArray() : q);
    strap(end, 0.032); const a = V(...end[3]), d = a.clone().sub(V(...end[2])).normalize(); kit.add('Laces', pull, tube([a.toArray(), a.clone().addScaledVector(d, 0.1).toArray()], 0.017, { sides: 10, steps: 1 }));
  }
  kit.add('Laces', lace, put(sphere(0.052, 16, 12), K[0], K[1] + 0.005, K[2] + 0.02, 0, 0, 0, [1.1, 0.8, 1]));

  // The sole: foam with a groove and a color line, a rubber tread below.
  const outline = grow => { const right = [], left = []; for (let i = 0; i <= 40; i++) { const t = -cos(i / 40 * PI), z = lerp(-1.55, 1.62, (t + 1) / 2), w = wide(z) * 1 + 0.02; right.push([lean(z) + w, z + t * grow]); left.unshift([lean(z) - w, z + t * grow]); } return through([...right, ...left].filter((_, i) => i % 2 === 0), 3, true); };
  const layers = (list, part, m, from = 0) => kit.add(part, m, loft(list.map(([y, g]) => { const o = OUT(g); return o.map(([x, z]) => [x, y + rise(z) * (1 - smooth(0.3, 0.5, y) * 0.0), z]); })));
  const base = outline(0), nrm = base.map((p, i) => { const a = base[(i + base.length - 1) % base.length], b = base[(i + 1) % base.length], l = hypot(b[0] - a[0], b[1] - a[1]) || 1; return [(b[1] - a[1]) / l, -(b[0] - a[0]) / l]; }), sign = (() => { let i = 0; base.forEach((p, k) => { if (p[0] > base[i][0]) i = k; }); return nrm[i][0] > 0 ? 1 : -1; })();
  const OUT = g => base.map((p, i) => [p[0] + nrm[i][0] * sign * g, p[1] + nrm[i][1] * sign * g]);
  layers([[0.075, 0.0], [0.075, 0.03], [0.1, 0.055], [0.17, 0.07], [0.215, 0.066], [0.225, 0.052], [0.24, 0.052], [0.25, 0.064], [0.3, 0.06], [0.36, 0.05], [0.395, 0.034], [0.4, 0.01], [0.38, -0.05]], 'Midsole', foam);
  layers([[0.222, 0.04], [0.224, 0.057], [0.241, 0.057], [0.243, 0.04]], 'Midsole', red);
  layers([[0.0, -0.03], [0.0, 0.03], [0.02, 0.05], [0.07, 0.052], [0.08, 0.03]], 'Outsole', gum);
  // Tread blocks under it.
  const under = region(OUT(-0.04)); for (let i = 0; i < 27; i++) for (let j = -4; j <= 4; j++) { const z = lerp(-1.45, 1.5, i / 26), x = j * 0.125 + (i % 2) * 0.03; if (under(x, z) < -0.03 && under(x + 0.05, z) < 0 && under(x - 0.05, z) < 0) kit.add('Outsole', gum, put(slab([[-0.05, -0.035], [0, -0.005], [0.05, -0.035], [0.05, 0.015], [0, 0.045], [-0.05, 0.015]], 0.04, { edge: 0 }), x, rise(z) - 0.012, z, PI / 2)); }
  return kit.at('Mesh upper', 0.5, 0.85, 0.75).at('Lining', 0, 0.8, -1.2).at('Toe guard', 0.4, 0.45, 1.3).at('Heel counter', 0.45, 0.6, -1.1).at('Side stripes', 0.5, 0.7, -0.1).at('Midsole', 0.62, 0.3, 0.6).at('Outsole', 0.6, 0.05, 0.9).at('Tongue', 0, 1.65, -0.35).at('Lace stay', 0.25, 1.0, 0.2).done({ turn: 48, reach: 0.12, detail: 105 });
}
