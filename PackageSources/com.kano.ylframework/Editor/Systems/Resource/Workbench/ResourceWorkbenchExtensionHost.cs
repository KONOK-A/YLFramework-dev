using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine.UIElements;

namespace YLFramework.Editor.Resource
{
    internal sealed class ResourceWorkbenchExtensionHost : IDisposable
    {
        private static readonly Lazy<Type[]> _discoveredTypes = new(() =>
            TypeCache.GetTypesDerivedFrom<IResourceWorkbenchExtension>()
                .Where(type => type.IsClass && type.IsVisible && !type.IsAbstract && !type.ContainsGenericParameters &&
                    type.GetConstructor(Type.EmptyTypes) != null)
                .OrderBy(type => type.Assembly.GetName().Name, StringComparer.Ordinal)
                .ThenBy(type => type.FullName, StringComparer.Ordinal)
                .ToArray());

        private readonly Type[] _types;
        private readonly Dictionary<Type, IResourceWorkbenchExtension> _instances = new();

        internal ResourceWorkbenchExtensionHost() : this(_discoveredTypes.Value)
        {
        }

        internal ResourceWorkbenchExtensionHost(Type[] types)
        {
            _types = types;
        }

        internal void Inspect(ResourceWorkbenchDeliveryContext context,
            Action<string, IReadOnlyList<Row>, IReadOnlyList<Notice>> render, Action<string> renderFailure)
        {
            if (string.IsNullOrEmpty(context.SettingsAssetPath))
            {
                return;
            }

            foreach (var type in _types)
            {
                try
                {
                    if (!_instances.TryGetValue(type, out var extension))
                    {
                        extension = (IResourceWorkbenchExtension)Activator.CreateInstance(type);
                        _instances.Add(type, extension);
                    }

                    var report = new Report(type);
                    extension.InspectDelivery(context, report);
                    if (report.Rows.Count > 0 || report.Notices.Count > 0)
                    {
                        var title = extension.Title;
                        if (string.IsNullOrWhiteSpace(title))
                        {
                            throw new InvalidOperationException();
                        }
                        render(title, report.Rows, report.Notices);
                    }
                }
                catch (Exception)
                {
                    // 扩展的实现和异常内容归扩展所有，主页面只显示可公开的故障提示。
                    renderFailure(type.Name);
                }
            }
        }

        public void Dispose()
        {
            foreach (var extension in _instances.Values)
            {
                try
                {
                    (extension as IDisposable)?.Dispose();
                }
                catch (Exception)
                {
                    // 某个扩展退出失败不影响其余页级实例的释放。
                }
            }
            _instances.Clear();
        }

        internal readonly struct Row
        {
            internal readonly string Label;
            internal readonly string Value;
            internal readonly HelpBoxMessageType Severity;
            internal readonly string AssetPath;

            internal Row(string label, string value, HelpBoxMessageType severity, string assetPath)
            {
                Label = label;
                Value = value;
                Severity = severity;
                AssetPath = assetPath;
            }
        }

        internal readonly struct Notice
        {
            internal readonly string Text;
            internal readonly HelpBoxMessageType Severity;
            internal readonly bool FromFrameworkPackage;

            internal Notice(string text, HelpBoxMessageType severity, bool fromFrameworkPackage)
            {
                Text = text;
                Severity = severity;
                FromFrameworkPackage = fromFrameworkPackage;
            }
        }

        private sealed class Report : IResourceWorkbenchReport
        {
            internal readonly List<Row> Rows = new();
            internal readonly List<Notice> Notices = new();
            private readonly bool _fromFrameworkPackage;

            internal Report(Type extensionType)
            {
                // 仅用于确认页的展示顺序，不改变扩展调用顺序或预检结果。
                var package = UnityEditor.PackageManager.PackageInfo.FindForAssembly(extensionType.Assembly);
                _fromFrameworkPackage = package?.name.StartsWith("com.kano.ylframework.", StringComparison.Ordinal) == true;
            }

            public void AddRow(string label, string value, HelpBoxMessageType severity, string assetPath = null)
            {
                if (string.IsNullOrWhiteSpace(label))
                {
                    throw new ArgumentException("状态行须提供标题。", nameof(label));
                }
                Rows.Add(new Row(label, value, severity, assetPath));
            }

            public void AddBuildNotice(string text, HelpBoxMessageType severity)
            {
                if (string.IsNullOrWhiteSpace(text))
                {
                    throw new ArgumentException("构建提示须提供内容。", nameof(text));
                }
                Notices.Add(new Notice(text, severity, _fromFrameworkPackage));
            }
        }
    }
}
