using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Compilation;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UI;
using YLFramework.Core.Tests;
using YLFramework.Editor.Core;
using Object = UnityEngine.Object;

namespace YLFramework.Core.Editor.Tests
{
    [Category("YL.UPM.Generators")]
    public class UIScriptCompilationTests
    {
        private const string Key = "YL.UI.ScriptCompilation.";
        private const string Prefix = "Assets/YLUICompile_";
        private static string Guid => SessionState.GetString(Key + "Guid", "");
        private static string Folder => AssetDatabase.GUIDToAssetPath(Guid);
        private static string Business => Folder + "/Business";
        private static string AssemblyName => "Game.UI.Probe" + Guid;
        private static string Source => Business + "/ProbePanel.cs";
        private static string First => Folder + "/Inventory.prefab";
        private static string Second => Folder + "/Other.prefab";

        [UnityTest]
        public IEnumerator CreationSurvivesReloadAndManualEditsRemainOwnedByTheDeveloper()
        {
            yield return new RecompileScripts(false);
            yield return Settle();
            if (string.IsNullOrEmpty(Guid))
            {
                Prepare();
            }
            // 导入 asmdef 会触发编译。与用户在已就绪的业务目录中创建脚本保持一致。
            yield return new RecompileScripts(false);
            yield return Settle();
            CreateDerivedControlPanel();
            yield return new RecompileScripts();
            yield return Settle();
            CreatePanel();
            yield return new RecompileScripts();
            yield return Settle();
            VerifyPanelAndEditSource();

            yield return new RecompileScripts();
            yield return Settle();
            BindNewFieldAndVerifyEvents();
            CancelNextAttachment();
            AddItemCounters();

            yield return new RecompileScripts();
            yield return Settle();
            Assert.That(CompiledType(Folder + "/CancelledItem.cs"), Is.Not.Null);
            Assert.That(AssetDatabase.LoadAssetAtPath<GameObject>(Second).GetComponent(CompiledType(Folder + "/CancelledItem.cs")),
                Is.Null);
            Assert.That(AssetDatabase.LoadAssetAtPath<GameObject>(First).GetComponents<PanelBase>(), Has.Length.EqualTo(1));
            Assert.That(Hash128.Compute(File.ReadAllText(Source)).ToString(), Is.EqualTo(SessionState.GetString(Key + "Edit", "")));
            yield return new EnterPlayMode();
            VerifyRuntimeUse();
            yield return new ExitPlayMode();
        }

        private sealed class TestModule : YLFramework.Core.Module
        {
        }

        private static void VerifyRuntimeUse()
        {
            var item = Object.Instantiate(AssetDatabase.LoadAssetAtPath<GameObject>(Second));
            var host = new GameObject("Generated UI", typeof(RectTransform), typeof(Canvas), typeof(GraphicRaycaster));
            var module = ModuleManager.Start<TestModule>();
            try
            {
                var type = CompiledType(Folder + "/ProbeItem.cs");
                var component = item.GetComponent(type);
                var hits = type.GetProperty("Hits");
                var close = item.transform.Find("Surface/Close").GetComponent<Button>();
                var confirm = item.transform.Find("Surface/Confirm").GetComponent<Button>();
                const BindingFlags Fields = BindingFlags.NonPublic | BindingFlags.Instance;

                // 先不绑定，再只绑定第二个，最后补齐。首项为空不应中止后续监听。
                close.onClick.Invoke();
                confirm.onClick.Invoke();
                Assert.That(hits.GetValue(component), Is.EqualTo(0));
                item.SetActive(false);
                type.GetField("confirmButton", Fields).SetValue(component, confirm);
                item.SetActive(true);
                confirm.onClick.Invoke();
                Assert.That(hits.GetValue(component), Is.EqualTo(10));
                item.SetActive(false);
                type.GetField("closeButton", Fields).SetValue(component, close);
                item.SetActive(true);
                confirm.onClick.Invoke();
                close.onClick.Invoke();
                Assert.That(hits.GetValue(component), Is.EqualTo(21));
                item.SetActive(false);
                confirm.onClick.Invoke();
                Assert.That(hits.GetValue(component), Is.EqualTo(21));

                host.SetActive(false);
                module.PanelRoot = CorePanelTestRoots.Create(host);
                var layout = AssetDatabase.LoadAssetAtPath<GameObject>(UIWindowTemplates.LayoutRoot + "Window.prefab");
                VerifyPanel(layout, typeof(YLCoreSmokePanel), 17);
                VerifyPanel(layout, CompiledType(Business + "/ProbeArgsPanel.cs"), "Record A");

                void VerifyPanel<T>(GameObject source, Type panelType, T args)
                {
                    var template = Object.Instantiate(source);
                    try
                    {
                        template.SetActive(false);
                        var prefab = (Panel<T>)template.AddComponent(panelType);
                        var opened = module.OpenPanel(prefab, args);
                        Assert.That(opened.GetType(), Is.EqualTo(panelType));
                        Assert.That(opened.IsLoaded, Is.True);
                        Assert.That(opened.CaptureHandle().TryClose(), Is.True);
                    }
                    finally
                    {
                        Object.Destroy(template);
                    }
                }
            }
            finally
            {
                module.Close();
                Object.Destroy(item);
                Object.Destroy(host);
            }
        }

        private static void Prepare()
        {
            Assert.That(UIScriptAttachment.Pending, Is.Null);
            string name = "YLUICompile_" + System.Guid.NewGuid().ToString("N");
            string guid = AssetDatabase.CreateFolder("Assets", name);
            Assert.That(guid, Is.Not.Empty);
            Assert.That(AssetDatabase.GUIDToAssetPath(guid), Is.EqualTo("Assets/" + name));
            SessionState.SetString(Key + "Guid", guid);
            SessionState.SetString(Key + "Owner", TestContext.CurrentContext.Test.FullName);
            if (Selection.activeObject)
            {
                SessionState.SetString(Key + "Selection", GlobalObjectId.GetGlobalObjectIdSlow(Selection.activeObject).ToString());
            }

            string template = UIWindowTemplates.LayoutRoot + "Window.prefab";
            UIWindowTemplates.Copy(template, First);
            UIWindowTemplates.Copy(UIWindowTemplates.LayoutRoot + "Modal.prefab", Second);
            SessionState.SetString(Key + "Other", Hash128.Compute(File.ReadAllBytes(Second)).ToString());
            Assert.That(AssetDatabase.CreateFolder(Folder, "Business"), Is.Not.Empty);
            File.WriteAllText(Business + "/Game.asmdef", "{\"name\":\"" + AssemblyName +
                "\",\"references\":[\"YLFramework.Runtime\",\"UnityEngine.UI\"]}");
            File.WriteAllText(Business + "/FancyButton.cs",
                "namespace " + AssemblyName + "\n{\n" +
                "    public sealed class FancyButton : UnityEngine.UI.Button\n    {\n" +
                "        public new int onClick => 0;\n" +
                "        public struct @event { }\n    }\n}\n");
            Assert.That(AssetDatabase.CreateFolder(Folder, "Consumer"), Is.Not.Empty);
            File.WriteAllText(Folder + "/Consumer/Consumer.asmdef", "{\"name\":\"Consumer" + Guid +
                "\",\"references\":[\"" + AssemblyName + "\"]}");
            AssetDatabase.ImportAsset(Business + "/Game.asmdef", ImportAssetOptions.ForceSynchronousImport);
            AssetDatabase.ImportAsset(Business + "/FancyButton.cs", ImportAssetOptions.ForceSynchronousImport);
        }

        private static void CreatePanel()
        {
            RequireOwner();
            var first = AssetDatabase.LoadAssetAtPath<GameObject>(First);
            var second = AssetDatabase.LoadAssetAtPath<GameObject>(Second);
            var request = new UIScriptRequest
            {
                Directory = Business,
                Root = first,
                Namespace = AssemblyName,
                ClassName = "ProbePanel",
                Preset = UIWindowPreset.Modal
            };
            request.Fields.Add(new UIScriptField(first.GetComponentInChildren<Button>(true), "closeButton", generateEvent: true));
            Selection.activeObject = first;
            Assert.That(UIScriptGenerator.Create(request), Is.EqualTo(Source));
            Assert.That(UIScriptAttachment.Pending, Is.Not.Null);
            Selection.activeObject = second;

            request.Kind = UIScriptKind.PanelWithArgs;
            request.ArgsType = typeof(string);
            request.ClassName = "ProbeArgsPanel";
            request.Attach = false;
            request.Fields[0].GenerateEvent = false;
            UIScriptGenerator.Create(request);
        }

        private static void CreateDerivedControlPanel()
        {
            RequireOwner();
            var root = new GameObject("Derived control", typeof(RectTransform));
            try
            {
                var type = CompiledType(Business + "/FancyButton.cs");
                var request = new UIScriptRequest
                {
                    Root = root,
                    Directory = Folder + "/Consumer",
                    Namespace = AssemblyName,
                    ClassName = "DerivedControlPanel",
                    Kind = UIScriptKind.Item,
                    Attach = false
                };
                request.Fields.Add(new UIScriptField(root.AddComponent(type), "confirm", generateEvent: true));
                Assert.That(Assert.Throws<InvalidOperationException>(() => UIScriptGenerator.Preview(request)).Message,
                    Does.Contain("UnityEngine.UI"));

                request.Directory = Business;
                request.Kind = UIScriptKind.PanelWithArgs;
                request.ArgsType = type.GetNestedType("event");
                string preview = UIScriptGenerator.Preview(request);
                Assert.That(preview, Does.Contain("FancyButton.@event").And.Contain("onClick.AddListener")
                    .And.Contain("onClick.RemoveListener"));
                UIScriptGenerator.Create(request);
            }
            finally
            {
                Object.DestroyImmediate(root);
            }
        }

        private static void VerifyPanelAndEditSource()
        {
            RequireOwner();
            Assert.That(Hash128.Compute(File.ReadAllBytes(Second)).ToString(), Is.EqualTo(SessionState.GetString(Key + "Other", "")));
            Assert.That(AssetDatabase.LoadAssetAtPath<GameObject>(Second).GetComponent<View>(), Is.Null);
            var type = CompiledType(Source);
            Assert.That(type.Assembly.GetName().Name, Is.EqualTo(AssemblyName));
            Assert.That(CompiledType(Business + "/ProbeArgsPanel.cs").BaseType, Is.EqualTo(typeof(Panel<string>)));
            var argsType = CompiledType(Business + "/FancyButton.cs").GetNestedType("event");
            Assert.That(CompiledType(Business + "/DerivedControlPanel.cs").BaseType,
                Is.EqualTo(typeof(Panel<>).MakeGenericType(argsType)));
            var player = CompilationPipeline.GetAssemblies(AssembliesType.PlayerWithoutTestAssemblies).Single(a => a.name == AssemblyName);
            Assert.That(player.assemblyReferences.Select(a => a.name), Does.Contain("YLFramework.Runtime").And.Contain("UnityEngine.UI"));
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(First);
            Assert.That(prefab.GetComponents<View>(), Has.Length.EqualTo(1));
            using (var data = new SerializedObject(prefab.GetComponent(type)))
            {
                Assert.That(data.FindProperty("closeButton").objectReferenceValue, Is.EqualTo(prefab.GetComponentInChildren<Button>(true)));
                Assert.That(data.FindProperty("settings").FindPropertyRelative("modal").boolValue, Is.True);
            }

            var item = new UIScriptRequest
            {
                Directory = Folder,
                Namespace = AssemblyName,
                Root = AssetDatabase.LoadAssetAtPath<GameObject>(Second),
                Kind = UIScriptKind.Item,
                ClassName = "ProbeItem",
                Bind = false
            };
            item.Fields.Add(new UIScriptField(item.Root.transform.Find("Surface/Close").GetComponent<Button>(), "closeButton", generateEvent: true));
            item.Fields.Add(new UIScriptField(item.Root.transform.Find("Surface/Confirm").GetComponent<Button>(), "confirmButton", generateEvent: true));
            UIScriptGenerator.Create(item);

            // 创建之后手改源码，补一个序列化字段和方法。下一次编译只允许消费新代码。
            string source = File.ReadAllText(Source);
            const string Method = "private void HandleCloseButton()\n        {\n        }";
            Assert.That(source, Does.Contain(Method));
            string edited = source.Replace(Method,
                "[global::UnityEngine.SerializeField] private global::UnityEngine.UI.Button extraButton;\n" +
                "        public int Hits { get; private set; }\n" +
                "        private void HandleCloseButton() => Hits++;\n" +
                "        private void HandleExtraButton() => Hits += 10;");
            SessionState.SetString(Key + "Edit", Hash128.Compute(edited).ToString());
            File.WriteAllText(Source, edited);
            AssetDatabase.ImportAsset(Source, ImportAssetOptions.ForceSynchronousImport);
        }

        private static void BindNewFieldAndVerifyEvents()
        {
            RequireOwner();
            Type itemType = CompiledType(Folder + "/ProbeItem.cs");
            Assert.That(itemType.Assembly.GetName().Name, Is.EqualTo("Assembly-CSharp"));
            Assert.That(itemType.BaseType, Is.EqualTo(typeof(MonoBehaviour)));
            var item = AssetDatabase.LoadAssetAtPath<GameObject>(Second).GetComponent(itemType);
            using (var data = new SerializedObject(item))
            {
                Assert.That(data.FindProperty("closeButton").objectReferenceValue, Is.Null);
            }
            var contents = PrefabUtility.LoadPrefabContents(First);
            try
            {
                var extra = new GameObject("Extra", typeof(RectTransform), typeof(Button));
                extra.transform.SetParent(contents.transform, false);
                PrefabUtility.SaveAsPrefabAsset(contents, First, out bool saved);
                Assert.That(saved, Is.True);
            }
            finally
            {
                PrefabUtility.UnloadPrefabContents(contents);
            }

            var first = AssetDatabase.LoadAssetAtPath<GameObject>(First);
            var preview = new UIBindingPreview(first.GetComponent<PanelBase>());
            Assert.That(preview.Fields.Single(field => field.Name == "extraButton").IsSelected, Is.True);
            byte[] source = File.ReadAllBytes(Source);
            Assert.That(UIBindingWriter.Apply(preview), Is.EqualTo(1));
            first = AssetDatabase.LoadAssetAtPath<GameObject>(First);
            Assert.That(UIPanelAssetValidator.ValidateReferences(first), Is.Empty);
            var duplicate = new UIScriptRequest
            {
                Root = first,
                ClassName = "ProbePanel",
                Namespace = AssemblyName,
                Directory = Business,
                Attach = false
            };
            Assert.That(Assert.Throws<InvalidOperationException>(() => UIScriptGenerator.Create(duplicate)).Message,
                Does.Contain("已存在"));
            Assert.That(File.ReadAllBytes(Source), Is.EqualTo(source));

            var clone = Object.Instantiate(first);
            try
            {
                var panel = clone.GetComponent<PanelBase>();
                var type = panel.GetType();
                const BindingFlags Flags = BindingFlags.NonPublic | BindingFlags.Instance;
                var close = (Button)type.GetField("closeButton", Flags).GetValue(panel);
                Assert.That(((Button)type.GetField("extraButton", Flags).GetValue(panel)).name, Is.EqualTo("Extra"));
                var enable = type.GetMethod("OnViewEnabled", Flags);
                var disable = type.GetMethod("OnViewDisabled", Flags);
                enable.Invoke(panel, null);
                close.onClick.Invoke();
                disable.Invoke(panel, null);
                close.onClick.Invoke();
                Assert.That(type.GetProperty("Hits").GetValue(panel), Is.EqualTo(1));
                enable.Invoke(panel, null);
                close.onClick.Invoke();
                Assert.That(type.GetProperty("Hits").GetValue(panel), Is.EqualTo(2));
                Object.DestroyImmediate(close);
                disable.Invoke(panel, null);
            }
            finally
            {
                Object.DestroyImmediate(clone);
            }
        }

        private static void CancelNextAttachment()
        {
            var request = new UIScriptRequest
            {
                Directory = Folder,
                Root = AssetDatabase.LoadAssetAtPath<GameObject>(Second),
                Namespace = AssemblyName,
                ClassName = "CancelledItem",
                Kind = UIScriptKind.Item
            };
            UIScriptGenerator.Create(request);
            LogAssert.Expect(LogType.Warning, new Regex("取消.*CancelledItem.cs.*手动挂载"));
            UIScriptAttachment.Pending.Cancel("主动取消。");
            Assert.That(UIScriptAttachment.Pending, Is.Null);
        }

        private static void AddItemCounters()
        {
            string path = Folder + "/ProbeItem.cs";
            string source = File.ReadAllText(path);
            const string Close = "private void HandleCloseButton()\n        {\n        }";
            const string Confirm = "private void HandleConfirmButton()\n        {\n        }";
            Assert.That(source, Does.Contain(Close).And.Contain(Confirm));
            File.WriteAllText(path, source.Replace(Close,
                "public int Hits { get; private set; }\n        private void HandleCloseButton() => Hits++;")
                .Replace(Confirm, "private void HandleConfirmButton() => Hits += 10;"));
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
        }

        private static Type CompiledType(string path)
        {
            Type type = AssetDatabase.LoadAssetAtPath<MonoScript>(path).GetClass();
            Assert.That(type, Is.Not.Null, path);
            return type;
        }

        private static IEnumerator Settle()
        {
            double deadline = EditorApplication.timeSinceStartup + 90;
            int idleFrames = 0;
            while (idleFrames < 2)
            {
                yield return null;
                Assert.That(EditorApplication.timeSinceStartup, Is.LessThan(deadline));
                idleFrames = EditorApplication.isCompiling || EditorApplication.isUpdating ? 0 : idleFrames + 1;
            }
            Assert.That(EditorUtility.scriptCompilationFailed, Is.False);
            Assert.That(UIScriptAttachment.Pending, Is.Null);
        }

        private static void RequireOwner()
        {
            Assert.That(SessionState.GetString(Key + "Owner", ""), Is.EqualTo(TestContext.CurrentContext.Test.FullName));
            Assert.That(Folder, Does.StartWith(Prefix));
            Assert.That(AssetDatabase.AssetPathToGUID(Folder), Is.EqualTo(Guid));
        }

        [UnityTearDown]
        public IEnumerator CleanUp()
        {
            if (string.IsNullOrEmpty(Guid))
            {
                yield break;
            }
            RequireOwner();
            if (GlobalObjectId.TryParse(SessionState.GetString(Key + "Selection", ""), out var id))
            {
                Selection.activeObject = GlobalObjectId.GlobalObjectIdentifierToObjectSlow(id);
            }
            else
            {
                Selection.activeObject = null;
            }
            var allowed = new[]
            {
                "Inventory.prefab", "Other.prefab", "ProbeItem.cs", "CancelledItem.cs",
                "Business", "Business/Game.asmdef", "Business/ProbePanel.cs", "Business/ProbeArgsPanel.cs",
                "Business/FancyButton.cs", "Business/DerivedControlPanel.cs", "Consumer", "Consumer/Consumer.asmdef"
            };
            foreach (string entry in Directory.EnumerateFileSystemEntries(Folder, "*", SearchOption.AllDirectories))
            {
                string local = entry.Substring(Folder.Length + 1).Replace('\\', '/');
                Assert.That(allowed, Does.Contain(local.EndsWith(".meta", StringComparison.Ordinal) ? local.Substring(0, local.Length - 5) : local));
            }
            Assert.That(AssetDatabase.DeleteAsset(Folder), Is.True);
            foreach (string suffix in new[] { "Owner", "Selection", "Guid", "Edit", "Other" })
            {
                SessionState.EraseString(Key + suffix);
            }
            yield return new RecompileScripts(false);
            yield return Settle();
        }
    }
}
