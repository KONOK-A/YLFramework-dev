using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using YLFramework.Actions;
using YLFramework.Editor.Help;

namespace YLFramework.Editor.Actions
{
    /// <summary>连接 ActionKit 主题、已加载的程序集和 API 关联。</summary>
    internal static class ActionKitApiHelpContent
    {
        /// <summary>帮助导航中的指南分组顺序。</summary>
        internal static readonly string[] GuideGroups = { "入门与生命周期", "基础动作", "组合与执行", "扩展与工具" };

        /// <summary>一篇指南的文本、示例和类型关联配置，不持有运行时动作。</summary>
        internal sealed class Topic
        {
            /// <summary>指南页的稳定标识。</summary>
            internal readonly string Id;
            /// <summary>指南页标题。</summary>
            internal readonly string Title;
            /// <summary>指南所属的导航分组。</summary>
            internal readonly string Group;
            /// <summary>主题的简要介绍。</summary>
            internal readonly string Summary;
            /// <summary>参数、执行和生命周期说明文本。</summary>
            internal readonly string Behavior;
            /// <summary>使用限制和注意事项文本。</summary>
            internal readonly string Notes;
            /// <summary>示例的放置位置、前置条件和调用方式。</summary>
            internal readonly string ExampleContext;
            /// <summary>供阅读和复制的示例源码。</summary>
            internal readonly string Example;
            /// <summary>关联类型及搜索使用的类型名，不带泛型元数后缀。</summary>
            internal readonly string[] TypeNames;
            /// <summary>指南优先展示的类型名；默认沿用关联类型，可单独指定嵌套类型名。</summary>
            internal string[] FeaturedTypeNames;
            /// <summary>示例要求已加载的可选程序集简单名称；null 表示无此要求。</summary>
            internal string RequiredAssembly;
            /// <summary>当前已加载程序集是否满足本主题的可选依赖要求。</summary>
            internal bool IsAvailable => RequiredAssembly == null || ApiAssemblies().Any(assembly => assembly.GetName().Name == RequiredAssembly);

            /// <summary>保存指南配置，并将关联类型作为默认的优先展示类型。</summary>
            /// <param name="id">稳定页面标识。</param>
            /// <param name="title">页面标题。</param>
            /// <param name="group">导航分组。</param>
            /// <param name="summary">主题简介。</param>
            /// <param name="behavior">行为与生命周期说明。</param>
            /// <param name="notes">注意事项。</param>
            /// <param name="exampleContext">示例使用上下文。</param>
            /// <param name="example">示例源码文本。</param>
            /// <param name="typeNames">关联 API 的类型名。</param>
            internal Topic(string id, string title, string group, string summary, string behavior, string notes,
                string exampleContext, string example, params string[] typeNames)
            {
                Id = id;
                Title = title;
                Group = group;
                Summary = summary;
                Behavior = behavior;
                Notes = notes;
                ExampleContext = exampleContext;
                Example = example;
                TypeNames = typeNames;
                FeaturedTypeNames = typeNames;
            }
        }

        /// <summary>取得共享的静态指南配置。</summary>
        internal static Topic[] Topics => ActionKitApiHelpGuides.Topics;

        /// <summary>枚举核心和已经加载的精确 DOTween 包装程序集，不主动加载可选集成。</summary>
        internal static IEnumerable<Assembly> ApiAssemblies() => new[] { typeof(ActionKit).Assembly }
            .Concat(AppDomain.CurrentDomain.GetAssemblies().Where(assembly =>
                assembly.GetName().Name == "YLFramework.Actions.DOTween")).Distinct();

        /// <summary>按根类型名查找关联主题，并为屏幕过渡嵌套类型保留专属主题。</summary>
        /// <param name="type">要查找指南关联的 API 类型。</param>
        internal static IEnumerable<Topic> RelatedTopics(Type type)
        {
            var root = type;
            while (root.IsNested && root != typeof(ActionKit.ScreenTransition))
            {
                root = root.DeclaringType;
            }

            var name = root.Name.Split('`')[0];
            return Topics.Where(topic => topic.TypeNames.Contains(name));
        }

        /// <summary>按 Action 命名空间的展示规则格式化类型名。</summary>
        /// <param name="type">待格式化类型。</param>
        internal static string FormatType(Type type) => HelpApiFormatter.FormatType(type, "YLFramework.Actions");
    }
}
