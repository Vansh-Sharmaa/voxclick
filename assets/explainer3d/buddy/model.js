// "ADD model mask of=iron man mask": a real object. Either one made by hand (handmade.js) or one from a library of models people made,
// which arrives as a .glb from the app. The usual choice, "best", takes the one made by hand if there is one.
import * as THREE from './three.module.min.js';
import { GLTFLoader } from './GLTFLoader.js';
import { RoomEnvironment } from './RoomEnvironment.js';
import { handmade } from './handmade.js';
import { oldMaterials } from './oldmaterials.js';
import { surface, outline, trim, turn, movement } from './pose.js';
import { packed } from './packed.js';

/// How big a model is on the stage: its longest side.
export const TALL = 4.2;
const shelf = new Map();
let source = 'off', room = null;

export function setSource(name) {
  if (name !== source) shelf.clear();
  source = name;
}

/// Light from all around, so that metal looks like metal. Made once.
export function prepare(renderer) {
  const maker = new THREE.PMREMGenerator(renderer);
  room = maker.fromScene(new RoomEnvironment(), 0.04).texture;
  maker.dispose();
}

/// A model from outside, ready to be shown: only the thing, in one piece, turned the right way. It keeps moving if that's nice to see.
function present(scene, clips) {
  const inner = new THREE.Group(), object = new THREE.Group();
  inner.add(scene);
  object.add(inner);
  trim(scene);
  let mixer = null;
  if (clips.length && clips[0].duration > 0) {
    mixer = new THREE.AnimationMixer(scene);
    mixer.clipAction(clips[0]).play();
    const { plays, best } = movement(scene, mixer, clips[0].duration);
    mixer.setTime(best * clips[0].duration);
    if (!plays) mixer = null;
  }
  const size = new THREE.Box3().setFromPoints(surface(scene)).getSize(new THREE.Vector3()), way = turn(size);
  [inner.rotation.y, object.rotation.x] = [way.y, way.x];
  scene.traverse(o => {
    if (!o.isSkinnedMesh) return;
    // Where its bones hold it, not where it was drawn.
    o.frustumCulled = false;
    const box = new THREE.Box3(), p = new THREE.Vector3();
    for (let i = 0; i < o.geometry.attributes.position.count; i += 7) box.expandByPoint(o.getVertexPosition(i, p));
    o.geometry.boundingBox = box;
  });
  const holder = new THREE.Group();
  holder.add(object);
  return { object: holder, mixer };
}

/// The stage is lit for comic colors. White paint made for a dim room would glow in it and lose its shape, so it takes less of the light.
function calm(object) {
  const seen = new Set();
  object.traverse(o => [o.material].flat().filter(m => m?.isMeshStandardMaterial && !seen.has(m)).forEach(m => {
    seen.add(m);
    // Bare white, never painted: grey, or it's lost on the light paper.
    const isBare = !m.map && !m.vertexColors && Math.min(m.color.r, m.color.g, m.color.b) > 0.75;
    m.color.multiplyScalar(isBare ? 0.32 : 0.62 + 0.3 * m.metalness);
    m.envMapIntensity = 0.5 + 0.4 * m.metalness;
    if (m.emissiveMap && m.emissiveMap.source === m.map?.source) m.emissiveIntensity *= 0.3;  // its colors, lit a second time
  }));
}

/// Gives its materials the light of the room.
function dress(object) {
  object.traverse(o => { for (const m of [o.material].flat().filter(Boolean)) if (m.isMeshStandardMaterial) { m.envMap = room; m.envMapIntensity = 0.8; } });
}

/// Its longest side is TALL, its middle at 0,0,0.
function fit(object) {
  const box = new THREE.Box3().setFromObject(object), size = box.getSize(new THREE.Vector3()), middle = box.getCenter(new THREE.Vector3());
  const holder = new THREE.Group(), scale = TALL / (Math.max(size.x, size.y, size.z) || 1);
  object.position.sub(middle);
  holder.add(object);
  holder.scale.setScalar(scale);
  object.traverse(o => { if (o.isLight || o.isCamera) o.visible = false; });
  dress(object);
  const outside = new THREE.Group();
  outside.add(holder);
  return outside;
}

async function fetchModel(name) {
  if (source === 'off') throw new Error('models are off');
  if (source === 'handmade' || source === 'best') {
    const made = handmade(name);
    if (made) {
      const fitted = fit(made);
      return { object: fitted, points: outline(surface(fitted)), credit: '' };
    }
    if (source === 'handmade') throw new Error('not made yet');
  }
  const answer = await fetch(`model.glb?of=${encodeURIComponent(name)}`);
  if (!answer.ok) throw new Error('no model');
  const gltf = await new GLTFLoader().register(oldMaterials).parseAsync(await answer.arrayBuffer(), '');
  const { object, mixer } = present(gltf.scene, gltf.animations);
  const fitted = fit(object);
  calm(fitted);
  return { object: fitted, mixer, points: outline(surface(fitted)), credit: decodeURIComponent(answer.headers.get('X-Credit') ?? ''), id: answer.headers.get('X-Id') ?? '', parts: packed[answer.headers.get('X-Id')] ?? null };
}

/// The model of a thing: at once if it was here before, or null. `news` hears when that changes: 'here' (ask again) or 'missing'.
export function get(name, news) {
  const key = name.toLowerCase().trim(), have = shelf.get(key);
  if (have?.object) return have;
  const entry = have ?? { waiting: new Set() };
  entry.waiting.add(news);
  if (!have) {
    entry.tell = what => [...entry.waiting].forEach(hear => hear(what));
    shelf.set(key, entry);
    fetchModel(name).then(made => {
      Object.assign(entry, made);
      entry.tell('here');
    }).catch(() => {
      if (shelf.get(key) === entry) shelf.delete(key);
      entry.tell('missing');
    }).finally(() => entry.waiting.clear());
  }
  return null;
}
