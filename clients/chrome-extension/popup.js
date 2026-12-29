async function refreshStatus() {
  const statusDot = document.getElementById("statusDot");
  const statusText = document.getElementById("statusText");
  const tabTitle = document.getElementById("tabTitle");
  const extId = document.getElementById("extId");

  extId.textContent = chrome.runtime.id || "unknown";

  try {
    const status = await chrome.runtime.sendMessage({ type: "get_status" });
    const connected = Boolean(status && status.connected);
    statusDot.classList.toggle("ok", connected);
    statusText.textContent = connected ? "Connected" : "Disconnected";
  } catch {
    statusDot.classList.remove("ok");
    statusText.textContent = "Disconnected";
  }

  try {
    const tabs = await chrome.tabs.query({ active: true, lastFocusedWindow: true });
    if (tabs && tabs[0]) {
      tabTitle.textContent = tabs[0].title || tabs[0].url || "Untitled";
    }
  } catch {
    tabTitle.textContent = "Unavailable";
  }
}

document.getElementById("copyBtn").addEventListener("click", async () => {
  const id = chrome.runtime.id || "";
  if (!id) return;
  try {
    await navigator.clipboard.writeText(id);
    const btn = document.getElementById("copyBtn");
    btn.textContent = "Copied!";
    setTimeout(() => {
      btn.textContent = "Copy ID";
    }, 1200);
  } catch {
    // Ignore clipboard permission failures.
  }
});

document.getElementById("reconnectBtn").addEventListener("click", async () => {
  try {
    await chrome.runtime.sendMessage({ type: "reconnect" });
  } catch {
    // Ignore.
  }
  setTimeout(refreshStatus, 250);
});

refreshStatus();
