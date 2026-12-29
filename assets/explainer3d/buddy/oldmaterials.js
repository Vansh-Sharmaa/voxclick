// Many models people made before 2022 describe their surfaces the old way (glTF's "specular-glossiness"), which Three.js no longer
// reads: they'd come out as plain dark metal. This turns the old description into the usual one, closely enough.
import * as THREE from './three.module.min.js';

const NAME = 'KHR_materials_pbrSpecularGlossiness';

/// How much of a metal it is. A metal only reflects; what has a color of its own underneath is paint, plastic or bone, however shiny.
export function metalness(diffuse, specular) {
  return Math.min(1, Math.max(0, (Math.max(...specular) - 1.5 * Math.max(...diffuse) - 0.1) / 0.3));
}

/// For GLTFLoader.register.
export const oldMaterials = parser => ({
  name: NAME,
  extendMaterialParams(index, params) {
    const old = parser.json.materials[index].extensions?.[NAME];
    if (!old) return Promise.resolve();
    const [r, g, b, a] = old.diffuseFactor ?? [1, 1, 1, 1], specular = old.specularFactor ?? [1, 1, 1], gloss = old.glossinessFactor ?? 1;
    const jobs = [];
    params.color = new THREE.Color().setRGB(r, g, b, THREE.LinearSRGBColorSpace);
    params.opacity = a ?? 1;
    if (old.diffuseTexture) jobs.push(parser.assignTexture(params, 'map', old.diffuseTexture, THREE.SRGBColorSpace));
    if (old.specularGlossinessTexture) {
      // How shiny each spot is sits in the picture's alpha: worked out from there, pixel by pixel.
      const picture = {};
      jobs.push(parser.assignTexture(picture, 'map', old.specularGlossinessTexture, THREE.SRGBColorSpace).then(() => {
        const made = picture.map && roughAndMetal(picture.map, specular, gloss);
        params.metalness = made ? 1 : 0;
        params.roughness = made ? 1 : 0.7;
        if (made) params.metalnessMap = params.roughnessMap = made;
      }));
    } else {
      params.metalness = old.diffuseTexture ? 0 : metalness([r, g, b], specular);
      params.roughness = Math.max(1 - gloss, params.metalness > 0.5 ? 0.1 : 0.3);
      // A dark metal: its color is in the reflection.
      if (params.metalness > 0.5) params.color.setRGB(...specular, THREE.LinearSRGBColorSpace);
    }
    return Promise.all(jobs);
  },
});

/// A picture with roughness in green and metalness in blue, as Three.js wants it, from one with the reflected color and the gloss.
function roughAndMetal(texture, specular, gloss) {
  const image = texture.image, most = 1024;
  if (!image?.width) return null;
  const scale = Math.min(1, most / Math.max(image.width, image.height)), w = Math.max(1, Math.round(image.width * scale)), h = Math.max(1, Math.round(image.height * scale));
  const canvas = document.createElement('canvas');
  [canvas.width, canvas.height] = [w, h];
  const context = canvas.getContext('2d', { willReadFrequently: true });
  context.drawImage(image, 0, 0, w, h);
  const pixels = context.getImageData(0, 0, w, h), d = pixels.data;
  for (let i = 0; i < d.length; i += 4) {
    const bright = Math.max(d[i] * specular[0], d[i + 1] * specular[1], d[i + 2] * specular[2]) / 255;
    // From screen values to light. Reflecting more than a fifth is metal; what's between is worn paint, dust, edges.
    const light = bright ** 2.2;
    d[i + 1] = 255 - d[i + 3] * gloss;
    d[i + 2] = 255 * Math.min(1, Math.max(0, (light - 0.08) / 0.17));
    d[i] = 0;
    d[i + 3] = 255;
  }
  context.putImageData(pixels, 0, 0);
  const made = new THREE.CanvasTexture(canvas);
  Object.assign(made, { flipY: false, wrapS: texture.wrapS, wrapT: texture.wrapT, channel: texture.channel, colorSpace: THREE.NoColorSpace });
  made.offset.copy(texture.offset); made.repeat.copy(texture.repeat); made.rotation = texture.rotation;
  return made;
}
