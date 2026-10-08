import * as THREE from "three";
import { bodyGeometry, decodeMesh, worldMatrix, type NativeBody, type SourceMesh } from "./feudal3dNative";
import { buildSheetGeometry, sheetSpecToSheetPart, type Feudal3dSheetSpec } from "./feudal3dSheet";

/** 缩略图只画实体网格，不截当前视口（视口可能是空的或被面板挡住）。 */
const THUMB_SIZE = 256;

type ThumbPart = {
  mesh?: SourceMesh;
  bodyMeshes?: SourceMesh[];
  nativeBodies?: NativeBody[];
  sheet?: Feudal3dSheetSpec;
};

export type Feudal3dThumbSnapshot = {
  components?: Array<{
    path?: string;
    configuration?: string;
    assembly?: boolean;
    suppressed?: boolean;
    hidden?: boolean;
    transformSI?: number[];
  }>;
  parts?: Record<string, ThumbPart>;
};

function meshGeometry(mesh: SourceMesh): THREE.BufferGeometry {
  const decoded = decodeMesh(mesh);
  const geometry = new THREE.BufferGeometry();
  geometry.setAttribute("position", new THREE.Float32BufferAttribute(decoded.positions, 3));
  geometry.setIndex(decoded.indices);
  geometry.computeVertexNormals();
  return geometry;
}

function addPartMeshes(group: THREE.Group, part: ThumbPart, matrix: THREE.Matrix4): void {
  const material = new THREE.MeshStandardMaterial({ color: 0x7f93a8, metalness: 0.18, roughness: 0.42 });
  const place = (geometry: THREE.BufferGeometry) => {
    const mesh = new THREE.Mesh(geometry, material);
    mesh.matrixAutoUpdate = false;
    mesh.matrix.copy(matrix);
    group.add(mesh);
  };
  if (part.sheet) {
    try { place(buildSheetGeometry(sheetSpecToSheetPart(part.sheet)).geometry); } catch { /* 单件失败不影响其余 */ }
    return;
  }
  if (part.nativeBodies?.length) {
    for (const body of part.nativeBodies) {
      try { place(bodyGeometry(body)); } catch { /* 跳过画不出的实体 */ }
    }
    return;
  }
  const meshes = part.bodyMeshes?.length ? part.bodyMeshes : part.mesh ? [part.mesh] : [];
  for (const mesh of meshes) {
    try { place(meshGeometry(mesh)); } catch { /* 跳过坏网格 */ }
  }
}

/** 装配快照 → 毫米、Z 朝上的网格组。没有可画的面时返回 null。 */
export function buildFeudal3dProjectGroup(snapshot: Feudal3dThumbSnapshot): THREE.Group | null {
  const parts = snapshot.parts ?? {};
  const group = new THREE.Group();
  const components = (snapshot.components ?? []).filter((c) => c && !c.assembly && !c.suppressed && !c.hidden);
  if (components.length) {
    for (const component of components) {
      const key = `${component.path ?? ""}|${component.configuration || "默认"}`;
      const part = parts[key];
      if (!part) continue;
      addPartMeshes(group, part, worldMatrix(component.transformSI));
    }
  } else {
    for (const part of Object.values(parts)) addPartMeshes(group, part, new THREE.Matrix4());
  }
  return group.children.length ? group : null;
}

/** 合并成一份几何（仍是毫米、Z 朝上），调用方负责 dispose。 */
export function collectFeudal3dProjectGeometry(snapshot: Feudal3dThumbSnapshot): THREE.BufferGeometry | null {
  const group = buildFeudal3dProjectGroup(snapshot);
  if (!group) return null;
  group.updateMatrixWorld(true);
  const positions: number[] = [];
  const indices: number[] = [];
  const v = new THREE.Vector3();
  group.traverse((obj) => {
    if (!(obj instanceof THREE.Mesh)) return;
    const pos = obj.geometry.getAttribute("position");
    const index = obj.geometry.getIndex();
    const base = positions.length / 3;
    obj.updateWorldMatrix(true, false);
    for (let i = 0; i < pos.count; i++) {
      v.fromBufferAttribute(pos, i).applyMatrix4(obj.matrixWorld);
      positions.push(v.x, v.y, v.z);
    }
    const count = index ? index.count : pos.count;
    for (let i = 0; i < count; i++) indices.push(base + (index ? index.getX(i) : i));
  });
  disposeObject(group);
  if (positions.length < 9 || indices.length < 3) return null;
  const geometry = new THREE.BufferGeometry();
  geometry.setAttribute("position", new THREE.Float32BufferAttribute(positions, 3));
  geometry.setIndex(indices);
  geometry.computeVertexNormals();
  return geometry;
}

function disposeObject(root: THREE.Object3D): void {
  root.traverse((obj) => {
    if (!(obj instanceof THREE.Mesh)) return;
    obj.geometry.dispose();
    const materials = Array.isArray(obj.material) ? obj.material : [obj.material];
    for (const material of materials) material.dispose();
  });
}

/** 等轴测渲染零件网格。画不出实体（空白）时返回空字符串。 */
export function renderFeudal3dThumbnail(snapshot: Feudal3dThumbSnapshot): string {
  const group = buildFeudal3dProjectGroup(snapshot);
  if (!group) return "";
  const scene = new THREE.Scene();
  scene.background = new THREE.Color(0xe7eef6);
  scene.add(group);
  scene.add(new THREE.AmbientLight(0xffffff, 0.72));
  const key = new THREE.DirectionalLight(0xffffff, 1.15);
  key.position.set(1, 1.4, 0.8);
  scene.add(key);
  const fill = new THREE.DirectionalLight(0xdbe7f5, 0.45);
  fill.position.set(-0.8, 0.3, -1);
  scene.add(fill);

  const box = new THREE.Box3().setFromObject(group);
  if (box.isEmpty()) {
    disposeObject(group);
    return "";
  }
  const size = box.getSize(new THREE.Vector3());
  const center = box.getCenter(new THREE.Vector3());
  const radius = Math.max(size.x, size.y, size.z, 1) * 0.5;
  const camera = new THREE.PerspectiveCamera(32, 1, Math.max(radius / 100, 0.01), radius * 40);
  camera.position.copy(center).add(new THREE.Vector3(1, 0.72, 1.15).normalize().multiplyScalar(radius * 4.4));
  camera.lookAt(center);
  camera.updateProjectionMatrix();

  let renderer: THREE.WebGLRenderer;
  try {
    renderer = new THREE.WebGLRenderer({ antialias: true, alpha: false, preserveDrawingBuffer: true });
  } catch {
    disposeObject(group);
    return "";
  }
  try {
    renderer.setSize(THUMB_SIZE, THUMB_SIZE, false);
    renderer.setClearColor(0xe7eef6, 1);
    renderer.render(scene, camera);
    const gl = renderer.getContext();
    const sample = new Uint8Array(THUMB_SIZE * 4);
    gl.readPixels(0, Math.floor(THUMB_SIZE / 2), THUMB_SIZE, 1, gl.RGBA, gl.UNSIGNED_BYTE, sample);
    const bg = [0xe7, 0xee, 0xf6];
    let ink = 0;
    for (let i = 0; i < sample.length; i += 4) {
      if (Math.abs(sample[i] - bg[0]) > 12 || Math.abs(sample[i + 1] - bg[1]) > 12 || Math.abs(sample[i + 2] - bg[2]) > 12) ink++;
    }
    if (ink < 8) return "";
    return renderer.domElement.toDataURL("image/png");
  } catch {
    return "";
  } finally {
    disposeObject(group);
    renderer.dispose();
    renderer.forceContextLoss();
  }
}
