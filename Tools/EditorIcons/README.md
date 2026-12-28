# YL 编辑器图标源文件

这里保留从 [lucide-static 1.96.0](https://www.npmjs.com/package/lucide-static/v/1.96.0) 的 `icons/` 选出的 SVG 原件，仅用于维护编辑器图标。版权归 Lucide Icons and Contributors 以及相应的 Feather 原作者所有。请保留 [完整 ISC 与 MIT 声明和 Feather 清单](../../PackageSources/com.kano.ylframework/Editor/Licenses/Lucide-LICENSE.txt)，单独再分发源图或导出图片时也应随附。新增或升级图标时按实际来源更新许可。

## 更新一张图标

1. 从对应版本的官方包取同名 SVG，保留原始路径、24 × 24 画板、2 单位描边、圆角和留白。图标名与共享样式中的 `yl-icon-<名称>` 对应。
2. 在透明画布上以白色渲染。常规图标输出 32 × 32，兼作空状态的 `file`、`folder`、`search` 输出 64 × 64。当前图片采用 Chromium SVG 渲染，在目标长宽的 4 倍下绘制，再用 Canvas 2D 的高质量平滑缩小到目标尺寸并导出 RGBA PNG。渲染参数仅作用于导出副本。
3. PNG 放在主包 [Styles/Icons](../../PackageSources/com.kano.ylframework/Editor/Common/UI/Styles/Icons)。`chevron-right.svg` 复用 [Disclosure.png](../../PackageSources/com.kano.ylframework/Editor/Common/UI/Styles/Disclosure.png) 的原路径与 GUID，方向由控件旋转决定。更新图片保留原有元数据。新图由 Unity 生成元数据，使用 GUI、透明、Clamp 与无压缩。32 × 32 图标关闭 Mip Maps，使用 Bilinear，减少工具栏细线发虚。64 × 64 的三个图标保留 Mip Maps 和 Trilinear，兼顾小尺寸搜索框和大尺寸空状态。
4. 在 [共享样式](../../PackageSources/com.kano.ylframework/Editor/Common/UI/Styles/YLEditorControls.uss) 绑定图形。主题负责着色，业务纹理按原色预览。用实际窗口检查小尺寸、深浅主题、禁用与选中状态，并确认导出包内有图片、配套元数据和许可证。
