/** 终末地物品栏 → Feudal3D 零件编辑。页可能还没挂载，所以先记下再发事件。 */

export type Feudal3dEditRequest = {
  /** 项目 .f3d.json 绝对路径 */
  path: string;
  /** 最近列表里的显示名，用来在装配里对上那个零件 */
  name: string;
};

const EVENT = "feudal3d-edit-part";

let pending: Feudal3dEditRequest | null = null;

export function requestFeudal3dPartEdit(req: Feudal3dEditRequest): void {
  pending = { path: req.path, name: req.name };
  window.dispatchEvent(new CustomEvent<Feudal3dEditRequest>(EVENT, { detail: pending }));
}

export function peekFeudal3dPartEdit(): Feudal3dEditRequest | null {
  return pending;
}

export function takeFeudal3dPartEdit(): Feudal3dEditRequest | null {
  const req = pending;
  pending = null;
  return req;
}

export function subscribeFeudal3dPartEdit(cb: (req: Feudal3dEditRequest) => void): () => void {
  const onEvent = (event: Event) => {
    const req = (event as CustomEvent<Feudal3dEditRequest>).detail;
    if (req?.path) cb(req);
  };
  window.addEventListener(EVENT, onEvent);
  return () => window.removeEventListener(EVENT, onEvent);
}
