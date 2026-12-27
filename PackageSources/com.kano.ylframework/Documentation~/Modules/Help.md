# 编辑器帮助（HelpKit）

> [文档首页](../README.md) · [架构总览](../Architecture.md) · [Action](Action.md) · [Audio](Audio.md)

| 接入项 | 说明 |
| --- | --- |
| 所属包与依赖 | 主包 `com.kano.ylframework` |
| 程序集 | `YLFramework.Editor`，仅供 Editor 扩展引用。 |
| 命名空间 | `YLFramework.Editor.Help` |
| 初始化 | 用 `YLFramework/帮助` 查看手册。自定义提供方在 `[InitializeOnLoad]` 静态构造中注册。 |
| 生命周期与释放 | 长期注册随 Editor 域存在。临时提供方结束时调用 `HelpRegistry.Unregister(id)`。 |

## 模块定位

HelpKit 是 Unity Editor 内的只读帮助窗口基础设施：项目模块显式注册帮助内容，窗口统一提供“使用指南 / API 参考 / 关于”三个页签；API 声明来自编译元数据。Action 的成员说明来自 Runtime XML。

- 主要能力：模块注册表、帮助内容模型、API 索引与签名格式化、XML 文档读取与合并、搜索与导航。
- 不负责：运行时帮助、自动扫描程序集/模块、执行示例代码、代码生成。
- HelpKit 自身不注册帮助模块；它是承载其他模块帮助的容器。

## 位置与隔离

| 目录 | 程序集 | 依赖 |
|---|---|---|
| [`Editor/Help/`](../../Editor/Help/) | `YLFramework.Editor` | 帮助注册、索引与窗口，共享 namespace `YLFramework.Editor.Help` |
| [`Editor/Systems/Action/Help/`](../../Editor/Systems/Action/Help/)、[`Editor/Systems/Audio/Help/`](../../Editor/Systems/Audio/Help/) | `YLFramework.Editor` | 对应领域提供方，按显式类型索引 |
| [`Editor/Help/FoundationToolsHelpProvider.cs`](../../Editor/Help/FoundationToolsHelpProvider.cs) | `YLFramework.Editor` | 基础机制与工具提供方，namespace 为 `YLFramework.Editor.Help` |
| [`Editor/Core/CoreHelpProvider.cs`](../../Editor/Core/CoreHelpProvider.cs) | `YLFramework.Editor` | Core提供方；主体依赖Runtime/UGUI/Json.NET，不要求外部资源后端 |

Core 提供方 namespace 为 `YLFramework.Editor.Core`，Action / Audio 提供方为 `YLFramework.Editor.Actions` / `.Audio`；所有正式编辑器类型共用 Editor-only 主体。帮助核心与领域提供方按职责分离，注册表不发现模块，API 索引不自动收集依赖程序集。

Runtime / Editor 主体的 `autoReferenced` 为 true；具体程序集依赖见[架构](../Architecture.md#目录与程序集)。有 asmdef 的 Editor 扩展仍须显式引用 `YLFramework.Editor`。

<a id="core-concepts"></a>

## 核心概念

- `HelpRegistry` / `HelpRegistration`：`Register(id, displayName, Func<HelpModule>)`；重复 id 替换并保持登记顺序；内容工厂在被选中时才调用；不扫描程序集。
- `HelpModule`：模块内容描述，包括 `Guides`、`About`、`ApiTypes`（显式选择的类型）、`XmlPaths`（按 `Assembly` 键）、`Documentation` 覆盖回调和初始折叠组。
- `HelpPage` / `HelpBlock`：页面与四种内容块（Text / Code / Notice / Link）；`RelatedTypes` 与 `FeaturedTypes` 关联 API。
- `HelpApiTypeDefinition` / `HelpApiType` / `HelpApiMember`：显式类型 → 索引结果（声明、签名、成员、合并后的 `HelpDocumentation`）。
- `HelpApiIndex.Build(module)`：一次索引构建；只处理显式选择的类型；成员仅 public / protected（含 protected internal）且 declared-only。
- `HelpXmlDocumentation`：编译器成员 ID 映射 Reflection；支持 `inheritdoc`；通用模块可选 `Documentation` 的非空白字段优先于 XML，Action 不设置该回调。
- `HelpSearch`：空白分词 AND、大小写不敏感；空查询匹配全部。
- `HelpWindow`：三页签（使用指南 / API 参考 / 关于）、模块下拉、搜索高亮、返回历史；窗口状态经 `SerializeField` 持久化。

<a id="main-entry-points"></a>

## 主要入口

1. [`HelpRegistry.cs`](../../Editor/Help/HelpRegistry.cs)：模块接入协议。
2. [`HelpModel.cs`](../../Editor/Help/HelpModel.cs)：内容模型。
3. [`HelpWindow.cs`](../../Editor/Help/HelpWindow.cs)：窗口与 `Open(moduleId)` 入口。导航历史、阅读区、成员列表、代码展示与样式由同一窗口的分部文件组织。`HelpResultFilter` 处理筛选和排序，`HelpMemberPresentation` 从编译元数据生成成员说明。
4. [`Api/HelpApiIndex.cs`](../../Editor/Help/Api/HelpApiIndex.cs)：索引、声明 / 签名与合并。
5. [`Api/HelpXmlDocumentation.cs`](../../Editor/Help/Api/HelpXmlDocumentation.cs)：XML 成员 ID 与 `inheritdoc`。

<a id="runtime-flow"></a>

## 编辑器流程

没有运行时生命周期，编辑器内流程如下：

```text
注册：模块 Editor 程序集 [InitializeOnLoad] 静态构造 → HelpRegistry.Register(id, displayName, factory)
打开：菜单 YLFramework/帮助 → HelpWindow.Open() → 在模块下拉中选择模块
定位：所属界面调用 HelpWindow.Open(id) → SelectModule → LoadModule
构建：registration.Create()（调用工厂）→ HelpApiIndex.Build（反射 + XML + Documentation 覆盖合并）
交互：CreateGUI 初始化页签、模块选择、搜索与返回。注册项替换后重新加载当前内容。
```

宽窗的返回、模块、页签与搜索在同一行，拖动分隔条可以调整目录宽度，按 Esc 可取消这次拖动。窗口暂时变窄时，轻点分隔条仍会保留原来的目录宽度。短代码块随正文纵向滚动，较长代码块限制高度，超出宽度时可横向滚动。点击「复制」可获得原始代码。窄窗默认用全宽显示正文，点击「目录」查看条目，点击「正文」或目录中的当前条目可回到原阅读位置。输入关键词后目录显示当前模块及页签的结果。选择一项后可在正文中查看匹配高亮，API 成员结果会定位到对应的 C# 签名。点击「返回」或按 `Alt+←` 可回到上一阅读或搜索位置。

类型声明、成员签名和指南示例显示 C# 语法颜色。可以选取片段或点击「复制」取得原文，搜索命中通过底色标出。

<a id="extension-points"></a>

## 接入方式

- 新增模块帮助时，在提供方的 `[InitializeOnLoad]` 静态构造中调用 `HelpRegistry.Register(id, 显示名, Func<HelpModule>)`，注册项会出现在统一帮助的模块下拉中。所属界面的帮助按钮可调用 `HelpWindow.Open(id)`。
- 内容扩展：`HelpPage` / `HelpBlock` 工厂方法；`XmlPaths` 指定实际编译器 XML；通用 `Documentation` 是显式可选覆盖能力，不要求每个提供方维护一套成员模板。`CollapsedGuideGroups` / `CollapsedApiGroups` 控制初始折叠。
- 窗口使用 UI Toolkit。代码示例和签名保留专门的着色与选区绘制。扩展帮助内容时使用注册入口，窗口不提供自定义渲染接口。

**完整示例** 将 `InventoryHelp.cs` 放入 Editor 程序集。编译后在 `YLFramework/帮助` 中选择「背包」。需要生成 API 索引时再配置 `ApiTypes`。

```csharp
using UnityEditor;
using YLFramework.Editor.Help;

[InitializeOnLoad]
internal static class InventoryHelp
{
    static InventoryHelp() => HelpRegistry.Register("inventory", "背包", () => new HelpModule
    {
        Guides = new[]
        {
            new HelpPage("start", "接入", "使用指南", "背包模块接入说明",
                HelpBlock.Paragraph("初始化", "在业务入口初始化背包。"))
        }
    });
}
```

类型与页面注册只提供展示数据，不使业务 API 自动执行或接入 Runtime。

## 注册、XML 与菜单

- HelpKit 自身不注册帮助模块；打开 `YLFramework/帮助` 可看到 Core、Foundation / Tools、ActionKit、AudioKit。
- 窗口标题为 `YL 框架帮助`，选中模块后显示 `YL <DisplayName> 帮助`。
- ActionKit 和 AudioKit 的稳定注册 id 分别为 `actionkit` 和 `audiokit`。
- Core 的稳定注册 id 为 `core`，内容包括 Module/MVC、View/UI 最小接入、生成器入口、依赖边界，以及编译器诊断的作用域、配置与源码重建。Help 依据共享目录展示 [Attributes 规则](Attributes.md#core-使用诊断)。
- Foundation / Tools 的稳定注册 id 为 `foundation-tools`，内容包括 Foundation、Tools、Attributes 的导航与精选 API。CustomClassNameGui/CustomPropertyGui 仍是显式扩展元数据。
- 内容工厂在实际加载模块时惰性调用；窗口复用未变化的当前注册项，切换模块或替换该注册项才重新构建。API 索引只读取元数据与文档，不执行成员或示例，也不初始化 Runtime 宿主。
- Action/Audio Provider 按所属 namespace 的精确或点分边界筛选类型；Core/Foundation-Tools 直接列出精选类型，共享 Runtime 不意味着展示全程序集。Observable / Audio bridge 内建，只有 DOTween 指南保留 optional 门控。
- 主包 [`Runtime/csc.rsp`](../../Runtime/csc.rsp) 生成 `Library/YLFramework.Runtime.xml`，覆盖 Action、Observable、Audio、bridge；optional 生成 `Library/YLFramework.Actions.DOTween.xml`。选装 DataAssets/Localization 输出各自程序集 XML，但没有自动新增 HelpProvider。`XmlPaths` 按真实 Assembly key 去重。
- Help 优先显式 XML 路径，仅文件缺失时回退 DLL 邻接 XML；格式或访问错误只警告，不掩盖为路径回退。`Library/` 是构建产物，不随产品包交付。
- Core / Foundation 精选类型与其他 Runtime 类型共用 `Library/YLFramework.Runtime.xml`；XML是实际编译器执行时的产物，可能缺失或过时。Unity跨工程Bee缓存恢复DLL不保证恢复`-doc`的额外输出，不能因DLL已编译就认定XML存在。提供方不额外生成XML，缺失时保留元数据声明与人工指南，不根据名称伪造成员说明。文档链接仅在点击时打开本地说明，不执行示例或工具操作。
- 主包包含 Editor 帮助核心、提供方及 `Documentation~`，不含仓库测试或选装包源码；接入见[安装指南](../Installation.md)。隐藏文档从已解析包的实际磁盘路径打开，不通过 AssetDatabase 加载，不固定 PackageCache 的哈希目录。

<a id="known-notes"></a>

## 使用限制

- 仅供 Editor，不提供运行时帮助窗口；引用程序集为 `YLFramework.Editor`。
- API 索引不展开继承成员，也不执行 API。类型未列入 `ApiTypes` 就不会自动进入索引。
- 内容工厂、`Documentation` 覆盖回调是提供方代码；窗口不把它们变成沙箱，回调应保持只读，异常不能当作“无内容”。
- `CustomPropertyGui` 的领域 Inspector 接入与 Help 的展示无关；已有消费位置见 [Attributes](Attributes.md#custompropertygui)，不能将帮助导航当成自动 Inspector 注册系统。
