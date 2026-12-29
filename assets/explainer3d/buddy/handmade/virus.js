// The coronavirus: a ball of fat with a crown of spikes, opened at one side to show the genetic material inside.
import { Kit, THREE, V, PI, TAU, abs, max, min, sin, cos, sqrt, hypot, carve, panel, limb, ball, egg, smin, lathe, put, tube, sphere, noise, mix, rgb, tint, smooth, dice, matte, paint, grain, clamp } from './sculpt.js';

export default function build() {
  const kit = new Kit(), chance = dice(11), R = 1.12, HOLE = V(0.5, 0.42, 0.76).normalize();
  const fat = grain(matte(0xffffff, 0.62), { kind: 'beads', size: 0.05, depth: 0.6, stain: 0x8f8a96 }), fatInside = grain(matte(0x7a4a55, 0.8), { kind: 'beads', size: 0.05, depth: 0.5, stain: 0x8a7a80 });
  const spike = matte(0xffffff, 0.5), m = matte(0xd98a2b, 0.55), e = matte(0xe8c93a, 0.5), rna = matte(0xffffff, 0.5);
  // How far from the hole's rim: negative where the skin stays.
  const angle = (x, y, z) => { const l = hypot(x, y, z); return (0.66 - Math.acos(clamp((x * HOLE.x + y * HOLE.y + z * HOLE.z) / l, -1, 1))) * l; };

  const skin = new THREE.SphereGeometry(R, 112, 64), p = skin.attributes.position, n = skin.attributes.normal;
  for (let i = 0; i < p.count; i++) { const x = p.getX(i) / R, y = p.getY(i) / R, z = p.getZ(i) / R, r = R + 0.022 * noise(x * 3, y * 3, z * 3) + 0.01 * noise(x * 9, y * 9, z * 9); p.setXYZ(i, x * r, y * r, z * r); n.setXYZ(i, x, y, z); }
  kit.add('Membrane', fat, tint(panel(skin, angle, { edge: 0.03, thick: 0.1 }), (x, y, z) => { const l = hypot(x, y, z), t = 0.5 + 0.5 * noise(x * 2.2, y * 2.2, z * 2.2); return l < R - 0.055 ? rgb(0x9a5a62) : mix(rgb(0x7d828c), rgb(0x9c98a4), t); }));
  const lining = put(new THREE.SphereGeometry(R - 0.1, 64, 40), 0, 0, 0, 0, 0, 0); lining.index.array.reverse(); for (let i = 0; i < lining.attributes.normal.array.length; i++) lining.attributes.normal.array[i] *= -1; kit.add('Membrane', fatInside, lining);

  // One spike: a stalk and a head of three lobes, like a clover.
  const lobe = (x, y, z, k) => { const a = k * TAU / 3, c = cos(a), s = sin(a), u = x * c + z * s, w = -x * s + z * c; return smin(egg(u, y, w, 0.052, 0.4, 0.012, 0.055, 0.066, 0.05), egg(u, y, w, 0.03, 0.3, -0.012, 0.036, 0.085, 0.034), 0.035); };
  const club = carve((x, y, z) => { const stalk = limb(x, y, z, 0, -0.04, 0, 0, 0.26, 0, 0.026, 0.03); return smin(stalk, smin(lobe(x, y, z, 0), smin(lobe(x, y, z, 1), lobe(x, y, z, 2), 0.02), 0.02), 0.03); }, { from: [-0.13, -0.06, -0.13], to: [0.13, 0.49, 0.13], cell: 0.0212, color: (x, y, z) => mix(rgb(0x7a1420), rgb(0xc5202c), smooth(0.05, 0.4, y + 0.1 * noise(x * 20, y * 20, z * 20))) });
  const q = new THREE.Quaternion(), spots = [], stand = (g, d, lift, lean = 0, size = 1) => { const way = d.clone().add(V(chance() - 0.5, chance() - 0.5, chance() - 0.5).multiplyScalar(lean)).normalize(); q.setFromUnitVectors(V(0, 1, 0), way).multiply(new THREE.Quaternion().setFromAxisAngle(V(0, 1, 0), chance() * TAU)); return g.clone().applyMatrix4(new THREE.Matrix4().compose(d.clone().multiplyScalar(lift), q, V(size, size, size))); };
  const N = 62; for (let i = 0; i < N; i++) { const y = 1 - (i + 0.5) * 2 / N, r = sqrt(1 - y * y), a = i * 2.39996 + 0.25 * chance(), d = V(cos(a) * r, y, sin(a) * r).add(V(chance() - 0.5, chance() - 0.5, chance() - 0.5).multiplyScalar(0.14)).normalize(); if (angle(d.x, d.y, d.z) > -0.13) continue; spots.push(d); kit.add('Spikes', spike, stand(club, d, R, 0.35, 0.92 + chance() * 0.2)); }

  // Between them, the small proteins that hold the ball together.
  const lump = put(sphere(0.034, 10, 7), 0, 0.018, 0), five = Array.from({ length: 5 }, (_, i) => put(sphere(0.02, 8, 6), cos(i / 5 * TAU) * 0.026, 0.018, sin(i / 5 * TAU) * 0.026));
  let small = 0; for (let i = 0; i < 420; i++) { const y = 1 - (i + 0.5) * 2 / 420, r = sqrt(1 - y * y), a = i * 2.39996, d = V(cos(a) * r, y, sin(a) * r).add(V(chance() - 0.5, chance() - 0.5, chance() - 0.5).multiplyScalar(0.1)).normalize(); if (angle(d.x, d.y, d.z) > -0.07 || spots.some(s => s.distanceTo(d) < 0.075)) continue; small++; if (small % 13 === 0) kit.add('Envelope proteins', e, five.map(g => { const s = q.setFromUnitVectors(V(0, 1, 0), d); return g.clone().applyMatrix4(new THREE.Matrix4().compose(d.clone().multiplyScalar(R), s, V(1, 1, 1))); })); else if (chance() < 0.75) kit.add('Membrane proteins', m, stand(lump, d, R, 0, 0.75 + chance() * 0.5)); }

  // Inside: one long strand, wound up, with proteins sitting on it like beads.
  const strand = Array.from({ length: 150 }, (_, i) => { const t = i / 149, a = t * TAU * 11, y = 1 - 2 * t, r = sqrt(max(0, 1 - y * y)), w = 0.72 + 0.1 * sin(t * 90) + 0.06 * noise(t * 30, 1, 2); return [cos(a) * r * w, y * w, sin(a) * r * w]; });
  const beads = matte(0xffffff, 0.5), c = new THREE.CatmullRomCurve3(strand.map(s => V(...s))), count = 330, bead = sphere(0.05, 8, 6);
  kit.add('Genetic material (RNA)', rna, tint(tube(strand, 0.017, { sides: 6, steps: 3 }), () => rgb(0x8fd0ff)));
  for (let i = 0; i < count; i++) { const d = c.getPointAt((i + 0.5) / count), out = d.clone().normalize(), z = d.dot(HOLE); if (z < -0.5) continue; kit.add('Nucleoproteins', beads, tint(put(bead.clone(), d.x - out.x * 0.02, d.y - out.y * 0.02, d.z - out.z * 0.02, i, i * 2, 0, 0.85 + 0.3 * chance()), () => mix(rgb(0x3b4fb0), rgb(0x6a4ac0), (i % 7) / 7))); }
  return kit.at('Membrane', -0.5, 0.3, 1).at('Spikes', -0.9, 1, 0.8).at('Genetic material (RNA)', 0.4, 0.3, 0.7).at('Nucleoproteins', 0.3, 0.4, 0.7).done({ reach: 0.14, detail: 90 });
}
