## Why

现有 HUD 渲染器已具备多纹理合批能力。为已经搭好的展示型 UGUI 子树增加根节点开关，可复用这条路径，并保留原有层级、布局和画面。

## What Changes

- 新增默认关闭的 `CacheAsMesh` 开关。符合白名单的子树在所属 Canvas 内整体切换到单个缓存 Mesh。任何条件不满足时，整棵子树使用原 UGUI。
- 支持 Built-in `Screen Space - Camera` 下的 `UIImage`、`UIText` 和单图集 `UITMPText`，并保留受支持的网格效果、透明叠加及根节点 `CanvasGroup.alpha`。
- 沿用七张图片纹理加一个文字图集的单批预算。稳定帧复用缓存，输入变化后在下一次可见提交前更新或回退。
- 在 Unity 2022.3.53f1 Editor 验收新入口。以同一子树关闭缓存时的画面为基准，确认完整还原及实际单次绘制。

## Capabilities

### New Capabilities

- `ui-cache-as-mesh` 提供子树缓存、绘制替换、失效更新和整树回退。

### Modified Capabilities

## Impact

- UPM Runtime 新增根组件及必要的提取和提交逻辑，复用现有 UGUI/TMP 提取、顶点协议和纹理槽绑定。
- Sample 增加图形 PlayMode 用例，复用已有八槽材质和场景资产，由验收负责人在 Editor 检查实际提交。
