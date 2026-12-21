using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.AddressableAssets;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.SceneManagement;
using YLFramework.Editor.Resource;

namespace YLFramework.Samples.Resource.Editor
{
    /// <summary>编辑样例引用，检查 Addressables 配置并提供内容构建入口。浏览 Inspector 不会启动资源服务。</summary>
    [CustomEditor(typeof(ResourceStartupExample))]
    public sealed class ResourceStartupExampleEditor : UnityEditor.Editor
    {
        private AddressableAssetSettings _settings;
        private string _message;
        private MessageType _messageType;
        private bool _showRawResult;

        private void OnEnable() => _settings = AddressableAssetSettingsDefaultObject.GetSettings(false);

        /// <summary>展示运行结果和关闭诊断。编辑模式下可显式校验配置，选择归档后构建内容或更新。</summary>
        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            using (var field = serializedObject.GetIterator())
            {
                for (bool enter = true; field.NextVisible(enter); enter = false)
                {
                    var label = field.name switch
                    {
                        "m_Script" => "脚本",
                        nameof(ResourceStartupExample.message) => "消息文本",
                        nameof(ResourceStartupExample.data) => "配置数据",
                        nameof(ResourceStartupExample.prefab) => "示例预制体",
                        nameof(ResourceStartupExample.preview) => "预览图片",
                        nameof(ResourceStartupExample.audioCue) => "示例音频",
                        nameof(ResourceStartupExample.audioPreloadLabel) => "音频预热标签",
                        nameof(ResourceStartupExample.scene) => "业务场景",
                        nameof(ResourceStartupExample.reusePrefab) => "复用预制体实例",
                        nameof(ResourceStartupExample.bindCoreResourceProvider) => "绑定核心资源服务",
                        nameof(ResourceStartupExample.contentProjectId) => "资源项目 ID",
                        nameof(ResourceStartupExample.startupCatalogId) => "启动时检查的 Catalog ID",
                        nameof(ResourceStartupExample.audioProjects) => "音频项目",
                        _ => field.displayName
                    };
                    using (new EditorGUI.DisabledScope(field.name == "m_Script"))
                    {
                        EditorGUILayout.PropertyField(field, new GUIContent(label, field.tooltip), true);
                    }
                }
            }
            serializedObject.ApplyModifiedProperties();
            var example = (ResourceStartupExample)target;
            EditorGUILayout.LabelField("运行结果", EditorStyles.boldLabel);
            GUILayout.Label(DescribeStatus(example.Result), EditorStyles.wordWrappedLabel);
            if (example.LastFailure != null)
            {
                EditorGUILayout.HelpBox(example.LastFailure.Message, MessageType.Error);
            }
            _showRawResult = EditorGUILayout.Foldout(_showRawResult, "原始结果（Result）", true);
            if (_showRawResult)
            {
                GUILayout.Label(example.Result, EditorStyles.wordWrappedLabel);
            }
            EditorGUILayout.HelpBox("打开已保存的 Bootstrap 场景，进入运行模式，在组件菜单中选择“YLFramework/样例/启动资源示例（仅运行模式）”。销毁组件前请等待关闭完成。", MessageType.Info);
            if (ResourceStartupExample.PendingShutdownCount != 0)
            {
                EditorGUILayout.HelpBox($"仍有 {ResourceStartupExample.PendingShutdownCount} 个会话待关闭。请按下方详情归还资源，再从组件菜单重试。\n" +
                    ResourceStartupExample.PendingShutdownDetails, MessageType.Error);
            }
            _settings = (AddressableAssetSettings)EditorGUILayout.ObjectField("Addressables 设置", _settings,
                typeof(AddressableAssetSettings), false);
            if (GUILayout.Button("打开 Addressables 分组"))
            {
                EditorApplication.ExecuteMenuItem("Window/Asset Management/Addressables/Groups");
            }
            using (new EditorGUI.DisabledScope(EditorApplication.isPlayingOrWillChangePlaymode))
            {
                if (GUILayout.Button("校验资源引用（只读）"))
                {
                    Run(() =>
                    {
                        Validate(example, _settings);
                        return "资源引用和配置校验通过。本次仅检查配置。";
                    });
                }
                if (GUILayout.Button("全量构建并归档内容状态…"))
                {
                    var path = EditorUtility.SaveFilePanel("保存新 Player 的内容状态归档", "", "addressables_content_state.bin", "bin");
                    if (!string.IsNullOrEmpty(path))
                    {
                        Run(() =>
                        {
                            Validate(example, _settings);
                            return DescribeBuild(ResourceContentBuildExample.Build(_settings, path));
                        });
                    }
                }
                if (GUILayout.Button("从已归档的状态构建内容更新…"))
                {
                    var path = EditorUtility.OpenFilePanel("选择目标 Player 的内容状态归档", "", "bin");
                    if (!string.IsNullOrEmpty(path))
                    {
                        Run(() =>
                        {
                            Validate(example, _settings);
                            return DescribeBuild(ResourceContentBuildExample.BuildUpdate(_settings, path));
                        });
                    }
                }
            }
            if (!string.IsNullOrEmpty(_message))
            {
                EditorGUILayout.HelpBox(_message, _messageType);
            }
        }

        /// <summary>检查样例引用是否实际参与构建，并核对本次使用的 GUID、命名地址和音频预热标签。</summary>
        /// <param name="example">位于独立启动场景的样例组件。</param>
        /// <param name="settings">提供资源条目与发布配置的 Addressables 设置。</param>
        /// <exception cref="ArgumentNullException">组件为 null 或已销毁。</exception>
        /// <exception cref="ArgumentException">样例组件上的资源引用或命名输入格式无效。</exception>
        /// <exception cref="InvalidOperationException">资源发布设置、条目类型、定位键或业务场景不符合样例要求。</exception>
        public static void Validate(ResourceStartupExample example, AddressableAssetSettings settings)
        {
            if (!example)
            {
                throw new ArgumentNullException(nameof(example));
            }
            example.ValidateReferences();
            var errors = ResourceAddressablesAuthoring.Validate(settings);
            if (errors.Length != 0)
            {
                throw new InvalidOperationException("请在资源工作台检查 Addressables 配置。原始诊断如下。\n" + string.Join("\n", errors));
            }
            var entries = new List<AddressableAssetEntry>();
            settings.GetAllAssets(entries, false, group =>
            {
                var schema = group.GetSchema<BundledAssetGroupSchema>();
#if YL_ADDRESSABLES_5
                return group.IncludeInBuild && schema && schema.IsEnabled;
#else
                return schema && schema.IncludeInBuild;
#endif
            });
            var message = Check(example.message, typeof(TextAsset));
            Check(example.data, typeof(ResourceStartupExampleData));
            Check(example.prefab, typeof(GameObject));
            if (example.bindCoreResourceProvider && !string.IsNullOrEmpty(example.contentProjectId))
            {
                CheckNamed(message, example.contentProjectId + "/message");
            }
            if (example.preview != null && !string.IsNullOrEmpty(example.preview.AssetGUID))
            {
                Check(example.preview, typeof(Texture2D));
            }
            if (example.audioCue != null && !string.IsNullOrEmpty(example.audioCue.AssetGUID))
            {
                // 音频引用用于在编辑器核对素材，运行时按项目名和 cue 地址加载，所以这里不要求发布该条目的 GUID。
                var cue = Check(example.audioCue, typeof(AudioClip), requiresGuid: false);
                CheckNamed(cue, example.contentProjectId + "/cue");
                if (!string.IsNullOrEmpty(example.audioPreloadLabel))
                {
                    if (!cue.parentGroup.GetSchema<BundledAssetGroupSchema>().IncludeLabelsInCatalog)
                    {
                        throw new InvalidOperationException("请在 Catalog 中发布音频预热标签 " + example.audioPreloadLabel);
                    }
                    if (!settings.GetLabels().Contains(example.audioPreloadLabel))
                    {
                        throw new InvalidOperationException("请在 Addressables 设置中登记音频预热标签 " + example.audioPreloadLabel);
                    }
                    if (!cue.labels.Contains(example.audioPreloadLabel))
                    {
                        throw new InvalidOperationException("请为音频条目分配预热标签 " + example.audioPreloadLabel);
                    }
                }
            }
            if (example.scene != null && !string.IsNullOrEmpty(example.scene.AssetGUID))
            {
                Check(example.scene, typeof(SceneAsset));
                if (AssetDatabase.GUIDToAssetPath(example.scene.AssetGUID) == example.gameObject.scene.path)
                {
                    throw new InvalidOperationException("请将启动组件放在独立的 Bootstrap 场景中，避免它随业务场景一起卸载。");
                }
            }

            AddressableAssetEntry Check(AssetReference reference, Type expected, bool requiresGuid = true)
            {
                var path = AssetDatabase.GUIDToAssetPath(reference.AssetGUID);
                var actual = AssetDatabase.GetMainAssetTypeAtPath(path);
                var matches = entries.Where(entry => entry.guid == reference.AssetGUID).ToArray();
                if (actual == null || !expected.IsAssignableFrom(actual) || matches.Length != 1)
                {
                    throw new InvalidOperationException($"请选择唯一且参与构建的 {expected.Name} 条目。资产路径为 {path}");
                }
                if (requiresGuid && !matches[0].parentGroup.GetSchema<BundledAssetGroupSchema>().IncludeGUIDInCatalog)
                {
                    throw new InvalidOperationException("请在 Catalog 中发布该资产引用使用的 GUID，资产路径为 " + path);
                }
                return matches[0];
            }

            static void CheckNamed(AddressableAssetEntry entry, string address)
            {
                var schema = entry.parentGroup.GetSchema<BundledAssetGroupSchema>();
#if YL_ADDRESSABLES_5
                entry.GetCatalogFolderKey(schema.IncludeFolderKeysInCatalog, schema.IncludeAddressesForFolderChildren,
                    out var includesAddress);
                if (!includesAddress)
                {
                    throw new InvalidOperationException("Addressables 文件夹策略阻止了桥接所需的独立地址发布，请检查地址 " + address);
                }
#endif
                // 跨条目的已发布键冲突由上面的通用校验处理；本条目的同名 Label 不构成第二个位置。
                if (entry.address != address || !schema.IncludeAddressInCatalog)
                {
                    throw new InvalidOperationException("请在 Catalog 中按桥接所需的完整地址发布条目 " + address);
                }
            }
        }

        [MenuItem("YLFramework/样例/创建资源启动示例", false, 90)]
        private static void CreateMenu()
        {
            var folder = Create(AddressableAssetSettingsDefaultObject.GetSettings(false));
            Debug.Log($"已在 {folder} 创建资源启动示例。运行或构建 Player 前，请先打开该目录下的 Bootstrap 场景。");
        }

        /// <summary>新建并保存样例资源与场景，在项目默认 Addressables 设置中创建分组、标签和对应条目。</summary>
        /// <param name="settings">通过内容构建预检的默认设置。须先保存已修改的设置、分组、Schema 和场景。</param>
        /// <returns>新建的 Assets 相对目录。成功时 Bootstrap 场景已打开，启动组件处于选中状态。</returns>
        /// <remarks>不会把场景加入 Player 构建列表。创建分步写入，失败时可能已经留下资产或登记，重试前请先核对。</remarks>
        /// <exception cref="InvalidOperationException">构建预检或样例资源校验失败。</exception>
        /// <exception cref="IOException">输出被占用或样例资源、场景写入失败。</exception>
        public static string Create(AddressableAssetSettings settings)
        {
            ResourceEditorOperations.ValidateBuild(settings);
            var folder = AssetDatabase.GenerateUniqueAssetPath("Assets/YLResourceStartupExample");
            if (Directory.Exists(folder) || File.Exists(folder) || File.Exists(folder + ".meta"))
            {
                throw new IOException("示例输出路径已占用，请选择新目录。当前路径为 " + folder);
            }
            AssetDatabase.CreateFolder("Assets", Path.GetFileName(folder));
            AssetDatabase.CreateFolder(folder, "Content");
            var content = folder + "/Content";
            var messagePath = content + "/Message.txt";
            var previewPath = content + "/Preview.png";
            var cuePath = content + "/Cue.wav";
            using (var output = new FileStream(messagePath, FileMode.CreateNew, FileAccess.Write))
            using (var writer = new StreamWriter(output, new UTF8Encoding(false)))
            {
                writer.Write("Hello from official Addressables");
            }
            AssetDatabase.ImportAsset(messagePath, ImportAssetOptions.ForceSynchronousImport);
            WritePreview(previewPath);
            WriteCue(cuePath);
            AssetDatabase.ImportAsset(previewPath, ImportAssetOptions.ForceSynchronousImport);
            AssetDatabase.ImportAsset(cuePath, ImportAssetOptions.ForceSynchronousImport);
            var data = CreateInstance<ResourceStartupExampleData>();
            data.text = "Scope-owned borrowed data";
            var dataPath = content + "/Data.asset";
            AssetDatabase.CreateAsset(data, dataPath);
            var previous = SceneManager.GetActiveScene();
            var businessPath = content + "/Business.unity";
            var prefabPath = content + "/ScopedPrefab.prefab";
            // 用附加场景隔离新对象，生成后关闭业务场景并恢复原活动场景。最后新开的 Bootstrap 用作样例入口。
            var business = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            try
            {
                SceneManager.SetActiveScene(business);
                var marker = GameObject.CreatePrimitive(PrimitiveType.Cube);
                marker.name = "Authored Business Scene Marker";
                marker.transform.position = Vector3.left * 2;
                var camera = new GameObject("Business Camera", typeof(Camera));
                camera.transform.position = new Vector3(0, 1, -8);
                var light = new GameObject("Business Light", typeof(Light));
                light.GetComponent<Light>().type = LightType.Directional;
                light.transform.rotation = Quaternion.Euler(45, -30, 0);
                var template = GameObject.CreatePrimitive(PrimitiveType.Cube);
                template.name = "Scope Created Prefab";
                try
                {
                    if (!PrefabUtility.SaveAsPrefabAsset(template, prefabPath))
                    {
                        throw new IOException("创建示例预制体失败。");
                    }
                }
                finally
                {
                    DestroyImmediate(template);
                }
                if (!EditorSceneManager.SaveScene(business, businessPath))
                {
                    throw new IOException("保存示例业务场景失败。");
                }
            }
            finally
            {
                EditorSceneManager.CloseScene(business, true);
                if (previous.IsValid() && previous.isLoaded)
                {
                    SceneManager.SetActiveScene(previous);
                }
            }
            var id = "startup-example-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            var group = settings.CreateGroup(id, setAsDefaultGroup: false, readOnly: false, postEvent: false,
                schemasToCopy: null, typeof(BundledAssetGroupSchema), typeof(ContentUpdateGroupSchema));
            var bundles = group.GetSchema<BundledAssetGroupSchema>();
            bundles.BuildPath.SetVariableByName(settings, AddressableAssetSettings.kLocalBuildPath);
            bundles.LoadPath.SetVariableByName(settings, AddressableAssetSettings.kLocalLoadPath);
#if YL_ADDRESSABLES_5
            group.IncludeInBuild = true;
#else
            bundles.IncludeInBuild = true;
#endif
            bundles.IncludeAddressInCatalog = true;
            bundles.IncludeGUIDInCatalog = true;
            bundles.IncludeLabelsInCatalog = true;
            group.GetSchema<ContentUpdateGroupSchema>().StaticContent = false;
            var cueLabel = id + "/audio-warmup";
            // 先持久化官方标签表，避免保存分组及 Schema 引起的重新导入丢掉尚未保存的登记。
            settings.AddLabel(cueLabel);
            AssetDatabase.SaveAssetIfDirty(settings);
            var entries = new[]
            {
                (messagePath, "message"),
                (dataPath, "data"),
                (prefabPath, "prefab"),
                (businessPath, "scene"),
                (previewPath, "preview"),
                (cuePath, "cue")
            };
            foreach (var (assetPath, address) in entries)
            {
                var entry = settings.CreateOrMoveEntry(AssetDatabase.AssetPathToGUID(assetPath), group);
                entry.SetAddress(id + "/" + address);
                if (address == "cue")
                {
                    entry.SetLabel(cueLabel, true);
                }
            }
            foreach (var schema in group.Schemas)
            {
                AssetDatabase.SaveAssetIfDirty(schema);
            }
            AssetDatabase.SaveAssetIfDirty(group);
            AssetDatabase.SaveAssetIfDirty(settings);

            var bootstrap = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
            SceneManager.SetActiveScene(bootstrap);
            var owner = new GameObject("Resource Startup Owner");
            var example = owner.AddComponent<ResourceStartupExample>();
            example.message = new AssetReferenceT<TextAsset>(AssetDatabase.AssetPathToGUID(messagePath));
            example.data = new AssetReferenceT<ResourceStartupExampleData>(AssetDatabase.AssetPathToGUID(dataPath));
            example.prefab = new AssetReferenceGameObject(AssetDatabase.AssetPathToGUID(prefabPath));
            example.scene = new AssetReference(AssetDatabase.AssetPathToGUID(businessPath));
            example.preview = new AssetReferenceT<Texture2D>(AssetDatabase.AssetPathToGUID(previewPath));
            example.audioCue = new AssetReferenceT<AudioClip>(AssetDatabase.AssetPathToGUID(cuePath));
            example.audioPreloadLabel = cueLabel;
            example.contentProjectId = id;
            Validate(example, settings);
            if (!EditorSceneManager.SaveScene(bootstrap, folder + "/Bootstrap.unity"))
            {
                throw new IOException("保存 Bootstrap 场景失败。");
            }
            Selection.activeObject = example;
            return folder;
        }

        private static void WritePreview(string path)
        {
            const int Size = 16;
            var texture = new Texture2D(Size, Size, TextureFormat.RGBA32, false);
            try
            {
                var pixels = new Color32[Size * Size];
                for (var y = 0; y < Size; y++)
                {
                    for (var x = 0; x < Size; x++)
                    {
                        var light = (x / 4 + y / 4) % 2 == 0;
                        pixels[y * Size + x] = light ? new Color32(152, 224, 194, 255) : new Color32(24, 68, 63, 255);
                    }
                }
                texture.SetPixels32(pixels);
                texture.Apply();
                var png = texture.EncodeToPNG();
                using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
                output.Write(png, 0, png.Length);
            }
            finally
            {
                DestroyImmediate(texture);
            }
        }

        private static void WriteCue(string path)
        {
            const int SampleRate = 16000;
            const int SampleCount = SampleRate / 5;
            using var writer = new BinaryWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write));
            writer.Write(Encoding.ASCII.GetBytes("RIFF"));
            writer.Write(36 + SampleCount * sizeof(short));
            writer.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
            writer.Write(16);
            // 前两个字段分别指定 PCM 编码和单声道，样本以 16 位有符号整数写入。
            writer.Write((short)1);
            writer.Write((short)1);
            writer.Write(SampleRate);
            writer.Write(SampleRate * sizeof(short));
            writer.Write((short)sizeof(short));
            writer.Write((short)16);
            writer.Write(Encoding.ASCII.GetBytes("data"));
            writer.Write(SampleCount * sizeof(short));
            for (var index = 0; index < SampleCount; index++)
            {
                // 在开头和结尾各用约 10 毫秒渐变，避免短音在边界处突然截断。
                var fade = Math.Min(1.0, (double)Math.Min(index, SampleCount - index - 1) / (SampleRate / 100));
                writer.Write((short)(Math.Sin(2 * Math.PI * 440 * index / SampleRate) * fade * (short.MaxValue / 10)));
            }
        }

        // Result 是示例对外提供的诊断文本。只识别会话状态前缀，资源内容和异常原文可展开查看。
        private static string DescribeStatus(string result)
        {
            if (result.StartsWith("Running: ", StringComparison.Ordinal))
            {
                return "运行中。展开原始结果可查看加载详情。销毁组件前请先停止示例并等待关闭完成。";
            }
            if (result.StartsWith("Closing;", StringComparison.Ordinal))
            {
                return "正在关闭，请等待资源清理完成。";
            }
            if (result.StartsWith("Stopped:", StringComparison.Ordinal))
            {
                return "已停止，资源已归还。";
            }
            if (result.StartsWith("Stopped with cleanup errors.", StringComparison.Ordinal))
            {
                return "已停止，清理时发生错误。";
            }
            if (result.StartsWith("Shutdown incomplete;", StringComparison.Ordinal))
            {
                return "关闭未完成。请归还占用的资源后重试。";
            }
            return result switch
            {
                "Not started" => "尚未启动",
                "Starting" => "正在启动…",
                _ => "请展开原始结果查看详情。"
            };
        }

        private static string DescribeBuild(ResourceEditorBuildReport report) =>
            $"Addressables {(report.IsContentUpdate ? "更新" : "全量")}构建完成\n目标平台 {report.Target}\n" +
            $"配置 ID {report.ProfileId}\n输出路径 {report.Result.OutputPath}\n内容状态 {report.ContentStatePath}";

        private void Run(Func<string> action)
        {
            try
            {
                _message = action();
                _messageType = MessageType.Info;
            }
            catch (Exception error) when (!(error is ExitGUIException))
            {
                _message = error.ToString();
                _messageType = MessageType.Error;
            }
        }
    }
}
