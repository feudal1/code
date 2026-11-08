/**
 * 安卓 APK 发布到 Gitee 发行版（替代 InfinityFree FTP 上传）。
 *
 * 两个包挂同一个发行版：feudal_1/code 的 tag `apks`「安卓安装包」。
 * 文件名固定 feudal3d.apk / kaoyan.apk → 下载链接稳定：
 *   https://gitee.com/feudal_1/code/releases/download/apks/feudal3d.apk
 *   https://gitee.com/feudal_1/code/releases/download/apks/kaoyan.apk
 *
 * 用法：
 *   node scripts/publish-apks-gitee.mjs             # 两个包都发
 *   node scripts/publish-apks-gitee.mjs feudal3d    # 只发一个
 *   node scripts/publish-apks-gitee.mjs kaoyan
 *
 * 凭据：E:\code\gitee_token.txt（第二行 32 位 token；也可 GITEE_TOKEN 环境变量）。
 * APK 先各自打包：feudal3d `npm run apk:release` / ts-assistant\apk-kaoyan `npm run apk:release`。
 */
import fs from "node:fs";
import path from "node:path";
import { fileURLToPath } from "node:url";

const codeRoot = path.resolve(path.dirname(fileURLToPath(import.meta.url)), "..");
const OWNER = "feudal_1";
const REPO = "code";
const TAG = "apks";
const RELEASE_NAME = "安卓安装包";
const API = `https://gitee.com/api/v5/repos/${OWNER}/${REPO}`;

const APPS = {
  feudal3d: {
    label: "Feudal3D 建模",
    file: "feudal3d.apk",
    apk: path.join(codeRoot, "feudal3d", "android", "app", "build", "outputs", "apk", "release", "app-release.apk"),
  },
  kaoyan: {
    label: "考研数学",
    file: "kaoyan.apk",
    apk: path.join(codeRoot, "ts-assistant", "apk-kaoyan", "android", "app", "build", "outputs", "apk", "release", "app-release.apk"),
  },
};

function readToken() {
  if (process.env.GITEE_TOKEN?.trim()) return process.env.GITEE_TOKEN.trim();
  const lines = fs
    .readFileSync(path.join(codeRoot, "gitee_token.txt"), "utf8")
    .split(/\r?\n/)
    .map((s) => s.trim())
    .filter(Boolean);
  const token = lines.find((l) => /^[0-9a-f]{32}$/i.test(l));
  if (!token) throw new Error("gitee_token.txt 里没有 32 位 token");
  return token;
}

function apkVersion(apkPath) {
  try {
    const meta = JSON.parse(
      fs.readFileSync(path.join(path.dirname(apkPath), "output-metadata.json"), "utf8"),
    );
    const el = meta?.elements?.[0];
    return el?.versionName ? `v${el.versionName}` : "";
  } catch {
    return "";
  }
}

async function api(token, urlPath, init = {}) {
  const sep = urlPath.includes("?") ? "&" : "?";
  const res = await fetch(`${API}${urlPath}${sep}access_token=${token}`, init);
  const text = await res.text();
  let data;
  try {
    data = text ? JSON.parse(text) : null;
  } catch {
    data = text;
  }
  if (!res.ok) {
    throw new Error(`Gitee ${init.method || "GET"} ${urlPath} → ${res.status}: ${String(text).slice(0, 200)}`);
  }
  return data;
}

/** 取得 tag `apks` 的发行版；没有就建（Gitee 建发行版会自动从 target_commitish 打 tag） */
async function ensureRelease(token) {
  try {
    return await api(token, `/releases/tags/${TAG}`);
  } catch {
    /* 404 → 建 */
  }
  return await api(token, "/releases", {
    method: "POST",
    headers: { "Content-Type": "application/x-www-form-urlencoded" },
    body: new URLSearchParams({
      tag_name: TAG,
      name: RELEASE_NAME,
      target_commitish: "master",
      body: "Feudal3D 建模 + 考研数学 安卓安装包（发布脚本自动更新）。",
    }),
  });
}

const only = process.argv[2];
const targets = Object.entries(APPS).filter(([k]) => !only || k === only);
if (!targets.length) throw new Error(`未知包名 ${only}（可选 ${Object.keys(APPS).join(" / ")}）`);
for (const [key, app] of targets) {
  if (!fs.existsSync(app.apk)) {
    throw new Error(`找不到 ${key} 的 release 包：${app.apk}（先各自 npm run apk:release）`);
  }
}

const token = readToken();
const release = await ensureRelease(token);
console.log(`[gitee] 发行版 #${release.id}（tag ${TAG}）`);

// 同名附件会重复堆：先列出来删掉旧同名，再传新的
const attachments = await api(token, `/releases/${release.id}/attach_files`);
const lines = [];
for (const [key, app] of targets) {
  for (const att of attachments.filter((a) => a.name === app.file)) {
    await api(token, `/releases/${release.id}/attach_files/${att.id}`, { method: "DELETE" });
    console.log(`[gitee] 删旧附件 ${app.file} #${att.id}`);
  }
  const ver = apkVersion(app.apk);
  const sizeMB = (fs.statSync(app.apk).size / 1048576).toFixed(1);
  const fd = new FormData();
  fd.append("file", new Blob([fs.readFileSync(app.apk)]), app.file);
  const up = await api(token, `/releases/${release.id}/attach_files`, { method: "POST", body: fd });
  console.log(`[gitee] ${app.label} ${ver} ${sizeMB}MB → ${up.browser_download_url}`);
  lines.push(`- [${app.label} ${ver}](${up.browser_download_url})（${sizeMB}MB）`);
}

// 发行版说明同步成当前版本清单（保留不在这次发布范围的另一行旧附件说明）
try {
  const fresh = await api(token, `/releases/${release.id}`);
  const oldBody = String(fresh.body || "");
  const kept = oldBody
    .split("\n")
    .filter((l) => l.trim() && !targets.some(([k]) => l.includes(`${APPS[k].label} v`) || l.includes(`/${APPS[k].file}`)));
  const body = [
    "Feudal3D 建模 + 考研数学 安卓安装包（发布脚本自动更新）。",
    "",
    ...lines,
    ...kept.filter((l) => !lines.some((n) => n === l)),
    "",
    `更新于 ${new Date().toLocaleString("zh-CN", { timeZone: "Asia/Shanghai" })}`,
  ].join("\n");
  await api(token, `/releases/${release.id}`, {
    method: "PATCH",
    headers: { "Content-Type": "application/x-www-form-urlencoded" },
    body: new URLSearchParams({ tag_name: TAG, name: RELEASE_NAME, body }),
  });
} catch (e) {
  console.warn(`[gitee] 发行版说明更新失败（附件已传好）：${e instanceof Error ? e.message : e}`);
}

console.log(`\n下载页：https://gitee.com/${OWNER}/${REPO}/releases/tag/${TAG}`);
