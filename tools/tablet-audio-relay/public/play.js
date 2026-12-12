import { setStatus, wsUrl } from "./common.js";

const statusEl = document.getElementById("status");
const btnStop = document.getElementById("btnStop");
const audioEl = document.getElementById("player");
const unlockEl = document.getElementById("unlock");

let listening = true;
let ws = null;
let mediaSource = null;
let sourceBuffer = null;
let queue = [];
let appending = false;
let mimeType = "audio/webm;codecs=opus";
let needsUnlock = false;

function teardown() {
  listening = false;
  if (ws && ws.readyState <= 1) ws.close();
  ws = null;
  queue = [];
  appending = false;
  sourceBuffer = null;
  if (mediaSource && mediaSource.readyState === "open") {
    try {
      mediaSource.endOfStream();
    } catch {
      /* ignore */
    }
  }
  mediaSource = null;
  audioEl.removeAttribute("src");
  audioEl.load();
  btnStop.disabled = true;
  unlockEl.hidden = true;
}

function flushQueue() {
  if (!sourceBuffer || appending || queue.length === 0) return;
  if (sourceBuffer.updating) return;
  appending = true;
  const chunk = queue.shift();
  try {
    sourceBuffer.appendBuffer(chunk);
  } catch (e) {
    appending = false;
    console.warn(e);
  }
}

function setupMse() {
  mediaSource = new MediaSource();
  audioEl.src = URL.createObjectURL(mediaSource);
  mediaSource.addEventListener("sourceopen", () => {
    if (!MediaSource.isTypeSupported(mimeType)) {
      mimeType = "audio/webm";
    }
    if (!MediaSource.isTypeSupported(mimeType)) {
      setStatus(statusEl, `无法播放编码：${mimeType}`, "err");
      return;
    }
    sourceBuffer = mediaSource.addSourceBuffer(mimeType);
    sourceBuffer.mode = "sequence";
    sourceBuffer.addEventListener("updateend", () => {
      appending = false;
      flushQueue();
    });
    flushQueue();
  });
}

function resetPipeline() {
  queue = [];
  appending = false;
  sourceBuffer = null;
  if (mediaSource && mediaSource.readyState === "open") {
    try {
      mediaSource.endOfStream();
    } catch {
      /* ignore */
    }
  }
  mediaSource = null;
  audioEl.removeAttribute("src");
  audioEl.load();
}

async function tryPlay() {
  if (!needsUnlock) {
    try {
      await audioEl.play();
      unlockEl.hidden = true;
      return;
    } catch {
      needsUnlock = true;
      unlockEl.hidden = false;
      setStatus(statusEl, "收到声音；若听不到，点一下蓝色区域", "warn");
    }
    return;
  }
}

function unlockAudio() {
  audioEl
    .play()
    .then(() => {
      needsUnlock = false;
      unlockEl.hidden = true;
    })
    .catch(() => {});
}

function connect() {
  if (ws && ws.readyState === WebSocket.CONNECTING) return;
  if (ws && ws.readyState === WebSocket.OPEN) return;

  ws = new WebSocket(wsUrl());
  ws.binaryType = "arraybuffer";

  ws.addEventListener("open", () => {
    ws.send(JSON.stringify({ type: "role", role: "receiver" }));
    setStatus(statusEl, "已连接，等待手机上传…", "ok");
  });

  ws.addEventListener("message", (ev) => {
    if (typeof ev.data === "string") {
      const msg = JSON.parse(ev.data);
      if (msg.type === "mime" && msg.mime) {
        if (mimeType !== msg.mime || mediaSource) {
          resetPipeline();
          mimeType = msg.mime;
        }
        setupMse();
        flushQueue();
      } else if (msg.type === "sender") {
        if (!msg.online) {
          setStatus(statusEl, "手机已停；点上传会再次播放", "warn");
        }
      } else if (msg.type === "status" && msg.senderOnline) {
        setStatus(statusEl, "手机已连接，马上有声音", "ok");
      }
      return;
    }
    const buf = new Uint8Array(ev.data);
    queue.push(buf);
    if (mediaSource) flushQueue();
    tryPlay();
    setStatus(statusEl, "正在播放手机声音", "ok");
  });

  ws.addEventListener("close", () => {
    ws = null;
    if (!listening) return;
    setStatus(statusEl, "连接断开，自动重连中…", "warn");
    setTimeout(() => {
      if (listening) connect();
    }, 1200);
  });
}

unlockEl.addEventListener("click", unlockAudio);

btnStop.addEventListener("click", () => {
  teardown();
  setStatus(statusEl, "已停止（刷新页面恢复待命）", "");
});

listening = true;
btnStop.disabled = false;
setStatus(statusEl, "连接中…", "warn");
connect();