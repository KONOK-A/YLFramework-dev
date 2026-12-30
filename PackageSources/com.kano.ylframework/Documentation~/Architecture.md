# YLFramework 架构

> [文档首页](README.md) · [安装指南](Installation.md) · [代码规范](CodingStyle.md)

本文解释框架分层、程序集依赖、装配与所有权。操作和 API 用法见[模块手册](README.md#主包能力)。

## 产品边界

主包提供 Foundation、Core、Systems、Utilities 四个职责区，共用 `YLFramework.Runtime` 与 Editor-only 的 `YLFramework.Editor`。独立能力按 UPM 包选择，不要求使用一个工具就启动所有系统。

| 内容 | 所有者与边界 |
| --- | --- |
| Runtime / Editor | 正式框架实现与作者工具 |
| Prefabs / Resources | 随包的默认模板与运行资产 |
| `Documentation~` / `Samples~` | 随包手册与[可单独导入的样例](README.md#随包样例) |
| 选装包 | 见[选装能力与包 ID](README.md#选装能力)；程序集依赖见下表 |
| `Plugins/BouncyCastle/SOURCE.txt` | 仅保留第三方来源记录，不包含运行时 DLL |
| `Assets/YLFrameworkData` | 使用工程自己的配置与生成内容，不属于框架包输入 |

框架包、Resource 发布内容与 HybridCLR 基座是不同交付物，不能相互覆盖或混为一份安装输入。

## 目录与程序集

产品仓库按以下目录分发。开发工程中的包源目录名为 `PackageSources`。

```text
Packages/
  com.kano.ylframework/
    Runtime/
      Foundation/  Core/  Systems/  Utilities/
    Editor/
      Foundation/  Core/  Systems/  UI/  Common/  Tools/  Help/  Licenses/
    Plugins/  Prefabs/  Documentation~/  Samples~/
    package.json  README.md  LICENSE.md
  <选装包 ID>/
```

安装后的主包逻辑根是 `Packages/com.kano.ylframework`。`Documentation~` 与 `Samples~` 不进入 AssetDatabase，前者按实际磁盘路径打开，后者导入为使用工程副本后才编译。业务有 asmdef 时须显式引用所属程序集，`autoReferenced` 不能替代 asmdef 引用。

| 程序集 | 依赖与条件 |
| --- | --- |
| `YLFramework.Runtime` | Unity / UGUI、Json.NET、官方 Addressables 与 ResourceManager，不引用框架 Editor |
| `YLFramework.Editor` | 主 Runtime、UGUI、Json.NET 和官方 Addressables Editor，仅 Editor；Help 共用该主体 |
| `YLFramework.DataAssets` / `.Editor` | 主包与自身 Runtime，Editor 不引用 Excel |
| `YLFramework.Localization` / `.Editor` | 主包、UGUI、官方 Localization/Addressables；TMP 及 DataAssets/Excel 作者适配分开编译，不强装选装包 |
| `YLFramework.Localization.Sample` / `.Editor` | 导入 Basic UI 样例后才编译。仅样例 Editor 引用 `YLFramework.Editor`，无需其他样例 |
| `YLFramework.Save` | Json.NET 与 UnityEngine，不依赖主包；普通 DTO/BCL 存储与主包字典组合可分别使用 |
| `YLFramework.StateMachine` / `.Editor` | 主包与自身 Runtime，配置式执行内核独立于主包轻量 FSM |
| `YLFramework.Character2D` / `YLFramework.Platform2D` | 同属 Movement2D，各引用主 Runtime，不互相引用；作者工具归 `YLFramework.Movement2D.Editor` |
| `YLFramework.Overlap` / `.Editor` | Runtime 使用 Unity 物理模块，Editor 引用主包 Editor，不依赖 Movement2D、Gameplay 或 Save |
| `YLFramework.Skill` / `YLFramework.Buff` / `YLFramework.Mission` / `YLFramework.Equipment` | 同属 Gameplay，各引用主 Runtime，Buff/Mission 引用 Json.NET；统一作者工具为 `YLFramework.Gameplay.Editor` |
| `YLFramework.RedDots` / `.Editor` | 红点核心引用主 Runtime，诊断工具只引用红点核心和 `YLFramework.Editor`，无需 Save |
| `YLFramework.Excel.Editor` | 主包和 DataAssets 的 Runtime / Editor、MiniExcel、Json.NET，仅 Editor |
| `YLFramework.HybridCLR` / `.Editor` | 主包与官方 HybridCLR SDK，编辑器工具另引用 `YLFramework.Editor` 和 dnlib，业务显式引用，主体不反向依赖 |
| `YLFramework.Resource.Encryption` / `.Editor` | 选装包依赖主包；加密程序集与 Windows x64 原生插件不进入主包，普通资源继续由 Addressables 管理 |
| `YLFramework.Actions.DOTween` | 主包内的条件程序集，外置 DOTween.dll 与 `DOTWEEN` 同时成立才启用，需显式引用 |
| `YLFramework.RedDots.Save` | RedDots 包内条件适配，由真实 Save 包的 Version Define 启用 |
| `YLFramework.Domain.Excel.Editor` | Excel 包内 Gameplay 适配，由真实 Gameplay 包的 Version Define 启用 |

资源模块将 Editor 构建差异限制在官方构建器、分组策略与交付制品处理处。Unity 2022.3 使用 Packed，Unity 6 使用 Schema Driven，两者均构建 AssetBundle。运行时共用 Scope、Lease 和更新事务，场景提交和官方 Catalog 读取按包能力适配。加密选装包负责自己的保护组、密文路由和制品审计。版本组合见[安装与接入](Installation.md)。

资源工作台的公开只读扩展契约位于 `YLFramework.Editor` 的 `YLFramework.Editor.Resource` 命名空间。已安装的选装 Editor 程序集通过主包的 `IResourceWorkbenchExtension` 提交交付状态行、资产定位路径和普通构建提醒。主包通过 `TypeCache` 发现具有公开无参构造器的公开具体实现，按交付页管理实例并隔离每个扩展的异常。主包统一托管展示与定位，检查输入为当前 Settings 的只读路径上下文。未安装实现时，交付页自然省略对应入口。

两个主体和普通选装程序集启用自动引用；HybridCLR 与 DOTween 适配不启用。平台、define、预编译白名单及 Sample 的独立 asmdef 以实际 `.asmdef`/`.asmref` 为准，完整依赖来源见[安装指南](Installation.md)。

namespace 表达功能域，不机械复制物理目录，例如 `YLFramework.DependencyInjection`、`Pooling`、`Actions`、`RedDots`、`Character2D`、`Platform2D`。类型名、程序集、字段、资源地址和 JSON/Excel 键是不同身份，`rootNamespace` 也不会改写现有类型声明。

## 依赖方向

```mermaid
flowchart BT
    Core --> Foundation
    Systems --> Foundation
    Systems --> Core
    Systems --> Utilities
    Utilities --> Foundation
    ColorSelector --> Core
    Editor --> Runtime
    Optional[选装能力] --> Runtime
    Save[独立 Save] --> JsonNet[Json.NET]
```

图表示代码层依赖，不能从同一个 Runtime DLL 推导出内部任意引用合法。

| 职责区 | 责任与约束 |
| --- | --- |
| Foundation | 异步、事件、池、计时、更新、注入、序列化及必要 Unity 适配，不反向消费 Core / Systems / Utilities |
| Core | Module / MVC / View / Panel、UI 会话与窄资源合同，不绑定具体 Resource 实现 |
| Systems | Resource、Audio、Action、HTTP、Logging、Debugger 等明确系统，通过合同协作 |
| Utilities | 数据结构、扩展、轻量 FSM 与控件；有明确需要时消费 Core，不升级为全局系统 |

Foundation 的 Unity 挂载/销毁直接使用原生 API。[UIList](Modules/UIList.md) 通过 Foundation 的集合与对象池管理自己的条目，无需 Module 或 UI 根。ColorSelector 与 [Dialog](Modules/Dialog.md) 作为 Utilities 控件消费 Core Panel，Core 不反向依赖控件实现。Runtime 内条件使用的编辑器 API 由 `#if UNITY_EDITOR` 隔离，Player 不引用 UnityEditor。

### Core 职责归口

| 所有者 | 责任 |
| --- | --- |
| Module / ModuleManager | 具体类型唯一登记。可选配表后 OnRegister，默认场景与 View 挂接后 OnStart。统一关闭所属 Models / Controllers / Views / Panels |
| View / ViewManager | 表现会话、索引、加载、查询与归还；Panel 复用此生命周期 |
| OpenPanelRequest / PanelManager | 每个请求独立取消和交付；同源 Single 按提交时最新有效参数创建或更新一次展示 |
| PanelHandle | 标识窗口的业务会话与展示代次；成功重开或关闭使旧回调失去关闭权 |
| PanelManager / UIRootContext | 按实际根协调层、遮罩、排序与输入；资源租约沿 Core 原有所有权归还 |
| SceneController | 经 `ICoreResourceProvider` 提交场景请求。使用 YL 资源适配器时，应用场景 Scope 持有卸载责任，Core 接收方只观察加载结果 |
| CoreEvents | 领域事件键；View 使用 Foundation EventBus 的共享上下文 |
| 默认资源与 Analyzer marker | Core 的配置和编译元数据；Analyzer DLL 是编译器输入，不是运行时系统 |

### 跨系统协作

- [Debugger](Modules/Debugger.md) 由应用在播放时显式启用。窗口借用 `LoggerManager.Current` 订阅日志，手动采集时读取 `ResourceSystem.Current` 或已有 UI 根与面板。UI 页只保留本次采集的诊断值。关闭调试器只释放自己的订阅、历史与宿主。Logging 和 Resource 均不依赖窗口，运行时 IMGUI 也不依赖 Editor 工作台。
- Resource 为 Core 安装资源适配，Core 不直接依赖具体加载器。命名 View 与 Panel 默认使用模块自己的项目，备用项目由模块显式绑定，与基础模块关闭策略无关。
- Resource → Audio 的装配在 `Systems/Resource/Integration/Audio`，命名 Provider 用独立资源租约保活；ResourceSystem 只结算自己取得的官方引用，Addressables 管底层共享内容和依赖。
- `Systems/Audio/Actions/PlaySoundAction` 是同一 Runtime 内的 Action/Audio 协作；DOTween 则是有外部 SDK 前置的条件适配。
- DataAssets 与 Gameplay 配置可以借用 ResourceSystem；主包资源以 Addressables 为唯一内核，Scope/Lease 表达 YL 业务所有权。Localization 的表/Locale/本地化资产继续由官方包管理，各消费方只归还自己取得的句柄，不清全局设施。主包不反向引用选装模块。

| 能力 | 调度边界 |
| --- | --- |
| Timing | 秒、帧、日期投递与作用域，不提供统一全局任务表 |
| Action | 逐帧进度、插值、条件与组合，不自动取得音频资源权 |
| Audio | 播放、逻辑取消与代次句柄，不替 Resource 释放 Bundle |
| HTTP / Async | HTTP 独占传输并处理稳定终态；异步基类只提供等待与通知，不替请求定义传输取消 |

这些能力的时钟、首帧、循环与异常语义按各模块定义，不为了形式统一而合并调度器。

## 装配与所有权

`Runtime/YLFrameworkRoot.cs` 是常驻宿主与 UI 装配入口，不是自动启动器。纯工具不要求 Root/Module；应用决定资源、Provider、业务 Module 的初始化与关闭顺序。

| 资源或会话 | 释放责任 |
| --- | --- |
| 资产、实例与场景 | Addressables 管底层依赖，YL Scope/Lease 结算自身责任，消费者不擅自卸载共享 Bundle |
| Module / View / Panel | 所属 Module 清理注册、业务对象和在途工作，不因关闭一个模块而关闭全局服务 |
| 命名音频 | 先停播放，再归还 Provider 和资源租约 |
| 配置登记 | 先结束使用配置的业务与 UI，再归还登记句柄和根资源 |
| Gameplay 运行态 | Skill/Buff/Equipment 按宿主结束，Mission 按任务配置结束 |
| Timer / Action / HTTP | 创建或登记者结束自身工作；等待完成不自动等于成功、取消或资源已归还 |

共享定义与实例状态分离。重入、池化复用、停用/销毁、场景结束、禁用 Domain Reload 时都需保留准确的会话身份，避免迟到回调作用于新的使用者。

主包资源模块的内部 `AssetLoadGroup<T>` 负责一组配置加载的在途请求和取消代次。Gameplay 四域各持有自己的请求组，通过登记回调接管租约，拒绝或失败的登记由请求组归还本次租约。关闭某个领域不会停止另一组，配置退役和宿主退出仍由各自的 Manager 处理。主包不引用领域类型。

## Editor 与生成内容

Editor 按 Runtime 所有者组织。`YLFramework.Editor.Common` 提供中立资产、Inspector、Scene、Settings、TreeView 和 Window 支撑；领域作者策略归所属选装包，例如 Gameplay 的 `Editor/Shared` 与 Overlap 的 `Editor/OverlapDetectorInspector.cs`。

共用主题和交互位于主包 `Editor/Common/UI`。复用内部实现的工具直接引用 `YLFramework.Editor`，由主包按程序集名声明 `InternalsVisibleTo`。友元能访问整个程序集的内部成员。主包无需安装这些工具，业务脚本也无需引用其内部 UI 实现。

[UI 制作工具](Modules/UIAuthoring.md) 在 `Editor/Core/UI` 内复用 Unity 选区、Prefab 与序列化机制。生成后不接管脚本，运行时直接使用序列化引用。`Editor/UI/List` 提供 UIList 的 Inspector。两者都编入 `YLFramework.Editor`。

Module 生成器在作者指定的可写业务目录生成脚本，默认复用所在程序集，显式选择时才生成独立 asmdef。SO 创建助手默认为 `Assets/YLFrameworkData/ScriptableObjects`。作者工具须尊重 Undo、Prefab、只读包输入、未知输出与脏场景，不自动覆盖项目内容。详见 [Editor](Modules/Editor.md)和[UI 资产准备](Modules/UI.md#资产准备)。

工作台由 `ResourceWorkbenchWindow` 协调页面与生命周期。编排页由 `ResourceWorkbenchQuery` 处理行查询与排序，`ResourceWorkbenchFocus` 处理键盘及模态焦点，交付页通过 `ResourceDeliveryChecks` 比对预览和构建上下文。Excel 作者工具的筛选、路径检查和提交由窗口之外的内部类型负责。HybridCLR 的公开构建入口保留阶段次序，环境、编译、AOT 验证、指纹、载荷归属和资源发布分别处理。

Help 按显式类型与真实编译器 XML 构建索引。`Runtime/csc.rsp` 生成主体 XML，DOTween 有独立 XML 配置；`Library` 中的 XML 是生成物，不随包分发，缺失时只显示可反射声明，不伪造 API 说明，见 [Help](Modules/Help.md)。

`Runtime/Core/Analyzers/YLFramework.Analyzers.dll` 通过 `RoslynAnalyzer` 标签生效，不是 Player 插件。Analyzer SDK 链接编译 Editor 下 BCL-only 的规则目录，两边不互相引用程序集，规则、配置和重建只维护在 [Attributes](Modules/Attributes.md#core-使用诊断)。

## 可选集成

默认产品不能静态依赖未安装的 SDK、供应商 DLL 或全局宏，安装选择见[选装能力](README.md#选装能力)。

HybridCLR 复用唯一 ResourceSystem。构建流程完成生成、剥离、metadata、资源发布/部署与 Player 后冻结基线；补丁只读基线，不重新剥离或修改基座。SDK、native、裁剪与基座组成实际执行前置，不是普通包更新就能替换的输入。

运行时先关闭 loader 启动的 Module，再 Dispose loader，最后关闭应用拥有的资源系统。Dispose 不卸载程序集，部分不可逆失败或同进程内容冲突要求重启。Native、EditorSimulation、EditorFast 是不同执行模式，详细用法见[HybridCLR 手册](https://github.com/KONOK-A/YLFramework-dev/blob/main/PackageSources/com.kano.ylframework.hybridclr/Documentation~/README.md)。
