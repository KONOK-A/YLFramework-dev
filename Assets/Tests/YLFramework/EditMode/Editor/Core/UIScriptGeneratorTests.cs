using System;
using System.IO;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using YLFramework.Editor.Core;
using Object = UnityEngine.Object;

namespace YLFramework.Core.Editor.Tests
{
    public class UIScriptGeneratorTests
    {
        private string _folder;
        private GameObject _root;
        private UIScriptRequest _request;
        private Button _button;

        [SetUp]
        public void Prepare()
        {
            string guid = AssetDatabase.CreateFolder("Assets", "YLUI_" + Guid.NewGuid().ToString("N"));
            Assert.That(guid, Is.Not.Empty);
            _folder = AssetDatabase.GUIDToAssetPath(guid);
            _root = new GameObject("Inventory", typeof(RectTransform));
            _button = new GameObject("Confirm", typeof(RectTransform), typeof(Button)).GetComponent<Button>();
            _button.transform.SetParent(_root.transform, false);
            _request = new UIScriptRequest
            {
                Directory = _folder,
                Root = _root,
                Namespace = "Shop.UI",
                ClassName = "InventoryPanel"
            };
            _request.Fields.Add(new UIScriptField(_button, "confirmButton", generateEvent: true));
        }

        [TearDown]
        public void RemoveFixture()
        {
            if (_root)
            {
                Object.DestroyImmediate(_root);
            }
            if (!string.IsNullOrEmpty(_folder))
            {
                Assert.That(AssetDatabase.DeleteAsset(_folder), Is.True);
            }
        }

        [TestCase((int)UIScriptKind.Panel, "YLFramework.Core.Panel", "OnViewEnabled", "OnViewDisabled")]
        [TestCase((int)UIScriptKind.View, "YLFramework.Core.View", "OnViewEnabled", "OnViewDisabled")]
        [TestCase((int)UIScriptKind.Item, "UnityEngine.MonoBehaviour", "OnEnable", "OnDisable")]
        [TestCase((int)UIScriptKind.MonoBehaviour, "UnityEngine.MonoBehaviour", "OnEnable", "OnDisable")]
        public void ScriptHasOnlySelectedFieldsAndPairedListeners(int kind, string parent, string enable, string disable)
        {
            _request.Kind = (UIScriptKind)kind;
            var toggle = _root.AddComponent<Toggle>();
            var input = new GameObject("Name", typeof(RectTransform), typeof(InputField)).GetComponent<InputField>();
            input.transform.SetParent(_root.transform, false);
            _request.Fields.Add(new UIScriptField(toggle, "isReady", generateEvent: true));
            _request.Fields.Add(new UIScriptField(input, "playerName", generateEvent: true));
            _request.Fields.Add(new UIScriptField(_root.transform, "title"));
            string source = UIScriptGenerator.Preview(_request);
            Assert.That(source, Does.Contain("public sealed class InventoryPanel : global::" + parent)
                .And.Contain("void " + enable + "()").And.Contain("void " + disable + "()")
                .And.Contain("if (confirmButton)").And.Contain("confirmButton.onClick.AddListener(HandleConfirmButton)")
                .And.Contain("confirmButton.onClick.RemoveListener(HandleConfirmButton)")
                .And.Contain("void HandleIsReady(bool value)").And.Contain("void HandlePlayerName(string value)")
                .And.Contain("RectTransform title;").And.Not.Contain("HandleTitle").And.Not.Contain("RemoveAllListeners")
                .And.Not.Contain("UnityEditor").And.Not.Contain("Find(").And.Not.Contain("\r"));
            Assert.That(Directory.GetFileSystemEntries(_folder), Is.Empty);
        }

        [Test]
        public void ParameterizedPanelAlwaysImplementsOpenEvenWithoutEvents()
        {
            _request.Kind = UIScriptKind.PanelWithArgs;
            Assert.Throws<InvalidOperationException>(() => UIScriptGenerator.Preview(_request));
            _request.ArgsType = typeof(string);
            _request.Fields[0].GenerateEvent = false;
            Assert.That(UIScriptGenerator.Preview(_request), Does.Contain("Panel<global::System.String>")
                .And.Contain("protected override void OnOpen(global::System.String args)")
                .And.Contain("Button confirmButton;").And.Not.Contain("Listener").And.Not.Contain("OnViewEnabled"));
            _request.ArgsType = typeof(EditorWindow);
            Assert.Throws<InvalidOperationException>(() => UIScriptGenerator.Preview(_request));
        }

        [Test]
        public void EmptyBusinessAssemblyChecksOnlyTheNeededReferences()
        {
            string path = _folder + "/Game.asmdef";
            File.WriteAllText(path, "{\"name\":\"UIInventoryAssembly\",\"references\":[]}");
            Assert.That(Assert.Throws<InvalidOperationException>(() => UIScriptGenerator.Preview(_request)).Message,
                Does.Contain("YLFramework.Runtime"));
            _request.Kind = UIScriptKind.Item;
            Assert.That(Assert.Throws<InvalidOperationException>(() => UIScriptGenerator.Preview(_request)).Message,
                Does.Contain("UnityEngine.UI"));
            _request.Fields.Clear();
            Assert.That(UIScriptGenerator.Preview(_request), Does.Not.Contain("YLFramework"));
            File.WriteAllText(path, "{\"name\":\"UIInventoryAssembly\",\"references\":[\"UnityEngine.UI\",\"YLFramework.Runtime\"]}");
            _request.Kind = UIScriptKind.Panel;
            _request.Fields.Add(new UIScriptField(_button, "accept"));
            Assert.That(UIScriptGenerator.Preview(_request), Does.Contain("Button accept;"));
        }

        [Test]
        public void EditorOnlyAssemblyReferenceBlocksEvenAnOrdinaryItem()
        {
            File.WriteAllText(_folder + "/EditorScope.asmref", "{\"reference\":\"YLFramework.Editor\"}");
            _request.Fields.Clear();
            _request.Kind = UIScriptKind.Item;
            Assert.That(Assert.Throws<InvalidOperationException>(() => UIScriptGenerator.Create(_request)).Message,
                Does.Contain("YLFramework.Editor"));
            Assert.That(File.Exists(_request.Path), Is.False);
        }

        [TestCase("YLFramework", "Core")]
        [TestCase("", "YLFramework")]
        [TestCase("YLFramework.Core.Panel.Children", "MyPanel")]
        public void DeclarationCannotReplaceANamespaceOrNestANamespaceInAnExistingType(string scope, string name)
        {
            File.WriteAllText(_folder + "/RuntimeScope.asmref", "{\"reference\":\"YLFramework.Runtime\"}");
            _request.Namespace = "YLFramework.Core";
            Assert.That(UIScriptGenerator.Preview(_request), Does.Contain("class InventoryPanel"));
            _request.Namespace = scope;
            _request.ClassName = name;
            Assert.That(Assert.Throws<InvalidOperationException>(() => UIScriptGenerator.Preview(_request)).Message,
                Does.Contain("命名空间"));
            Assert.That(File.Exists(_request.Path), Is.False);
        }

        [TestCase((int)UIScriptKind.Panel, "", "YLFramework", false)]
        [TestCase((int)UIScriptKind.PanelWithArgs, "", "System", false)]
        [TestCase((int)UIScriptKind.Item, "UnityEngine", "UI", true)]
        [TestCase((int)UIScriptKind.Panel, "YLFramework.Core.Panel.Children", "Inventory", false)]
        public void BusinessDeclarationCannotHideARequiredTypeOrNamespace(int kind, string scope, string name,
            bool includeButton)
        {
            File.WriteAllText(_folder + "/Game.asmdef",
                "{\"name\":\"UIInventoryAssembly\",\"references\":[\"UnityEngine.UI\",\"YLFramework.Runtime\"]}");
            _request.Kind = (UIScriptKind)kind;
            _request.ArgsType = typeof(string);
            if (!includeButton)
            {
                _request.Fields.Clear();
            }

            // 只改变声明位置。同名类放在独立业务命名空间时仍可正常使用这些类型。
            _request.ClassName = name;
            Assert.That(UIScriptGenerator.Preview(_request), Does.Contain("class " + name));
            _request.Namespace = scope;
            Assert.That(Assert.Throws<InvalidOperationException>(() => UIScriptGenerator.Preview(_request)).Message,
                Does.Contain("命名空间"));
            Assert.That(File.Exists(_request.Path), Is.False);
        }

        [Test]
        public void BusinessDeclarationOnlyChecksTypesActuallyWrittenToTheScript()
        {
            File.WriteAllText(_folder + "/Game.asmdef",
                "{\"name\":\"UIInventoryAssembly\",\"references\":[\"UnityEngine.UI\",\"YLFramework.Runtime\"]}");
            _request.Kind = UIScriptKind.Item;
            _request.Namespace = "";
            _request.ClassName = "YLFramework";
            _request.Fields.Clear();
            Assert.That(UIScriptGenerator.Preview(_request), Does.Contain("class YLFramework"));

            _request.Kind = UIScriptKind.Panel;
            _request.ClassName = "UnityEngine";
            Assert.That(UIScriptGenerator.Preview(_request), Does.Contain("class UnityEngine"));
            var list = _root.AddComponent<YLFramework.UI.UIList>();
            _request.Fields.Add(new UIScriptField(list, "items"));
            // 字段类型和基类都在 YLFramework 下，只有生成的 SerializeField 需要 UnityEngine。
            Assert.That(Assert.Throws<InvalidOperationException>(() => UIScriptGenerator.Preview(_request)).Message,
                Does.Contain("命名空间"));
            Assert.That(File.Exists(_request.Path), Is.False);
        }

        [Test]
        public void DuplicateDeclarationsAndChangedCandidatesStopBeforeWriting()
        {
            _request.Fields.Add(new UIScriptField(_root.transform, "HandleConfirmButton"));
            Assert.Throws<InvalidOperationException>(() => UIScriptGenerator.Create(_request));
            _request.Fields.Clear();
            _request.Fields.Add(new UIScriptField(_button, "event"));
            Assert.Throws<InvalidOperationException>(() => UIScriptGenerator.Create(_request));
            _request.Fields[0].Name = "submit";
            Object.DestroyImmediate(_button);
            Assert.Throws<InvalidOperationException>(() => UIScriptGenerator.Create(_request));
            Assert.That(Directory.GetFileSystemEntries(_folder), Is.Empty);
        }

        [Test]
        public void ExistingViewBlocksAttachmentButNotFileOnlyPreview()
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(UIPanelAssetValidator.ColorPath);
            _request.Root = Object.Instantiate(prefab);
            try
            {
                _request.Fields.Clear();
                Assert.That(Assert.Throws<InvalidOperationException>(() => UIScriptGenerator.Create(_request)).Message,
                    Does.Contain("已有 View"));
                _request.Attach = false;
                Assert.That(UIScriptGenerator.Preview(_request), Does.Contain("class InventoryPanel"));
                Assert.That(Directory.GetFileSystemEntries(_folder), Is.Empty);
            }
            finally
            {
                Object.DestroyImmediate(_request.Root);
            }
        }

        [TestCase("")]
        [TestCase(".meta")]
        public void OccupiedOutputIsNeverOverwritten(string suffix)
        {
            string path = _request.Path + suffix;
            File.WriteAllText(path, "// user content");
            Assert.Throws<IOException>(() => UIScriptGenerator.Create(_request));
            Assert.That(File.ReadAllText(path), Is.EqualTo("// user content"));
            Assert.That(UIScriptAttachment.Pending, Is.Null);
            File.Delete(path);
        }
    }
}
