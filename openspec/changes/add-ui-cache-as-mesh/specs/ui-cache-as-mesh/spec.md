## ADDED Requirements

### Requirement: Explicit opt-in and atomic subtree fallback

根节点组件 SHALL 提供默认关闭的 `CacheAsMesh` 开关。开启时 SHALL 仅接管 Built-in Play Mode 中位于同一个有效 `Screen Space - Camera` 根 Canvas 的可保序展示子树。支持仓库适配的 `UIImage`、`UIText`、`UITMPText`，以及普通布局容器。有效遮罩、裁剪、独立排序、未知绘制、交互和其他接管者均 SHALL 触发整树回退。任一图元、效果、资源、容量或提交不满足支持条件时，系统 SHALL 保持或恢复原 UGUI 输出。组件 SHALL 保留层级、布局、源图元启用状态和交互设置，并公开当前路径与回退的首个阻塞原因及对象（如适用）。

#### Scenario: The component starts off or is removed

- **WHEN** 组件新挂载、开关关闭、组件禁用或销毁
- **THEN** 缓存输出为空，原子树按其启用状态和绘制设置正常工作

#### Scenario: A visible unsupported node is present at startup

- **WHEN** 启用缓存时存在有效未知 Graphic、遮罩或开启 Raycast Target 的源图元
- **THEN** 整树保持原 UGUI，诊断指出阻塞条件，源对象的启用和交互状态保持原值

#### Scenario: An unsupported component is added after publication

- **WHEN** 缓存稳定后激活原本隐藏的不支持图元，或给已有子节点添加有效 CanvasGroup
- **THEN** 下一次可见帧前撤回缓存，所有源图元按原 UGUI 绘制

#### Scenario: The batch exceeds the resource budget

- **WHEN** 可见内容需要第八张不同图片纹理、第二个文字图集或至少 65,000 个合并顶点
- **THEN** 整树恢复原 UGUI，缓存路径没有任何分批输出

### Requirement: Root CanvasGroup alpha

缓存 SHALL 支持与缓存组件位于同一根节点的单个 `CanvasGroup.alpha`，并在 Canvas 的原有层级中产生等同于原 UGUI 的透明叠加。祖先或后代出现有效 CanvasGroup 时 SHALL 整树回退。

#### Scenario: The root alpha changes while cached

- **WHEN** 缓存子树及其外侧透明兄弟发生重叠，依次将根节点 Alpha 设为 1、0.5、0，并恢复到 1
- **THEN** 各状态的最终画面分别与原 UGUI 一致，根外图元的透明度不受影响，根节点保持缓存路径

### Requirement: Full visual fidelity and one Canvas draw

缓存 SHALL 保留支持图元的布局、几何、字形、纹理、颜色、效果以及子树内与根外图元的前后顺序。图片 SHALL 支持标准材质下的 Simple、Sliced、Tiled、Filled 及有效 Override Sprite。文字 SHALL 支持普通 `UIText` 或同一默认 SDF 材质的单图集 `UITMPText`，混用两类文字时整树回退。`UIImage` 和 `UIText` 上支持的 Outline、Shadow、UIOutline SHALL 按原组件顺序应用。符合条件且有可见内容的子树 SHALL 在所属 Canvas 内提交一个使用现有槽位协议的 draw call。图片槽按 Texture 实例去重，原图元 SHALL 没有重复提交。

#### Scenario: Four image modes and stock mesh effects are enabled

- **WHEN** 同一子树含 Simple、Sliced、Tiled、Filled 图片和 Outline、Shadow、UIOutline 网格效果
- **THEN** 启用缓存的几何、颜色和最终画面与原 UGUI 一致

#### Scenario: Seven image textures and one legacy or TMP font atlas are used

- **WHEN** 子树包含七张不同图片纹理，并分别使用普通 UIText 或同一默认材质的单图集 UITMPText
- **THEN** 两组各使用正确的八槽变体提交一次 draw call，七图及全部字形采样正确，最终画面与关闭缓存时一致

#### Scenario: Transparent graphics overlap inside and around the subtree

- **WHEN** 子树内的半透明图元互相遮叠，且与根前后的半透明兄弟重叠
- **THEN** 开关缓存前后的最终合成画面一致，不能保序时整树回退

### Requirement: Mesh reuse and invalidation before visible submission

稳定状态 SHALL 复用已发布的几何和纹理绑定，无需重新生成、合并或上传 Mesh。支持范围内发生内容、布局、顺序、启用状态或资源变更时，系统 SHALL 在下一次可见帧前发布完整新结果或恢复原 UGUI。

#### Scenario: Stable frames are followed by content and layout changes

- **WHEN** 已缓存子树运行若干稳定帧，再改变文字、Sprite、填充、相对布局或兄弟顺序
- **THEN** 稳定帧复用缓存，改变后的第一个可见帧只显示新内容

#### Scenario: A font atlas changes during capture

- **WHEN** 采集期间文字图集变更，先前采集的 UV 已失效
- **THEN** 旧 UV 不进入可见提交，原 UGUI 负责显示直到完整缓存可重新发布
