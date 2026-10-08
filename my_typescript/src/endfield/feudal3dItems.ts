import * as THREE from "three";
import { feudal3dProjectThumbUrl, loadFeudal3dProjectPicks, readFeudal3dProjectText } from "../feudal3dProjectFile";
import { collectFeudal3dProjectGeometry, type Feudal3dThumbSnapshot } from "../feudal3dThumbnail";

/** 终末地物品栏：直接用 Feudal3D 最近项目（同一份列表和缩略图），不再扫 feudal3d_models */
export type Feudal3dItem = {
  id: string;
  /** 项目 .f3d.json 绝对路径 */
  key: string;
  path: string;
  name: string;
  hasMesh: boolean;
  thumbnail: string;
};

/** mm → 场景单位：MMD 角色身高约 20 units ≈ 1.6m，即 1 unit ≈ 8cm */
const MM_TO_UNIT = 1 / 8;

const geometryCache = new Map<string, THREE.BufferGeometry>();

export async function fetchFeudal3dItems(): Promise<{ items: Feudal3dItem[]; project: string }> {
  const picks = await loadFeudal3dProjectPicks();
  const items = picks.filter((row) => row.exists).map((row) => ({
    id: row.path,
    key: row.path,
    path: row.path,
    name: row.name,
    hasMesh: true,
    thumbnail: feudal3dProjectThumbUrl(row.thumbnail),
  }));
  return { items, project: "最近项目" };
}

/** 读取最近项目里的零件网格，转成终末地场景几何（Y 朝上、落地、XZ 居中） */
export async function loadFeudal3dItemGeometry(key: string): Promise<THREE.BufferGeometry> {
  const cached = geometryCache.get(key);
  if (cached) return cached;
  const text = await readFeudal3dProjectText(key);
  let snapshot: Feudal3dThumbSnapshot;
  try {
    snapshot = JSON.parse(text) as Feudal3dThumbSnapshot;
  } catch {
    throw new Error("项目文件不是 JSON");
  }
  const geometry = collectFeudal3dProjectGeometry(snapshot);
  if (!geometry) throw new Error("该项目没有可放置的网格");
  geometry.scale(MM_TO_UNIT, MM_TO_UNIT, MM_TO_UNIT);
  geometry.rotateX(-Math.PI / 2);
  geometry.computeBoundingBox();
  const box = geometry.boundingBox ?? new THREE.Box3();
  const cx = (box.min.x + box.max.x) / 2;
  const cz = (box.min.z + box.max.z) / 2;
  geometry.translate(-cx, -box.min.y, -cz);
  geometry.computeVertexNormals();
  geometryCache.set(key, geometry);
  return geometry;
}
