# Basic Panels

在 Unity Package Manager 打开 **YLFramework → Samples → Basic Panels**，点击 **Import**。在导入目录打开 `BasicPanels.unity`，进入 Play Mode。

1. 点击 **Open A**，窗口显示 `Record A` 并捕获 A 的关闭回调。
2. 点击 **Present B**，同一个窗口显示 `Record B`。
3. 点击 **Run A callback**，界面显示 `A's saved close callback returned False.`，B 保持打开。
4. 点击 **Close current**，窗口消失，场景显示 `Current record closed: True.`。

**Open guide** 打开无参窗口 `GuidePanel`。`RecordPanel` 使用 `Panel<RecordPanelArgs>`，由 `OnOpen(RecordPanelArgs)` 刷新内容。`BasicPanelsDemo` 创建自己的 Module，绑定场景内的 `UIRootContext`，通过 Inspector 中的具体 Prefab 组件引用调用 `OpenPanel`。场景自带 Canvas 与模态遮罩，直接引用的 Prefab 无需配置项目表、Addressables 地址或导入 Resource Startup 样例。
