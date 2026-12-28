using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.Events;
using UnityEditor.Localization;
using UnityEditor.SceneManagement;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Localization;
using UnityEngine.Localization.Settings;
using UnityEngine.Localization.Tables;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;
using ActionButton = UnityEngine.UIElements.Button;
using Button = UnityEngine.UI.Button;
using Image = UnityEngine.UI.Image;

namespace YLFramework.Localization.Samples.Editor
{
    /// <summary>在编辑模式下生成本地化 UI 场景、窗口模板和本地化表，并将样例资源登记到项目配置。</summary>
    public static class LocalizationSampleBuilder
    {
        /// <summary>创建英法双语计数器样例，复用已有 Localization 设置和 Locale，缺失时创建并登记。</summary>
        /// <param name="folder">Assets 下的新目录。父目录须已存在，目标及其 .meta 路径均须空闲。</param>
        /// <param name="englishFont">可选的英语 Font 资产。与法语字体一起指定，或同时留空以使用默认字体。</param>
        /// <param name="frenchFont">法语 Font 资产。仅引用项目或包内已导入的字体，不复制字体文件。</param>
        /// <returns>新建的 LocalizationDemo.unity 资产路径。创建后打开此场景并进入 Play 可观察语言切换。</returns>
        /// <remarks>先保存或关闭未命名场景，处理尚未保存的资产改动。此方法会持久化本地化表和相关 Addressables 配置。
        /// 生成后关闭本次创建的附加场景，恢复先前的活动场景。失败时可能已有部分文件或配置落盘。</remarks>
        /// <exception cref="InvalidOperationException">编辑状态、场景、目录或待保存资产不满足前提，或场景保存失败。</exception>
        /// <exception cref="ArgumentException">只选了一种字体，或字体不是可登记的项目或包资产。</exception>
        /// <exception cref="IOException">未能按预定路径创建目录或写入文件。</exception>
        public static string Create(string folder, Font englishFont = null, Font frenchFont = null)
        {
            string issue = GetSceneIssue();
            if (issue != null)
            {
                throw new InvalidOperationException(issue);
            }

            issue = GetDirectoryIssue(folder, out folder, out string parent);
            if (issue != null)
            {
                throw new InvalidOperationException(issue);
            }

            string fontIssue = GetFontIssue(englishFont, frenchFont);
            if (fontIssue != null)
            {
                throw new ArgumentException(fontIssue);
            }

            EnsureNoPendingAssetChanges();

            string folderGuid = AssetDatabase.CreateFolder(parent, Path.GetFileName(folder));
            string createdFolder = AssetDatabase.GUIDToAssetPath(folderGuid);
            if (!string.Equals(createdFolder, folder, StringComparison.Ordinal))
            {
                throw new IOException(string.IsNullOrEmpty(createdFolder)
                    ? $"无法创建示例目录 {folder}。"
                    : $"Unity 创建的目录与预览路径不一致。实际目录为 {createdFolder}。");
            }

            var settings = LocalizationEditorSettings.ActiveLocalizationSettings;
            if (!settings)
            {
                settings = ScriptableObject.CreateInstance<LocalizationSettings>();
                AssetDatabase.CreateAsset(settings, folder + "/LocalizationSettings.asset");
                LocalizationEditorSettings.ActiveLocalizationSettings = settings;
                AssetDatabase.SaveAssetIfDirty(settings);
            }

            var english = LocaleFor("en", folder);
            var french = LocaleFor("fr", folder);
            var locales = new[] { english, french };
            var suffix = Guid.NewGuid().ToString("N");

            var strings = LocalizationEditorSettings.CreateStringTableCollection("YL_Demo_Text_" + suffix, folder, locales);
            foreach (var locale in locales)
            {
                var table = (StringTable)strings.GetTable(locale.Identifier);
                table.AddEntry("title", locale == english ? "LOCALIZATION / SESSION" : "LOCALISATION / SESSION");
                var countTemplate = locale == english ? "{count:N0} items in this view" : "{count:N0} objets dans cette vue";
                table.AddEntry("count", countTemplate).IsSmart = true;
                EditorUtility.SetDirty(table);
                AssetDatabase.SaveAssetIfDirty(table);
            }
            EditorUtility.SetDirty(strings.SharedData);
            AssetDatabase.SaveAssetIfDirty(strings.SharedData);
            AssetDatabase.SaveAssetIfDirty(strings);

            var assets = LocalizationEditorSettings.CreateAssetTableCollection("YL_Demo_Assets_" + suffix, folder, locales);
            assets.AddAssetToTable(english.Identifier, "icon", Icon(folder + "/English.png", new Color(0.15f, 0.55f, 0.9f)));
            assets.AddAssetToTable(french.Identifier, "icon", Icon(folder + "/French.png", new Color(0.9f, 0.35f, 0.25f)));
            if (englishFont && frenchFont)
            {
                assets.AddAssetToTable(english.Identifier, "font", englishFont);
                assets.AddAssetToTable(french.Identifier, "font", frenchFont);
            }
            foreach (var table in assets.AssetTables)
            {
                AssetDatabase.SaveAssetIfDirty(table);
            }
            EditorUtility.SetDirty(assets.SharedData);
            AssetDatabase.SaveAssetIfDirty(assets.SharedData);
            AssetDatabase.SaveAssetIfDirty(assets);
            SaveAddressablesChanges();

            var previous = SceneManager.GetActiveScene();
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            try
            {
                SceneManager.SetActiveScene(scene);
                var canvas = new GameObject("Localization Demo", typeof(RectTransform), typeof(Canvas),
                    typeof(CanvasScaler), typeof(GraphicRaycaster));
                canvas.GetComponent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;
                var background = canvas.AddComponent<Image>();
                background.color = new Color(0.95f, 0.97f, 0.99f);
                background.raycastTarget = false;
                var scaler = canvas.GetComponent<CanvasScaler>();
                scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
                scaler.referenceResolution = new Vector2(960, 540);

                var card = Rect("Localized Card", canvas.transform, new Vector2(560, 310), new Vector2(0, 40));
                var content = Rect("Content", card, new Vector2(540, 300), Vector2.zero);
                var gate = content.gameObject.AddComponent<CanvasGroup>();
                var layout = content.gameObject.AddComponent<VerticalLayoutGroup>();
                layout.spacing = 12;
                layout.padding = new RectOffset(20, 20, 20, 20);
                layout.childAlignment = TextAnchor.MiddleCenter;
                layout.childControlHeight = false;
                layout.childForceExpandHeight = false;

                var title = Label("Title", content, 26, englishFont);
                var titleBinding = title.gameObject.AddComponent<LocalizeText>();
                titleBinding.StringReference = new LocalizedString(strings.SharedData.TableCollectionNameGuid, "title");
                var image = Rect("Localized Icon", content, new Vector2(80, 80), Vector2.zero).gameObject.AddComponent<Image>();
                image.preserveAspect = true;
                image.gameObject.AddComponent<LocalizeSprite>().SpriteReference = new LocalizedSprite
                {
                    TableReference = assets.SharedData.TableCollectionNameGuid,
                    TableEntryReference = "icon"
                };
                var count = Label("Counter", content, 22, englishFont);
                var counterBinding = count.gameObject.AddComponent<LocalizeText>();
                counterBinding.StringReference = new LocalizedString(strings.SharedData.TableCollectionNameGuid, "count");
                if (englishFont && frenchFont)
                {
                    titleBinding.FontReference = new LocalizedFont
                    {
                        TableReference = assets.SharedData.TableCollectionNameGuid,
                        TableEntryReference = "font"
                    };
                    counterBinding.FontReference = new LocalizedFont
                    {
                        TableReference = assets.SharedData.TableCollectionNameGuid,
                        TableEntryReference = "font"
                    };
                }

                var loading = Label("Loading...", card, 20, englishFont).gameObject;
                var failure = Label("Content failed. Inspect the status and retry.", card, 20, englishFont).gameObject;
                var group = card.gameObject.AddComponent<LocalizationGroup>();
                group.Content = gate;
                group.LoadingRoot = loading;
                group.FailureRoot = failure;
                // 等官方初始化完成后再由 LocalizationUIExample 统一装配 count，避免组件先用缺少变量的表项开始加载。
                group.AutoStart = false;

                var status = Label("Content status", canvas.transform, 16, englishFont);
                status.rectTransform.anchoredPosition = new Vector2(0, -110);
                var example = canvas.AddComponent<LocalizationUIExample>();
                var serialized = new SerializedObject(example);
                serialized.FindProperty("group").objectReferenceValue = group;
                serialized.FindProperty("counter").objectReferenceValue = counterBinding;
                serialized.FindProperty("status").objectReferenceValue = status;
                serialized.ApplyModifiedPropertiesWithoutUndo();
                ButtonAt(canvas.transform, "English", -225, example.English, englishFont);
                ButtonAt(canvas.transform, "Francais", -75, example.French, englishFont);
                ButtonAt(canvas.transform, "+1 item", 75, example.Increase, englishFont);
                ButtonAt(canvas.transform, "Rebind view", 225, example.RestartBindings, englishFont);

                var events = new GameObject("EventSystem", typeof(EventSystem));
                var input = Type.GetType("UnityEngine.InputSystem.UI.InputSystemUIInputModule, Unity.InputSystem");
                if (input != null)
                {
                    events.AddComponent(input);
                }
                else
                {
                    events.AddComponent<StandaloneInputModule>();
                }

                SaveCounterPanelPrefab(card, folder);
                var path = folder + "/LocalizationDemo.unity";
                if (!EditorSceneManager.SaveScene(scene, path))
                {
                    throw new InvalidOperationException("无法保存新的示例场景。");
                }
                return path;
            }
            finally
            {
                EditorSceneManager.CloseScene(scene, true);
                if (previous.IsValid() && previous.isLoaded)
                {
                    SceneManager.SetActiveScene(previous);
                }
            }
        }

        internal static void EnsureNoPendingAssetChanges()
        {
            // Addressables 创建组和 Schema 时可能调用 SaveAssets，先检查可能被一并保存的资产。
            var dirtyPaths = Resources.FindObjectsOfTypeAll<UnityEngine.Object>()
                .Where(asset => asset && EditorUtility.IsPersistent(asset) && EditorUtility.IsDirty(asset))
                .Select(AssetDatabase.GetAssetPath)
                .Distinct()
                .Where(IsInSaveScope)
                .ToArray();
            if (dirtyPaths.Length != 0)
            {
                throw new InvalidOperationException("请先手动保存或撤销以下资产的改动，再创建示例：" + string.Join(", ", dirtyPaths));
            }

            // 旧版 Settings getter 会迁移项目并调用 SaveAssets，先用只读入口检查其原对象。
            var addressables = EditorBuildSettings.TryGetConfigObject(
                    AddressableAssetSettingsDefaultObject.kDefaultConfigObjectName, out AddressableAssetSettingsDefaultObject _)
                ? AddressableAssetSettingsDefaultObject.Settings
                : GetLegacyAddressablesSettings();
            if (!addressables)
            {
                return;
            }

            if (EditorUtility.IsDirty(addressables) || addressables.groups.Where(group => group)
                .Any(group => EditorUtility.IsDirty(group) ||
                    group.Schemas.Any(schema => schema && EditorUtility.IsDirty(schema))))
            {
                throw new InvalidOperationException("请先手动保存或撤销当前 Addressables 改动，再创建示例。");
            }
        }

        private static void SaveAddressablesChanges()
        {
            // 创建本地化表时可能首次生成 Addressables 设置，此处重新读取。
            var addressables = AddressableAssetSettingsDefaultObject.Settings;
            if (!addressables)
            {
                return;
            }

            foreach (var group in addressables.groups.Where(item => item))
            {
                foreach (var schema in group.Schemas)
                {
                    if (schema)
                    {
                        AssetDatabase.SaveAssetIfDirty(schema);
                    }
                }
                AssetDatabase.SaveAssetIfDirty(group);
            }
            AssetDatabase.SaveAssetIfDirty(addressables);
        }

        private static void SaveCounterPanelPrefab(RectTransform card, string folder)
        {
            // 复用同一套卡片布局。预制体的绑定要指向副本自己的组和文本，不能保留对样例场景对象的引用。
            var panelObject = UnityEngine.Object.Instantiate(card.gameObject);
            panelObject.name = "LocalizedCounterPanel";
            var panel = panelObject.AddComponent<LocalizedCounterPanel>();
            var panelData = new SerializedObject(panel);
            panelData.FindProperty("group").objectReferenceValue = panelObject.GetComponent<LocalizationGroup>();
            panelData.FindProperty("counter").objectReferenceValue =
                panelObject.GetComponentsInChildren<LocalizeText>(true).Single(item => item.name == "Counter");
            panelData.ApplyModifiedPropertiesWithoutUndo();
            PrefabUtility.SaveAsPrefabAsset(panelObject, folder + "/LocalizedCounterPanel.prefab");
            UnityEngine.Object.DestroyImmediate(panelObject);
        }

        private static bool IsInSaveScope(string path)
        {
            if (path.StartsWith("Assets/", StringComparison.Ordinal))
            {
                return true;
            }

            // Unity 2022 导入 uGUI 时会给内置脚本置脏。只排除已确认的引擎内置包，未知来源仍受保护。
            return path.StartsWith("Packages/", StringComparison.Ordinal) &&
                   UnityEditor.PackageManager.PackageInfo.FindForAssetPath(path)?.source != UnityEditor.PackageManager.PackageSource.BuiltIn;
        }

        private static AddressableAssetSettings GetLegacyAddressablesSettings()
        {
            EditorBuildSettings.TryGetConfigObject(AddressableAssetSettingsDefaultObject.kDefaultConfigAssetName,
                out AddressableAssetSettings settings);
            return settings;
        }

        internal static string GetSceneIssue()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                return "请退出 Play Mode 后创建示例。";
            }

            for (int i = 0; i < SceneManager.sceneCount; i++)
            {
                if (string.IsNullOrEmpty(SceneManager.GetSceneAt(i).path))
                {
                    return "请先保存或关闭未命名场景。";
                }
            }

            return null;
        }

        internal static string GetDirectoryIssue(string input, out string folder, out string parent)
        {
            folder = (input ?? string.Empty).Replace('\\', '/').TrimEnd('/');
            parent = null;
            if (!folder.StartsWith("Assets/", StringComparison.Ordinal))
            {
                return "请填写 Assets/ 下的新目录。";
            }

            var invalidCharacters = Path.GetInvalidFileNameChars();
            foreach (string part in folder.Split('/'))
            {
                if (part.Length == 0 || part.EndsWith(".", StringComparison.Ordinal) ||
                    part.EndsWith(" ", StringComparison.Ordinal) || part.IndexOfAny(invalidCharacters) >= 0)
                {
                    return "目录名称无效。请检查空目录段、.、..、尾随空格或非法字符。";
                }
            }

            int separator = folder.LastIndexOf('/');
            parent = folder.Substring(0, separator);
            string name = folder.Substring(separator + 1);
            if (Application.platform == RuntimePlatform.WindowsEditor)
            {
                const string WindowsDeviceNames = @"\A(?:CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³])(?:\.|\z)";
                if (Regex.IsMatch(name, WindowsDeviceNames, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                {
                    return "Windows 保留了此目录名。请选择其他目录名。";
                }

                const int MaxFileNameLength = 255;
                if (name.Length > MaxFileNameLength - ".meta".Length)
                {
                    return "目录名过长，对应的 .meta 文件名将超过 Windows 上限。";
                }
            }

            if (!AssetDatabase.IsValidFolder(parent))
            {
                return "请先创建上级目录。";
            }

            // 使用 AssetDatabase 中的父目录路径，使预览与创建后的路径一致。
            string assetParent = AssetDatabase.GUIDToAssetPath(AssetDatabase.AssetPathToGUID(parent));
            if (!string.IsNullOrEmpty(assetParent))
            {
                parent = assetParent;
                folder = parent + folder.Substring(separator);
            }

            if (Directory.Exists(folder) || File.Exists(folder) ||
                File.Exists(folder + ".meta") || Directory.Exists(folder + ".meta"))
            {
                return "输出目录已被目录、文件或 .meta 占用。";
            }

            return null;
        }

        internal static string GetFontIssue(Font english, Font french)
        {
            if (!IsProjectFont(english) || !IsProjectFont(french))
            {
                return "请选择 Assets/ 或 Packages/ 下的 Font 资产。使用 Unity 默认字体时，请同时留空。";
            }

            return (bool)english != (bool)french ? "请同时选择两种字体，或将两项都留空。" : null;
        }

        private static bool IsProjectFont(Font font)
        {
            if (!font)
            {
                return true;
            }

            if (!EditorUtility.IsPersistent(font))
            {
                return false;
            }

            // Unity Localization 的 Asset Table 拒绝登记内置资源。
            string path = AssetDatabase.GetAssetPath(font);
            return path.StartsWith("Assets/", StringComparison.Ordinal) ||
                path.StartsWith("Packages/", StringComparison.Ordinal);
        }

        private static Locale LocaleFor(string code, string folder)
        {
            var locale = LocalizationEditorSettings.GetLocale(code);
            if (locale)
            {
                return locale;
            }
            locale = Locale.CreateLocale(code);
            AssetDatabase.CreateAsset(locale, folder + "/" + code + ".asset");
            LocalizationEditorSettings.AddLocale(locale);
            return locale;
        }

        private static Sprite Icon(string path, Color color)
        {
            var texture = new Texture2D(8, 8, TextureFormat.RGBA32, false);
            try
            {
                texture.SetPixels(Enumerable.Repeat(color, 64).ToArray());
                texture.Apply();
                File.WriteAllBytes(path, texture.EncodeToPNG());
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(texture);
            }
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            var importer = (TextureImporter)AssetImporter.GetAtPath(path);
            importer.textureType = TextureImporterType.Sprite;
            importer.spriteImportMode = SpriteImportMode.Single;
            importer.SaveAndReimport();
            return AssetDatabase.LoadAssetAtPath<Sprite>(path);
        }

        private static RectTransform Rect(string name, Transform parent, Vector2 size, Vector2 position)
        {
            var rect = new GameObject(name, typeof(RectTransform)).GetComponent<RectTransform>();
            rect.SetParent(parent, false);
            rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
            rect.sizeDelta = size;
            rect.anchoredPosition = position;
            return rect;
        }

        private static Text Label(string name, Transform parent, int size, Font font)
        {
            var label = Rect(name, parent, new Vector2(510, 44), Vector2.zero).gameObject.AddComponent<Text>();
            label.font = font ? font : Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            label.fontSize = size;
            label.alignment = TextAnchor.MiddleCenter;
            label.color = new Color(0.13f, 0.18f, 0.24f);
            label.text = name;
            return label;
        }

        private static void ButtonAt(Transform parent, string title, float x, UnityEngine.Events.UnityAction action, Font font)
        {
            var rect = Rect(title, parent, new Vector2(138, 44), new Vector2(x, -185));
            var image = rect.gameObject.AddComponent<Image>();
            image.color = new Color(0.82f, 0.9f, 0.97f);
            var button = rect.gameObject.AddComponent<Button>();
            button.targetGraphic = image;
            UnityEventTools.AddPersistentListener(button.onClick, action);
            var label = Label(title, rect, 17, font);
            label.rectTransform.sizeDelta = rect.sizeDelta;
        }

        [MenuItem("YLFramework/样例/创建本地化 UI 示例", false, 91)]
        private static void CreateFromMenu()
        {
            LocalizationSampleWindow.Open();
        }
    }

    /// <summary>预览样例目录和可选字体。仅在用户确认后调用生成器，成功后可在 Project 中定位场景。</summary>
    public sealed class LocalizationSampleWindow : EditorWindow
    {
        private const string WindowTitle = "YL 本地化 UI 示例";

        [SerializeField] private bool isInitialized;
        [SerializeField] private string folder;
        [SerializeField] private Font englishFont;
        [SerializeField] private Font frenchFont;
        [SerializeField] private bool showFonts;
        [SerializeField] private string createdScenePath;

        private string _outputPath;
        private string _folderIssue;
        private string _fontIssue;
        private string _failure;
        private string _failureDetails;
        private YLEditorForm _form;
        private TextField _folderField;
        private Foldout _fonts;
        private Label _fontSummary;
        private Label _folderHint;
        private Label _folderError;
        private Label _previewOutput;
        private Label _impact;
        private Label _fontError;
        private Label _sceneWarning;
        private Label _result;
        private ActionButton _create;
        private ActionButton _locate;

        internal static void Open()
        {
            bool alreadyOpen = HasOpenInstances<LocalizationSampleWindow>();
            var window = GetWindow<LocalizationSampleWindow>();
            if (!alreadyOpen && !window.docked)
            {
                window.position = new Rect(window.position.position, new Vector2(500, 360));
            }
        }

        private void OnEnable()
        {
            titleContent = new GUIContent(WindowTitle);
            minSize = new Vector2(360, 260);
            if (!isInitialized)
            {
                isInitialized = true;
                folder = "Assets/YLLocalizationDemo_" + DateTime.Now.ToString("yyyyMMdd_HHmmss");
            }

            RefreshInputs();
        }

        private void OnFocus() => RefreshInputs();

        private void OnProjectChange() => RefreshInputs();

        private void OnHierarchyChange() => UpdateSceneAndActions();

        private void CreateGUI()
        {
            _form = null;
            rootVisualElement.Clear();
            if (!YLEditorTheme.Apply(rootVisualElement))
            {
                return;
            }

            _form = new YLEditorForm(rootVisualElement, "英法双语 UI 示例",
                "在 Assets 下填写尚未使用的新目录，上级目录须已存在。可同时指定两种语言的 Font 资产，" +
                "或都留空使用 Unity 默认字体。请确认字体许可适用于该示例。", "输出预览");
            var path = new VisualElement();
            path.AddToClassList("yl-form-row");
            path.AddToClassList("yl-form-next");
            _form.Fields.Add(path);
            _folderField = new TextField("输出目录") { name = "sample-folder" };
            YLEditorForm.AddField(path, _folderField, folder, value =>
            {
                folder = value;
                HandleInputChange();
            });
            path.Add(new ActionButton(ChooseParentFolder)
            {
                name = "sample-folder-parent",
                text = "选择上级…",
                tooltip = "选择已有的上级目录，保留新目录名称。"
            });
            _folderHint = new Label("请在 Assets 或其已有子目录下指定新目录。") { name = "sample-folder-hint" };
            _folderHint.AddToClassList("yl-card-copy");
            _folderHint.AddToClassList("yl-form-hint");
            _form.Fields.Add(_folderHint);
            _folderError = YLEditorForm.AddIssue(_form.Fields, "sample-folder-issue");
            AddFonts();
            _sceneWarning = YLEditorForm.AddIssue(_form.Fields, "sample-scene-issue", warning: true);
            AddPreview();

            _create = new ActionButton(ConfirmCreation) { name = "sample-create", text = "创建示例…" };
            _create.AddToClassList("yl-primary");
            _form.Actions.Add(_create);
            _locate = new ActionButton(LocateScene) { name = "sample-locate", text = "定位场景" };
            _locate.AddToClassList("yl-primary");
            _form.Actions.Add(_locate);
            RefreshInputs();
        }

        private void ChooseParentFolder()
        {
            string path = EditorUtility.OpenFolderPanel("选择上级目录", Application.dataPath, "");
            if (string.IsNullOrEmpty(path))
            {
                return;
            }

            string parent = FileUtil.GetProjectRelativePath(path);
            if (parent != "Assets" && !parent.StartsWith("Assets/", StringComparison.Ordinal))
            {
                ShowNotification(new GUIContent("请选择 Assets 或其子目录。"));
                return;
            }
            SetParentFolder(parent);
        }

        private void SetParentFolder(string parent)
        {
            if (string.IsNullOrEmpty(parent))
            {
                return;
            }
            string path = folder.Replace('\\', '/').TrimEnd('/');
            string leaf = path.Substring(path.LastIndexOf('/') + 1);
            if (path == "Assets" || leaf.Length == 0)
            {
                leaf = "YLLocalizationDemo_" + DateTime.Now.ToString("yyyyMMdd_HHmmss");
            }
            _folderField.value = parent + "/" + leaf;
        }

        private void AddFonts()
        {
            _fonts = new Foldout { name = "sample-fonts", text = "字体（可选）" };
            _fonts.AddToClassList("yl-form-next");
            _fonts.SetValueWithoutNotify(showFonts);
            _fonts.RegisterValueChangedCallback(evt =>
            {
                showFonts = evt.newValue || _fontIssue != null;
                _fonts.SetValueWithoutNotify(showFonts);
            });
            _form.Fields.Add(_fonts);
            _fontSummary = new Label { pickingMode = PickingMode.Ignore };
            _fontSummary.AddToClassList("yl-muted");
            _fonts.Q<UnityEngine.UIElements.Toggle>().Add(_fontSummary);

            var fontHint = new Label("英法字体请同时指定或同时留空。使用前请确认字体许可。");
            fontHint.AddToClassList("yl-card-copy");
            _fonts.Add(fontHint);
            var english = new ObjectField("英语字体")
            {
                name = "sample-english",
                tooltip = "选择用于 en 的 Font 资产。",
                objectType = typeof(Font),
                allowSceneObjects = false
            };
            YLEditorForm.AddField(_fonts, english, englishFont, asset =>
            {
                englishFont = (Font)asset;
                HandleInputChange();
            });
            var french = new ObjectField("法语字体")
            {
                name = "sample-french",
                tooltip = "选择用于 fr 的 Font 资产。",
                objectType = typeof(Font),
                allowSceneObjects = false
            };
            YLEditorForm.AddField(_fonts, french, frenchFont, asset =>
            {
                frenchFont = (Font)asset;
                HandleInputChange();
            });
            _fontError = YLEditorForm.AddIssue(_fonts, "sample-font-issue");
        }

        private void AddPreview()
        {
            var preview = _form.Preview;
            _previewOutput = YLEditorForm.AddOutput(preview, "输出目录", "sample-output");
            YLEditorForm.AddOutput(preview, "场景", "sample-scene").text = "LocalizationDemo.unity";
            YLEditorForm.AddOutput(preview, "窗口模板", "sample-prefab").text = "LocalizedCounterPanel.prefab";
            YLEditorForm.AddOutput(preview, "本地化资源", "sample-tables").text = "String Table、Asset Table 和两张 Sprite";
            _impact = YLEditorForm.AddOutput(preview, "项目设置", "sample-impact");

            _result = new Label { name = "sample-result", enableRichText = false };
            _result.selection.isSelectable = true;
            _result.AddToClassList("yl-success");
            _result.AddToClassList("yl-form-next");
            _form.Fields.Add(_result);
        }

        private static string DescribeProjectChanges()
        {
            // 旧设置的 Settings getter 会保存迁移结果。预览只读登记状态，不获取或创建实际配置。
            string localization = LocalizationEditorSettings.ActiveLocalizationSettings
                ? "复用 Localization Settings" : "创建并启用 Localization Settings";
            string addressables = EditorBuildSettings.TryGetConfigObject(
                AddressableAssetSettingsDefaultObject.kDefaultConfigObjectName, out AddressableAssetSettingsDefaultObject _)
                ? "更新 Addressables 登记" : "可能创建或迁移 Addressables 设置并登记资源";
            return $"{localization}，补齐缺少的 en / fr Locale。\n{addressables}。";
        }

        private void UpdateSceneAndActions()
        {
            if (_form == null)
            {
                return;
            }

            bool hasResult = !string.IsNullOrEmpty(createdScenePath);
            string sceneIssue = hasResult ? null : LocalizationSampleBuilder.GetSceneIssue();
            YLEditorForm.SetIssue(_sceneWarning, sceneIssue);
            bool canCreate = !hasResult && sceneIssue == null && _folderIssue == null && _fontIssue == null;
            _create.SetEnabled(canCreate);
            _create.style.display = hasResult ? DisplayStyle.None : DisplayStyle.Flex;
            _locate.style.display = hasResult ? DisplayStyle.Flex : DisplayStyle.None;

            if (hasResult)
            {
                _form.Status.text = "示例已创建";
            }
            else if (_failure != null)
            {
                _form.Status.text = "创建失败";
            }
            else
            {
                _form.Status.text = canCreate ? "可以创建示例" : "请先处理上方问题";
            }
        }

        private void ConfirmCreation()
        {
            RefreshInputs();
            if (!_create.enabledSelf)
            {
                _form.Scroll.scrollOffset = Vector2.zero;
                return;
            }

            string output = _outputPath;
            var english = englishFont;
            var french = frenchFont;
            try
            {
                // 确认前就指出待保存资产。用户确认后 Create 会在创建目录前再次检查。
                LocalizationSampleBuilder.EnsureNoPendingAssetChanges();
                var settings = LocalizationEditorSettings.ActiveLocalizationSettings;
                string settingsSummary = settings ? "复用当前 Localization Settings。" : "创建并启用 Localization Settings。";
                string message = $"输出目录\n{output}\n\n{settingsSummary}\n登记或更新相关 Addressables 组和条目。" +
                    "\n首次使用会创建 Addressables Settings，旧版设置可能会迁移。";
                if (!EditorUtility.DisplayDialog("创建本地化 UI 示例", message, "创建", "取消"))
                {
                    return;
                }

                _failure = null;
                _failureDetails = null;
                createdScenePath = LocalizationSampleBuilder.Create(output, english, french);
                LocateScene();
            }
            catch (Exception error) when (error is not ExitGUIException)
            {
                string summary = error.Message.Split('\n')[0].TrimEnd('\r');
                const int SummaryLimit = 150;
                if (summary.Length > SummaryLimit)
                {
                    int length = char.IsHighSurrogate(summary[SummaryLimit - 1]) ? SummaryLimit - 1 : SummaryLimit;
                    summary = summary.Substring(0, length) + "…";
                }

                _failure = Directory.Exists(output)
                    ? summary + "\n请检查输出目录是否留有部分文件，再重试。"
                    : summary;
                _failureDetails = output + "\n\n" + error;
            }

            RefreshInputs();
            _form.Scroll.scrollOffset = Vector2.zero;
        }

        private void LocateScene()
        {
            var scene = AssetDatabase.LoadAssetAtPath<SceneAsset>(createdScenePath);
            if (scene)
            {
                Selection.activeObject = scene;
                EditorGUIUtility.PingObject(scene);
                return;
            }

            _failure = "示例场景已移动或删除。请核对输出目录。";
            _failureDetails = createdScenePath;
            createdScenePath = null;
            RefreshInputs();
        }

        private void HandleInputChange()
        {
            createdScenePath = null;
            _failure = null;
            _failureDetails = null;
            RefreshInputs();
        }

        private void RefreshInputs()
        {
            _folderIssue = LocalizationSampleBuilder.GetDirectoryIssue(folder, out _outputPath, out _);
            _fontIssue = LocalizationSampleBuilder.GetFontIssue(englishFont, frenchFont);
            if (_form == null)
            {
                return;
            }

            bool hasResult = !string.IsNullOrEmpty(createdScenePath);
            _folderField.tooltip = folder;
            _previewOutput.text = _folderIssue == null ? _outputPath : "请检查输出目录";
            _impact.text = DescribeProjectChanges();
            _folderHint.style.display = hasResult || _folderIssue != null ? DisplayStyle.None : DisplayStyle.Flex;
            YLEditorForm.SetIssue(_folderError, hasResult ? null : _folderIssue);
            YLEditorForm.SetIssue(_fontError, _fontIssue);
            if (_fontIssue != null)
            {
                showFonts = true;
                _fonts.SetValueWithoutNotify(true);
            }
            _fontSummary.text = _fontIssue != null ? string.Empty : englishFont ? "使用所选字体" : "Unity 默认字体";
            _form.SetFailure(_failure, _failureDetails);
            _form.Preview.style.display = hasResult || _failure != null ? DisplayStyle.None : DisplayStyle.Flex;
            _result.style.display = hasResult ? DisplayStyle.Flex : DisplayStyle.None;
            _result.text = createdScenePath ?? string.Empty;
            UpdateSceneAndActions();
        }
    }
}
