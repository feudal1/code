import { createServer as createHttpServer } from "node:http";
import { createServer as createHttpsServer } from "node:https";
import { readFileSync, existsSync, mkdirSync, writeFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";
import { networkInterfaces } from "node:os";
import { exec } from "node:child_process";
import { WebSocketServer } from "ws";

const __dirname = dirname(fileURLToPath(import.meta.url));
const PUBLIC = join(__dirname, "public");
const PORT = Number(process.env.PORT) || 8876;

const MIME = {
  ".html": "text/html; charset=utf-8",
  ".js": "text/javascript; charset=utf-8",
  ".css": "text/css; charset=utf-8",
  ".ico": "image/x-icon",
  ".svg": "image/svg+xml",
};

function localIps() {
  const out = [];
  for (const list of Object.values(networkInterfaces())) {
    if (!list) continue;
    for (const i of list) {
      if (i.family === "IPv4" && !i.internal) out.push(i.address);
    }
  }
  return [...new Set(out)];
}

function serveStatic(req, res) {
  let path = new URL(req.url || "/", `http://${req.headers.host}`).pathname;
  if (path === "/") path = "/index.html";
  const file = join(PUBLIC, path.replace(/\.\./g, ""));
  if (!file.startsWith(PUBLIC) || !existsSync(file)) {
    res.writeHead(404, { "Content-Type": "text/plain; charset=utf-8" });
    res.end("404");
    return;
  }
  const ext = file.slice(file.lastIndexOf("."));
  res.writeHead(200, { "Content-Type": MIME[ext] || "application/octet-stream" });
  res.end(readFileSync(file));
}

let sender = null;
const receivers = new Set();
let listenScheme = "https";
let lastPlayBrowserAt = 0;

function notifySenderReceiverReady() {
  if (sender?.readyState !== 1) return;
  sender.send(JSON.stringify({ type: "receiver-ready", receivers: receivers.size }));
}

function openPlayBrowser() {
  if (receivers.size > 0) {
    notifySenderReceiverReady();
    return;
  }
  const now = Date.now();
  if (now - lastPlayBrowserAt < 4000) return;
  lastPlayBrowserAt = now;
  const url = `${listenScheme}://127.0.0.1:${PORT}/play.html`;
  if (process.platform === "win32") {
    exec(`cmd /c start "" "${url}"`, { windowsHide: true });
  } else {
    exec(`xdg-open "${url}"`);
  }
}

function attachWs(server) {
  const wss = new WebSocketServer({ server, path: "/ws" });

  wss.on("connection", (ws) => {
    let role = null;

    ws.on("message", (data, isBinary) => {
      if (!isBinary) {
        try {
          const msg = JSON.parse(data.toString());
          if (msg.type === "role") {
            role = msg.role;
            if (role === "sender") {
              if (sender && sender !== ws) sender.close(4000, "replaced");
              sender = ws;
              ws.send(JSON.stringify({ type: "status", ok: true, text: "已是发送端" }));
              for (const r of receivers) {
                if (r.readyState === 1) r.send(JSON.stringify({ type: "sender", online: true }));
              }
              if (receivers.size > 0) notifySenderReceiverReady();
              else openPlayBrowser();
            } else if (role === "receiver") {
              receivers.add(ws);
              ws.send(
                JSON.stringify({
                  type: "status",
                  ok: true,
                  senderOnline: sender?.readyState === 1,
                })
              );
              notifySenderReceiverReady();
            }
          } else if (msg.type === "mime" && role === "sender") {
            for (const r of receivers) {
              if (r.readyState === 1) r.send(JSON.stringify({ type: "mime", mime: msg.mime }));
            }
          }
        } catch {
          /* ignore */
        }
        return;
      }

      if (role === "sender") {
        for (const r of receivers) {
          if (r.readyState === 1) r.send(data, { binary: true });
        }
      }
    });

    ws.on("close", () => {
      if (ws === sender) {
        sender = null;
        for (const r of receivers) {
          if (r.readyState === 1) r.send(JSON.stringify({ type: "sender", online: false }));
        }
      }
      receivers.delete(ws);
    });
  });
}

function startServer(create, opts) {
  // https.createServer(options, listener)：options 必须在前，原先把顺序写反会导致
  // 证书/私钥被忽略，平板首连 TLS 握手直接失败（no suitable signature algorithm）。
  const handler = (req, res) => serveStatic(req, res);
  const server = opts ? create(opts, handler) : create(handler);
  attachWs(server);
  server.listen(PORT, "0.0.0.0", () => {
    const scheme = opts ? "https" : "http";
    listenScheme = scheme;
    const ips = localIps();
    console.log(`平板声音中继已启动 (${scheme})`);
    console.log(`  本机: ${scheme}://127.0.0.1:${PORT}`);
    for (const ip of ips) console.log(`  局域网: ${scheme}://${ip}:${PORT}`);
    if (!opts) {
      console.log("\n提示: 平板浏览器采集麦克风/系统声需要 HTTPS。");
      console.log("请运行: npm run cert  然后重启服务（会自动用 certs/ 下的证书）。");
    }
  });
}

const certDir = join(__dirname, "certs");
const keyPath = join(certDir, "key.pem");
const certPath = join(certDir, "cert.pem");

async function ensureCert() {
  if (existsSync(keyPath) && existsSync(certPath)) return true;
  try {
    const { default: selfsigned } = await import("selfsigned");
    mkdirSync(certDir, { recursive: true });
    const attrs = [{ name: "commonName", value: "tablet-audio-relay" }];
    const pems = selfsigned.generate(attrs, { days: 825, keySize: 2048, algorithm: "sha256" });
    writeFileSync(keyPath, pems.private);
    writeFileSync(certPath, pems.cert);
    console.log("已自动生成 certs/（HTTPS）");
    return true;
  } catch (e) {
    console.warn("无法生成证书，退回 HTTP：", e?.message || e);
    return false;
  }
}

const hasCert = await ensureCert();
if (hasCert) {
  startServer(createHttpsServer, {
    key: readFileSync(keyPath),
    cert: readFileSync(certPath),
  });
} else {
  startServer(createHttpServer);
}