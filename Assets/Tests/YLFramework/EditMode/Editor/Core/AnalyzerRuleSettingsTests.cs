using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using YLFramework.Editor.Core.Analyzers;

namespace YLFramework.Core.Editor.Tests
{
    public class AnalyzerRuleSettingsTests
    {
        private const BindingFlags Members = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;

        [Test]
        public void NativeProviderRegistersTheOwnedRouteAndElevenSearchableRulesWithoutWriting()
        {
            var files = Directory.GetFiles(global::YLFramework.Testing.PackageTestPaths.Physical("Assets"), "*.ruleset", SearchOption.AllDirectories).OrderBy(path => path).ToArray();
            var scenes = Enumerable.Range(0, SceneManager.sceneCount).Select(index => SceneManager.GetSceneAt(index).isDirty).ToArray();
            var type = ProviderType();
            var factory = type.GetMethods(Members).Single(method => method.IsDefined(typeof(SettingsProviderAttribute), false));
            var provider = (SettingsProvider)Invoke(factory);
            Assert.That(provider.settingsPath, Is.EqualTo("Project/YLFramework/Analyzers"));
            Assert.That(provider.label, Is.EqualTo("分析器规则"));
            Assert.That(provider.scope, Is.EqualTo(SettingsScope.Project));
            Assert.That(provider.keywords, Does.Contain("YL0010"));
            Assert.That(provider.keywords, Does.Contain("YL0011"));
            Assert.That(AnalyzerRuleCatalog.Rules.Select(rule => rule.Id), Is.EqualTo(new[]
            {
                "YL0001", "YL0002", "YL0003", "YL0004", "YL0005", "YL0006", "YL0007", "YL0008", "YL0009", "YL0010", "YL0011"
            }));
            var menus = TypeCache.GetMethodsWithAttribute<MenuItem>().SelectMany(method => method.GetCustomAttributes<MenuItem>())
                .Where(menu => menu.menuItem == "YLFramework/Core/分析器规则");
            Assert.That(menus, Is.Empty);
            Assert.That(Directory.GetFiles(global::YLFramework.Testing.PackageTestPaths.Physical("Assets"), "*.ruleset", SearchOption.AllDirectories).OrderBy(path => path), Is.EqualTo(files));
            Assert.That(Enumerable.Range(0, SceneManager.sceneCount).Select(index => SceneManager.GetSceneAt(index).isDirty), Is.EqualTo(scenes));
        }

        [TestCase(0, true, true, true, true, false, false, "未找到")]
        [TestCase(2, true, true, true, true, false, false, "多份")]
        [TestCase(1, false, true, true, true, false, false, "RoslynAnalyzer")]
        [TestCase(1, null, true, true, true, false, false, "RoslynAnalyzer")]
        [TestCase(1, true, false, true, true, false, false, "平台")]
        [TestCase(1, true, null, true, true, false, false, "平台")]
        [TestCase(1, true, true, false, true, false, false, "Runtime")]
        [TestCase(1, true, true, true, false, false, false, "编译图")]
        [TestCase(1, true, true, true, null, false, false, "编译图")]
        [TestCase(1, true, true, true, true, true, false, "等待编译")]
        [TestCase(1, true, true, true, true, false, true, "编译失败")]
        [TestCase(1, true, true, true, true, false, false, "结构检查通过")]
        public void ConnectionStateNeverClaimsThatSavingOrZeroDiagnosticsProvesExecution(int count, bool? label,
            bool? platforms, bool? explicitReference, bool? included, bool compiling, bool failed, string expected)
        {
            var text = (string)Invoke(ProviderType().GetMethod("DescribeConnection", Members),
                count, label, platforms, explicitReference, included, compiling, failed);
            Assert.That(text, Does.Contain(expected));
            Assert.That(text, Does.Contain("未核实"));
            Assert.That(text, Does.Not.Contain("分析已生效"));
        }

        [TestCase("Assembly-CSharp", null, true, "Assets/Games/Feature.cs", true)]
        [TestCase("Game.Feature", "Assets/Games/Feature/Feature.asmdef", true, "Assets/Games/Feature/Feature.cs", true)]
        [TestCase("UnknownDefault", null, true, "Assets/Games/Feature.cs", false)]
        [TestCase("YLFramework.Runtime", "Packages/com.kano.ylframework/Runtime/YLFramework.Runtime.asmdef", true, "Packages/com.kano.ylframework/Runtime/Core/Module.cs", false)]
        [TestCase("Package.Consumer", "Packages/Other/Other.asmdef", true, "Packages/Other/Other.cs", false)]
        [TestCase("Unrelated", "Assets/Other/Other.asmdef", false, "Assets/Other/Other.cs", false)]
        public void ConfigurationScopeDistinguishesBusinessFromFrameworkPackagesAndUnrelatedAssemblies(
            string name, string definition, bool referencesRuntime, string source, bool writable)
        {
            var root = Path.GetFullPath(global::YLFramework.Testing.PackageTestPaths.Physical("Temp/AnalyzerSettingsScope"));
            var reason = (string)Invoke(ProviderType().GetMethod("ConfigurationBlock", Members),
                root, name, definition, referencesRuntime, new[] { source });
            Assert.That(reason == null, Is.EqualTo(writable), reason);
        }

        [TestCase("编译完成", false, true, "当前有编译错误")]
        [TestCase("编译失败", true, true, "正在编译")]
        [TestCase("编译完成", false, false, "上次观察到编译完成")]
        [TestCase("编译失败", false, false, "上次观察到编译失败")]
        public void CompileSummaryPrioritizesCurrentStateAndLabelsRecordedResults(string activity, bool isCompiling,
            bool hasErrors, string expected)
        {
            Assert.That(AnalyzerRuleSettingsProvider.DescribeCompileActivity(activity, isCompiling, hasErrors), Is.EqualTo(expected));
        }

        [Test]
        public void RefreshCompilerStateKeepsDraft()
        {
            var provider = (AnalyzerRuleSettingsProvider)AnalyzerRuleSettingsProvider.CreateProvider();
            var refresh = ProviderType().GetMethod("Refresh", Members);
            refresh.Invoke(provider, null);
            var changes = (Dictionary<string, string>)ProviderType().GetField("_changes", Members).GetValue(provider);
            provider.SetRuleAction("YL0001", "Warning", "Error");
            var preview = ProviderType().GetField("_preview", Members);
            preview.SetValue(provider, new RuleSetPreview { HasChanges = true });
            refresh.Invoke(provider, null);
            Assert.That(changes, Does.ContainKey("YL0001"));
            Assert.That(preview.GetValue(provider), Is.Null);

            // 编译失败时可能没有域重载，完成通知本身也必须刷新观察结果。
            var type = ProviderType();
            string activityKey = (string)type.GetField("CompileActivityKey", Members).GetRawConstantValue();
            string previous = SessionState.GetString(activityKey, "");
            try
            {
                preview.SetValue(provider, new RuleSetPreview { HasChanges = true });
                type.GetField("_hasObservedCompilationStart", Members).SetValue(provider, true);
                type.GetField("_hasCompileErrors", Members).SetValue(provider, true);
                type.GetMethod("CompilationFinished", Members).Invoke(provider, new object[] { null });
                Assert.That(type.GetField("_activity", Members).GetValue(provider), Is.EqualTo("编译失败"));
            }
            finally
            {
                if (previous.Length == 0)
                {
                    SessionState.EraseString(activityKey);
                }
                else
                {
                    SessionState.SetString(activityKey, previous);
                }
            }
            Assert.That(changes["YL0001"], Is.EqualTo("Error"));
            Assert.That(preview.GetValue(provider), Is.Null);
        }

        [Test]
        public void MovedOrMissingCompilerTargetCannotReuseAnOldPreviewOrLoseItsDraft()
        {
            var root = Path.GetFullPath(Path.Combine("Temp", "YLCompilerTarget-" + Guid.NewGuid().ToString("N")));
            var provider = (AnalyzerRuleSettingsProvider)AnalyzerRuleSettingsProvider.CreateProvider();
            var scope = ProviderType().GetField("_scopeBlock", Members);
            var changes = (Dictionary<string, string>)ProviderType().GetField("_changes", Members).GetValue(provider);
            var preview = ProviderType().GetField("_preview", Members);
            var read = ProviderType().GetField("_loaded", Members);
            var buildPreview = ProviderType().GetMethod("PreviewChanges", Members);
            AnalyzerRuleSettingsProvider.CompilerTarget Target(string name, string directory, string block = null)
            {
                var file = Path.Combine(root, "Assets", directory, name + ".asmdef");
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                File.WriteAllText(file, "{\"name\":\"" + name + "\"}");
                return new AnalyzerRuleSettingsProvider.CompilerTarget(name, file, block,
                    Path.ChangeExtension(file, ".ruleset"), Array.Empty<string>());
            }

            try
            {
                var original = Target("Game", "First");
                provider.RefreshCompilerState(root, new[] { original });
                provider.SetRuleAction("YL0001", null, "Error");
                buildPreview.Invoke(provider, null);
                Assert.That(((RuleSetPreview)preview.GetValue(provider)).CanApply, Is.True);

                var moved = Target("Game", "Moved");
                var other = Target("Another", "Other");
                File.Delete(original.Definition);
                provider.RefreshCompilerState(root, new[] { other, moved });
                Assert.That(preview.GetValue(provider), Is.Null);
                Assert.That(((RuleSetPreview)read.GetValue(provider)).TargetPath, Is.EqualTo(moved.RuleSet));
                Assert.That(changes["YL0001"], Is.EqualTo("Error"));
                buildPreview.Invoke(provider, null);
                Assert.That(((RuleSetPreview)preview.GetValue(provider)).TargetPath, Is.EqualTo(moved.RuleSet));

                provider.RefreshCompilerState(root, new[] { other, Target("Game", "Moved", "只读") });
                Assert.That(scope.GetValue(provider), Is.EqualTo("只读"));
                buildPreview.Invoke(provider, null);
                Assert.That(preview.GetValue(provider), Is.Null);

                provider.RefreshCompilerState(root, new[] { other });
                Assert.That(scope.GetValue(provider), Does.Contain("Game"));
                Assert.That(read.GetValue(provider), Is.Null);
                buildPreview.Invoke(provider, null);
                Assert.That(preview.GetValue(provider), Is.Null);
                provider.RefreshCompilerState(root, new[] { other, moved });
                Assert.That(((RuleSetPreview)read.GetValue(provider)).TargetPath, Is.EqualTo(moved.RuleSet));
                Assert.That(changes["YL0001"], Is.EqualTo("Error"));
                Assert.That(Directory.GetFiles(root, "*.ruleset", SearchOption.AllDirectories), Is.Empty);
            }
            finally
            {
                if (Directory.Exists(root))
                {
                    Directory.Delete(root, true);
                }
            }
        }

        [Test]
        public void RuleEditAndReturnToLegacyActionDiscardAnExistingPreview()
        {
            var provider = (AnalyzerRuleSettingsProvider)AnalyzerRuleSettingsProvider.CreateProvider();
            var preview = ProviderType().GetField("_preview", Members);
            var changes = (Dictionary<string, string>)ProviderType().GetField("_changes", Members).GetValue(provider);
            preview.SetValue(provider, new RuleSetPreview { HasChanges = true });

            provider.SetRuleAction("YL0001", "Info", "Error");
            Assert.That(changes["YL0001"], Is.EqualTo("Error"));
            Assert.That(preview.GetValue(provider), Is.Null);

            preview.SetValue(provider, new RuleSetPreview { HasChanges = true });
            provider.SetRuleAction("YL0001", "Info", "Info");
            Assert.That(changes, Is.Empty);
            Assert.That(preview.GetValue(provider), Is.Null);
        }

        [UnityTest]
        public IEnumerator RealProviderRendersLiveConnectionWithoutCreatingRuleSetsOrDirtyingScenes()
        {
            var files = Directory.GetFiles(global::YLFramework.Testing.PackageTestPaths.Physical("Assets"), "*.ruleset", SearchOption.AllDirectories).OrderBy(path => path).ToArray();
            var scenes = Enumerable.Range(0, SceneManager.sceneCount).Select(index => SceneManager.GetSceneAt(index).isDirty).ToArray();
            var focus = EditorWindow.focusedWindow;
            var provider = AnalyzerRuleSettingsProvider.CreateProvider();
            var window = ScriptableObject.CreateInstance<AnalyzerSettingsTestWindow>();
            try
            {
                window.position = new Rect(100, 100, 900, 700);
                window.Attach(provider);
                window.ShowUtility();
                window.Repaint();
                for (var frame = 0; frame < 60 && !window.Rendered; frame++)
                {
                    yield return null;
                }
                Assert.That(window.Rendered, Is.True);
                Assert.That(provider.GetType().GetField("_dllCount", Members).GetValue(provider), Is.EqualTo(1));
                Assert.That(provider.GetType().GetField("_readError", Members).GetValue(provider), Is.Null);
                Assert.That(provider.GetType().GetField("_dllDetails", Members).GetValue(provider),
                    Does.Contain("版本：").And.Contain("SHA256："));
                foreach (var field in new[] { "_hasLabel", "_isPlatformImportDisabled", "_hasExplicitReference", "_isIncluded" })
                {
                    Assert.That(provider.GetType().GetField(field, Members).GetValue(provider), Is.EqualTo(true), field);
                }
                Assert.That(provider.GetType().GetField("_preview", Members).GetValue(provider), Is.Null);
                Assert.That(Directory.GetFiles(global::YLFramework.Testing.PackageTestPaths.Physical("Assets"), "*.ruleset", SearchOption.AllDirectories).OrderBy(path => path), Is.EqualTo(files));
                Assert.That(Enumerable.Range(0, SceneManager.sceneCount).Select(index => SceneManager.GetSceneAt(index).isDirty), Is.EqualTo(scenes));
            }
            finally
            {
                window.Close();
                provider.OnDeactivate();
                if (focus != null)
                {
                    focus.Focus();
                }
            }
        }

        private static Type ProviderType()
        {
            var type = System.Reflection.Assembly.Load("YLFramework.Editor").GetType(
                "YLFramework.Editor.Core.Analyzers.AnalyzerRuleSettingsProvider");
            Assert.That(type, Is.Not.Null, "分析器规则设置页尚未实现");
            return type;
        }

        private static object Invoke(MethodInfo method, params object[] arguments)
        {
            try
            {
                return method.Invoke(null, arguments);
            }
            catch (TargetInvocationException exception) when (exception.InnerException != null)
            {
                ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
                throw;
            }
        }
    }

    internal sealed class AnalyzerSettingsTestWindow : EditorWindow
    {
        private SettingsProvider _provider;
        internal bool Rendered
        {
            get; private set;
        }

        internal void Attach(SettingsProvider provider)
        {
            _provider = provider;
            _provider.OnActivate("", null);
        }

        private void OnGUI()
        {
            _provider?.OnGUI("");
            if (Event.current.type == EventType.Repaint)
            {
                Rendered = true;
            }
        }

        private void OnDisable() => _provider?.OnDeactivate();
    }
}
