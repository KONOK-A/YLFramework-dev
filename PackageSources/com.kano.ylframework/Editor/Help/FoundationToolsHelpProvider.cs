using System;
using System.IO;
using System.Linq;
using UnityEditor;
using YLFramework.Foundation;
using YLFramework.Attributes;
using YLFramework.Serialization;

namespace YLFramework.Editor.Help
{
    /// <summary>显式提供 Foundation 与工具精选帮助，不自动收集全工程 API 或运行工具操作。</summary>
    [InitializeOnLoad]
    internal static class FoundationToolsHelpProvider
    {
        private const string ModuleId = "foundation-tools";

        /// <summary>在 Editor 初始化时注册内容工厂，内容留到模块被选中时才建立。</summary>
        static FoundationToolsHelpProvider() => HelpRegistry.Register(ModuleId, "Foundation / Tools", CreateModule);

        /// <summary>建立指南与明确选定的类型，并按实际程序集指定 XML 读取路径；不生成缺失 XML。</summary>
        private static HelpModule CreateModule()
        {
            var guides = new[]
            {
                Guide("foundation", "Foundation 基础机制", "按需使用池、事件、绑定、计时与序列化，不要求创建 Module 或公共 Root。",
                    new[] { typeof(Pooling.ObjectPool<>), typeof(Events.EventBus), typeof(Binding.BindableProperty<>),
                        typeof(Timing.Timer), typeof(Timing.TimerScope), typeof(SerializedDictionary<,>) },
                    HelpBlock.Paragraph("引用与所有权", "业务 asmdef 显式引用 YLFramework.Runtime。Foundation与Core是同主体的职责分区；Core 与 Audio 已通过消费合同接入唯一 ResourceSystem；ObjectPool<T>的借用对象由调用方归还；" +
                        "EventBus 的 IUnregister 令牌由订阅所有者注销，独立 EventBus 实例须自行 Dispose。BindableProperty<T> 的监听沿同一注销协议。" +
                        "Timer/TimerScope 管理到期回调与生命周期，不替代 Action 的逐帧插值/组合。"),
                    HelpBlock.Paragraph("编辑与导航", "SerializedDictionary<TKey,TValue> 由普通 Editor 的现有 Drawer 编辑并提示重复键等问题。" +
                        "Singleton、Pool、Events、Binding、IOC、Timing、AssemblyTool 的完整契约见 Documentation~/Modules 下对应说明；" +
                        "这里仅展示精选 API，不扫描整个工程或执行成员。"),
                    Document("基础模块导航", "README.md")),
                Guide("timing", "Timing：到期调度与所有权", "等待秒数或渲染帧、周期回调及精确取消使用 Timing；插值和逐帧组合仍使用 Action。",
                    new[] { typeof(Timing.Timer), typeof(Timing.TimerScheduler), typeof(Timing.TimerHandle), typeof(Timing.TimerScope),
                        typeof(Timing.ReusableTimer), typeof(Timing.TimerHandleGroup), typeof(Timing.TimerWait), typeof(Timing.TimerObject) },
                    HelpBlock.Paragraph("时间与结果", "默认 Unscaled，显式 Scaled 才受 timeScale 影响；登记不 inline，零等待也只在后续合法渲染帧派发。" +
                        "Completed、Cancelled、Faulted、Invalidated 是不同终态；TimerWait 只观察，不拥有 Timer，等待结束不代表正常计时完成或业务成功。" +
                        "Timer 与 Action 不共享句柄、名字索引或 Shutdown 责任，也不统一双方的首步和重复次数语义。"),
                    HelpBlock.Paragraph("按所有者清理", "普通组件在 OnEnable 新建 TimerScope，OnDisable Dispose 本方范围；下一次启用新建范围。" +
                        "ReusableTimer 适合显式复用单个计时槽，活跃 run 必须先 Cancel 才能重启；TimerHandleGroup 收集并取消已交付的精确句柄，不改 Scope 归属。" +
                        "TimerObject 的 delay 必须有限且非负，非法值保留 fail-fast，不钳制或静默跳过；更正字段并重新启用可开始新一轮。" +
                        "所有操作要求 Unity 主线程，不调用全局 Timer.Shutdown 代替组件退出，不让旧会话范围收养新 Play 会话。"),
                    HelpBlock.Code("完整组件示例", "保存为 TimingScopeExample.cs。启用时登记计时并观察其终态；停用先停止本方观察，再取消本方范围，重新启用可重新运行。",
                        "using System.Collections;\nusing UnityEngine;\nusing YLFramework.Timing;\n\n" +
                        "public sealed class TimingScopeExample : MonoBehaviour\n{\n" +
                        "    private TimerScope _scope;\n    private Coroutine _observer;\n\n" +
                        "    private void OnEnable()\n    {\n        _scope = new TimerScope();\n" +
                        "        var run = _scope.Delay(1, () => Debug.Log(\"计时正常完成\"));\n" +
                        "        _observer = StartCoroutine(Observe(run));\n    }\n\n" +
                        "    private IEnumerator Observe(TimerHandle run)\n    {\n        TimerWait wait = run.WaitForTermination();\n" +
                        "        yield return wait;\n        Debug.Log(wait.Status);\n    }\n\n" +
                        "    private void OnDisable()\n    {\n        if (_observer != null) StopCoroutine(_observer);\n" +
                        "        _observer = null;\n        _scope?.Dispose();\n        _scope = null;\n    }\n}"),
                    Document("Timing 完整合同", "Modules/Timing.md")),
                Guide("tools", "Tools 与 Editor 工具", "按需选用数据与 UI 便利工具，不增加统一工具宿主或配置中心。",
                    new[] { typeof(global::YLFramework.Utilities.StringTools), typeof(FSM.Fsm<>), typeof(Grids.NormalGrid<>),
                        typeof(global::YLFramework.UI.ColorSelector), typeof(global::YLFramework.UI.ColorSelectorWindow),
                        typeof(global::YLFramework.Diagnostics.RuntimeDebugger) },
                    HelpBlock.Paragraph("选用工具", "StringTools/Extensions、FSM、Grid、Table 位于 YLFramework.Runtime；JSON 树直接使用既有 Json.NET 依赖的 JObject/JArray/JToken。FSM 由调用方驱动及回收，" +
                          "不替代 com.kano.ylframework.state-machine 的可视化状态机。ZipTool也归Runtime主体，源码仍BCL-only；Zip/GZip的reader以using管理寿命。" +
                         "这些工具不强制依赖 Core Module，也不把 Save/HTTP 改为另一套 JSON 内核。"),
                    HelpBlock.Paragraph("取色便利工具", "ColorSelector 的控件、渲染与窗口统一位于 Utilities/UI/ColorSelector，不是 Foundation 基础机制。" +
                        "窗口通过 Module.OpenPanel/OpenPanelAsync 显式打开，按 Prefab 默认、规则快照和本次覆盖合成；控件读取最近 Panel 的 IsLoaded/IsInputBlocked，无 Panel 时沿默认输入行为。" +
                        "IUIInputGate 与自定义宿主门禁已退出，不新增 Manager 或要求控件脱离 Core 编译。"),
                    HelpBlock.Paragraph("Editor 入口", "使用 YLFramework/资源工作台 编排官方 Addressables 分组、条目和标签，检查设置、生成常量、构建内容或查看运行诊断。分组策略和编辑器运行模式仍保存在各自的官方配置中。" +
                        "通过 YLFramework/维护/打开持久化数据目录 定位当前项目的数据。通过 YLFramework/帮助 切换帮助模块。" +
                        "Action/Audio 保持各自帮助和成熟工具，不在此复制其 API 文档。"),
                    HelpBlock.Paragraph("资源工作台诊断与交付",
                        "在 Project 右键定位或添加资产。资源编排支持拖放、地址直编、标签复选与单步撤销。" +
                        "在运行诊断中选择下次运行时录制，筛选并复制脱敏事件。显式采集后可搜索所有快照分区，展开一行查看原文，分享详情前请脱敏。" +
                        "停止返回 Busy 时重新采集资源持有快照，勾选“仅看停止阻塞”，按租约编号找到持有者。顶部计数仍为所选快照的总量。" +
                        "构建与交付显示当前 Settings 的 Catalog 配置。已安装加密选装包时可核对保护组，正式制品由项目发布流程生成。"),
                    HelpBlock.Paragraph("运行时调试",
                        "在 Play 模式或 Development Build 中调用 RuntimeDebugger.TryEnable，按 F3 或三指长按后松开即可切换窗口。" +
                        "要回看日志，请先启用 LoggerManager。点一行查看详情，展开筛选选项选择级别。清除只移除关键词，清空会移除调试器历史。" +
                        "分享时优先使用脱敏摘要。展开含日志原文的操作后，复制或导出前请核对确认页中的条数和序号范围。" +
                        "由启用者调用 Disable 结束观察，日志与资源服务由原创建者关闭。"),
                    HelpBlock.Notice("交付边界", "通过 UPM 安装框架。主包包含 Runtime、Editor、正式资产、许可、Documentation~ 与需显式导入的 Samples~。" +
                        "不含 Tests、独立选装包、外部SDK、开发工具、中间产物、游戏资源或 Assets/YLFrameworkData。" +
                         "框架仍需 UGUI、Newtonsoft 等既有依赖，主体不依赖外部资源框架。EventListener 使用原生 Inspector，Sirenix 插件已退出，宿主商业插件不分发。"),
                    Document("工具导航与 UPM 安装", "README.md"),
                    Document("资源工作台与制作", "Modules/Resource/Authoring.md"),
                    Document("运行时调试与报告", "Modules/Debugger.md"),
                    Document("取色工具接入", "Modules/UI.md")),
                Guide("attributes", "Attributes 与显示边界", "Foundation 展示元数据与 Core 编译器诊断是不同机制。",
                    new[] { typeof(DisableEdit), typeof(CustomClassNameGui), typeof(CustomPropertyGui) },
                    HelpBlock.Paragraph("必要 Drawer", "DisableEdit的原生Drawer位于Editor主体，只在编辑器禁用序列化字段及子属性并恢复GUI状态；普通C# property不会因此变成可序列化字段。" +
                        "Attributes源码归Foundation，元数据不消费上层Core逻辑；主体身份与源码边界分开核验。"),
                    HelpBlock.Paragraph("显式扩展元数据", "CustomClassNameGui 保存类型显示名。为可编辑的扩展字段标注 CustomPropertyGui 后，Gameplay 和 DataAssets 配置窗口会用你的绘制器替代该字段的内置控件。" +
                        "普通 Inspector 不会自动调用它。OnPropertyGui 及其业务 override 须保持 #if UNITY_EDITOR 隔离，Player 不包含该方法。"),
                    HelpBlock.Notice("声明与文档", "精选 API 来自真实编译元数据，读取不构造对象或访问静态实例属性。缺少 XML 时仍显示声明，不按名字编造摘要。" +
                        "在 Core 帮助中按诊断 ID 或中文规则名称搜索改正建议，点击对应规则即可打开 Attributes 文档。"),
                    Document("Attributes、分析器与配置", "Modules/Attributes.md"))
            };
            var types = guides.SelectMany(p => p.FeaturedTypes).Distinct().ToArray();
            var toolTypes = guides.Single(p => p.Id == "tools").FeaturedTypes;
            return new HelpModule
            {
                Guides = guides,
                ApiTypes = types.Select(t => new HelpApiTypeDefinition(t,
                    toolTypes.Contains(t) ? "Tools 精选 API" : "Foundation 精选 API")).ToArray(),
                XmlPaths = types.Select(t => t.Assembly).Distinct().ToDictionary(a => a,
                    a => Path.GetFullPath("Library/" + a.GetName().Name + ".xml"))
            };
        }

        /// <summary>建立工具指南，将所选类型登记为关联 API 与正文精选入口。</summary>
        private static HelpPage Guide(string id, string title, string summary, Type[] types, params HelpBlock[] blocks) =>
            new HelpPage(id, title, "Foundation / Tools 指南", summary, blocks) { RelatedTypes = types, FeaturedTypes = types };

        /// <summary>为框架文档建立本地链接，不在创建帮助数据时读取或打开文档。</summary>
        private static HelpBlock Document(string title, string path) => HelpBlock.Link(title,
            new Uri(global::YLFramework.Editor.Common.FrameworkPackagePaths.FullPath(typeof(FoundationToolsHelpProvider).Assembly,
                "Documentation~/" + path)).AbsoluteUri);
    }
}
