# 绑定已有 UI，或一次创建窗口脚本

已有脚本只缺引用时，选 **自动绑定组件**。从空布局开始时，选 **创建 UI 脚本**。两者都可以单独使用，也可以一直在 Inspector 里手工拖引用。[手册首页](../README.md) · [打开第一个窗口](UI.md#打开第一个窗口)

| 接入项 | 说明 |
| --- | --- |
| 所属包与依赖 | 主包 `com.kano.ylframework`，使用 Unity Editor 和 uGUI。无需选装包。 |
| 程序集 | 操作工具在 `YLFramework.Editor`。业务 asmdef 按使用的类型引用 `YLFramework.Runtime`、`UnityEngine.UI` 和自己的业务程序集。 |
| 命名空间 | 窗口和 View 使用 `YLFramework.Core`，列表和对话框使用 `YLFramework.UI`。创建时自行填写业务命名空间。 |
| 初始化 | 在编辑模式中选一个对象。预览和检查不启动 Root、Module 或资源服务。 |
| 生命周期与释放 | 工具只处理当前操作。脚本和 Prefab 由项目维护，业务窗口由所属 Module 打开与关闭。 |

## 第一次运行

用一个关闭按钮验证从布局到可开窗 Prefab 的完整流程。

1. 在 Project 下选可写的 `Assets` 业务目录，执行 **Assets → Create → YLFramework → UI 布局 → 普通窗口…**，另存为 `Inventory.prefab`。这一步只保存层级、图形和按钮。双击打开，能直接编辑布局。
2. 在 Prefab 模式中右键 Hierarchy 根，选 **YLFramework → 创建 UI 脚本**。也可以关闭 Prefab 模式后，在 Project 中选已保存的 Prefab 执行相同操作。
3. 选择 `Panel`，输入类名 `InventoryPanel`，选择业务目录。在「组件引用」勾选 `Close` 节点的 `Button`。展开该行，把字段名设为 `closeButton`，开启「生成点击事件」。在「更多设置」核对「编译后挂载」和「自动绑定」已开启，显示预设为「普通」。
4. 从底部确认「创建、挂载并绑定」，展开「预览源码」核对输出路径和代码，点 **创建脚本**。等待 Unity 编译。回到原目标，检查根上只有一个 `InventoryPanel`，`Close Button` 已引用原按钮。在 Prefab 模式中保存自己的改动。
5. 在新建的 `InventoryPanel.cs` 中把 `HandleCloseButton()` 的方法体写成 `Close();`。按 [UI 接入](UI.md#从空场景接入)准备好 Module 和 UI 根后，从 Inspector 直接引用此 Prefab 的 `InventoryPanel`，调用 `owner.OpenPanel(prefab)`。点击关闭按钮，窗口关闭。再次打开一次，点击仍只响应一次。

业务代码现在可以自由修改。若已有具体的 Panel 脚本，直接在布局根添加组件，按需要在组件上下文菜单使用 **YLFramework → 显示预设**，再绑定即可。不要在已含 View 或 Panel 的同一根上再挂第二个 View。

## 只补手写字段

例如在刚才的脚本里手写 `[UnityEngine.SerializeField] private UnityEngine.UI.Button sortButton;`，等编译完成，在 `Content` 下新增名为 `Sort` 的按钮。

1. 从脚本的 Inspector 组件菜单、Hierarchy 目标或 Project 中的业务 Prefab 选择 **YLFramework → 自动绑定组件**。有多个脚本时先确认目标组件。改选其他对象不会转移已经打开的操作。
2. 展开「扫描范围」可指定一个 Item 根和要跳过的子树。默认包含未激活节点，遇到子 View、Panel 或指定 Item 时保留其根，跳过内部节点。
3. 在「绑定预览」查看 `sortButton` 右侧的对象名或候选数。点击字段行可展开完整路径和选择器。唯一匹配的 uGUI 组件和 Transform 可预选。同名按钮需手动选一个。候选路径或脚本名称相同时，可通过序号和类型信息区分。拖入不属于目标的扫描边界时，先前范围与手选结果会保留。业务组件先确认用途，`GameObject` 需显式选择。已有有效的单项引用保留。数组和 `List<T>` 仅在主动选择后按层级顺序替换，请先核对数量。细调、清空或重排仍用 Inspector。
4. 勾选本次要修改的字段，核对底部的写入数量，点 **应用绑定**。收起字段保留当前选择。「未匹配」和「保留原引用」按需展开。已有 `closeButton`、持久 UnityEvent 和脚本文件不变。若提交时原目标、字段或候选已改变，这次不会写入。窗口重新扫描后会取消预勾选，请核对并重新选择。给 `Sort` 写事件处理逻辑仍由业务负责。

单项可从对象选择器或本地候选列表选择。贴图、ScriptableObject、列表条目 Prefab、Tips 的条目 Prefab 及其他外部资源用 Inspector 赋值。空字段未必需要配置，运行时赋值的引用可以保留为空。

## 如何选择输出和事件

「组件引用」直接列出 uGUI 可交互控件和图形组件。展开「其他组件」可选 Transform、布局组件或业务脚本。左侧勾选决定是否生成字段，点击行可查看完整路径、修改字段名和事件选项。收起后保留选择。

在「更多设置」可以更改命名空间、挂载、绑定和适用的显示预设。底部始终显示实际动作。展开「预览源码」可查看目标文件、程序集和带高亮的 C# 源码。长行可横向滚动，选中文字复制或点「复制源码」复制全文，保留原始缩进。

| 选项 | 结果 |
| --- | --- |
| 关闭「编译后挂载」 | 一次写入一个同名 `.cs`，自动绑定同时关闭。 |
| 只挂载 | 编译成功后把组件加到原对象。用 Inspector 或自动绑定补齐需要的引用。 |
| 挂载并绑定 | 编译后重新核对脚本、原目标和控件，再挂载并填写选中的本地字段。 |
| `Panel<TArgs>` | 填写可访问类型的完整名称，例如 `System.String`。即使不生成事件也有 `OnOpen`。按 `owner.OpenPanel(prefab, args)` 调用。 |
| `View`、`MonoBehaviour`、`Item` | 普通 View 使用现有视图生命周期。Item 是普通 MonoBehaviour，绘制和解绑方式见 [UIList](UIList.md)。 |

展开按钮或数值控件可分别设置「生成点击事件」或「生成值变化事件」。已连接的持久事件保留。为自定义 Button 等派生控件生成监听时，业务 asmdef 也要直接引用 `UnityEngine.UI`。脚本保留派生字段类型，监听使用 uGUI 基类事件。Panel 和 View 在 `OnViewEnabled`、`OnViewDisabled` 配对监听，普通组件在 `OnEnable`、`OnDisable` 处理。未绑定的控件跳过，已绑定控件正常工作。后续加字段无需再次创建脚本。两个工具窗口都支持 Ctrl 或 ⌘ 加 Enter 确认、Esc 取消。

## 布局、预设与成品控件

| 布局或控件 | 使用方式 |
| --- | --- |
| 普通、全屏、模态、HUD | 布局只提供视觉结构。创建脚本时显式选择预设。普通窗口参与 Top，全屏额外声明完整覆盖，模态额外阻止下层输入，HUD 不参与 Top 且默认图形不拦射线。 |
| 滚动列表、列表条目 | 可复制的 [UIList](UIList.md) 和条目模板。列表可直接放在独立 Canvas 上。需要自有条目时，将副本拖到列表的 Item Prefab。 |
| 对话框 | 已带组件的 [Dialog](Dialog.md)，从所属 Module 展示。自定义外观时改业务副本，保留根和按钮的引用。 |

显示预设只改 `modal`、`coversRoot`、`participatesInTop`。层、优先级、实例模式和缓存沿用原值。Dialog 始终保留 `modal`。修改预设不调整实际布局或射线目标。完整覆盖只用于确实遮住整个根的窗口。

## 保存、撤销和故障处理

- 场景、实例覆盖和 Prefab 模式里的操作使用 Unity 撤销，按自己的工作流程保存。Project 中直接操作已保存的 Prefab 会写入该资产。创建的新脚本与新 Prefab 需自行管理。遇到未保存修改时先处理原资产。
- 创建前若提示名称冲突、文件或 `.meta` 已存在，请换名或维护原文件。生成的类名和命名空间也不能遮蔽脚本实际引用的类型或命名空间。遇到冲突时，换用业务类名或填写独立的业务命名空间。业务目录必须属于可用的运行时程序集。缺引用时在自己的 asmdef 中核对，工具不会更改程序集。仅 Player 可用的类型不能在 Editor 挂载。
- 编译失败、取消或无法确认原对象时保留脚本。修复编译错误后核对原目标，手动 Add Component，再按需绑定。后续编译不会重新执行上一次挂载。
- 从目标菜单选择 **YLFramework → 检查 UI 引用**，在 Console 按资产、节点和字段定位失效引用、缺失脚本和可确认的无效持久事件。普通 Item 无需 Panel。窗口、根和 Tips 等专检仍从 [UI 资产准备](UI.md#资产准备)进入。检查只读，修复后可再次运行。

操作入口见 [Editor](Editor.md#编辑器入口)。列表、对话框和窗口过渡都有[独立的可运行样例](UI.md#窗口过渡与可见性)。
