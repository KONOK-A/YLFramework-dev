using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UI;
using YLFramework.Core;
using YLFramework.UI;

namespace YLFramework.Editor.Core
{
    /// <summary>只读核对随包 UI 模板。另有编辑器菜单可检查项目中选定的 UI 对象。</summary>
    public static partial class UIPanelAssetValidator
    {
        /// <summary>默认 UI 根资产路径。</summary>
        public const string BaseRootPath = "Packages/com.kano.ylframework/Runtime/Core/Resources/YLFramework/Core/Canvas.prefab";
        /// <summary>完整框架模板路径。</summary>
        public const string TemplatePath = "Packages/com.kano.ylframework/Prefabs/YLFramework.prefab";
        /// <summary>默认提示资产路径。</summary>
        public const string TipsPath = "Packages/com.kano.ylframework/Prefabs/UITips.prefab";
        /// <summary>完整模板的提示 Variant 路径。</summary>
        public const string TipsVariantPath = "Packages/com.kano.ylframework/Prefabs/UITipsOverlay.prefab";
        /// <summary>正式取色窗口资产路径。</summary>
        public const string ColorPath = "Packages/com.kano.ylframework/Prefabs/ColorSelector.prefab";

        private const string SelectionMenu = "YLFramework/诊断/校验选中 UI 资产";

        [MenuItem("YLFramework/维护/校验框架 UI 资产", false, 66)]
        private static void ValidateMenu() => Debug.Log(ValidateAssets());

        [MenuItem(SelectionMenu, true)]
        private static bool CanValidateSelection() => Array.Exists(Selection.gameObjects, IsProjectSelection);

        [MenuItem(SelectionMenu, false, 62)]
        private static void ValidateSelectionMenu()
        {
            foreach (var target in Selection.gameObjects)
            {
                if (!IsProjectSelection(target))
                {
                    continue;
                }

                var issues = ValidateSelection(target);
                if (issues.Length == 0)
                {
                    Debug.Log($"UI 资产核验通过：{Location(target)}", target);
                }
                else
                {
                    Debug.LogError(string.Join("\n", issues), target);
                }
            }
        }

        internal static string[] ValidateReferences(GameObject target, bool log = false)
        {
            var issues = log ? new ConsoleIssues() : new List<string>();
            CollectIssues(target, issues);
            if (issues is ConsoleIssues report)
            {
                report.Log(target);
            }
            return issues.ToArray();
        }

        internal static string[] ValidateSelection(GameObject target)
        {
            var issues = new List<string>();
            CollectIssues(target, issues);
            if (!target.GetComponent<PanelBase>() && !target.GetComponentInChildren<UIRootContext>(true) &&
                !target.GetComponentInChildren<UITipsPresenter>(true))
            {
                AddIssue(issues, target, "PanelBase / UIRootContext", "需要根 Panel 组件、UI 根或短提示 Presenter。");
            }

            return issues.ToArray();
        }

        /// <summary>检查随包 UI 根、窗口、短提示、列表和对话框预制体，包括序列化引用、持久事件和控件配置。</summary>
        /// <returns>通过时返回校验说明。此检查不运行场景，也不验证输入和 Player 行为。</returns>
        /// <exception cref="InvalidOperationException">缺少必要资产、组件或检测到无效绑定。</exception>
        public static string ValidateAssets()
        {
            var basic = Required(BaseRootPath);
            var template = Required(TemplatePath);
            var tips = Required(TipsPath);
            var variant = Required(TipsVariantPath);
            var color = Required(ColorPath);
            var issues = new List<string>();
            ValidateControlAssets(issues);
            foreach (var prefab in new[] { basic, template, tips, variant, color })
            {
                CollectIssues(prefab, issues);
            }

            var contexts = template.GetComponentsInChildren<UIRootContext>(true);
            if (!template.GetComponent<YLFrameworkRoot>() || contexts.Length != 1 || !basic.GetComponent<UIRootContext>() ||
                !color.GetComponent<ColorSelectorWindow>() || !tips.GetComponent<UITipsItem>())
            {
                throw new InvalidOperationException("框架 UI 模板缺少必要组件，请重新安装 YLFramework。");
            }
            foreach (var context in new[] { basic.GetComponent<UIRootContext>(), contexts[0] })
            {
                if (!context.GetComponent<CanvasScaler>())
                {
                    AddIssue(issues, context.gameObject, "CanvasScaler", "正式模板需要 CanvasScaler。");
                }
            }

            var presenters = template.GetComponentsInChildren<UITipsPresenter>(true);
            if (presenters.Length != 1 || !presenters[0].transform.IsChildOf(contexts[0].transform) ||
                new SerializedObject(presenters[0]).FindProperty("uiTipItemPrefab").objectReferenceValue != variant ||
                PrefabUtility.GetPrefabAssetType(variant) != PrefabAssetType.Variant || PrefabUtility.GetCorrespondingObjectFromSource(variant) != tips)
            {
                AddIssue(issues, template, "UITipsPresenter.uiTipItemPrefab", "正式模板需要指向与默认提示身份对应的 Variant。");
            }

            if (issues.Count != 0)
            {
                throw new InvalidOperationException(string.Join("\n", issues));
            }

            return "框架 UI 资产只读校验通过。运行模式、输入和 Player 行为需分别验证。";
        }

        private static void CollectIssues(GameObject target, List<string> issues)
        {
            foreach (var transform in target.GetComponentsInChildren<Transform>(true))
            {
                foreach (var component in transform.GetComponents<MonoBehaviour>())
                {
                    if (component)
                    {
                        UIBindingDiagnostics.Check(component, (field, message) =>
                            AddIssue(issues, transform.gameObject, $"{component.GetType().Name}.{field}", message));
                    }
                }

                int missing = GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(transform.gameObject);
                if (missing > 0)
                {
                    AddIssue(issues, transform.gameObject, "m_Script", $"有 {missing} 个 Missing Script 组件，请恢复脚本或移除失效组件。");
                }
            }

            foreach (var context in target.GetComponentsInChildren<UIRootContext>(true))
            {
                CheckRoot(context, issues);
            }

            foreach (var panel in target.GetComponentsInChildren<PanelBase>(true))
            {
                var defaults = panel.Defaults;
                var root = panel.GetComponentInParent<UIRootContext>(true);
                if (!IsLayerInRange(root, defaults.layer))
                {
                    AddIssue(issues, panel.gameObject, "settings.layer", "层索引无效或超出所属 UI 根的映射。");
                }

                if (defaults.instanceMode != PanelInstanceMode.Single && defaults.instanceMode != PanelInstanceMode.Multiple)
                {
                    AddIssue(issues, panel.gameObject, "settings.instanceMode", "应为 Single 或 Multiple。");
                }

                if (panel is ColorSelectorWindow window)
                {
                    CheckColorWindow(window, issues);
                }

                if (panel is UITipsItem item)
                {
                    CheckTipsItem(item, issues);
                }
            }

            foreach (var presenter in target.GetComponentsInChildren<UITipsPresenter>(true))
            {
                CheckTipsPresenter(presenter, issues);
            }
            CheckControls(target, issues);
        }

        private static void CheckRoot(UIRootContext context, List<string> issues)
        {
            if (!context.HasValidComponents)
            {
                var canvas = context.Canvas;
                if (!canvas || canvas.gameObject != context.gameObject)
                {
                    AddIssue(issues, context.gameObject, "canvas", "根对象需要自己的 Canvas。");
                }

                var raycaster = context.Raycaster;
                if (!raycaster || raycaster.gameObject != context.gameObject)
                {
                    AddIssue(issues, context.gameObject, "graphicRaycaster", "根对象需要自己的 GraphicRaycaster。");
                }
            }

            var layers = new SerializedObject(context).FindProperty("uiLayers");
            if (layers.arraySize == 0)
            {
                AddIssue(issues, context.gameObject, "uiLayers", "需要显式配置 Layer 0。");
            }

            for (int i = 0; i < layers.arraySize; i++)
            {
                var layer = layers.GetArrayElementAtIndex(i);
                var container = layer.FindPropertyRelative("root").objectReferenceValue as Transform;
                var mask = layer.FindPropertyRelative("maskImage").objectReferenceValue as Image;
                if (!context.OwnsLayer(container))
                {
                    AddIssue(issues, context.gameObject, $"uiLayers[{i}].root", "层容器必须是此 UI 根下的后代。");
                }

                if (mask ? !context.OwnsMask(container, mask) : layer.FindPropertyRelative("enableMask").boolValue)
                {
                    AddIssue(issues, context.gameObject, $"uiLayers[{i}].maskImage", "遮罩 Image 必须位于所属层和 UI 根内。");
                }
            }
        }

        private static void CheckColorWindow(ColorSelectorWindow window, List<string> issues)
        {
            var data = new SerializedObject(window);
            var selector = RequireLocalComponent<ColorSelector>(data, "selector", issues);
            RequireLocalComponent<Button>(data, "closeButton", issues);
            if (selector && !selector.GetComponent<ColorWheelGraphic>())
            {
                AddIssue(issues, selector.gameObject, "ColorWheelGraphic", "取色组件需要同对象上的色轮。");
            }
        }

        private static void CheckTipsItem(UITipsItem item, List<string> issues)
        {
            var data = new SerializedObject(item);
            RequireLocalComponent<Image>(data, "bg", issues);
            RequireLocalComponent<Text>(data, "text", issues);
        }

        private static bool IsLayerInRange(UIRootContext root, int layer)
        {
            // 独立窗口预制体可能尚未放入 UI 根，只能先排除负层号。挂到具体根下才能核对上限。
            if (!root)
            {
                return layer >= 0;
            }

            using var data = new SerializedObject(root);
            return layer >= 0 && layer < data.FindProperty("uiLayers").arraySize;
        }

        private static void CheckTipsPresenter(UITipsPresenter presenter, List<string> issues)
        {
            using var data = new SerializedObject(presenter);
            var root = presenter.GetComponentInParent<UIRootContext>(true);
            var prefab = data.FindProperty("uiTipItemPrefab").objectReferenceValue as GameObject;
            if (!prefab || !PrefabUtility.IsPartOfPrefabAsset(prefab) || !prefab.TryGetComponent<UITipsItem>(out var item))
            {
                AddIssue(issues, presenter.gameObject, "uiTipItemPrefab", "需要根对象带有 UITipsItem 的 Prefab 资产。");
            }
            else if (!IsLayerInRange(root, item.Defaults.layer))
            {
                AddIssue(issues, presenter.gameObject, "uiTipItemPrefab.settings.layer",
                    $"提示 Prefab {AssetDatabase.GetAssetPath(prefab)} 的 Layer {item.Defaults.layer} 超出此 Presenter 所属 UI 根的映射。");
            }

            foreach (string field in new[] { "leftTopTipRoot", "leftDownTipRoot", "rightTopTipRoot", "rightDownTipRoot", "middleTipRoot", "uiTipItemPool" })
            {
                var container = data.FindProperty(field).objectReferenceValue as Transform;
                if (!container || !root || !root.OwnsLayer(container))
                {
                    AddIssue(issues, presenter.gameObject, field, "容器必须是此 Presenter 所属 UI 根下的后代。");
                }
            }
        }

        private static T RequireLocalComponent<T>(SerializedObject data, string field, List<string> issues) where T : Component
        {
            var owner = (Component)data.targetObject;
            var binding = data.FindProperty(field).objectReferenceValue as T;
            if (!binding || !binding.transform.IsChildOf(owner.transform))
            {
                AddIssue(issues, owner.gameObject, field, $"需要此对象或其后代上的 {typeof(T).Name}。");
            }

            return binding;
        }

        private static bool IsProjectSelection(GameObject target)
        {
            string assetPath = AssetDatabase.GetAssetPath(target);
            if (string.IsNullOrEmpty(assetPath))
            {
                assetPath = PrefabStageUtility.GetPrefabStage(target)?.assetPath;
            }

            if (!string.IsNullOrEmpty(assetPath))
            {
                return assetPath.StartsWith("Assets/", StringComparison.Ordinal) &&
                    assetPath.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase);
            }

            return target.scene.IsValid() && !EditorSceneManager.IsPreviewScene(target.scene) &&
                (target.GetComponentInChildren<UIRootContext>(true) || target.GetComponentInChildren<UITipsPresenter>(true));
        }

        // 仅用户主动运行检查时逐条输出并保留具体节点，供 Console 点击定位。
        private sealed class ConsoleIssues : List<string>
        {
            internal readonly List<GameObject> Nodes = new();

            internal void Log(GameObject root)
            {
                if (Count == 0)
                {
                    Debug.Log($"UI 引用检查通过：{Location(root)}", root);
                }
                for (int i = 0; i < Count; i++)
                {
                    Debug.LogError(this[i], Nodes[i]);
                }
            }
        }

        private static void AddIssue(List<string> issues, GameObject target, string field, string message)
        {
            string issue = $"{Location(target)} [{field}] {message}";
            issues.Add(issue);
            if (issues is ConsoleIssues report)
            {
                report.Nodes.Add(target);
            }
        }

        private static string Location(GameObject target)
        {
            string path = AssetDatabase.GetAssetPath(target);
            if (string.IsNullOrEmpty(path))
            {
                path = PrefabStageUtility.GetPrefabStage(target)?.assetPath ?? target.scene.path;
            }

            var names = new Stack<string>();
            for (var current = target.transform; current; current = current.parent)
            {
                names.Push(current.name);
            }

            return $"{(string.IsNullOrEmpty(path) ? "(未保存场景)" : path)} / {string.Join("/", names)}";
        }

        private static GameObject Required(string path) => AssetDatabase.LoadAssetAtPath<GameObject>(path) ??
            throw new InvalidOperationException("框架缺少必要资产，请重新安装 YLFramework。缺失路径为 " + path);
    }
}
