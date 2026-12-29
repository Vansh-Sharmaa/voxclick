// How a model someone else made gets presentable: without the floor it stood on, turned so there's something to see, in one piece,
// and with the points the camera needs to come close. Used by model.js.
import * as THREE from './three.module.min.js';

const V = (x = 0, y = 0, z = 0) => new THREE.Vector3(x, y, z);

/// Points on it as it stands now, in `root`'s space: every vertex, or enough of them.
export function surface(root, most = 150000) {
  root.updateMatrixWorld(true);
  const back = root.matrixWorld.clone().invert(), found = [];
  let all = 0;
  root.traverseVisible(o => { if (o.isMesh) all += o.geometry.attributes.position?.count ?? 0; });
  const step = Math.max(1, Math.ceil(all / most));
  root.traverseVisible(o => {
    if (!o.isMesh || !o.geometry.attributes.position) return;
    const place = back.clone().multiply(o.matrixWorld);
    // Something shrunk to nothing isn't there.
    if (Math.abs(place.determinant()) < 1e-18) return;
    for (let i = 0; i < o.geometry.attributes.position.count; i += step) {
      const p = o.getVertexPosition(i, V()).applyMatrix4(place);
      if (Number.isFinite(p.x + p.y + p.z)) found.push(p);
    }
  });
  return found;
}

const ways = [];
for (const x of [-1, -0.5, 0, 0.5, 1]) for (const y of [-1, -0.5, 0, 0.5, 1]) for (const z of [-1, -0.5, 0, 0.5, 1]) if (Math.max(Math.abs(x), Math.abs(y), Math.abs(z)) === 1) ways.push(V(x, y, z).normalize());

/// Its outermost points, a few dozen: enough to frame it.
export function outline(points) {
  const out = new Set();
  for (const way of ways) {
    let best = null, far = -Infinity;
    for (const p of points) { const d = p.x * way.x + p.y * way.y + p.z * way.z; if (d > far) { far = d; best = p; } }
    if (best) out.add(best);
  }
  return [...out];
}

/// Takes away what people put under and around their models: a floor much wider than the thing, a backdrop all around it.
export function trim(root) {
  root.updateMatrixWorld(true);
  const meshes = [];
  root.traverseVisible(o => { if (o.isMesh && !o.isSkinnedMesh) meshes.push({ o, box: new THREE.Box3().setFromObject(o) }); });
  let gone = 0;
  // The biggest first: a backdrop would hide that the floor is a floor.
  meshes.sort((a, b) => b.box.getSize(V()).length() - a.box.getSize(V()).length());
  for (const { o, box } of meshes) {
    const rest = new THREE.Box3();
    meshes.forEach(m => { if (m.o !== o && m.o.visible) rest.union(m.box); });
    if (rest.isEmpty()) continue;
    const a = box.getSize(V()), b = rest.getSize(V());
    const isFloor = a.y < 0.02 * Math.max(a.x, a.z) && a.x > 1.25 * b.x && a.z > 1.25 * b.z && box.max.y < rest.min.y + 0.05 * b.y && b.y > 0.1 * Math.max(b.x, b.z);
    const isBackdrop = a.x > 2.5 * b.x && a.y > 2.5 * b.y && a.z > 2.5 * b.z && box.containsBox(rest);
    if (isFloor || isBackdrop) { o.visible = false; gone++; }
  }
  return gone;
}

/// How to turn a thing of this size for a first look, in radians: `y` around itself, then `x` toward the viewer.
export function turn(size) {
  const long = size.z > 1.5 * size.x, low = size.y / Math.max(1e-9, Math.min(size.x, size.z));
  // Long from front to back, like an animal or a car: from the side. Lying flat, like a guitar on a table or a watch: tipped up.
  return { y: long ? -Math.PI / 4 : 0, x: low < 0.12 ? 1 : low < 0.35 ? 0.55 : 0 };
}

/// What to do with a model's own movement. Turning wheels are nice to see; an engine flying apart isn't.
/// One that only spins as a whole, like on a turntable, stands still: its names would turn away with it, and it can be turned by hand.
/// - Returns: whether it may play, and the moment (0 to 1) when all of it is there and together.
export function movement(root, mixer, length, looks = 24) {
  let isSkinned = false;
  root.traverse(o => { isSkinned ||= !!o.isSkinnedMesh; });
  if (isSkinned) return { plays: true, best: 0 };
  const seen = [], first = new Map();
  let isMoving = false;
  for (let i = 0; i <= looks; i++) {
    mixer.setTime(length * Math.min(i / looks, 0.9999));
    root.updateMatrixWorld(true);
    const box = new THREE.Box3();
    let parts = 0, back = null;
    root.traverseVisible(o => {
      if (o.isMesh && o.morphTargetInfluences?.length) isMoving = true;
      if (o.isMesh && Math.abs(o.matrixWorld.determinant()) >= 1e-18) {
        // Where it is, seen from the first mesh.
        back ??= o.matrixWorld.clone().invert();
        const now = back.clone().multiply(o.matrixWorld).elements, was = first.get(o) ?? first.set(o, now).get(o);
        const most = Math.max(...was.map(Math.abs), 1e-9);
        isMoving ||= now.some((n, k) => Math.abs(n - was[k]) > 1e-3 * most);
      }
      if (!o.isMesh || Math.abs(o.matrixWorld.determinant()) < 1e-18) return;
      parts++;
      box.union(new THREE.Box3().setFromObject(o));
    });
    seen.push({ at: Math.min(i / looks, 0.9999), parts, size: box.isEmpty() ? Infinity : box.getSize(V()).length() });
  }
  const parts = Math.max(...seen.map(s => s.parts)), whole = seen.filter(s => s.parts === parts), least = Math.min(...whole.map(s => s.size));
  const best = whole.find(s => s.size <= least * 1.01);
  return { plays: isMoving && seen.every(s => s.parts === parts && s.size < least * 1.25), best: best.at };
}
