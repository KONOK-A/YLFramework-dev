# YLFramework 文档编写规范

[使用手册模板](ManualTemplate.md) · [API 注释模板](ApiTemplate.md) · [交付检查](#交付检查) · [初始基线](#初始基线)

面向主包、选装包和 Editor 工具的维护者。使用者从[框架手册](../../PackageSources/com.kano.ylframework/Documentation~/README.md)开始。正文用简体中文，保留源码标识符、菜单原名、单位和错误类型，遵循[代码规范](../../PackageSources/com.kano.ylframework/Documentation~/CodingStyle.md)。

## 先确定改动影响

| 这次改了什么 | 同一次交付必须完成 |
| --- | --- |
| 新模块、选装包或独立工具 | 提供手册、可复现的最短流程和导航。有编程接口时列出 API 入口，为对外契约写 XML。新增包另核对安装说明和打包清单。 |
| 新增 API 或扩展点 | 写源码 XML，确保能从所属手册找到入口。涉及新用法、重载选择或易误用约束时，补相应示例。 |
| 改变签名、参数名、默认值、执行时机或可观察结果 | 逐个核对受影响的重载、接口与实现。同步 XML、操作步骤、示例、样例和现有 Editor 帮助中受影响的内容。配置、Inspector、资源地址和数据格式变化也要核对。 |
| 改名、移动或删除 | 搜索旧名称、路径、锚点和 `cref`，修正调用、链接和生成源，移除失效条目。只在确有存量数据或接入步骤需要处理时写迁移说明。 |
| 纯内部改动，或修复后恢复已正确描述的行为 | 对照既有文档和回归证据，说明为何用法及契约未变即可。 |

手册解释如何完成任务，源码 XML 描述每个 API 对调用方的承诺，签名和默认值以源码为准。生成代码的说明随生成源维护。编辑器帮助和后续 API 页面复用这些内容。不要手抄一份完整签名清单或修改编译产物。

## 使用手册

从[可复制的完整示范](ManualTemplate.md)开始。按读者的使用顺序组织，标题可以随任务调整。以下要求以模块为单位，子页可直接链接共用步骤。

1. **用途和选择**。先写能实现的效果、适用条件和容易选错的相邻入口。让读者知道从哪里开始。
2. **接入信息**。主包 `QuickStart.md`、`Modules/` 下的手册和选装包各手册页都须保留一张接入表，沿用模板中的两列表头和五行顺序。用行内代码写所属包 ID 和直接引用的程序集全名。核对 `package.json`、asmdef、编译宏、平台和 Editor 限制，区分必需依赖与可选集成。
3. **最小成功路径**。给出从已安装包到看到结果的步骤。说明脚本文件名、挂载或调用位置、资产与 Inspector 配置、执行动作和可观察结果。代码型模块提供可独立编译的完整示例或链接到有运行说明的随包样例。纯操作工具给出菜单、输入、输出位置和验证方法，说明会覆盖或持久化什么。
4. **常用任务与边界**。说明最常见的选择、错误表现和处理方法。涉及异步、资源或订阅时，交代谁创建、谁拥有、何时失效、失败或退出如何收尾。无关栏目可以删去。
5. **API 入口**。按任务列出关键类型和成员，关联示例。已有参考页时链接到对应类型或成员。参考页尚未生成时，使用准确的类型、成员名和同包源码链接。纯操作工具没有编程入口时，说明可用操作即可。

### 存放和导航

- 主包手册放在 `PackageSources/com.kano.ylframework/Documentation~/Modules/`，每个页面都要从[主包手册首页](../../PackageSources/com.kano.ylframework/Documentation~/README.md)直接可达。独立业务能力应有可直接定位的入口，可用专页或明确的小节。
- 选装包从本包 `README.md` 链到 `Documentation~/README.md`，子页由本包手册导航。主包首页的选装包表在包 ID 同一行链接其手册。包内使用相对路径，跨包使用标明来源的仓库主线链接，避免依赖 UPM 缓存布局。
- 示例说明段以 **完整示例**、**方法片段** 或 **API 示意** 开头，紧接 C# 围栏。片段写清所在方法、上下文与输入。多文件示例、引用子集、诊断示意按[围栏规则](../Testing/README.md#离线文档检查)标记。不能把编译失败的完整示例改标成片段。

## API 文档

覆盖自有产品中外部可访问的类型和成员，包括接口、委托、枚举值、构造函数、运算符、扩展方法、公开字段及外部派生类可用的 `protected` 和 `protected internal` 成员。按包含类型的实际可见性判断。第三方源码、测试夹具、编译器合成成员和纯内部实现不纳入此要求。

每个对外声明须有中文 `<summary>` 或可解析且契约一致的 `<inheritdoc/>`。摘要写调用效果或选择依据。例如 `ResourceScope.IsDisposed` 应说明“已开始关闭，清理可能仍在进行”。按[API 模板](ApiTemplate.md)补齐适用项。

| 对象 | 必写内容 |
| --- | --- |
| 类型、接口、委托 | 用途、有效期、创建或获取方式。涉及线程、共享状态或实现者义务时明确限制。 |
| 参数、泛型参数 | 每个参数和类型参数分别写 `<param>`、`<typeparam>`，名称与声明一致。写明语义、单位、允许范围、空值和默认行为，按需说明 `ref` / `out` 在失败时的值。 |
| 方法、构造函数、索引器与重载 | 说明副作用和重载差异。非 `void` 方法及有返回值的委托写 `<returns>`，区分成功、无结果和失败。构造函数写创建前提，索引器说明索引与值。 |
| 属性、字段、枚举 | 写值的含义、单位、取值和读写限制。逐个说明枚举值，标清特殊默认值、标志组合或无效状态。可用 `<value>` 补充取值语义。 |
| 事件、回调和重写点 | 谁在何时调用、参数含义、顺序、能否重入、如何注销或结束。重写点交代基类调用和顺序要求。 |
| 异步、资源和失败 | 说明同步拒绝、异步完成与失败的区别，取消的影响范围、结果领取与释放责任。对调用方有意义的异常用 `<exception cref="…">` 写明触发条件。 |

共用约束写在类型或接口上，成员用 `<remarks>` 写差异或易错点。用可解析的 `<see cref="…"/>` 和 `<paramref name="…"/>` 引用。继承说明须核实目标、参数和返回语义，不能留下空引用或循环。复杂流程、易错重载、所有权转移至少提供一处可定位的用例，可以复用手册或随包样例。

## 记录和验证编辑器交互

框架维护者可以参考下表选择宿主。消费方手册请用菜单与控件的可见名称，下面的内部方法不作为接入 API。

| 宿主 | 适用方式 |
|---|---|
| YL 独立窗口和内容选择弹窗 | 用 UI Toolkit，在内容根加载主包的局部深浅主题。资源工作台保留 UXML 和页面样式。选择弹窗用 Unity 的原生宿主管理失焦关闭。 |
| Inspector、PropertyDrawer、Project Settings 与 Scene | 用宿主原有的字体、缩进、混合值和禁用范围。状态机详情等专用窗口可复用写入命令，嵌入面板保留原生呈现。 |
| 专业视图 | 图使用 GraphView，过渡连线仍由 Handles 绘制。代码阅读保留词法着色、选区与可见行绘制。外部自定义 IMGUI 字段只在对应字段内承载。 |

**方法片段**　放入内部 `EditorWindow.CreateGUI()` 方法体。使用主包 `YLFramework.Editor` 或 [AssemblyInfo.cs](../../PackageSources/com.kano.ylframework/Editor/AssemblyInfo.cs) 明确授权且引用主包 Editor 的程序集，引入 `System`、`System.Linq`、`UnityEngine.UIElements` 和 `YLFramework.Editor.Common`。下列三条数据仅在内存中使用。输入 `UI/` 应显示两个条目，从「更多」清除搜索恢复三个。

```csharp
var root = rootVisualElement;
root.Clear();
if (!YLEditorTheme.Apply(root))
{
    return;
}

var bar = new VisualElement();
bar.AddToClassList("yl-topbar");
root.Add(bar);
var search = YLEditorSearch.Add(bar, "entry-search", "搜索条目", "");
var more = new Button { text = "更多" };
YLEditorIcon.Dropdown(more);
YLEditorMenu.BindTrigger(more);
bar.Add(more);

var entries = new[] { "UI/Login", "UI/Shop", "Audio/Menu" };
var list = new ListView
{
    fixedItemHeight = 26,
    makeItem = () => new Label { enableRichText = false },
    unbindItem = (row, _) => ((Label)row).text = ""
};
list.bindItem = (row, i) => ((Label)row).text = (string)list.itemsSource[i];
list.style.flexGrow = 1;
YLEditorInteraction.BindCollection(list);
root.Add(list);
search.RegisterValueChangedCallback(_ => RefreshList());
more.clicked += () =>
{
    var menu = new YLEditorMenu();
    menu.Add("清除搜索", () => search.value = "",
        string.IsNullOrEmpty(search.value) ? "当前未筛选" : null);
    menu.Open(more);
};
RefreshList();

void RefreshList()
{
    list.ClearSelection();
    list.itemsSource = entries.Where(entry =>
        entry.IndexOf(search.value, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
}
```

在此窗口的 `OnDisable()` 调用 `rootVisualElement.Clear()`。回调仅由本轮的控件持有，行复用由 `unbindItem` 清除旧文字。订阅 `EditorApplication.projectChanged` 等外部事件时还需要成对退订。

- 新窗口先查[公共 UI](../../PackageSources/com.kano.ylframework/Editor/Common/UI)。表单可用 `YLEditorForm.AddField` 添加普通字段，用 `StyleProperty` 整理已有的序列化字段，在详情容器上调用 `AdaptToWidth` 适配窄窗。
- 菜单按钮用 `YLEditorIcon.Dropdown` 显示箭头，按钮本身负责点击和焦点。新增图形时参考[图标来源与导出](../EditorIcons/README.md)。
- 编辑 YL 资源地址时，独立窗口参考[配表详情](../../PackageSources/com.kano.ylframework.data-assets/Editor/Systems/DataAssets/ConfigsWindow.Details.cs)中的 `ResourceAddressField.AddPicker`，原生 Inspector 参考[图标字段](../../PackageSources/com.kano.ylframework.data-assets/Editor/Systems/DataAssets/IconInfoDrawer.cs)中的 `ResourceAddressField.Draw` 和 `Capture`。保留手输，用下箭头选 Project ID、圆点选项目内路径。验证窄窗下长路径不遮挡选择入口，切换条目后旧菜单不能写入新条目。
- 创建流程参考 [Module 生成器](../../PackageSources/com.kano.ylframework/Editor/Core/ModuleGeneration/CreateModuleCommand.cs)。表单以业务字段为准，重建时静默填值。预览不写盘，提交前再次校验，失败保留草稿。
- 持久化列表参考 [通用数据配置](../../PackageSources/com.kano.ylframework.data-assets/Editor/Systems/DataAssets/ConfigsWindow.List.cs) 和 [玩法配表](../../PackageSources/com.kano.ylframework.gameplay/Editor/Shared/GameplayEntriesView.cs)。筛选后的索引不能当作业务 ID。菜单执行与放置前应复查表、源槽、权限及对象。换表、重建和停用时解绑旧选区、序列化包装和窗口独占的 Editor。
- 需要新增共用控件时，先核对实际窗口中的重复生命周期与错误处理。仅样式相同优先使用 USS，领域规则留在所属包。样式加载失败保留明确路径提示，避免继续挂载不可用的字段。

## 交付检查

1. 对照实际 diff、新增文件、调用方和测试，核对本次增删改的每个契约。检查 XML 名称、引用、示例和手册陈述是否一致。核对线程、失败、取消和释放时机时以实现及可复现证据为准。
2. 文档、导航或示例变化时，从仓库根运行 `pwsh -NoLogo -NoProfile -NonInteractive -File Tools/Testing/Tests/Test-YLDocumentationNoUnity.ps1`。完整示例或所用 API、依赖变化时，再按[离线文档检查](../Testing/README.md#离线文档检查)使用 `-Unity` 编译。可直接运行带 `-Unity` 的命令覆盖两步。
3. 新增、移动随包文档或调整包内容时核对[打包清单与验证](../Packaging/README.md#验证工作区内容)。涉及实际功能的改动按[分级验证](../Testing/README.md#分级验证)验证可见结果，符合[复用条件](../Testing/README.md#结果复用)的证据可沿用。
4. 交付时简述更新范围或无影响理由、实跑与复用结果、缺失前置或待验项。当前离线工具检查链接、接入表、程序集和示例语法，`-Unity` 模式编译完整示例。两种模式都不执行示例，也不判断 XML 契约是否完整、正确。

## 初始基线

以下为 `f4076737` 的一次性盘点，供后续自动化对照。新增和变更的契约按本规范交付，未涉及的历史缺口分批补齐。

| 范围 | 初始值 |
| --- | --- |
| 手册 | 12 个包的 `Documentation~/` 下共 50 页 Markdown。以下示例统计另含仓库维护页和样例。 |
| 离线检查 | 69 页，46 张接入表，39 个完整示例代码块、67 个方法片段、10 个常规 API 示意及 7 个诊断示意。 |
| 产品程序集 | 排除 `Samples~/` 后共 32 个。15 个在同目录 `csc.rsp` 中配置了 `-doc:`。 |
| 可解析的 28 个程序集 | 786 个类型中 774 个、5,112 个成员中 4,659 个含 `summary` 或 `inheritdoc`。2,261 个带参方法中 1,019 个直接写了至少一个 `param` 标签。 |

统计使用 Unity 6000.3.27f1 开发宿主引用和[现有 Roslyn 编译逻辑](../Testing/Common/DocumentationCompiler.ps1)，按程序集分别取运行时或 Editor 配置，遍历对外可见的显式声明。排除 `ICSharpCode` 第三方命名空间、属性和事件的访问器，方法数包含构造函数、运算符和转换。只统计标签存在性，未展开继承说明或判定参数是否齐全。

`YLFramework.Localization.TMP`、`YLFramework.Resource.Encryption.Editor`、`YLFramework.HybridCLR` 和 `YLFramework.HybridCLR.Editor` 尚未由该引用组合完整解析。后续统计需单列这些程序集，避免把扩大扫描范围误读为覆盖率变化。
