using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using YLFramework.Core;

namespace YLFramework.Editor.Core
{
    internal static class UIScriptGenerator
    {
        internal static string Preview(UIScriptRequest request) => Preview(request, null);

        internal static string Preview(UIScriptRequest request, UIScriptAssembly assembly)
        {
            if (!request.Root)
            {
                throw new InvalidOperationException("原目标已移除，请从 Hierarchy 重新打开。");
            }
            if (request.Attach)
            {
                CheckTarget(request.Root, request.IsView);
            }
            CheckNames(request);
            string path = request.Path;
            if (File.Exists(path) || Directory.Exists(path) || File.Exists(path + ".meta") || Directory.Exists(path + ".meta"))
            {
                throw new IOException($"文件或 .meta 已存在，不会覆盖 {path}。");
            }

            assembly ??= new UIScriptAssembly(request.Directory, path);
            string fullName = request.FullName;
            assembly.CheckDeclaration(request.Namespace, fullName);
            if (request.Attach && assembly.PlayerOnly)
            {
                throw new InvalidOperationException($"{assembly.Name} 不在 Editor 编译图中，无法挂载。请关闭挂载或更换输出目录。");
            }
            assembly.CheckType(request.BaseType, fullName);
            if (request.Kind == UIScriptKind.PanelWithArgs)
            {
                if (request.ArgsType == null || request.ArgsType.IsGenericType)
                {
                    throw new InvalidOperationException("请选择公开的非泛型参数类型。");
                }
                assembly.CheckType(request.ArgsType, fullName);
            }

            var available = new HashSet<Component>(UIComponentScanner.Scan(request.Root));
            var requiredTypes = new HashSet<Type>();
            if (request.Fields.Count > 0)
            {
                requiredTypes.Add(typeof(SerializeField));
            }
            foreach (var field in request.Fields)
            {
                if (!field.Component || !available.Remove(field.Component))
                {
                    throw new InvalidOperationException($"{field.Name} 的控件重复或已离开原范围。");
                }
                requiredTypes.Add(field.Component.GetType());
                if (field.GenerateEvent)
                {
                    if (!field.SupportsEvent)
                    {
                        throw new InvalidOperationException($"{field.Name} 不支持生成事件。");
                    }
                    requiredTypes.Add(field.EventOwner);
                }
            }
            foreach (var type in requiredTypes)
            {
                assembly.CheckType(type, fullName);
            }
            return BuildSource(request);
        }

        internal static string Create(UIScriptRequest request)
        {
            string source = Preview(request);
            if (request.Attach && UIScriptAttachment.Pending)
            {
                throw new InvalidOperationException("请等待上一次脚本挂载结束。");
            }

            var output = new CreateModuleCommand.ModuleOutput(request.ClassName, request.Directory, request.Namespace,
                createAssembly: false);
            CreateModuleCommand.Publish(output, source, null, (path, content) =>
            {
                using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
                using var writer = new StreamWriter(file, new UTF8Encoding(false));
                writer.Write(content);
            });

            try
            {
                AssetDatabase.ImportAsset(request.Path, ImportAssetOptions.ForceSynchronousImport);
                if (request.Attach)
                {
                    UIScriptAttachment.Schedule(request, source);
                }
            }
            catch (Exception error)
            {
                throw new InvalidOperationException(
                    $"已保留 {request.Path}。请在编译成功后手动挂载并绑定组件。{error.Message}", error);
            }
            return request.Path;
        }

        internal static void CheckTarget(GameObject root, bool isView)
        {
            if (!UIBindingWriter.CanEdit(root, out string reason))
            {
                throw new InvalidOperationException(reason);
            }
            if (isView && root.GetComponent<View>())
            {
                throw new InvalidOperationException("根上已有 View 或 Panel。请维护已有绑定，或换用没有 View 的根。");
            }
            if (EditorUtility.IsPersistent(root) &&
                (root != root.transform.root.gameObject || UIBindingWriter.HasUnsavedChanges(root)))
            {
                throw new InvalidOperationException("请选择已保存的业务 Prefab 根，或在 Prefab 模式中操作。");
            }
        }

        internal static void CheckClassName(string name)
        {
            string issue = CreateModuleCommand.GetIdentifierIssue(name, isClass: true);
            if (issue != null)
            {
                throw new InvalidOperationException("请填写有效的类名。" + issue);
            }
        }

        private static void CheckNames(UIScriptRequest request)
        {
            CheckClassName(request.ClassName);
            if (!string.IsNullOrEmpty(request.Namespace) && CreateModuleCommand.GetNamespaceIssue(request.Namespace) != null)
            {
                throw new InvalidOperationException("命名空间须由点号分隔的有效 C# 标识符组成。");
            }
            if (UIScriptAssembly.FindTypes(request.FullName).Any())
            {
                throw new InvalidOperationException($"类型 {request.FullName} 已存在。");
            }

            var members = new HashSet<string> { "m_Script", "settings" };
            if (request.Kind == UIScriptKind.PanelWithArgs)
            {
                members.Add("OnOpen");
            }
            if (request.Fields.Any(field => field.GenerateEvent))
            {
                members.Add(request.IsView ? "OnViewEnabled" : "OnEnable");
                members.Add(request.IsView ? "OnViewDisabled" : "OnDisable");
            }
            if (!members.Add(request.ClassName))
            {
                throw new InvalidOperationException("类名与模板成员重名。");
            }
            foreach (var field in request.Fields)
            {
                if (CreateModuleCommand.GetIdentifierIssue(field.Name, isClass: false) != null ||
                    !members.Add(field.Name) || field.GenerateEvent && !members.Add(field.Handler))
                {
                    throw new InvalidOperationException($"请修改无效或重名的字段及处理方法 {field.Name}。");
                }
            }
        }

        private static string BuildSource(UIScriptRequest request)
        {
            var text = new StringBuilder();
            bool hasNamespace = !string.IsNullOrEmpty(request.Namespace);
            if (hasNamespace)
            {
                text.Append("namespace ").Append(request.Namespace).Append("\n{\n");
            }
            string indent = hasNamespace ? "    " : "";
            string baseName = request.Kind == UIScriptKind.PanelWithArgs
                ? $"global::YLFramework.Core.Panel<{TypeName(request.ArgsType)}>"
                : TypeName(request.BaseType);
            string role = request.IsPanel ? "由所属 Module 打开的窗口" :
                request.IsView ? "由所属 Module 管理的视图" : "可直接挂载的 UI 组件";
            Line($"/// <summary>{role}。在 Inspector 中配置本地引用。</summary>");
            Line($"public sealed class {request.ClassName} : {baseName}");
            Line("{");
            indent += "    ";
            foreach (var field in request.Fields)
            {
                Line($"[global::UnityEngine.SerializeField] private {TypeName(field.Component.GetType())} {field.Name};");
            }
            bool hasContent = request.Fields.Count > 0;
            if (request.Kind == UIScriptKind.PanelWithArgs)
            {
                if (hasContent)
                {
                    text.Append('\n');
                }
                Line("/// <summary>首次打开及每次重开时刷新展示。请勿在此钩子中重入开窗或关闭当前窗口。</summary>");
                Line("/// <param name=\"args\">本次展示的数据，引用类型可为空。</param>");
                Line($"protected override void OnOpen({TypeName(request.ArgsType)} args)");
                Line("{");
                Line("}");
            }
            var events = request.Fields.Where(field => field.GenerateEvent).ToArray();
            if (events.Length > 0)
            {
                WriteListeners(true);
                WriteListeners(false);
                foreach (var field in events)
                {
                    text.Append('\n');
                    Line($"private void {field.Handler}({field.Parameter})");
                    Line("{");
                    Line("}");
                }
            }
            indent = hasNamespace ? "    " : "";
            Line("}");
            if (hasNamespace)
            {
                text.Append("}\n");
            }
            return text.ToString();

            void Line(string line) => text.Append(indent).Append(line).Append('\n');

            void WriteListeners(bool enable)
            {
                text.Append('\n');
                if (request.IsView)
                {
                    Line(enable
                        ? "/// <summary>会话加载并启用后注册当前控件的监听。基类实现为空。</summary>"
                        : "/// <summary>会话停用时仅移除本视图添加的监听。基类实现为空。</summary>");
                    Line(enable ? "protected override void OnViewEnabled()" : "protected override void OnViewDisabled()");
                }
                else
                {
                    Line(enable ? "private void OnEnable()" : "private void OnDisable()");
                }
                Line("{");
                string operation = enable ? "AddListener" : "RemoveListener";
                foreach (var field in events)
                {
                    // 自定义控件可以隐藏同名成员。字段仍保留具体类型，监听始终指向标准 uGUI 事件。
                    string control = field.Component.GetType() == field.EventOwner
                        ? field.Name
                        : $"(({TypeName(field.EventOwner)}){field.Name})";
                    Line($"    if ({field.Name})");
                    Line("    {");
                    Line($"        {control}.{field.EventName}.{operation}({field.Handler});");
                    Line("    }");
                }
                Line("}");
            }
        }

        private static string TypeName(Type type)
        {
            // 反射名称会丢掉源码中关键字前的 @，命名空间与嵌套类型都需要逐段处理。
            var parts = type.FullName.Split(new[] { '.', '+' });
            for (int i = 0; i < parts.Length; i++)
            {
                if (CreateModuleCommand.GetIdentifierIssue(parts[i], isClass: false) != null)
                {
                    parts[i] = "@" + parts[i];
                }
            }
            return "global::" + string.Join(".", parts);
        }
    }
}
