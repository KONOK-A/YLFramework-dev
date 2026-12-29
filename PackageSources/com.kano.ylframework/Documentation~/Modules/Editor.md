# Editor 扩展与资产维护

> [文档首页](../README.md) · [架构](../Architecture.md) · [Attributes](Attributes.md) · [Help](Help.md)

| 接入项 | 说明 |
| --- | --- |
| 所属包与依赖 | 主包 `com.kano.ylframework`。选装包提供各自的菜单和作者工具。 |
| 程序集 | 扩展工具引用 `YLFramework.Editor`。直接使用框架运行时类型时另引 `YLFramework.Runtime`。 |
| 命名空间 | 公共工具使用 `YLFramework.Editor.Common`，其他工具按模块引入。 |
| 初始化 | 从 Unity 顶栏 `YLFramework` 打开工具。自定义扩展放在仅限 Editor 的程序集。 |
| 生命周期与释放 | 由工具管理窗口、订阅和临时资源。使用工程持有生成的资产和配置。 |

## 编辑器入口

从 Unity 顶栏的 `YLFramework` 打开工具。选装包按安装组合提供对应命令。导入带有编辑器工具的样例后，可在 `样例` 中找到创建命令。

| 顶栏位置 | 可用操作 |
| --- | --- |
| 资源工作台 | 编排资源、构建与交付、运行诊断。Windows 快捷键为 `Ctrl+Shift+R` |
| HybridCLR 构建 | 配置并构建原生基座或内容更新 |
| 数据 | 通用数据配置、Excel 数据工作簿、Excel 转 JSON |
| 玩法 | 技能配置、Buff 配置、效果配置、装备配置、任务配置、状态机编辑器 |
| 诊断 | 音频诊断、红点诊断、校验选中 UI 资产 |
| 维护 | 刷新技能、Buff 或任务脚本绑定，校验框架 UI 资产，打开持久化数据目录 |
| 帮助 | 在模块下拉中选择指南和 API 参考 |

需要先选定对象时，按以下位置操作。

- **Project 右键 → YLFramework** 可定位或添加资源、编辑数据工作簿，以及处理玩法数据和本地化引用。导入前先在预览中检查变更。
- **Assets → Create → YLFramework** 可生成 `Core/Module`，创建通用数据、玩法、音频和 HybridCLR 配置。状态机控制器和状态脚本位于「玩法」。
- **Inspector** 中的本地化组和引用字段通过上下文菜单 `YLFramework/本地化` 提供校验、复制或定位操作。添加组件时可在 `Add Component/YLFramework` 下按分类查找，也可搜索英文组件名。
- **Project Settings → YLFramework** 提供「分析器规则」和选装的 Buff 设置页。脚本定位分析器时使用 `Project/YLFramework/Analyzers`。

独立窗口跟随编辑器的深浅主题，Inspector、项目设置和场景工具沿用 Unity 的原生外观。配表窗口变窄时，可用页签在列表和详情间切换。

在支持拖动排序的配表列表里，按住已选行拖到上、下边缘，列表会继续滚动。移回中间可停止滚动，松开后按插入线放置，按 Esc 取消。拖选输入框里的文字不会改变行序。

选择效果、条件参数或状态脚本时，输入关键词筛选。列表中高亮的是按 Enter 将确认的候选，✓ 只标记能唯一确定的当前绑定，两者可以是不同条目。筛选后若没有保留选中项，会高亮首个可选项。没有可选项时，按 Enter 不会提交。输入和移动高亮都不会改写配置。用方向键移动，按 Enter 确认，按 Esc 返回或关闭。

通过 `EditorApplication.ExecuteMenuItem` 调用命令时，传入完整菜单路径，例如 `"YLFramework/资源工作台"`。刷新脚本绑定会扫描对应配表并保存资产。定位持久化数据目录可调用 `YLFramework.Editor.Tools.OpenFolder.OpenPersistentFolder()`。

## 扩展开发

主包 Editor 程序集为 `YLFramework.Editor`，选装包的作者工具归各自安装单元，见[程序集清单](../Architecture.md#目录与程序集)。

## 资产编辑

- 区分只读查询和显式修改；只修改明确选择或拥有的资产，按操作使用 `SerializedObject` / `SerializedProperty`、Undo 与 Prefab 保存机制。方法名或 getter 形式不是无副作用保证。
- 配置定义与运行实例分开。外部引用只解除关联，不因其出现在列表里就删除外部文件。
- 使用工程的配置数据位于 `Assets/YLFrameworkData` 等明确所有者根，不是 UPM 包输入。安装、更新或移除包不覆盖或删除这些数据。
- 配置图标时，填写 Project ID 和项目内路径，例如 `inventory` 和 `icons/star`。使用内嵌选择器时，点下箭头选项目，再点圆点选资源地址。候选来自工程已有的 Addressables 配置。独立窗口中可将焦点移到图标按钮，按 Enter 打开菜单，按 Esc 取消。`EditorAssetTool` 默认在工程已有的 Addressables 设置中按 `inventory/icons/star` 精确匹配主资产，区分大小写。在配置窗口中展开「图标」，沿右侧方框核对图片，单击可定位原资产。收起后仍可查看地址末段，悬停可看完整地址。未配置时列表显示短横线。只填写一项、地址未找到或对应多个资产时，独立配置窗口显示警告，悬停可查看原因。资产已找到但 Unity 暂无预览时显示缺图标记。详情中的定位只指向已解析的项目资产。预览不启动资源服务，也不代表资产已发布到 Catalog。
- 默认解析器由 Resource 编辑器安装，不覆盖已有的 `EditorAssetTool.PreviewResolver`。临时替换时保存并恢复原委托，显式清空会停用预览解析。
- 剪贴板与序列化属性扩展的限制见 [Attributes](Attributes.md#编辑器剪贴板)，不要直接覆盖共享资源来实现预览。

`ProjectSettingsScriptableObject<T>.Instance` 在设置缺失时会创建默认实例并保存。Gameplay 的 `BuffSystemSettings.AllEffectDatas` 读取也可能清理失效项、扫描 EffectData 并保存。因此做只读统计前应先核实调用的真实副作用和资产路径。

### 给配表增加自绘字段

普通的可见序列化字段会沿用窗口的自动排版。需要特殊交互时，可以在自己的 Editor 程序集中为该字段提供 `PropertyDrawer`，由 `PropertyField` 创建并绑定控件。不要在绘制时给目标对象直接赋值。

**方法片段**　在已关联整数特性的 `PropertyDrawer` 类中重写 `public override VisualElement CreatePropertyGUI(SerializedProperty property)`，将以下代码放入方法体。文件引入 `UnityEditor` 和 `UnityEngine.UIElements`。选择条目，修改数值后撤销，再切换条目，字段会跟随当前绑定。

```csharp
return new IntegerField(property.displayName)
{
    bindingPath = property.propertyPath,
    tooltip = property.tooltip
};
```

显式标注的 [CustomPropertyGui](Attributes.md#custompropertygui) 继续使用 IMGUI。自定义绘制器自行决定内部控件和行数。宿主只提供外部间距和标签列，保留绘制器自身的多行与嵌套布局。提供专用 `CustomEditor` 的通用数据条目仍优先走该编辑器。

## ReorderableTreeView

`YLFramework.Editor.Common.ReorderableTreeView<T>` 构造参数为：

```text
(ScriptableObject owner, Func<IList<T>> getData, TreeViewState state[, MultiColumnHeader header])
```

1. 传入实际序列化数据所有者及读取其当前列表的 getter，不捕获 Undo 前的 List。
2. 初始化后调用 `Reload()`，显示字段变更由所属 Inspector 显式刷新。
3. 停用时调用 `Dispose()`，归还订阅与本实例的拖拽责任。

默认一槽位一行，保留空项和重复引用。过滤行或使用业务 ID 时，覆盖 `GetItemIndex(int)` 映射真实索引。陈旧节点起拖会拒绝并刷新；重排只标脏当前 owner，不自动去重、删空或保存资产。

## 设置与生成

在 Project 中选定 `Assets` 下可写的运行时业务目录，执行 **Assets → Create → YLFramework → Core → Module**。窗口优先采用业务 asmdef 的 `rootNamespace`，没有建议值时使用 `Game`，可以修改。改选目录会重新建议命名空间。若已有手填值，可点击「恢复原命名空间」取回。生成前在「输出预览」核对目录、文件和程序集，可选中文本复制。底栏显示将生成的文件数，以及新建还是沿用程序集。默认只创建 `MainModule.cs`，沿用业务目录所在程序集。输出预览显示实际的程序集名，可以在更换目录后核对。脚本提供 `OnRegister()` 和 `OnStart()` 两个业务钩子。资源项目和启动场景均可留空，使用直引 Panel 时无需额外资源配置。

菜单和脚本共用 `YLFramework.Editor.Core.CreateModuleCommand.CreateModule("MainModule", "Assets/Game", "Game")`。调用前创建业务目录。脚本调用成功后由调用方按需刷新 AssetDatabase。预定义程序集自动引用主包，业务 asmdef 须直接引用 `YLFramework.Runtime`。工具只报告缺失引用，不改写项目已有的程序集定义。

仅在需要单独维护程序集时勾选“独立程序集”或传入 `createAssembly: true`。该模式在新建同名子目录内同时发布源码与 asmdef，程序集名为 `<命名空间>.<类名>`，默认不自动引用。业务启动脚本可以放在新程序集内，也可以由业务 asmdef 显式引用它。生成前会核对已导入的程序集与已加载的类型，拒绝已有目标文件、孤立的 `.meta` 和链接目录。脚本生成不注册 Undo，写入失败会清理本轮暂存，不覆盖项目内容。

Resource 生成器有独立的专属目录与输出保护，见[地址常量生成](Resource/Authoring.md#常量与图集)。修改生成器时改源模板和输入，再验证正式输出与消费者，不手补生成代码。

`ScriptableObjectExtensions.CreateAsset()` 默认输出 `Assets/YLFrameworkData/ScriptableObjects`，显式路径也只能在该根或子目录中。它只接受尚未归属 AssetDatabase 的新实例，不移动或覆盖已有资产、不接受链接目录，不注册 Undo。失败时由调用者处理自己仍持有的实例。

Core 设置根为 `ProjectSettings/YLFramework/Core`；各工具按自己的当前类型和设置身份访问，不扫描或接管外部设置。Gameplay 的 Buff 设置见源码当前 [Gameplay 手册](https://github.com/KONOK-A/YLFramework-dev/blob/main/PackageSources/com.kano.ylframework.gameplay/Documentation~/README.md)。

## 绑定和创建 UI

在 Hierarchy 或 Project 中选定一个 UI 根，右键进入 **YLFramework**。有脚本时选 **自动绑定组件**，勾选本地引用后应用。只想定位问题时选 **检查 UI 引用**。两项都可从 Inspector 的脚本组件菜单进入。要新增脚本时选 **创建 UI 脚本**，预览文件、字段和可选监听，编译后按需挂载。若输出程序集缺少生成事件需要的 uGUI 引用，工具会在写入前提示。生成的普通 C# 文件由项目自行维护。

从 **Assets → Create → YLFramework → UI 布局** 可将窗口布局、列表、列表条目或对话框另存到业务目录。窗口布局没有占位 Panel。具体步骤、可撤销操作与失败处理见[绑定和制作窗口](UIAuthoring.md)。

## 模板与输出所有权

正式 Prefab 与默认 Resources 已随包保存，不在 Editor 启动时重新生成。`UIPanelAssetValidator.ValidateAssets()` 只读核验模板，见 [UI 资产准备](UI.md#资产准备)。自定义模板存放于使用工程自有目录，不修改 PackageCache。

显式创建默认资源时仍须保护只读包、未知输出和已经存在的内容。样例导入后也是工程自有副本；检查重复程序集与自己的改动后再更新。缺失脚本未补齐时不要保存场景。

工作簿、StreamingAssets、Resource 快照、HybridCLR 基座均由使用工程拥有。预览、导出、包更新或卸载不自动认领、覆盖或清理这些输出。SDK/native/AOT/裁剪输入变化需要新的匹配基座，不能直接覆盖冻结产物。

## 公共支撑

| 职责 | 目录与 namespace |
| --- | --- |
| AssetNameTools、EditorAssetTool、属性扩展、Handles、设置基类、TreeView、SplitWindow | `Editor/Common`，`YLFramework.Editor.Common` |
| 持久化数据目录菜单与 OpenFolder | `Editor/Tools`，`YLFramework.Editor.Tools` |
| Core 默认资源、Module 生成、ScriptableObject 创建 | `Editor/Core`，`YLFramework.Editor.Core` |
| Gameplay 资产所有权与领域共享作者策略 | Gameplay 包 `Editor/Shared`，`YLFramework.Editor.Domain` |

菜单归功能所有者；存在 `MenuItem` 不意味着应移入通用 Tools。作者写入、调试、帮助浏览与发行导出是不同副作用，应在入口上区分。

## 相关文档

- [资源工作台与构建](Resource/Authoring.md)
- [帮助注册与 XML](Help.md)
- [选装能力与所属手册](../README.md#选装能力)
- [安装与项目数据](../Installation.md#样例与项目数据)

`Documentation~` 必须从已解析包的真实文件系统路径打开，不能经 AssetDatabase 查找，也不固定 PackageCache 的哈希目录。
