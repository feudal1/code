import type { Feudal3dPartHandoff } from "./Feudal3dAssembly";
import { copyNativeBody, reconstructBody, type NativeBody, type SourceMesh } from "./feudal3dNative";
import { readFeudal3dProjectText, setFeudal3dProjectFilePath } from "./feudal3dProjectFile";
import type { Feudal3dSheetSpec } from "./feudal3dSheet";

type Comp = {
  name?: string;
  path?: string;
  configuration?: string;
  assembly?: boolean;
  suppressed?: boolean;
  hidden?: boolean;
};

type PartRow = {
  nativeBodies?: NativeBody[];
  sheet?: Feudal3dSheetSpec;
  mesh?: SourceMesh;
  bodyMeshes?: SourceMesh[];
};

type ProjectFile = {
  name?: string;
  sourcePath?: string;
  capturedAt?: string;
  components?: Comp[];
  parts?: Record<string, PartRow>;
};

function stem(name: string): string {
  return name.replace(/-\d+$/, "").trim();
}

function matches(comp: Comp, prefer: string): boolean {
  if (!prefer) return false;
  const name = (comp.name ?? "").trim();
  const pathStem = (comp.path ?? "").split(":").pop()?.trim() ?? "";
  return name === prefer || stem(name) === prefer || pathStem === prefer || prefer.endsWith(stem(name)) || (pathStem.length > 0 && prefer.endsWith(pathStem));
}

/** 读最近项目，整理成和装配页「去建模编辑」一样的零件交接。同时记住项目路径，编辑器保存才写回这个文件。 */
export async function loadFeudal3dPartHandoff(path: string, preferName: string): Promise<Feudal3dPartHandoff> {
  const text = await readFeudal3dProjectText(path);
  let snap: ProjectFile;
  try {
    snap = JSON.parse(text) as ProjectFile;
  } catch {
    throw new Error("项目文件不是 JSON");
  }
  if (!snap || typeof snap.parts !== "object" || snap.parts == null) throw new Error("不是 Feudal3D 项目文件");
  const parts = snap.parts;
  const comps = (snap.components ?? []).filter((c) => c && !c.assembly && !c.suppressed && !c.hidden);
  const prefer = preferName.trim();
  const comp = comps.find((c) => matches(c, prefer)) ?? comps[0];
  let key = "";
  let row: PartRow | undefined;
  if (comp) {
    key = `${comp.path ?? ""}|${comp.configuration || "默认"}`;
    row = parts[key];
  }
  if (!row) {
    key = Object.keys(parts)[0] ?? "";
    row = key ? parts[key] : undefined;
  }
  const name = (comp?.name || prefer || snap.name || "零件").trim() || "零件";
  const handoff: Feudal3dPartHandoff = {
    name,
    features: [],
    partKey: key || undefined,
    sourcePath: snap.sourcePath,
    capturedAt: snap.capturedAt,
  };
  if (row?.sheet) handoff.sheet = row.sheet;
  else if (row?.nativeBodies?.length) handoff.nativeBodies = row.nativeBodies.map(copyNativeBody);
  else {
    const meshes = row?.bodyMeshes?.length ? row.bodyMeshes : row?.mesh ? [row.mesh] : [];
    handoff.nativeBodies = meshes.map((mesh, i) => reconstructBody(mesh, `实体 ${i + 1}`));
  }
  setFeudal3dProjectFilePath(path);
  return handoff;
}
