import { setStatus, wsUrl } from "./common.js";

const statusEl = document.getElementById("status");
const levelEl = document.getElementById("level");
const btnStart = document.getElementById("btnStart");
const btnStop = document.getElementById("btnStop");
const modeRadios = document.querySelectorAll('input[name="mode"]');

let ws = null;
let recorder = null;
let stream = null;
let analyser = null;
let levelTimer = null;

function pickMime() {
  const candidates = [
    "audio/webm;codecs=opus",
    "audio/webm",
    "audio/ogg;codecs=opus",
    "audio/mp4",
  ];
  return candidates.find((m) => MediaRecorder.isTypeSupported(m)) || "";
}

async function captureStream(mode) {
  if (mode === "screen") {
    const s = await navigator.mediaDevices.getDisplayMedia({
      video: true,
      audio: true,
    });
    return s;
  }
  return navigator.mediaDevices.getUserMedia({
    audio: {
      echoCancellation: false,
      noiseSuppression: false,
      autoGainControl: false,
    },
    video: false,
  });
}

function hookLevel(audioStream) {
  const ctx = new AudioContext();
  const src = ctx.createMediaStreamSource(audioStream);
  analyser = ctx.createAnalyser();
  analyser.fftSize = 256;
  src.connect(analyser);
  const data = new Uint8Array(analyser.frequencyBinCount);
  levelTimer = setInterval(() => {
    analyser.getByteFrequencyData(data);
    let sum = 0;
    for (const v of data) sum += v;
    const avg = sum / data.length / 255;
    levelEl.value = avg;
  }, 80);
}

function stopAll() {
  if (levelTimer) clearInterval(levelTimer);
  levelTimer = null;
  if (recorder && recorder.state !== "inactive") recorder.stop();
  recorder = null;
  if (stream) {
    for (const t of stream.getTracks()) t.stop();
  }
  stream = null;
  if (ws && ws.readyState <= 1) ws.close();
  ws = null;
  btnStart.disabled = false;
  btnStop.disabled = true;
  levelEl.value = 0;
}

function waitWsOpen(socket) {
  return new Promise((resolve, reject) => {
    if (socket.readyState === WebSocket.OPEN) {
      resolve();
      return;
    }
    const t = setTimeout(() => reject(new Error("连接服务器超时")), 8000);
    socket.addEventListener(
      "open",
      () => {
        clearTimeout(t);
        resolve();
      },
      { once: true }
    );
    socket.addEventListener(
      "error",
      () => {
        clearTimeout(t);
        reject(new Error("WebSocket 连接失败"));
      },
      { once: true }
    );
  });
}

function waitReceiverReady(socket, ms) {
  return new Promise((resolve, reject) => {
    const t = setTimeout(() => reject(new Error("电脑播放页未及时打开，请检查是否在电脑上")), ms);
    function onMsg(ev) {
      if (typeof ev.data !== "string") return;
      try {
        const msg = JSON.parse(ev.data);
        if (msg.type === "receiver-ready") {
          clearTimeout(t);
          socket.removeEventListener("message", onMsg);
          resolve();
        }
      } catch {
        /* ignore */
      }
    }
    socket.addEventListener("message", onMsg);
  });
}

async function start() {
  const mode = [...modeRadios].find((r) => r.checked)?.value || "mic";
  btnStart.disabled = true;
  setStatus(statusEl, "正在唤起电脑播放…", "warn");

  ws = new WebSocket(wsUrl());
  ws.binaryType = "arraybuffer";

  try {
    await waitWsOpen(ws);
    ws.send(JSON.stringify({ type: "role", role: "sender" }));
    const readyWait = waitReceiverReady(ws, 25000);

    setStatus(statusEl, "请选择麦克风/屏幕共享…", "warn");
    stream = await captureStream(mode);

    const mime = pickMime();
    if (!mime) {
      setStatus(statusEl, "此浏览器不支持 MediaRecorder 音频编码", "err");
      stopAll();
      btnStart.disabled = false;
      return;
    }

    setStatus(statusEl, "等待电脑播放页就绪…", "warn");
    await readyWait;

    ws.send(JSON.stringify({ type: "mime", mime }));

    recorder = new MediaRecorder(stream, { mimeType: mime, audioBitsPerSecond: 96000 });
    recorder.addEventListener("dataavailable", (ev) => {
      if (ev.data.size && ws?.readyState === WebSocket.OPEN) {
        ev.data.arrayBuffer().then((buf) => ws.send(buf));
      }
    });
    recorder.addEventListener("stop", () => stopAll());

    hookLevel(stream);
    recorder.start(120);
    btnStop.disabled = false;
    setStatus(statusEl, "正在上传，电脑应已在播放", "ok");
  } catch (e) {
    setStatus(statusEl, e.message || String(e), "err");
    stopAll();
    btnStart.disabled = false;
  }
}

btnStart.addEventListener("click", () => start());
btnStop.addEventListener("click", () => {
  setStatus(statusEl, "正在停止…", "warn");
  stopAll();
  setStatus(statusEl, "已停止", "");
});