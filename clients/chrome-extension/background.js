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
      case "read_page":
      case "click_selector":
      case "type_selector":
      case "scroll": {
        const tabId = await resolveTargetTabId(params);
        const resp = await sendToContentScript(tabId, action, params);
        if (!resp || resp.ok === false) {
          throw new Error((resp && resp.error) || `${action} failed`);
        }
        result = resp.result;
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

chrome.runtime.onStartup.addListener(connectNative);
chrome.runtime.onInstalled.addListener(connectNative);
connectNative();
