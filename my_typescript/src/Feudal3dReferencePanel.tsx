import { useCallback, useEffect, useRef, useState, type CSSProperties, type PointerEvent as ReactPointerEvent } from "react";

/**
 * Feudal3D 右侧参考面板：边看懒石网（lazystones.com）机械设备模型边建模。
 *
 * 懒石网带 `X-Frame-Options: SAMEORIGIN`，不能直接 iframe；Vite（dev/preview/公网隧道）上挂了
 * `/lazystones-proxy/<www|m>/…` 同源代理（vite-lazystones-proxy.ts），这里 iframe 走代理。
 * 代理不可用（Electron file:// 打包页、静态托管）时退回「右半屏新窗口」打开原站。
 */

export const LAZYSTONES_DEFAULT_URL = "https://www.lazystones.com/project?category_type=mechanical_equipment";
const PROXY = "/lazystones-proxy";
const WIDTH_KEY = "feudal3d.lazystones.width";
const SITE_KEY = "feudal3d.lazystones.site";
const MIN_W = 240;

type Site = "www" | "m";

function clampWidth(w: number): number {
  const max = Math.max(MIN_W, window.innerWidth - 160);
  return Math.round(Math.min(max, Math.max(MIN_W, w)));
}

function initialWidth(): number {
  const saved = Number(window.localStorage.getItem(WIDTH_KEY));
  if (Number.isFinite(saved) && saved > 0) return clampWidth(saved);
  return clampWidth(Math.min(560, window.innerWidth * 0.4));
}

function initialSite(): Site {
  const saved = window.localStorage.getItem(SITE_KEY);
  if (saved === "www" || saved === "m") return saved;
  return window.innerWidth < 900 ? "m" : "www";
}

/** 原站 URL → 同源代理 URL（只认 www / m 两个站） */
export function lazystonesProxyUrl(realUrl: string, site: Site): string {
  try {
    const u = new URL(realUrl);
    return `${PROXY}/${site}${u.pathname}${u.search}${u.hash}`;
  } catch {
    return `${PROXY}/${site}/`;
  }
}

/** 代理 URL（iframe 当前地址）→ 原站 URL，供「新窗口打开」 */
function realUrlFromProxy(path: string): string | null {
  const m = /^\/lazystones-proxy\/(www|m)(\/.*)?$/.exec(path);
  if (!m) return null;
  return `https://${m[1]}.lazystones.com${m[2] || "/"}`;
}

/** 退路：在屏幕右半边弹出独立窗口打开原站 */
export function openLazystonesPopup(url: string = LAZYSTONES_DEFAULT_URL): void {
  const sw = window.screen?.availWidth || window.innerWidth;
  const sh = window.screen?.availHeight || window.innerHeight;
  const w = Math.round(sw / 2);
  const left = Math.round((window.screen as Screen & { availLeft?: number }).availLeft ?? 0) + sw - w;
  const top = Math.round((window.screen as Screen & { availTop?: number }).availTop ?? 0);
  const win = window.open(url, "feudal3d-lazystones", `popup=yes,width=${w},height=${sh},left=${left},top=${top}`);
  if (!win) window.open(url, "_blank", "noopener");
  else win.focus();
}

const panelStyle: CSSProperties = {
  position: "relative",
  flex: "0 0 auto",
  height: "100%",
  display: "flex",
  flexDirection: "column",
  background: "#fff",
  borderLeft: "1px solid #d9dfe8",
  boxShadow: "-4px 0 16px rgba(31,41,55,0.08)",
  minWidth: MIN_W,
  zIndex: 5,
};
const headerStyle: CSSProperties = {
  display: "flex",
  alignItems: "center",
  gap: 4,
  padding: "6px 8px",
  borderBottom: "1px solid #e5e7eb",
  background: "#f8fafc",
  font: "600 13px system-ui, sans-serif",
  color: "#1f2937",
  flexShrink: 0,
};
const iconBtnStyle: CSSProperties = {
  border: "1px solid #d1d5db",
  background: "#fff",
  borderRadius: 6,
  padding: "2px 7px",
  font: "12px system-ui, sans-serif",
  color: "#374151",
  cursor: "pointer",
  lineHeight: "18px",
  whiteSpace: "nowrap",
};
const segStyle = (on: boolean): CSSProperties => ({
  ...iconBtnStyle,
  borderRadius: 0,
  background: on ? "#2563eb" : "#fff",
  color: on ? "#fff" : "#374151",
  borderColor: on ? "#2563eb" : "#d1d5db",
});
const dragHandleStyle: CSSProperties = {
  position: "absolute",
  left: -4,
  top: 0,
  bottom: 0,
  width: 8,
  cursor: "col-resize",
  zIndex: 2,
  touchAction: "none",
};

export function Feudal3dReferencePanel({ onClose }: { onClose: () => void }) {
  const [width, setWidth] = useState(initialWidth);
  const [site, setSite] = useState<Site>(initialSite);
  const [dragging, setDragging] = useState(false);
  /** null=检测中，true=同源代理可用（iframe），false=退回新窗口 */
  const [proxyOk, setProxyOk] = useState<boolean | null>(null);
  const [reloadKey, setReloadKey] = useState(0);
  const [loading, setLoading] = useState(true);
  const [title, setTitle] = useState("懒石网");
  const frameRef = useRef<HTMLIFrameElement | null>(null);
  const currentRealUrl = useRef<string>(LAZYSTONES_DEFAULT_URL);
  /** iframe src 只在显式操作（切站/回首页）时变；站内跳转靠 onLoad 记录，避免重渲染把 iframe 拉回去 */
  const [src, setSrc] = useState(() => lazystonesProxyUrl(LAZYSTONES_DEFAULT_URL, initialSite()));

  useEffect(() => {
    if (window.location.protocol === "file:") {
      setProxyOk(false);
      return;
    }
    let alive = true;
    fetch(`${PROXY}/__health`, { cache: "no-store" })
      .then((r) => (r.ok ? r.json() : null))
      .then((j) => { if (alive) setProxyOk(Boolean(j && j.ok)); })
      .catch(() => { if (alive) setProxyOk(false); });
    return () => { alive = false; };
  }, []);

  // load 事件要等页面上百张缩略图都下完；最多提示 8 秒
  useEffect(() => {
    if (!loading) return;
    const t = window.setTimeout(() => setLoading(false), 8000);
    return () => window.clearTimeout(t);
  }, [loading, src, reloadKey]);

  useEffect(() => { window.localStorage.setItem(WIDTH_KEY, String(width)); }, [width]);
  useEffect(() => { window.localStorage.setItem(SITE_KEY, site); }, [site]);
  useEffect(() => {
    const onResize = () => setWidth((w) => clampWidth(w));
    window.addEventListener("resize", onResize);
    return () => window.removeEventListener("resize", onResize);
  }, []);


  const onFrameLoad = useCallback(() => {
    setLoading(false);
    try {
      const loc = frameRef.current?.contentWindow?.location;
      const real = loc ? realUrlFromProxy(loc.pathname + loc.search + loc.hash) : null;
      if (real) currentRealUrl.current = real;
      const t = frameRef.current?.contentDocument?.title;
      if (t) setTitle(t.replace(/\s*[–-]\s*懒石网\s*$/, "") || "懒石网");
    } catch {
      /* 跨域时读不到，保持上次地址 */
    }
  }, []);

  const startDrag = (e: ReactPointerEvent<HTMLDivElement>) => {
    e.preventDefault();
    const startX = e.clientX;
    const startW = width;
    setDragging(true);
    const move = (ev: PointerEvent) => setWidth(clampWidth(startW + (startX - ev.clientX)));
    const up = () => {
      setDragging(false);
      window.removeEventListener("pointermove", move);
      window.removeEventListener("pointerup", up);
      window.removeEventListener("pointercancel", up);
    };
    window.addEventListener("pointermove", move);
    window.addEventListener("pointerup", up);
    window.addEventListener("pointercancel", up);
  };

  const switchSite = (next: Site) => {
    if (next === site) return;
    // 电脑版/手机版路径基本一致，切站时保持当前页
    try {
      const u = new URL(currentRealUrl.current);
      u.hostname = `${next}.lazystones.com`;
      currentRealUrl.current = u.toString();
    } catch {
      currentRealUrl.current = LAZYSTONES_DEFAULT_URL;
    }
    setLoading(true);
    setSite(next);
    setSrc(lazystonesProxyUrl(currentRealUrl.current, next));
  };

  const goHome = () => {
    currentRealUrl.current = LAZYSTONES_DEFAULT_URL.replace("://www.", `://${site}.`);
    setLoading(true);
    setSrc(lazystonesProxyUrl(currentRealUrl.current, site));
    setReloadKey((k) => k + 1);
  };

  const goBack = () => {
    try {
      frameRef.current?.contentWindow?.history.back();
    } catch {
      goHome();
    }
  };

  return (
    <aside style={{ ...panelStyle, width }} aria-label="懒石网参考">
      <div style={dragHandleStyle} title="拖动调整宽度" onPointerDown={startDrag} onDoubleClick={() => setWidth(clampWidth(window.innerWidth * 0.4))} />
      <div style={headerStyle}>
        <span style={{ flex: 1, minWidth: 0, overflow: "hidden", textOverflow: "ellipsis", whiteSpace: "nowrap" }} title={currentRealUrl.current}>
          参考 · {title}
        </span>
        {proxyOk ? (
          <>
            <span style={{ display: "inline-flex" }}>
              <button type="button" style={{ ...segStyle(site === "www"), borderRadius: "6px 0 0 6px" }} title="电脑版页面" onClick={() => switchSite("www")}>电脑</button>
              <button type="button" style={{ ...segStyle(site === "m"), borderRadius: "0 6px 6px 0", marginLeft: -1 }} title="手机版页面（窄面板更好看）" onClick={() => switchSite("m")}>手机</button>
            </span>
            <button type="button" style={iconBtnStyle} title="后退" onClick={goBack}>←</button>
            <button type="button" style={iconBtnStyle} title="回到机械设备列表" onClick={goHome}>⌂</button>
          </>
        ) : null}
        <button type="button" style={iconBtnStyle} title="在右半屏新窗口打开原站" onClick={() => openLazystonesPopup(currentRealUrl.current)}>↗</button>
        <button type="button" style={iconBtnStyle} title="关闭参考面板" onClick={onClose}>✕</button>
      </div>
      <div style={{ position: "relative", flex: 1, minHeight: 0 }}>
        {proxyOk ? (
          <>
            <iframe
              key={reloadKey}
              ref={frameRef}
              src={src}
              title="懒石网参考"
              onLoad={onFrameLoad}
              style={{ border: 0, width: "100%", height: "100%", display: "block", background: "#fff" }}
              referrerPolicy="no-referrer-when-downgrade"
            />
            {loading ? (
              <div style={{ position: "absolute", top: 8, left: "50%", transform: "translateX(-50%)", padding: "4px 10px", borderRadius: 6, background: "#111827cc", color: "#fff", font: "12px system-ui, sans-serif", pointerEvents: "none" }}>
                加载懒石网…
              </div>
            ) : null}
          </>
        ) : proxyOk === false ? (
          <div style={{ padding: 16, font: "13px/1.7 system-ui, sans-serif", color: "#374151" }}>
            <p style={{ marginTop: 0 }}>懒石网禁止被其它网站内嵌（X-Frame-Options），当前环境没有同源代理（打包桌面版或静态托管）。</p>
            <button type="button" style={{ ...iconBtnStyle, padding: "6px 12px", background: "#2563eb", color: "#fff", borderColor: "#2563eb" }} onClick={() => openLazystonesPopup(currentRealUrl.current)}>
              在右半屏新窗口打开
            </button>
          </div>
        ) : (
          <div style={{ padding: 16, font: "13px system-ui, sans-serif", color: "#6b7280" }}>检测代理…</div>
        )}
        {/* 拖宽度时盖住 iframe，避免指针事件被 iframe 吞掉 */}
        {dragging ? <div style={{ position: "absolute", inset: 0, cursor: "col-resize" }} /> : null}
      </div>
      {dragging ? <div style={{ position: "fixed", inset: 0, zIndex: 9999, cursor: "col-resize" }} /> : null}
    </aside>
  );
}

export default Feudal3dReferencePanel;
