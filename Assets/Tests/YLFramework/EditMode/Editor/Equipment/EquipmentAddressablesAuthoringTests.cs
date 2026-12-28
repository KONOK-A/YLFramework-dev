using System;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEngine;
using Object = UnityEngine.Object;

namespace YLFramework.Tests.Extensions.Equipment.Editor
{
    [Category("YL.Resource.Addressables.Consumers")]
    public sealed class EquipmentAddressablesAuthoringTests
    {
        private string _folder;
        private AddressableAssetSettings _settings;

        [SetUp]
        public void SetUp()
        {
            const string parent = "Assets";
            Assert.That(AssetDatabase.IsValidFolder(parent), Is.True);
            string name = "EquipmentAddressables-" + Guid.NewGuid().ToString("N");
            _folder = parent + "/" + name;
            AssetDatabase.CreateFolder(parent, name);
            _settings = AddressableAssetSettings.Create(_folder, "Settings", true, true);
        }

        [TearDown]
        public void TearDown()
        {
            if (_folder != null)
                AssetDatabase.DeleteAsset(_folder);
        }

        [Test]
        public void AddressSelectionUsesOfficialNamespaceAndAssetTypeWithoutLegacyProjects()
        {
            // Addressables 1.x 会同时列出包内 Resources 的隐式地址。冻结这部分，再验证新增项目的精确增量。
            var initial = GetChoices(null, null);
            Assert.That(initial, Does.Not.Contain("gameplay").And.Not.Contain("other"));
            AddPrefab("hero", "gameplay/weapons/hero");
            AddPrefab("other", "other/weapons/other");
            var text = new TextAsset("not a prefab");
            string path = _folder + "/text.asset";
            AssetDatabase.CreateAsset(text, path);
            _settings.CreateOrMoveEntry(AssetDatabase.AssetPathToGUID(path), _settings.DefaultGroup).address = "gameplay/text";

            var expected = initial.Concat(new[] { "gameplay", "other" }).OrderBy(name => name, StringComparer.Ordinal);
            Assert.That(GetChoices(null, null), Is.EqualTo(expected));
            Assert.That(GetChoices("gameplay", typeof(GameObject)), Is.EqualTo(new[] { "weapons/hero" }));
            Assert.That(GetChoices("gameplay", typeof(Object)), Is.EqualTo(new[] { "text", "weapons/hero" }));
            Assert.That(GetChoices("gameplay", typeof(AudioClip)), Is.Empty);
            Assert.That(GetChoices("Gameplay", typeof(GameObject)), Is.Empty);
        }

        [Test]
        public void AmbiguousOfficialAddressIsRejectedInsteadOfSelectingTheFirstEntry()
        {
            AddPrefab("first", "gameplay/duplicate");
            AddPrefab("second", "gameplay/duplicate");
            var error = Assert.Throws<TargetInvocationException>(() => GetChoices("gameplay", typeof(GameObject)));
            Assert.That(error.InnerException, Is.InstanceOf<InvalidOperationException>());
        }

        private void AddPrefab(string name, string address)
        {
            var source = new GameObject(name);
            string path = _folder + "/" + name + ".prefab";
            try
            {
                PrefabUtility.SaveAsPrefabAsset(source, path);
            }
            finally { Object.DestroyImmediate(source); }
            _settings.CreateOrMoveEntry(AssetDatabase.AssetPathToGUID(path), _settings.DefaultGroup).address = address;
        }

        private string[] GetChoices(string project, Type type)
        {
            var authoring = Type.GetType("YLFramework.Editor.Resource.ResourceAddressablesAuthoring, YLFramework.Editor", true);
            var method = authoring.GetMethod("GetAddressChoices", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.That(method, Is.Not.Null);
            return (string[])method.Invoke(null, new object[] { project, type, _settings });
        }
    }
}
