# YLFramework Overlap

`com.kano.ylframework.overlap` 提供调用方缓冲的二维/三维重叠与 Cast，以及支持 Enter / Stay / Exit 的持续检测组件。支持二维扇形/圆环解析查询、三维扇区/圆锥保守凸近似、局部 Union、二维 Area 与 Inspector 预览。

## 依赖与接入

- 依赖主包 `com.kano.ylframework`，直接声明 Unity 内置 physics 和 physics2d；不要求 Movement2D、Gameplay、RedDots 或 Save。
- 当前从源码使用本地 UPM 包，须为主包与本包提供明确来源；Git 接入不会由版本声明自动取得兄弟包。
- 查询、检测和自定义编辑器工具使用的公开 API 均在 `YLFramework.Overlap` 程序集和同名命名空间中。Unity 自动加载包内 Inspector 和场景预览，无需引用 `YLFramework.Overlap.Editor`。
- 安装步骤见[主包安装指南](https://github.com/KONOK-A/YLFramework-dev/blob/main/PackageSources/com.kano.ylframework/Documentation~/Installation.md)，框架入门见[快速开始](https://github.com/KONOK-A/YLFramework-dev/blob/main/PackageSources/com.kano.ylframework/Documentation~/QuickStart.md)。这些跨包资料按包 ID 和包内路径定位。

## 开始使用

一次查询用 `OverlapQuery2D/3D`，明确世界形状、Filter、物理场景和调用方数组。连续检测用 `OverlapDetector2D/3D`，配置局部 Composite，再手动采样或选择自动模式。单次查询只在 `OverlapQueryStatus.Complete` 时得到完整集合。持续检测看 `Sample()` 返回值的 `IsCommitted` 确认本轮是否已提交，`IsCompleted` 表示通知也已完成。缓冲截断或无效不能按未命中处理。

## 手册

[使用手册](Documentation~/README.md) 提供按任务组织的完整说明：

- [Query 与 Cast](Documentation~/Queries.md)：世界形状、Filter、容量、排序与失效原因。
- [二维扇形与圆环](Documentation~/Geometry2D.md)：解析几何、容差、目标类型和提取预算。
- [三维扇区与圆锥](Documentation~/Geometry3D.md)：近似精度、私有物理世界、支持目标与释放。
- [持续检测与作者工具](Documentation~/Detectors.md)：采样、完整差分、Contact、Area、Inspector 和预览。

## 许可证

[MIT](LICENSE.md)。
