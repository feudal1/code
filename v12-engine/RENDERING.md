# 机械可视化渲染 / 爆炸图制作笔记

这套页面共用一套「深色影棚 + 交互爆炸图」配方，已用在三个页面并移植进 Feudal3D。
下次做同类东西按这份清单抄即可。

| 页面 | 内容 |
|------|------|
| `index.html` | 程序化 V12 发动机（按 DeepSeek 提示词，单文件零资源） |
| `explode.html` | 下载的 GLB 装配体（Khronos GearboxAssy）自动爆炸图 |
| `gearbox.html` | 程序化两级减速箱（推荐参考，结构最干净） |
| `prompt.txt` | B 站视频里的原始提示词存档 |
| Feudal3D | 影棚渲染已做成可切换模式：`setStudio()`，建模页「更多 → 视图 → 影棚渲染」、装配页视图菜单同款 |

## 1. 影棚渲染配方（three.js）

核心五件套，缺一不可：

```js
// ① 深色渐变背景（CanvasTexture 竖向渐变，比纯色高级）
const c = document.createElement("canvas"); c.width = 16; c.height = 256;
const g = c.getContext("2d");
const grad = g.createLinearGradient(0, 0, 0, 256);
grad.addColorStop(0, "#232833"); grad.addColorStop(0.55, "#14171d"); grad.addColorStop(1, "#0a0c10");
g.fillStyle = grad; g.fillRect(0, 0, 16, 256);
const bg = new THREE.CanvasTexture(c);
bg.colorSpace = THREE.SRGBColorSpace;
scene.background = bg;

// ② PMREM 环境反射（RoomEnvironment 内置，零资源文件，PBR 高光全靠它）
const pmrem = new THREE.PMREMGenerator(renderer);
scene.environment = pmrem.fromScene(new RoomEnvironment(), 0.04).texture;
pmrem.dispose();

// ③ ACES 色调映射
renderer.toneMapping = THREE.ACESFilmicToneMapping;
renderer.toneMappingExposure = 1.0;

// ④ 三点灯位：冷色半球光 + 强主光 + 蓝色轮廓光（rim 是让边缘从暗背景里跳出来关键）
scene.add(new THREE.HemisphereLight(0x93a7c9, 0x11141a, 0.55));
const key = new THREE.DirectionalLight(0xffffff, 2.4); key.position.set(140, 240, 160);
const rim = new THREE.DirectionalLight(0xbfd4ff, 1.6); rim.position.set(-120, 200, -180);
const fill = new THREE.DirectionalLight(0x9db4e8, 0.5); fill.position.set(-160, 100, -120);

// ⑤ 软阴影：ShadowMaterial 承接面（只显影子不显面）+ PCFSoft
renderer.shadowMap.enabled = true;
renderer.shadowMap.type = THREE.PCFSoftShadowMap;
key.castShadow = true;
const sh = key.shadow;
sh.mapSize.set(2048, 2048);
sh.camera.left = sh.camera.bottom = -400; sh.camera.right = sh.camera.top = 400;
sh.camera.near = 10; sh.camera.far = 1200; sh.bias = -0.0006;
const ground = new THREE.Mesh(new THREE.PlaneGeometry(6000, 6000), new THREE.ShadowMaterial({ opacity: 0.42 }));
ground.rotation.x = -Math.PI / 2; ground.position.y = -0.02; ground.receiveShadow = true;
// 场景内 mesh 逐个：castShadow = true; receiveShadow = true;
```

材质：`MeshStandardMaterial`，金属件 `metalness 0.8~1.0 + roughness 0.25~0.45`，
铸铁/塑料 `metalness ~0.1 + roughness 0.55+`。环境反射下粗糙度决定高级感，别全给成镜面。

可选加分项（V12 用了）：`EffectComposer` + `UnrealBloomPass`（弱泛光，threshold ~0.9 防止全屏糊）
+ `OutlinePass`（选中描边）。CAD 工具慎用 Bloom——depthTest:false 的辅助线会被一起泛光。

## 2. 爆炸图算法

**零件发现**：按「含 mesh 的节点」递归分组（GLB 顶层可能是空节点/大组，别按顶层子节点分）。
名字在 mesh 层不在 node 层时，取 `node.children[0].name` 兜底。

**方向**：零件包围盒中心 − 装配中心 → 单位向量 × 层级距离。

```js
// 世界方向要转成零件局部坐标再施加位移（父节点可能带旋转/缩放！）
const q = part.parent.getWorldQuaternion(new THREE.Quaternion()).invert();
const s = part.parent.getWorldScale(new THREE.Vector3());
const local = worldDir.clone().applyQuaternion(q).divide(s);
part.position.copy(part.userData.p0).addScaledVector(local, dist * t);
```

**编排**：真实拆装顺序比纯径向炸好看。gearbox.html 的做法：全部沿轴 ±X 滑出，
端盖 → 端板 → 轴承 → 齿轮轴系层层错峰（每层 delay = index × 0.12，t 用 smoothstep 单件插值）。

**相机跟随**：全炸包围盒按取景基（view right/up/normal）逐角点反推所需距离，
`dolly = max(1, 炸开所需距 / 装配所需距)`，爆炸进度 t 直接乘相机距离——不要手调系数。

## 3. 程序化机械建模套路

- 阶梯轴：`LatheGeometry` 车削轮廓（半径, 高度 对数组），轴肩/键槽台阶都是轮廓点
- 齿轮：`Shape` 梯形齿廓 → `ExtrudeGeometry`，齿数 z、模数 m、分度圆 r = m·z/2，
  啮合中心距 = r1 + r2（齿轮对严格算距离才能咬合不穿插）；大齿轮加 `holes` 减重孔 + 轮毂段
- 轴承：内外圈各一段 Lathe 环 + 8~12 钢球 `InstancedMesh`（同半径圆周均布）
- 螺栓/钢球/气门等重复件：`InstancedMesh` + `setMatrixAt`，别逐个 new Mesh（V12 48 气门就 4 个 instanced 组）
- 活塞连杆运动学：`s(θ) = r·cosδ + √(L² − r²sin²δ)` 逐帧解算，连杆两端 `lookAt` 对目标点

## 4. 移植到宿主渲染器（Feudal3dEngine 做法）

- 灯光、背景、环境、阴影面全部**懒创建**，只在第一次开影棚时建，之后用 visible/强度切换
- `renderer.shadowMap.enabled` 只开一次永不关（反复开关会让已编译材质的阴影分支失效），
  用 `keyLight.castShadow` + 承接面 `visible` 控制
- 新网格进场要补 `castShadow/receiveShadow`：模型变更处置 `studioShadowDirty`，渲染循环里脏了才 traverse
- `scene.background` 保存原 Color 常量引用（`CAD_BG`），还原时赋回
- dispose 时手动释放 `studioBg` / `studioEnv`（场景 traverse 只覆盖 Mesh，不管 Texture/RenderTarget）
- 持久化 `localStorage` 一个 key 两页共用；`#studio` hash 直接进影棚（可当分享链接/截图参数）

## 5. 踩过的坑

- `copy(target).add(clone().sub(target))`：参数求值顺序，`copy` 先把相机挪走再算 sub——先算偏移再改
- GLB 模型几何中心偏离原点 ~160 单位：取景要以「零件包围盒中心的中位数」为准，离群件剔除
- 爆炸方向世界空间算、位移局部空间施加：必须过一遍父级四元数逆 + 缩放逆
- 初始化顺序：`let`/`const` 的 TDZ——animate 引用 `clock`/`dollyMax`/`B` 之类的要排在声明之后
- `instancedMesh.frustumCulled`：包围球不含实例偏移时会被误剔除，要么关要么手动算 boundingSphere
- Edge headless 截图 exit code 1 但图其实写了，别只看退出码
