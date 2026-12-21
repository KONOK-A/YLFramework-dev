using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor.PackageManager;
using UnityEngine;
using YLFramework.DataAssets;
using YLFramework.Localization;

namespace YLFramework.Tests.Localization.Data
{
    public class LocalizationDataInstallTests
    {
        private const string DataAssetsAdapter =
            "YLFramework.Editor.Localization.DataAssets.LocalizationDataAssetsCommands, YLFramework.Localization.DataAssets.Editor";

        [Test]
        public void DataAssetsOnlyEnablesItsAdapterWithoutInstallingExcel()
        {
            var packages = PackageInfo.GetAllRegisteredPackages().Select(package => package.name).ToArray();
            Assert.That(packages, Does.Contain("com.kano.ylframework.data-assets"));
            Assert.That(packages, Does.Not.Contain("com.kano.ylframework.excel"));
            Assert.That(Type.GetType(DataAssetsAdapter), Is.Not.Null);
            Assert.That(Type.GetType("YLFramework.Editor.Localization.Excel.LocalizationExcelCommands, YLFramework.Localization.Excel.Editor"), Is.Null);
            Assert.That(typeof(LocalizationSession).Assembly.GetReferencedAssemblies().Select(name => name.Name), Does.Not.Contain("YLFramework.DataAssets"));
        }

        [Test]
        public void ValidationNumbersRowsFromOneAndLeavesRootErrorsUnnumbered()
        {
            var validate = Type.GetType(DataAssetsAdapter, throwOnError: true).GetMethod("Validate");
            var root = ScriptableObject.CreateInstance<ScriptableObjectConfigs>();
            try
            {
                root.name = "Items";
                root.configs.Add(null);
                root.configs.Add(null);
                var errors = (IReadOnlyList<string>)validate.Invoke(null, new object[] { root });
                Assert.That(errors, Is.EqualTo(new[]
                {
                    "Items 的第 1 行：缺少条目引用。",
                    "Items 的第 2 行：缺少条目引用。"
                }));

                root.configs = null;
                errors = (IReadOnlyList<string>)validate.Invoke(null, new object[] { root });
                Assert.That(errors, Is.EqualTo(new[] { "Items：缺少条目列表。" }));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(root);
            }
        }
    }
}
