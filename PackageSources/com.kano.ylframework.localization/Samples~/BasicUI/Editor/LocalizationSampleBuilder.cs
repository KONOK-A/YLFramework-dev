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
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Localization;
using UnityEngine.Localization.Settings;
using UnityEngine.Localization.Tables;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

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

        private static void EnsureNoPendingAssetChanges()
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
        private const float InsetPoints = 8f;
        private const float RowHeightPoints = 22f;
        private const float LabelWidthPoints = 86f;
        private const float FooterHeightPoints = 36f;
        private const float ActionWidthPoints = 106f;

        private static readonly GUIContent _folderLabel = new GUIContent("输出目录", "填写 Assets/ 下的新目录。上级目录须已存在。");
        private static readonly GUIContent _fontGroupLabel = new GUIContent("字体（可选）",
            "同时选择两种语言的 Font 资产，或留空使用 Unity 默认字体。请确认资产许可适用于该示例。");
        private static readonly GUIContent _englishLabel = new GUIContent("英语字体", "选择用于 en 的 Font 资产。");
        private static readonly GUIContent _frenchLabel = new GUIContent("法语字体", "选择用于 fr 的 Font 资产。");

        [SerializeField] private bool isInitialized;
        [SerializeField] private string folder;
        [SerializeField] private Font englishFont;
        [SerializeField] private Font frenchFont;
        [SerializeField] private bool showFonts;
        [SerializeField] private string createdScenePath;

        private Vector2 _scroll;
        private string _outputPath;
        private string _folderIssue;
        private string _fontIssue;
        private string _failure;
        private string _failureDetails;
        private bool _showFailureDetails;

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

        private void OnGUI()
        {
            string sceneIssue = LocalizationSampleBuilder.GetSceneIssue();
            var footer = new Rect(0, position.height - FooterHeightPoints, position.width, FooterHeightPoints);
            var body = new Rect(InsetPoints, InsetPoints, Mathf.Max(0, position.width - InsetPoints * 2),
                Mathf.Max(0, footer.y - InsetPoints * 2));
            using (new GUILayout.AreaScope(body))
            using (var scroll = new EditorGUILayout.ScrollViewScope(_scroll))
            {
                _scroll = scroll.scrollPosition;
                DrawInputs();
                if (sceneIssue != null && string.IsNullOrEmpty(createdScenePath))
                {
                    EditorGUILayout.HelpBox(sceneIssue, MessageType.Warning);
                }

                if (_failure != null)
                {
                    DrawFailure();
                }
                else if (!string.IsNullOrEmpty(createdScenePath))
                {
                    DrawResult(body.width);
                }
                else
                {
                    DrawPreview();
                }
            }

            DrawFooter(footer, sceneIssue);
        }

        private void DrawInputs()
        {
            Rect pathField = DrawFieldLabel(_folderLabel);
            string nextFolder = EditorGUI.TextField(pathField, folder);
            if (nextFolder != folder)
            {
                folder = nextFolder;
                HandleInputChange();
            }

            if (Event.current.type == EventType.Repaint && !string.IsNullOrEmpty(folder))
            {
                GUI.Label(pathField, new GUIContent(string.Empty, folder), GUIStyle.none);
            }

            if (_folderIssue != null && string.IsNullOrEmpty(createdScenePath))
            {
                EditorGUILayout.HelpBox(_folderIssue, MessageType.Error);
            }

            EditorGUILayout.Space(InsetPoints);
            var row = EditorGUILayout.GetControlRect(false, RowHeightPoints);
            const float FontHeadingWidthPoints = 116f;
            var heading = new Rect(row.x, row.y, FontHeadingWidthPoints, row.height);
            showFonts = EditorGUI.Foldout(heading, showFonts, _fontGroupLabel, true) || _fontIssue != null;
            row.xMin += FontHeadingWidthPoints;
            if (_fontIssue == null)
            {
                GUI.Label(row, englishFont ? "使用所选字体" : "Unity 默认字体", EditorStyles.miniLabel);
            }

            if (!showFonts)
            {
                return;
            }

            using (var changed = new EditorGUI.ChangeCheckScope())
            {
                englishFont = (Font)EditorGUI.ObjectField(DrawFieldLabel(_englishLabel), englishFont, typeof(Font), false);
                frenchFont = (Font)EditorGUI.ObjectField(DrawFieldLabel(_frenchLabel), frenchFont, typeof(Font), false);
                if (changed.changed)
                {
                    HandleInputChange();
                }
            }

            if (_fontIssue != null)
            {
                EditorGUILayout.HelpBox(_fontIssue, MessageType.Error);
            }
        }

        private static Rect DrawFieldLabel(GUIContent label)
        {
            var row = EditorGUILayout.GetControlRect(false, RowHeightPoints);
            float height = EditorGUIUtility.singleLineHeight;
            float y = row.center.y - height / 2;
            EditorGUI.LabelField(new Rect(row.x, y, LabelWidthPoints, height), label);
            return new Rect(row.x + LabelWidthPoints, y, Mathf.Max(0, row.width - LabelWidthPoints), height);
        }

        private static void DrawPreview()
        {
            EditorGUILayout.Space(InsetPoints);
            EditorGUILayout.LabelField("创建预览", EditorStyles.boldLabel);
            EditorGUILayout.LabelField("LocalizationDemo.unity");
            EditorGUILayout.LabelField("LocalizedCounterPanel.prefab");
            EditorGUILayout.LabelField("String Table、Asset Table 和两张 Sprite", EditorStyles.wordWrappedLabel);
            EditorGUILayout.LabelField("Locale（en / fr）复用已有资产，缺少时创建。", EditorStyles.wordWrappedMiniLabel);
        }

        private void DrawResult(float width)
        {
            EditorGUILayout.Space(InsetPoints);
            EditorGUILayout.LabelField("示例已创建", EditorStyles.boldLabel);
            DrawWrapped(createdScenePath, width);
        }

        private void DrawFailure()
        {
            EditorGUILayout.Space(InsetPoints);
            EditorGUILayout.HelpBox(_failure, MessageType.Error);
            if (_failureDetails == null)
            {
                return;
            }

            _showFailureDetails = EditorGUILayout.Foldout(_showFailureDetails, "错误详情", true);
            if (_showFailureDetails)
            {
                if (GUILayout.Button("复制错误", GUILayout.Width(ActionWidthPoints)))
                {
                    EditorGUIUtility.systemCopyBuffer = _failureDetails;
                }

                DrawWrapped(_failureDetails, position.width - InsetPoints * 2);
            }
        }

        private static void DrawWrapped(string text, float width)
        {
            var content = new GUIContent(text, text);
            var style = EditorStyles.wordWrappedLabel;
            float textWidth = Mathf.Max(1, width - InsetPoints - GUI.skin.verticalScrollbar.fixedWidth);
            float height = Mathf.Max(EditorGUIUtility.singleLineHeight, style.CalcHeight(content, textWidth));
            GUI.Label(EditorGUILayout.GetControlRect(false, height), content, style);
        }

        private void DrawFooter(Rect footer, string sceneIssue)
        {
            if (Event.current.type == EventType.Repaint)
            {
                bool dark = EditorGUIUtility.isProSkin;
                EditorGUI.DrawRect(footer, dark ? new Color(0.23f, 0.23f, 0.23f) : new Color(0.81f, 0.81f, 0.81f));
                EditorGUI.DrawRect(new Rect(footer.x, footer.y, footer.width, 1f),
                    new Color(0f, 0f, 0f, dark ? 0.45f : 0.22f));
            }

            float y = footer.center.y - RowHeightPoints / 2;
            var action = new Rect(footer.xMax - InsetPoints - ActionWidthPoints, y, ActionWidthPoints, RowHeightPoints);
            var status = new Rect(InsetPoints, y, Mathf.Max(0, action.xMin - InsetPoints * 2), RowHeightPoints);
            bool hasResult = !string.IsNullOrEmpty(createdScenePath);
            bool canCreate = sceneIssue == null && _folderIssue == null && _fontIssue == null;
            string statusText;
            if (hasResult)
            {
                statusText = "已创建";
            }
            else if (_failure != null)
            {
                statusText = "创建失败";
            }
            else
            {
                statusText = canCreate ? "可以创建示例" : "请先处理上方问题";
            }

            GUI.Label(status, statusText, EditorStyles.miniLabel);

            if (hasResult)
            {
                if (GUI.Button(action, "定位场景"))
                {
                    LocateScene();
                }
            }
            else
            {
                using var disabled = new EditorGUI.DisabledScope(!canCreate);
                if (GUI.Button(action, "创建示例…"))
                {
                    ConfirmCreation();
                }
            }
        }

        private void ConfirmCreation()
        {
            RefreshInputs();
            if (_folderIssue != null || _fontIssue != null || LocalizationSampleBuilder.GetSceneIssue() != null)
            {
                _scroll = Vector2.zero;
                return;
            }

            string output = _outputPath;
            var english = englishFont;
            var french = frenchFont;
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
            _showFailureDetails = false;
            _scroll = Vector2.zero;
            try
            {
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
            _showFailureDetails = false;
            RefreshInputs();
        }

        private void RefreshInputs()
        {
            _folderIssue = LocalizationSampleBuilder.GetDirectoryIssue(folder, out _outputPath, out _);
            _fontIssue = LocalizationSampleBuilder.GetFontIssue(englishFont, frenchFont);
            Repaint();
        }
    }
}
