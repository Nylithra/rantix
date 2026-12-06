// rantix tarayıcı eklentisi
// - Bilgisayardaki rantix'e (yalnızca 127.0.0.1) WebSocket ile bağlanır; ilk mesajda gizli anahtarı yollar.
// - Ses çıkaran ve YouTube sekmelerini bildirir (başka sitelerin adresini göremez: yalnızca YouTube izni var).
// - Çalan YouTube videosunun "sıradaki" önerilerini, senin oturumunla açılan izleme sayfasından okuyup yollar.
// - rantix "şu sekmeyi şu adrese götür" deyince sekmeyi öne getirmeden adresini değiştirir.

let ws = null;
let cfg = null;
let backoff = 1000;
const related = new Map();   // tabId -> { videoId, items }
const scanned = new Map();   // tabId -> videoId (aynı videoyu tekrar tarama)

async function config() {
  if (!cfg) cfg = await (await fetch(chrome.runtime.getURL("config.json"))).json();
  return cfg;
}

function browserName() {
  const ua = navigator.userAgent;
  if (/OPR\/|Opera/.test(ua)) return "Opera";
  if (/Edg\//.test(ua)) return "Edge";
  if (/Vivaldi/.test(ua)) return "Vivaldi";
  if (navigator.brave) return "Brave";
  return "Chrome";
}

function send(o) {
  if (ws && ws.readyState === WebSocket.OPEN) ws.send(JSON.stringify(o));
}

async function connect() {
  if (ws && (ws.readyState === WebSocket.CONNECTING || ws.readyState === WebSocket.OPEN)) return;
  let c;
  try { c = await config(); } catch { return; }
  const sock = new WebSocket(`ws://127.0.0.1:${c.port}`);
  ws = sock;
  sock.onopen = () => sock.send(JSON.stringify({ type: "hello", token: c.token, browser: browserName() }));
  sock.onmessage = async (e) => {
    let m;
    try { m = JSON.parse(e.data); } catch { return; }
    if (m.type === "welcome") {
      backoff = 1000;
      await sendTabs();
      for (const [tabId, r] of related) send({ type: "related", tabId, ...r });
    } else if (m.type === "navigate") {
      let ok = false;
      try { await chrome.tabs.update(m.tabId, { url: m.url }); ok = true; } catch { }
      send({ type: "done", req: m.req, ok });
    }
  };
  sock.onclose = () => {
    if (ws === sock) ws = null;
    setTimeout(connect, backoff);
    backoff = Math.min(backoff * 2, 30000);
  };
  sock.onerror = () => { };
}

function isYouTube(url) {
  return /^https:\/\/(www|music)\.youtube\.com\//.test(url || "");
}

function videoIdOf(url) {
  try {
    const u = new URL(url);
    return u.pathname === "/watch" ? u.searchParams.get("v") : null;
  } catch { return null; }
}

// Yalnızca ses çıkaran ya da YouTube sekmeleri; YouTube dışındakilerin adresi/başlığı zaten görünmez.
async function sendTabs() {
  const tabs = await chrome.tabs.query({});
  const list = tabs
    .filter(t => t.audible || isYouTube(t.url))
    .map(t => ({ id: t.id, title: t.title || "", url: t.url || "", audible: !!t.audible }));
  send({ type: "tabs", tabs: list });
  for (const t of list) if (isYouTube(t.url)) scan(t.id, t.url);
}

let tabsTimer = null;
function tabsChanged() {
  clearTimeout(tabsTimer);
  tabsTimer = setTimeout(sendTabs, 300);
}

// ---- YouTube önerileri: izleme sayfasındaki ytInitialData'dan yan liste

function walk(node, seen, items) {
  if (!node || typeof node !== "object") return;
  if (Array.isArray(node)) { for (const x of node) walk(x, seen, items); return; }
  const l = node.lockupViewModel;
  if (l && l.contentType === "LOCKUP_CONTENT_TYPE_VIDEO" && l.contentId) {
    if (!seen.has(l.contentId)) {
      seen.add(l.contentId);
      const md = l.metadata?.lockupMetadataViewModel;
      const title = md?.title?.content;
      const channel = md?.metadata?.contentMetadataViewModel?.metadataRows?.[0]?.metadataParts?.[0]?.text?.content;
      if (title) items.push({ id: l.contentId, title, channel: channel || "" });
    }
    return;
  }
  const c = node.compactVideoRenderer;
  if (c && c.videoId) {
    if (!seen.has(c.videoId)) {
      seen.add(c.videoId);
      const title = c.title?.simpleText || c.title?.runs?.[0]?.text;
      const channel = c.longBylineText?.runs?.[0]?.text;
      if (title) items.push({ id: c.videoId, title, channel: channel || "" });
    }
    return;
  }
  for (const k in node) walk(node[k], seen, items);
}

async function scan(tabId, url) {
  const id = videoIdOf(url);
  if (!id || scanned.get(tabId) === id) return;
  scanned.set(tabId, id);
  try {
    const res = await fetch("https://www.youtube.com/watch?v=" + encodeURIComponent(id), { credentials: "include" });
    const html = await res.text();
    const m = html.match(/var ytInitialData\s*=\s*(\{.*?\});\s*<\/script>/s);
    if (!m) { scanned.delete(tabId); return; }
    const data = JSON.parse(m[1]);
    const items = [];
    walk(data?.contents?.twoColumnWatchNextResults?.secondaryResults, new Set([id]), items);
    const r = { videoId: id, items };
    related.set(tabId, r);
    send({ type: "related", tabId, ...r });
  } catch {
    scanned.delete(tabId);
  }
}

chrome.tabs.onUpdated.addListener((tabId, info, tab) => {
  if ("audible" in info || "title" in info || "url" in info || info.status === "complete") tabsChanged();
  if (tab && isYouTube(tab.url)) scan(tabId, tab.url);
});
chrome.tabs.onRemoved.addListener((tabId) => { related.delete(tabId); scanned.delete(tabId); tabsChanged(); });
chrome.tabs.onCreated.addListener(tabsChanged);

// Servis çalışanı uykuya geçmesin / uyanınca yeniden bağlansın
chrome.alarms.create("rantix-keepalive", { periodInMinutes: 0.5 });
chrome.alarms.onAlarm.addListener(() => { connect(); send({ type: "ping" }); });
setInterval(() => send({ type: "ping" }), 20000);
chrome.runtime.onStartup.addListener(connect);
chrome.runtime.onInstalled.addListener(connect);
connect();
