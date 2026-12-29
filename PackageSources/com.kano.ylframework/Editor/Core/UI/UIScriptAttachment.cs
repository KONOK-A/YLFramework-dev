using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEditor.SceneManagement;
using UnityEngine;
using YLFramework.Core;
using Object = UnityEngine.Object;

namespace YLFramework.Editor.Core
{
    // 只在一次编译期间存活。Unity 热重载恢复直接引用，场景中没有持久 ID 的对象也不用按名称查找。
    internal sealed class UIScriptAttachment : ScriptableObject
    {
        [Serializable]
        private sealed class Binding
        {
            public string field;
            public Component component;
            public string assetId;
            public string location;
        }

        [SerializeField] private string path;
        [SerializeField] private string scriptGuid;
        [SerializeField] private string sourceHash;
        [SerializeField] private string fullName;
        [SerializeField] private GameObject root;
        [SerializeField] private string assetId;
        [SerializeField] private string location;
        [SerializeField] private UIWindowPreset preset;
        [SerializeField] private Binding[] bindings;

        [NonSerialized] private bool _hasErrors;
        [NonSerialized] private bool _hasCompiled;

        internal static UIScriptAttachment Pending
        {
            get; private set;
        }

        internal static void Schedule(UIScriptRequest request, string source)
        {
            var job = CreateInstance<UIScriptAttachment>();
            job.hideFlags = HideFlags.HideAndDontSave;
            try
            {
                job.path = request.Path;
                job.scriptGuid = AssetDatabase.AssetPathToGUID(request.Path);
                if (string.IsNullOrEmpty(job.scriptGuid))
                {
                    throw new InvalidOperationException("无法确认新脚本的 GUID。");
                }
                job.sourceHash = Hash128.Compute(source).ToString();
                job.fullName = request.FullName;
                job.root = request.Root;
                job.assetId = AssetId(request.Root);
                job.location = Location(request.Root);
                job.preset = request.Preset;
                job.bindings = request.Bind
                    ? request.Fields.Select(field => new Binding
                    {
                        field = field.Name,
                        component = field.Component,
                        assetId = AssetId(field.Component),
                        location = UIComponentScanner.Describe(request.Root, field.Component)
                    }).ToArray()
                    : Array.Empty<Binding>();
                Pending = job;
                CompilationPipeline.assemblyCompilationFinished += job.AssemblyFinished;
                CompilationPipeline.compilationFinished += job.CompilationFinished;
            }
            catch
            {
                DestroyImmediate(job);
                throw;
            }
        }

        private static string AssetId(Object value) =>
            EditorUtility.IsPersistent(value) ? GlobalObjectId.GetGlobalObjectIdSlow(value).ToString() : "";

        private static string Location(GameObject target)
        {
            string context = EditorUtility.IsPersistent(target) ? AssetDatabase.GetAssetPath(target) :
                PrefabStageUtility.GetPrefabStage(target)?.assetPath ?? target.scene.path;
            return context + "/" + AnimationUtility.CalculateTransformPath(target.transform, null);
        }

        private void AssemblyFinished(string assembly, CompilerMessage[] messages)
        {
            _hasCompiled = true;
            _hasErrors |= messages.Any(message => message.type == CompilerMessageType.Error);
        }

        private void CompilationFinished(object context)
        {
            if (_hasErrors || !_hasCompiled)
            {
                Cancel("编译失败或已取消。");
            }
        }

        private void OnEnable()
        {
            // CreateInstance 首次调用时还没有路径。热重载后等导入结束再访问 MonoScript。
            if (!string.IsNullOrEmpty(path))
            {
                Pending = this;
                EditorApplication.update += Complete;
            }
        }

        private void OnDisable()
        {
            CompilationPipeline.assemblyCompilationFinished -= AssemblyFinished;
            CompilationPipeline.compilationFinished -= CompilationFinished;
            EditorApplication.update -= Complete;
            if (Pending == this)
            {
                Pending = null;
            }
        }

        internal void Cancel(string reason)
        {
            Debug.LogWarning($"{reason} 已保留 {path}。请在编译成功后手动挂载并执行「自动绑定组件」。");
            DestroyImmediate(this);
        }

        private void Complete()
        {
            if (EditorApplication.isCompiling || EditorApplication.isUpdating)
            {
                return;
            }
            EditorApplication.update -= Complete;

            try
            {
                var script = AssetDatabase.LoadAssetAtPath<MonoScript>(path);
                var type = script ? script.GetClass() : null;
                if (EditorUtility.scriptCompilationFailed || type == null || type.FullName != fullName ||
                    !typeof(MonoBehaviour).IsAssignableFrom(type) || type.IsAbstract ||
                    AssetDatabase.AssetPathToGUID(path) != scriptGuid ||
                    Hash128.Compute(File.ReadAllText(path)).ToString() != sourceHash)
                {
                    throw new InvalidOperationException("无法确认本次编译的脚本，或其内容已改变。");
                }
                if (!root || AssetId(root) != assetId || Location(root) != location || root.GetComponent(type))
                {
                    throw new InvalidOperationException("原目标已改变或已有此组件。");
                }

                UIScriptGenerator.CheckTarget(root, typeof(View).IsAssignableFrom(type));
                var local = UIComponentScanner.Scan(root);
                foreach (var item in bindings)
                {
                    if (!item.component || !local.Contains(item.component) || AssetId(item.component) != item.assetId ||
                        UIComponentScanner.Describe(root, item.component) != item.location)
                    {
                        throw new InvalidOperationException($"字段 {item.field} 的原控件已改变。");
                    }
                }

                if (EditorUtility.IsPersistent(root))
                {
                    SavePrefab(type, local);
                }
                else
                {
                    Attach(root, type, bindings.ToDictionary(item => item.field, item => item.component));
                }
            }
            catch (Exception error)
            {
                Cancel(error.Message);
                return;
            }
            DestroyImmediate(this);
        }

        private void SavePrefab(Type type, IReadOnlyList<Component> original)
        {
            string prefabPath = AssetDatabase.GetAssetPath(root);
            var contents = PrefabUtility.LoadPrefabContents(prefabPath);
            try
            {
                // 仅在已核实资产身份后，把引用对应到这一份临时内容。保存前不能修改原资产对象。
                var loaded = UIComponentScanner.Scan(contents);
                var values = new Dictionary<string, Component>();
                var source = original.ToList();
                foreach (var item in bindings)
                {
                    int index = source.IndexOf(item.component);
                    if (index >= loaded.Count || loaded[index].GetType() != item.component.GetType() ||
                        UIComponentScanner.Describe(contents, loaded[index]) != item.location)
                    {
                        throw new InvalidOperationException($"无法在 Prefab 中确认字段 {item.field} 的原控件。");
                    }
                    values.Add(item.field, loaded[index]);
                }
                Attach(contents, type, values);
                PrefabUtility.SaveAsPrefabAsset(contents, prefabPath, out bool success);
                if (!success)
                {
                    throw new IOException($"无法保存 {prefabPath}。");
                }
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(contents);
            }
        }

        private void Attach(GameObject target, Type type, IReadOnlyDictionary<string, Component> values)
        {
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("挂载 UI 脚本");
            try
            {
                var component = Undo.AddComponent(target, type) as MonoBehaviour;
                if (!component)
                {
                    throw new InvalidOperationException("Unity 未能挂载新脚本。");
                }
                if (component is PanelBase panel)
                {
                    UIWindowTemplates.ApplyPreset(panel, preset);
                }
                if (values.Count > 0)
                {
                    UIBindingWriter.AssignNew(component, values);
                }
                Undo.CollapseUndoOperations(group);
            }
            catch
            {
                Undo.RevertAllDownToGroup(group);
                throw;
            }
        }
    }
}
