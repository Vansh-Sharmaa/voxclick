const qs = new URLSearchParams(location.search);
const TOKEN = qs.get('token') || '';
const DIRECT_MODEL = qs.get('model') || '';

const beatEl = document.getElementById('hud-beat');
const sayEl = document.getElementById('hud-say');
let isDark = true;

function waitStage() {
  return new Promise(resolve => {
    const check = () => (window.stage ? resolve(window.stage) : setTimeout(check, 40));
    check();
  });
}

(async () => {
  const stage = await waitStage();
  stage.dark(true);
  stage.source('handmade');

  document.getElementById('bOpen').onclick = () => stage.run(['OPEN']);
  document.getElementById('bGlass').onclick = () => stage.run(['GLASS']);
  document.getElementById('bApart').onclick = () => stage.run(['APART']);
  document.getElementById('bTogether').onclick = () => stage.run(['TOGETHER']);
  document.getElementById('bDark').onclick = () => { isDark = !isDark; stage.dark(isDark); };

  if (DIRECT_MODEL) {
    beatEl.textContent = `3D MODEL · ${DIRECT_MODEL.toUpperCase()}`;
    sayEl.textContent = `Showing ${DIRECT_MODEL}. Drag to orbit, or use Cutaway / Glass / Apart.`;
    stage.run([`TITLE ${DIRECT_MODEL}`, `ADD model main of=${DIRECT_MODEL}`]);
    return;
  }

  if (!TOKEN) return;

  let applied = 0;
  let lastRev = -1;
  async function poll() {
    try {
      const resp = await fetch('/api/state?token=' + encodeURIComponent(TOKEN), { cache: 'no-store' });
      if (!resp.ok) return;
      const st = await resp.json();
      if (st.revision === lastRev) return;
      lastRev = st.revision;
      const beats = st.beats || [];
      const target = Math.min(beats.length, st.applied || 0);
      if (target < applied) {
        stage.clear();
        applied = 0;
      }
      while (applied < target) {
        const b = beats[applied];
        if (b && Array.isArray(b.lines) && b.lines.length) {
          stage.run(b.lines);
        }
        applied++;
      }
      if (target > 0 && beats[target - 1]) {
        beatEl.textContent = `${st.title || '3D LESSON'} · BEAT ${target} / ${beats.length}`;
        sayEl.textContent = beats[target - 1].say || '';
      }
    } catch (_) {}
  }

  poll();
  setInterval(poll, 350);
})();
