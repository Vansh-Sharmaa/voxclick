const NATIVE_HOST_NAME = "com.voxclick.browser";
const RECONNECT_BASE_MS = 1000;
const RECONNECT_MAX_MS = 15000;

let nativePort = null;
let reconnectAttempt = 0;
let reconnectTimer = null;

function connectNative() {
  if (nativePort) return;
  try {
    nativePort = chrome.runtime.connectNative(NATIVE_HOST_NAME);
  } catch (err) {
    scheduleReconnect();
    return;
  }

  reconnectAttempt = 0;

  nativePort.onMessage.addListener((message) => {
    handleNativeMessage(message).catch((err) => {
      sendReply(message && message.id, false, null, String(err && err.message ? err.message : err));
    });
  });

  nativePort.onDisconnect.addListener(() => {
    nativePort = null;
    scheduleReconnect();
  });
}

function scheduleReconnect() {
  if (reconnectTimer !== null) return;
  const delay = Math.min(RECONNECT_MAX_MS, RECONNECT_BASE_MS * Math.pow(2, reconnectAttempt));
  reconnectAttempt = Math.min(reconnectAttempt + 1, 6);
  reconnectTimer = setTimeout(() => {
    reconnectTimer = null;
    connectNative();
  }, delay);
}

function sendReply(id, ok, result, error) {
  if (!nativePort) return;
  const payload = { id: id ?? null, ok: Boolean(ok) };
  if (ok) {
    payload.result = result ?? null;
  } else {
    payload.error = error || "unknown error";
  }
  try {
    nativePort.postMessage(payload);
  } catch (_err) {
    nativePort = null;
    scheduleReconnect();
  }
}

async function resolveTargetTabId(params) {
  if (params && typeof params.tabId === "number") {
    return params.tabId;
  }
  const tabs = await chrome.tabs.query({ active: true, lastFocusedWindow: true });
  if (tabs && tabs.length > 0 && typeof tabs[0].id === "number") {
    return tabs[0].id;
  }
  const anyActive = await chrome.tabs.query({ active: true });
  if (anyActive && anyActive.length > 0 && typeof anyActive[0].id === "number") {
    return anyActive[0].id;
  }
  throw new Error("no active tab found");
}

async function sendToContentScript(tabId, action, params) {
  try {
    return await chrome.tabs.sendMessage(tabId, { action, params: params || {} });
  } catch (_err) {
    // Content script may not be injected yet on pre-existing tabs.
    await chrome.scripting.executeScript({
      target: { tabId },
      files: ["content.js"],
    });
    return await chrome.tabs.sendMessage(tabId, { action, params: params || {} });
  }
}

async function handleListTabs() {
  const tabs = await chrome.tabs.query({});
  return tabs.map((t) => ({
    id: t.id,
    windowId: t.windowId,
    active: Boolean(t.active),
    title: t.title || "",
    url: t.url || "",
    status: t.status || "",
  }));
}

async function handleNativeMessage(message) {
  if (!message || typeof message !== "object") return;
  const { id, action, params } = message;

  try {
    let result;
    switch (action) {
      case "ping":
        result = { pong: true };
        break;
      case "list_tabs":
        result = await handleListTabs();
        break;
      case "open_tab": {
        const url = params && typeof params.url === "string" ? params.url.trim() : "";
        if (!url) throw new Error("url is required");
        const active = !params || params.active !== false;
        const tab = await chrome.tabs.create({ url, active });
        result = {
          id: tab.id,
          windowId: tab.windowId,
          active: Boolean(tab.active),
          url: tab.url || url,
          title: tab.title || "",
        };
        break;
      }
      case "focus_tab": {
        const tabId = await resolveTargetTabId(params);
        const tab = await chrome.tabs.update(tabId, { active: true });
        if (tab && typeof tab.windowId === "number") {
          await chrome.windows.update(tab.windowId, { focused: true });
        }
        result = {
          focused: true,
          id: tabId,
          title: (tab && tab.title) || "",
          url: (tab && tab.url) || "",
        };
        break;
      }
      case "navigate": {
        const url = params && typeof params.url === "string" ? params.url.trim() : "";
        if (!url) throw new Error("url is required");
        const tabId = await resolveTargetTabId(params);
        const tab = await chrome.tabs.update(tabId, { url });
        result = {
          navigated: true,
          id: tabId,
          url: (tab && tab.url) || url,
        };
        break;
      }
      case "read_page":
      case "click_selector":
      case "type_selector":
      case "select_option":
      case "scroll":
      case "extract": {
        const tabId = await resolveTargetTabId(params);
        const resp = await sendToContentScript(tabId, action, params);
        if (!resp || resp.ok === false) {
          throw new Error((resp && resp.error) || `${action} failed`);
        }
        result = resp.result;
        break;
      }
      case "screenshot": {
        const tabId = await resolveTargetTabId(params);
        let tab = await chrome.tabs.get(tabId);
        if (tab && tab.active === false) {
          tab = (await chrome.tabs.update(tabId, { active: true })) || tab;
        }
        const format = params && params.format === "jpeg" ? "jpeg" : "png";
        const dataUrl = await chrome.tabs.captureVisibleTab(tab.windowId, { format });
        result = {
          dataUrl,
          tabId,
          title: (tab && tab.title) || "",
          url: (tab && tab.url) || "",
          format,
        };
        break;
      }
      default:
        throw new Error(`unsupported action: ${String(action)}`);
    }
    sendReply(id, true, result, null);
  } catch (err) {
    sendReply(id, false, null, String(err && err.message ? err.message : err));
  }
}

chrome.runtime.onMessage.addListener((message, _sender, sendResponse) => {
  if (!message || typeof message !== "object") return false;
  if (message.type === "get_status") {
    sendResponse({ connected: Boolean(nativePort), extensionId: chrome.runtime.id });
    return false;
  }
  if (message.type === "reconnect") {
    if (!nativePort) {
      reconnectAttempt = 0;
      connectNative();
    }
    sendResponse({ connected: Boolean(nativePort) });
    return false;
  }
  return false;
});

chrome.runtime.onStartup.addListener(connectNative);
chrome.runtime.onInstalled.addListener(connectNative);
connectNative();
