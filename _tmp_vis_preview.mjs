// 离线可视化预览：复刻 CadGeometryVisualizer 的绘制逻辑，输出 SVG
// 用法: node _tmp_vis_preview.mjs <input.json> <output.svg>
import fs from "node:fs";

const input = process.argv[2] ?? "_tmp_geom_full.json";
const output = process.argv[3] ?? "_tmp_vis_preview.svg";

const raw = fs.readFileSync(input, "utf8");
const m = raw.match(/GEOMETRY_JSON:(\{.*)/s);
const data = m ? JSON.parse(m[1]) : JSON.parse(raw);
const items = data.items ?? [];
const annotations = data.annotations ?? [];

// ---- 与 CadGeometryVisualizer 相同的坐标变换 ----
const SVG_W = 560;
const SVG_H = 480;
const endpointPts = (it) => {
  const pts = [];
  if (Array.isArray(it.start)) pts.push({ x: it.start[0], y: it.start[1] });
  if (Array.isArray(it.end)) pts.push({ x: it.end[0], y: it.end[1] });
  return pts;
};
const arcCenter = (it) => (Array.isArray(it.center) ? { x: it.center[0], y: it.center[1] } : null);

let minX = Infinity, minY = Infinity, maxX = -Infinity, maxY = -Infinity;
for (const it of items) {
  for (const p of endpointPts(it)) {
    minX = Math.min(minX, p.x); maxX = Math.max(maxX, p.x);
    minY = Math.min(minY, p.y); maxY = Math.max(maxY, p.y);
  }
  const c = arcCenter(it);
  if (c && typeof it.radius === "number") {
    minX = Math.min(minX, c.x - it.radius); maxX = Math.max(maxX, c.x + it.radius);
    minY = Math.min(minY, c.y - it.radius); maxY = Math.max(maxY, c.y + it.radius);
  }
}
if (!Number.isFinite(minX)) throw new Error("no geometry bounds");
const padX = Math.max((maxX - minX) * 0.08, 1e-6);
const padY = Math.max((maxY - minY) * 0.08, 1e-6);
const view = { minX: minX - padX, minY: minY - padY, maxX: maxX + padX, maxY: maxY + padY };
const w = view.maxX - view.minX;
const h = view.maxY - view.minY;
const scale = Math.min(SVG_W / w, SVG_H / h);
const ox = (SVG_W - w * scale) / 2;
const oy = (SVG_H - h * scale) / 2;
const sx = (p) => ox + (p.x - view.minX) * scale;
const sy = (p) => oy + (view.maxY - p.y) * scale;
const fontSize = Math.max(10, Math.min(15, Math.max(w, h) * scale * 0.022));
const strokeW = Math.max(1.2, Math.max(w, h) * scale * 0.003);
const dimOffset = fontSize * 2.6;

const allPts = [];
for (const it of items) allPts.push(...endpointPts(it));
const cx = allPts.reduce((s, p) => s + p.x, 0) / Math.max(allPts.length, 1);
const cy = allPts.reduce((s, p) => s + p.y, 0) / Math.max(allPts.length, 1);
const centroid = { x: cx, y: cy };

const farthestExtent = (ids) => {
  const pts = [];
  for (const id of ids) {
    const it = items.find((x) => x.id === id);
    if (it) pts.push(...endpointPts(it));
  }
  if (pts.length < 2) return null;
  let best = -1, bp1 = pts[0], bp2 = pts[1];
  for (let i = 0; i < pts.length; i++)
    for (let j = i + 1; j < pts.length; j++) {
      const d = (pts[i].x - pts[j].x) ** 2 + (pts[i].y - pts[j].y) ** 2;
      if (d > best) { best = d; bp1 = pts[i]; bp2 = pts[j]; }
    }
  return { p1: bp1, p2: bp2 };
};

const pal = ["#e6482e", "#2f6fed", "#00a870", "#9b59b6", "#d97706", "#0e7490"];
const PALETTE = pal;
const colorOf = (a) => {
  const idx = annotations.findIndex((x) => x.id === a.id);
  return PALETTE[(idx < 0 ? 0 : idx) % PALETTE.length];
};

let svg = `<svg xmlns="http://www.w3.org/2000/svg" width="${SVG_W}" height="${SVG_H}" viewBox="0 0 ${SVG_W} ${SVG_H}" style="background:#fbfcfe">`;

// 几何
for (const it of items) {
  const a = annotations.find((x) => x.geometryIds.includes(it.id));
  const color = a ? colorOf(a) : "#94a3b8";
  if (it.type === "arc" && it.center && typeof it.radius === "number" && typeof it.startAngle === "number" && typeof it.endAngle === "number") {
    let sweep = it.endAngle - it.startAngle;
    while (sweep <= 0) sweep += Math.PI * 2;
    const large = sweep > Math.PI ? 1 : 0;
    const c = { x: it.center[0], y: it.center[1] };
    const sPt = { x: c.x + it.radius * Math.cos(it.startAngle), y: c.y + it.radius * Math.sin(it.startAngle) };
    const ePt = { x: c.x + it.radius * Math.cos(it.endAngle), y: c.y + it.radius * Math.sin(it.endAngle) };
    const s = { x: sx(sPt), y: sy(sPt) };
    const e = { x: sx(ePt), y: sy(ePt) };
    svg += `<path d="M ${s.x} ${s.y} A ${it.radius * scale} ${it.radius * scale} 0 ${large} 0 ${e.x} ${e.y}" fill="none" stroke="${color}" stroke-width="${strokeW}"/>`;
  } else if (it.type === "circle" && it.center && typeof it.radius === "number") {
    const c = { x: it.center[0], y: it.center[1] };
    svg += `<circle cx="${sx(c)}" cy="${sy(c)}" r="${it.radius * scale}" fill="none" stroke="${color}" stroke-width="${strokeW}"/>`;
  } else if (Array.isArray(it.start) && Array.isArray(it.end)) {
    svg += `<line x1="${sx({ x: it.start[0], y: it.start[1] })}" y1="${sy({ x: it.start[0], y: it.start[1] })}" x2="${sx({ x: it.end[0], y: it.end[1] })}" y2="${sy({ x: it.end[0], y: it.end[1] })}" stroke="${color}" stroke-width="${strokeW}"/>`;
  }
}

// 尺寸线（与 CadGeometryVisualizer 当前逻辑一致）
for (const a of annotations) {
  if (!a.geometryIds || a.geometryIds.length === 0) continue;
  let p1w = null, p2w = null;
  if (Array.isArray(a.defPoints) && a.defPoints.length >= 2) {
    const d0 = a.defPoints[0], d1 = a.defPoints[1];
    if (d0 && d1) { p1w = { x: d0[0], y: d0[1] }; p2w = { x: d1[0], y: d1[1] }; }
  }
  const hasDefPoints = Boolean(p1w && p2w);
  const ext = p1w && p2w ? { p1: p1w, p2: p2w } : farthestExtent(a.geometryIds);
  if (!ext) continue;
  const p1 = { x: sx(ext.p1), y: sy(ext.p1) };
  const p2 = { x: sx(ext.p2), y: sy(ext.p2) };
  let dx = p2.x - p1.x, dy = p2.y - p1.y;
  if (typeof a.dimRotation === "number") {
    dx = Math.cos(a.dimRotation);
    dy = -Math.sin(a.dimRotation);
  }
  const len = Math.hypot(dx, dy);
  if (len < 1e-9) continue;
  dx /= len; dy /= len;
  const tickX = -dy, tickY = dx;
  let q1, q2;
  const dimLinePt =
    Array.isArray(a.dimLinePoint) && a.dimLinePoint.length >= 2
      ? { x: sx({ x: a.dimLinePoint[0], y: a.dimLinePoint[1] }), y: sy({ x: a.dimLinePoint[0], y: a.dimLinePoint[1] }) }
      : null;
  if (dimLinePt) {
    const t1 = (p1.x - dimLinePt.x) * dx + (p1.y - dimLinePt.y) * dy;
    const t2 = (p2.x - dimLinePt.x) * dx + (p2.y - dimLinePt.y) * dy;
    q1 = { x: dimLinePt.x + dx * t1, y: dimLinePt.y + dy * t1 };
    q2 = { x: dimLinePt.x + dx * t2, y: dimLinePt.y + dy * t2 };
  } else if (hasDefPoints) {
    q1 = p1; q2 = p2;
  } else {
    let nx = tickX, ny = tickY;
    const mid = { x: (p1.x + p2.x) / 2, y: (p1.y + p2.y) / 2 };
    const cg = { x: sx(centroid), y: sy(centroid) };
    if ((mid.x - cg.x) * nx + (mid.y - cg.y) * ny < 0) { nx = -nx; ny = -ny; }
    q1 = { x: p1.x + nx * dimOffset, y: p1.y + ny * dimOffset };
    q2 = { x: p2.x + nx * dimOffset, y: p2.y + ny * dimOffset };
  }
  let adx = q2.x - q1.x, ady = q2.y - q1.y;
  const alen = Math.hypot(adx, ady);
  if (alen > 1e-9) { adx /= alen; ady /= alen; } else { adx = dx; ady = dy; }
  const color = colorOf(a);
  const text = `${a.text}${a.hasTolerance && a.toleranceText ? ` ${a.toleranceText}` : ""}`;
  const tp = { x: (q1.x + q2.x) / 2, y: (q1.y + q2.y) / 2 - fontSize * 0.9 };
  const arrow = (q, dirx, diry) => {
    const al = fontSize * 0.9;
    const bx = -dirx, by = -diry;
    const c1 = { x: q.x + (bx + tickX * 0.55) * al, y: q.y + (by + tickY * 0.55) * al };
    const c2 = { x: q.x + (bx - tickX * 0.55) * al, y: q.y + (by - tickY * 0.55) * al };
    return `<line x1="${q.x}" y1="${q.y}" x2="${c1.x}" y2="${c1.y}" stroke="${color}" stroke-width="1.4"/><line x1="${q.x}" y1="${q.y}" x2="${c2.x}" y2="${c2.y}" stroke="${color}" stroke-width="1.4"/>`;
  };
  svg += `<g stroke="${color}">`;
  svg += `<line x1="${p1.x}" y1="${p1.y}" x2="${q1.x}" y2="${q1.y}" stroke-dasharray="3 2" opacity="0.7" stroke-width="1"/>`;
  svg += `<line x1="${p2.x}" y1="${p2.y}" x2="${q2.x}" y2="${q2.y}" stroke-dasharray="3 2" opacity="0.7" stroke-width="1"/>`;
  svg += `<line x1="${q1.x}" y1="${q1.y}" x2="${q2.x}" y2="${q2.y}" stroke-width="2"/>`;
  svg += arrow(q1, adx, ady);
  svg += arrow(q2, -adx, -ady);
  svg += `</g>`;
  svg += `<text x="${tp.x}" y="${tp.y}" text-anchor="middle" font-size="${fontSize}" font-weight="600" fill="${color}" stroke="#ffffff" stroke-width="3" paint-order="stroke">${text}</text>`;
  // 调试：定义点 + 尺寸线位置点
  if (Array.isArray(a.defPoints)) {
    for (const dp of a.defPoints) {
      if (dp) svg += `<circle cx="${sx({ x: dp[0], y: dp[1] })}" cy="${sy({ x: dp[0], y: dp[1] })}" r="4" fill="${color}" opacity="0.85"/>`;
    }
  }
  if (Array.isArray(a.dimLinePoint) && a.dimLinePoint.length >= 2) {
    svg += `<circle cx="${sx({ x: a.dimLinePoint[0], y: a.dimLinePoint[1] })}" cy="${sy({ x: a.dimLinePoint[0], y: a.dimLinePoint[1] })}" r="3.5" fill="none" stroke="#000" stroke-width="1.5"/>`;
  }
}

// 图元 id 标签
for (const it of items) {
  const pts = endpointPts(it);
  let m;
  if (pts.length === 2) m = { x: (pts[0].x + pts[1].x) / 2, y: (pts[0].y + pts[1].y) / 2 };
  else { const c = arcCenter(it); m = c ? { x: c.x, y: c.y + (it.radius ?? 0) * 0.6 } : pts[0]; }
  if (m) svg += `<text x="${sx(m)}" y="${sy(m)}" text-anchor="middle" font-size="${Math.max(9, fontSize * 0.72)}" fill="#64748b">${it.id}</text>`;
}

svg += `</svg>`;
fs.writeFileSync(output, svg, "utf8");
console.log(`written ${output} (${items.length} items, ${annotations.length} annotations)`);
