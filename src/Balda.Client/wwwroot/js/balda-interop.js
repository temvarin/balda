// Thin ES module for browser APIs Blazor C# cannot invoke directly.

const lightDismissBound = new WeakSet();

export function showModalDialog(dialogEl) {
  if (!dialogEl) return;
  if (!dialogEl.open) {
    dialogEl.showModal();
  }
  bindSafariClosedByFallback(dialogEl);
}

export function closeDialog(dialogEl) {
  if (!dialogEl) return;
  if (dialogEl.open) {
    dialogEl.close();
  }
  dialogEl.returnValue = "";
}

function bindSafariClosedByFallback(dialog) {
  if ("closedBy" in HTMLDialogElement.prototype) return;
  if (lightDismissBound.has(dialog)) return;
  if (dialog.getAttribute("closedby") !== "any") return;

  lightDismissBound.add(dialog);
  let pressedOutside = false;

  const isOutside = (e) => {
    const r = dialog.getBoundingClientRect();
    return e.clientX < r.left || e.clientX > r.right || e.clientY < r.top || e.clientY > r.bottom;
  };

  dialog.addEventListener("pointerdown", (e) => {
    pressedOutside = isOutside(e);
  });
  dialog.addEventListener("pointerup", (e) => {
    if (pressedOutside && isOutside(e)) {
      dialog.close();
    }
  });
}

// Theme toggle synced with <meta name="color-scheme"> and cross-tab storage event
export function getColorSchemePreference() {
  try {
    const saved = localStorage.getItem("color-scheme");
    if (saved === "light" || saved === "dark") return saved;
  } catch (_) { /* ignore */ }
  return "system";
}

export function setColorSchemePreference(pref) {
  const meta = document.querySelector('meta[name="color-scheme"]');
  try {
    if (pref === "light" || pref === "dark") {
      localStorage.setItem("color-scheme", pref);
      if (meta) meta.content = pref;
    } else {
      localStorage.removeItem("color-scheme");
      if (meta) meta.content = "light dark";
    }
  } catch (_) {
    if (meta) meta.content = pref === "light" || pref === "dark" ? pref : "light dark";
  }
}

export function bindStorageThemeSync() {
  window.addEventListener("storage", (e) => {
    if (e.key !== "color-scheme") return;
    const meta = document.querySelector('meta[name="color-scheme"]');
    if (!meta) return;
    meta.content = e.newValue === "light" || e.newValue === "dark" ? e.newValue : "light dark";
  });
}

// Pointer drag-to-trace on .balda-grid (fires Blazor callback only when cell changes)
const boardHandlers = new WeakMap();

export function attachBoardPointerTracing(gridEl, dotNetRef) {
  if (!gridEl) return;
  detachBoardPointerTracing(gridEl);

  let tracing = false;
  let lastKey = null;

  const hitTestCell = (clientX, clientY) => {
    const target = document.elementFromPoint(clientX, clientY);
    const cellEl = target && target.closest ? target.closest("[data-cell]") : null;
    if (!cellEl || !gridEl.contains(cellEl)) return null;
    const key = cellEl.getAttribute("data-cell");
    if (!key) return null;
    const parts = key.split(",");
    if (parts.length !== 2) return null;
    return { key, row: Number(parts[0]), col: Number(parts[1]) };
  };

  const onPointerDown = (e) => {
    if (e.button !== 0 && e.pointerType === "mouse") return;
    const hit = hitTestCell(e.clientX, e.clientY);
    if (!hit) return;
    tracing = true;
    lastKey = hit.key;
    try {
      gridEl.setPointerCapture(e.pointerId);
    } catch (_) { /* ignore */ }
    dotNetRef.invokeMethodAsync("OnPointerCellDown", hit.row, hit.col);
  };

  const onPointerMove = (e) => {
    if (!tracing) return;
    const hit = hitTestCell(e.clientX, e.clientY);
    if (!hit || hit.key === lastKey) return;
    lastKey = hit.key;
    dotNetRef.invokeMethodAsync("OnPointerCellEnter", hit.row, hit.col);
  };

  const endTrace = () => {
    if (!tracing) return;
    tracing = false;
    lastKey = null;
    dotNetRef.invokeMethodAsync("OnPointerTraceEnd");
  };

  gridEl.addEventListener("pointerdown", onPointerDown);
  gridEl.addEventListener("pointermove", onPointerMove);
  gridEl.addEventListener("pointerup", endTrace);
  gridEl.addEventListener("pointercancel", endTrace);

  boardHandlers.set(gridEl, { onPointerDown, onPointerMove, endTrace });
}

export function detachBoardPointerTracing(gridEl) {
  const h = boardHandlers.get(gridEl);
  if (!h) return;
  gridEl.removeEventListener("pointerdown", h.onPointerDown);
  gridEl.removeEventListener("pointermove", h.onPointerMove);
  gridEl.removeEventListener("pointerup", h.endTrace);
  gridEl.removeEventListener("pointercancel", h.endTrace);
  boardHandlers.delete(gridEl);
}

// Measure grid cell geometry accurately for Clean Track gap-only bridge placement
export function measureGridMetrics(gridEl) {
  if (!gridEl) return null;
  const styles = getComputedStyle(gridEl);
  const gap = parseFloat(styles.columnGap) || 6;
  const rect = gridEl.getBoundingClientRect();
  return { width: rect.width, height: rect.height, gap };
}

// Mobile wake & online resync
let resumeCleanup = null;
export function attachResumeListener(dotNetRef) {
  detachResumeListener();
  const onResume = () => {
    if (document.visibilityState === "visible") {
      dotNetRef.invokeMethodAsync("OnAppResumed");
    }
  };
  document.addEventListener("visibilitychange", onResume);
  window.addEventListener("online", onResume);
  resumeCleanup = () => {
    document.removeEventListener("visibilitychange", onResume);
    window.removeEventListener("online", onResume);
  };
}

export function detachResumeListener() {
  if (resumeCleanup) {
    resumeCleanup();
    resumeCleanup = null;
  }
}

// Accessible announcements (ariaNotify with aria-live fallback)
export function announce(message) {
  if (!message) return;
  if (typeof document.ariaNotify === "function") {
    try {
      document.ariaNotify(message);
      return;
    } catch (_) { /* fall back */ }
  }
  const el = document.getElementById("sr-announcer");
  if (!el) return;
  el.textContent = "";
  requestAnimationFrame(() => {
    el.textContent = message;
  });
}

// Web Push helpers
export function getPushEnvironment() {
  const ua = navigator.userAgent || "";
  const isIos = /iPad|iPhone|iPod/.test(ua) || (navigator.platform === "MacIntel" && navigator.maxTouchPoints > 1);
  const isStandalone = window.matchMedia("(display-mode: standalone)").matches || window.navigator.standalone === true;
  const supported = "serviceWorker" in navigator && "PushManager" in window && "Notification" in window;
  return { supported, isIos, isStandalone, permission: supported ? Notification.permission : "unsupported" };
}

export async function getExistingPushEndpoint() {
  if (!("serviceWorker" in navigator) || !("PushManager" in window)) return null;
  const reg = await navigator.serviceWorker.ready;
  const sub = await reg.pushManager.getSubscription();
  return sub ? sub.endpoint : null;
}

export async function subscribeWebPush(vapidPublicKey) {
  const permission = await Notification.requestPermission();
  if (permission !== "granted") {
    return null;
  }
  const reg = await navigator.serviceWorker.ready;
  let sub = await reg.pushManager.getSubscription();
  if (!sub) {
    sub = await reg.pushManager.subscribe({
      userVisibleOnly: true,
      applicationServerKey: urlBase64ToUint8Array(vapidPublicKey)
    });
  }
  const json = sub.toJSON();
  return {
    endpoint: sub.endpoint,
    p256dh: (json.keys && json.keys.p256dh) || "",
    auth: (json.keys && json.keys.auth) || ""
  };
}

export async function unsubscribeWebPush() {
  if (!("serviceWorker" in navigator) || !("PushManager" in window)) return null;
  const reg = await navigator.serviceWorker.ready;
  const sub = await reg.pushManager.getSubscription();
  if (!sub) return null;
  const endpoint = sub.endpoint;
  await sub.unsubscribe();
  return endpoint;
}

function urlBase64ToUint8Array(base64String) {
  const padding = "=".repeat((4 - (base64String.length % 4)) % 4);
  const base64 = (base64String + padding).replace(/-/g, "+").replace(/_/g, "/");
  const raw = atob(base64);
  const out = new Uint8Array(raw.length);
  for (let i = 0; i < raw.length; i++) {
    out[i] = raw.charCodeAt(i);
  }
  return out;
}

// Chat helpers (scroll-to-bottom, IME-safe Enter-to-submit, last-read tracking)
const chatKeyHandlers = new WeakMap();

export function scrollToBottom(el) {
  if (!el) return;
  requestAnimationFrame(() => {
    el.scrollTop = el.scrollHeight;
  });
}

export function attachChatEnterSubmit(textareaEl, dotNetRef) {
  if (!textareaEl) return;
  detachChatEnterSubmit(textareaEl);

  const onKeyDown = (event) => {
    // Only intercept hardware/desktop Enter; coarse mobile keyboards keep newline + explicit Send button.
    if (window.matchMedia("(pointer: coarse)").matches) return;
    if (event.key === "Enter" && !event.shiftKey) {
      event.preventDefault();
      // Guard IME composition (including Safari WebKit bug 165004 keyCode === 229 fallback).
      if (event.isComposing || event.keyCode === 229) {
        return;
      }
      dotNetRef.invokeMethodAsync("OnEnterPressed");
    }
  };

  textareaEl.addEventListener("keydown", onKeyDown);
  chatKeyHandlers.set(textareaEl, onKeyDown);
}

export function detachChatEnterSubmit(textareaEl) {
  const handler = chatKeyHandlers.get(textareaEl);
  if (!handler) return;
  textareaEl.removeEventListener("keydown", handler);
  chatKeyHandlers.delete(textareaEl);
}

export function getLastReadChatId(gameId, viewerSlot) {
  try {
    return localStorage.getItem(`balda-chat-read:${gameId}:${viewerSlot}`);
  } catch (_) {
    return null;
  }
}

export function setLastReadChatId(gameId, viewerSlot, messageId) {
  try {
    localStorage.setItem(`balda-chat-read:${gameId}:${viewerSlot}`, messageId);
  } catch (_) { /* ignore */ }
}
