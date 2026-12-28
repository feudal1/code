/**
 * 安卓 APK 发布到 Gitee 发行版（替代 InfinityFree FTP 上传）。
 *
 * 四个包挂同一个发行版：feudal_1/code 的 tag `apks`「安卓安装包」。
 * 文件名固定 feudal3d.apk / kaoyan.apk / story.apk / tvplay.apk → 下载链接稳定：
 *   https://gitee.com/feudal_1/code/releases/download/apks/feudal3d.apk
 *   https://gitee.com/feudal_1/code/releases/download/apks/kaoyan.apk
 *   https://gitee.com/feudal_1/code/releases/download/apks/story.apk
 *   https://gitee.com/feudal_1/code/releases/download/apks/tvplay.apk
 *
 * 用法：
 *   node scripts/publish-apks-gitee.mjs             # 四个包都发
 *   node scripts/publish-apks-gitee.mjs feudal3d    # 只发一个
 *   node scripts/publish-apks-gitee.mjs kaoyan
 *   node scripts/publish-apks-gitee.mjs story
 *   node scripts/publish-apks-gitee.mjs tvplayer
 *   node scripts/publish-apks-gitee.mjs gamebuddy
 *   node scripts/publish-apks-gitee.mjs pet
 *   node scripts/publish-apks-gitee.mjs kancolle   # 仅公开发布包 kancolle-public.apk（无内置 VPN/订阅）
 *
 * 凭据：E:\code\gitee_token.txt（第二行 32 位 token；也可 GITEE_TOKEN 环境变量）。
 * APK 先各自打包：feudal3d / ts-assistant\apk-* 用 `npm run apk:release`，tv-player 用 `build.ps1`。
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
  story: {
    label: "剧情对话",
    file: "story.apk",
    apk: path.join(codeRoot, "ts-assistant", "apk-story", "android", "app", "build", "outputs", "apk", "release", "app-release.apk"),
  },
  kancolle: {
    label: "feudalkancolle 舰C（公开版）",
    file: "kancolle.apk",
    apk: path.join(codeRoot, "feudalkancolle", "android", "kancolle-public.apk"),
    manifest: path.join(codeRoot, "feudalkancolle", "android", "AndroidManifest.xml"),
  },
  tvplayer: {
    label: "电视播放器",
    file: "tvplay.apk",
    apk: path.join(codeRoot, "tv-player", "tvplay.apk"),
    manifest: path.join(codeRoot, "tv-player", "AndroidManifest.xml"),
  },
  gamebuddy: {
    label: "陪玩转播",
    file: "gamebuddy.apk",
    apk: path.join(codeRoot, "game-buddy", "android", "gamebuddy.apk"),
    manifest: path.join(codeRoot, "game-buddy", "android", "AndroidManifest.xml"),
  },
  pet: {
    label: "陪玩桌宠",
    file: "pet.apk",
    apk: path.join(codeRoot, "game-buddy", "android-pet", "gamebuddy-pet.apk"),
    manifest: path.join(codeRoot, "game-buddy", "android-pet", "AndroidManifest.xml"),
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

function apkVersion(apkPath, manifestPath) {
  try {
    const meta = JSON.parse(
      fs.readFileSync(path.join(path.dirname(apkPath), "output-metadata.json"), "utf8"),
    );
    const el = meta?.elements?.[0];
    return {
      label: el?.versionName ? `v${el.versionName}` : "",
      versionName: String(el?.versionName || ""),
      versionCode: Number(el?.versionCode) || 0,
    };
  } catch {
    /* 非 Gradle 包装下面手写 manifest 版本 */
  }
  if (manifestPath && fs.existsSync(manifestPath)) {
    const xml = fs.readFileSync(manifestPath, "utf8");
    const versionName = xml.match(/android:versionName="([^"]+)"/)?.[1] || "";
    const versionCode = Number(xml.match(/android:versionCode="([^"]+)"/)?.[1]) || 0;
    return { label: versionName ? `v${versionName}` : "", versionName, versionCode };
  }
  return { label: "", versionName: "", versionCode: 0 };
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
    /* 404 或偶发 API 失败 → 再列发行版按 tag 找 */
    try {
      const all = await api(token, "/releases?per_page=100");
      if (Array.isArray(all)) {
        const hit = all.find((r) => r.tag_name === TAG);
        if (hit) return hit;
      }
    } catch {
      /* 继续尝试创建 */
    }
  }
  try {
    return await api(token, "/releases", {
      method: "POST",
      headers: { "Content-Type": "application/x-www-form-urlencoded" },
      body: new URLSearchParams({
        tag_name: TAG,
        name: RELEASE_NAME,
        target_commitish: "master",
        body: "Feudal3D 建模 + 考研数学 + 剧情对话 + 电视播放器 + 陪玩桌宠 安卓安装包（发布脚本自动更新）。",
      }),
    });
  } catch (e) {
    const msg = String(e?.message || e);
    if (msg.includes("已经存在") || msg.includes("already exists")) {
      return await api(token, `/releases/tags/${TAG}`);
    }
    throw e;
  }
}

const only = process.argv[2];
const targets = Object.entries(APPS).filter(([k]) => !only || k === only);
if (!targets.length) throw new Error(`未知包名 ${only}（可选 ${Object.keys(APPS).join(" / ")}）`);
for (const [key, app] of targets) {
  if (!fs.existsSync(app.apk)) {
    throw new Error(`找不到 ${key} 的 release 包：${app.apk}（先构建对应 APK）`);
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
  const ver = apkVersion(app.apk, app.manifest);
  app.version = ver;
  const sizeMB = (fs.statSync(app.apk).size / 1048576).toFixed(1);
  // 显式带 APK MIME——不带类型时 Gitee 按内容嗅探成 application/zip，浏览器下载下来变压缩包要改名
  const fd = new FormData();
  fd.append(
    "file",
    new Blob([fs.readFileSync(app.apk)], { type: "application/vnd.android.package-archive" }),
    app.file,
  );
  const up = await api(token, `/releases/${release.id}/attach_files`, { method: "POST", body: fd });
  console.log(`[gitee] ${app.label} ${ver.label} ${sizeMB}MB → ${up.browser_download_url}`);
  app.downloadUrl = up.browser_download_url;
  lines.push(`- [${app.label} ${ver.label}](${up.browser_download_url})（${sizeMB}MB）`);
}

// apks.json 版本清单：App 启动自检拉这个固定直链比 versionCode，判断有没有新版。
// 只发一个包时另一个包沿用线上旧清单，别拿本地未发布的构建号虚报新版。
try {
  let prevManifest = {};
  try {
    const r = await fetch(
      `https://gitee.com/${OWNER}/${REPO}/releases/download/${TAG}/apks.json`,
      { signal: AbortSignal.timeout(10000) },
    );
    if (r.ok) prevManifest = await r.json();
  } catch {
    /* 首次发布没有旧清单 */
  }
  for (const att of attachments.filter((a) => a.name === "apks.json")) {
    await api(token, `/releases/${release.id}/attach_files/${att.id}`, { method: "DELETE" });
  }
  const manifest = { updatedAt: new Date().toISOString() };
  for (const [key, app] of Object.entries(APPS)) {
    const prev = prevManifest?.[key];
    if (app.downloadUrl) {
      const v = app.version ?? { versionName: "", versionCode: 0 };
      manifest[key] = {
        versionName: v.versionName,
        versionCode: v.versionCode,
        sizeBytes: fs.statSync(app.apk).size,
        url: app.downloadUrl,
        label: app.label,
      };
    } else {
      manifest[key] = prev ?? {
        versionName: "",
        versionCode: 0,
        sizeBytes: 0,
        url: `https://gitee.com/${OWNER}/${REPO}/releases/download/${TAG}/${app.file}`,
        label: app.label,
      };
    }
  }
  const fd = new FormData();
  fd.append("file", new Blob([JSON.stringify(manifest, null, 2) + "\n"], { type: "application/json" }), "apks.json");
  const up = await api(token, `/releases/${release.id}/attach_files`, { method: "POST", body: fd });
  console.log(`[gitee] 版本清单 → ${up.browser_download_url}`);
} catch (e) {
  console.warn(`[gitee] apks.json 上传失败（APK 已传好）：${e instanceof Error ? e.message : e}`);
}

// 发行版说明同步成当前版本清单（保留不在这次发布范围的另一行旧附件说明）
try {
  const fresh = await api(token, `/releases/${release.id}`);
  const oldBody = String(fresh.body || "");
  const kept = oldBody
    .split("\n")
    .filter((l) => l.trim() && !targets.some(([k]) => l.includes(`${APPS[k].label} v`) || l.includes(`/${APPS[k].file}`)));
  const body = [
    "Feudal3D 建模 + 考研数学 + 剧情对话 + 电视播放器 + 陪玩桌宠 安卓安装包（发布脚本自动更新）。",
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

console.log(`\n下载页：https://gitee.com/${OWNER}/${REPO}/releases/latest`);
