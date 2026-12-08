## Context

基线为当前 `master`。现有 `UIImage`、`UIText`、`UITMPText` 提供几何提取入口，`HolderBatchRenderer` 和 `MaterialBinder` 提供单批几何构建与纹理绑定。现有 `HUD_8_TEX_SLOTS` 有七个图片槽和一个文字槽。普通文字使用 `_MainTex0`，TMP SDF 变体使用 `_MainTex`。验收复用这些已有能力的基线和资产，重点检查新的 Canvas 提交路径。

## Goals / Non-Goals

- 一个默认关闭、可恢复的根节点开关，为整个展示子树保留原有画面、布局和绘制顺序。
- 首版覆盖 Built-in 的 `Screen Space - Camera` 子树，验收环境为 Unity 2022.3.53f1 Editor。
- 范围止于单根、单 Mesh、单批。贴图重打包、超预算拆批、部分缓存、跨根合批、prefab 批量迁移及 Player 验收留待独立变更。

## Decisions

### 首版白名单

| 范围 | 支持条件 | 整树回退条件 |
| --- | --- | --- |
| Canvas | Built-in Play Mode，一个启用的 `Screen Space - Camera` 根 Canvas 和有效相机。原绘制项在同一 Canvas 内构成可保序区间。 | Overlay、World Space、SRP、Pixel Perfect、有效子 Canvas、独立排序、跨 Canvas、无法保序或脱离 UI 平面的变换。 |
| 图元 | 仓库适配的 `UIImage`、`UIText`、`UITMPText`。普通 RectTransform 和 Layout 容器可保留。 | 原生或未知 Graphic、改变绘制的派生类型、非 Graphic 驱动且实际绘制的 CanvasRenderer、混用 MeshRenderer 等其他绘制路径。 |
| 图片 | Simple、Sliced、Tiled、Filled，原始 Image 顶点生成，默认材质，有效 Sprite 或 Override Sprite，单纹理或 SpriteAtlas，顶点颜色。 | Use Sprite Mesh、Preserve Aspect、缺少有效 Sprite、分离 Alpha、自定义材质或未支持的采样。 |
| 文字 | 普通 `UIText` 或单图集 `UITMPText`，两类文字各自与图片合批。支持标准字号、对齐、换行、颜色，空字符串不占文字槽。批内 TMP 共用同一默认 SDF 材质。 | 混用两类文字、多图集、缺字体、有效富文本标签、自定义字体材质、TMP fallback glyph、内联 Sprite、多个子网格、下划线、删除线、高亮、Underlay 或 Glow。 |
| 效果与透明度 | 保持颜色和透明叠加。`UIImage`、`UIText` 上的 Outline、Shadow 和仓库 UIOutline 按原组件顺序应用。支持挂载缓存组件的根节点上一个 `CanvasGroup` 的 Alpha。 | 祖先或后代的有效 CanvasGroup、Mask、RectMask2D、ScrollRect、Stencil、裁剪、额外的材质或网格修改、自定义混合、CanvasRenderer 独立 tint 或 Alpha。 |
| 交互与所有权 | 展示图元的 Raycast Target 关闭，交互对象在子树外。非绘制容器和不影响绘制的禁用组件可保留。 | 有效交互组件、依赖源图元命中的代码、有效嵌套缓存或其他渲染器已接管图元。 |
| 容量 | 按 Texture 实例去重，最多七张图片纹理和一个文字图集。单批用 16 位索引，最多 64,999 个合并顶点。 | 第八张图片纹理、第二个文字图集、达到 65,000 个顶点、Shader 变体或 Mesh 提交不可用。 |

### Canvas 提交与根节点 Alpha

按原绘制顺序采集与预检，复用已有顶点和纹理槽协议，在原 Canvas 内提交专用输出。该输出保持在缓存根节点下并继承其 `CanvasGroup.alpha`。由原 Canvas 层级应用一次 Alpha，缓存顶点与材质保留源图元自己的颜色和 Alpha。保持子树内以及外部透明图元的前后关系。使用实际帧捕获确认 CanvasRenderer 提交仍能传递纹理槽与文字标记。

图片与普通文字复用各自的 UGUI 顶点生成和网格效果。TMP 保留源 SDF 几何和缩放数据，由 Canvas 材质执行相同的字形采样和 Alpha 混合。Canvas 提交使用 `TEXCOORD2` 传递原有图片槽编号和文字标记，纹理仍由 `MaterialBinder` 绑定。稳定帧只预检资格和输入。

### 原子切换与缓存失效

只在完整缓存可提交时抑制原绘制，保留原 Graphic 的启用、布局与交互设置。关闭、禁用、销毁或出现不兼容输入时，清除缓存输出并恢复原绘制。诊断提供 `Off`、`Cached`、`Fallback`，回退时记录原因和首个阻塞对象（如适用）。组件管理自己的输出、Mesh 和材质实例。

几何或绑定的有效输入改变后，在下一次可见提交前发布完整结果或回退。跟踪内容、布局、顺序、启用状态、Sprite、字体图集及影响资格的组件。无原生通知的外部资源原地变更由调用方显式失效。采集过程中图集变化时，恢复原 UGUI 并在输入稳定后重试。稳定帧复用已发布的 Mesh 和绑定。

调用 `UICacheAsMesh.Invalidate()` 可通知未触发 UGUI 或资源变更事件的原地修改。

## Risks / Trade-offs

- CanvasRenderer 的实际槽位与透明排序需要通过画面和 Frame Debugger 确认。提交无法还原画面时保持原路径，并将相应验收项保留为未通过。
- TMP 字形形状、位置、颜色和混合结果均纳入开关对照。用相同相机、背景、尺寸和内容捕获最终画面像素。不同字形刚好覆盖相同面积的情况也能被检出。
- 验收同时覆盖运行中变化。在不改变层级和 Graphic 属性的情况下给子节点添加不兼容组件，可验证稳定帧检查是否遗漏资格失效。

## Migration Plan

现有 prefab 保持原样。需要验证的展示子树在根节点挂载组件并显式开启。关闭开关即可恢复原 UGUI。

## Editor 验收夹具

在原 `HUDRenderTestSample` 中运行 PlayMode 的 `TestUICacheAsMesh`。夹具在运行时创建独立的 Screen Space - Camera Canvas、正交相机和 256 × 160 的 ARGB32 RenderTexture。相机关闭 HDR 和 MSAA，使用固定背景和独立的图层。两个八槽用例都使用相同的七张测试纹理、四种图片模式、网格效果及前后透明图元，分别使用 LegacyRuntime 和 Sample 默认 LiberationSans SDF。缓存关闭时先捕获 Alpha 为 1、0.5、0、1 的基准帧，再持续开启缓存重放这四个状态。对照同时验证基准确实包含子树和文字像素。

稳定帧用例通过 `UIData.CacheAsMesh.Capture`、`UIData.CacheAsMesh.Merge` 和 `UIData.CacheAsMesh.MeshUpload` 的 Profiler 标记验证。显式失效先提供正向对照，随后测量三个稳定帧。
