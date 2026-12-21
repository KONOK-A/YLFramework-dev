using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEditor.AddressableAssets.Settings.GroupSchemas;
using UnityEngine;

namespace YLFramework.Resource.Encryption.Editor
{
    /// <summary>为保护组配置交付方式、密钥标识和允许公开的依赖 GUID，不保存密钥内容。</summary>
    [DisplayName("加密资源包交付")]
    public sealed class EncryptedBundleGroupSchema : AddressableAssetGroupSchema
    {
        private static readonly GUIContent[] _deliveryLabels =
        {
            new GUIContent(nameof(EncryptedBundleDeliveryMode.Embedded)),
            new GUIContent(nameof(EncryptedBundleDeliveryMode.RemoteHttps))
        };
        private static readonly int[] _deliveryValues =
        {
            (int)EncryptedBundleDeliveryMode.Embedded,
            (int)EncryptedBundleDeliveryMode.RemoteHttps
        };

        [SerializeField] private string keyId = "";
        [SerializeField] private string[] publicDependencyGuids = Array.Empty<string>();
        [SerializeField] private EncryptedBundleDeliveryMode deliveryMode = EncryptedBundleDeliveryMode.RemoteHttps;

        /// <summary>该组在初始 Player 版本中采用的密文来源，默认从远端下载。</summary>
        public EncryptedBundleDeliveryMode DeliveryMode => deliveryMode;
        internal string KeyId => keyId;
        internal string[] PublicDependencyGuids => publicDependencyGuids;

        /// <summary>在 Addressables 分组中编辑交付配置，沿用序列化属性的撤销与数组编辑行为。</summary>
        public override void OnGUI()
        {
            using var data = new SerializedObject(this);
            DrawFields(data);
        }

        /// <summary>只编辑所选分组中已有的加密 Schema。</summary>
        /// <param name="otherSchemas">其他选中分组的现有配置，仅合并同类有效实例。含只读项时整组选项仅供查看。</param>
        public override void OnGUIMultiple(List<AddressableAssetGroupSchema> otherSchemas)
        {
            var selected = otherSchemas.OfType<EncryptedBundleGroupSchema>()
                .Where(schema => schema).Prepend(this).Distinct().ToArray();
            using var data = new SerializedObject(selected);
            DrawFields(data, showSelectionCount: true);
        }

        internal static void DrawFields(SerializedObject data, bool showSelectionCount = false)
        {
            data.Update();
            var selected = data.targetObjects;
            bool isReadOnly = selected.Cast<EncryptedBundleGroupSchema>().Any(IsReadOnly);
            EditorGUILayout.LabelField("交付配置", EditorStyles.boldLabel);
            if (showSelectionCount || data.isEditingMultipleObjects)
            {
                string verb = isReadOnly ? "查看" : "编辑";
                EditorGUILayout.LabelField($"{verb} {selected.Length} 个加密 Schema", EditorStyles.miniLabel);
            }

            if (isReadOnly)
            {
                EditorGUILayout.HelpBox("当前选择包含只读配置。", MessageType.Info);
            }

            using (new EditorGUI.DisabledScope(true))
            {
                // 直接绘制对象字段，避免 AddressableReadOnly 的 Drawer 重复绘制标签。
                EditorGUILayout.ObjectField(data.FindProperty("m_Group"), typeof(AddressableAssetGroup),
                    new GUIContent("所属分组"));
            }
            var exemptions = data.FindProperty(nameof(publicDependencyGuids));
            using (new EditorGUI.DisabledScope(isReadOnly))
            {
#if YL_ADDRESSABLES_5
                EditorGUILayout.PropertyField(data.FindProperty("m_SchemaIsEnabled"),
                    new GUIContent("启用加密交付", "分组、BundledAssetGroupSchema 和此 Schema 启用后才参与加密构建。"));
#endif
                EditorGUILayout.IntPopup(data.FindProperty(nameof(deliveryMode)), _deliveryLabels, _deliveryValues,
                    new GUIContent("交付方式", "Embedded 随应用安装。RemoteHttps 从 HTTPS 发布目录下载到专用缓存。"));
                EditorGUILayout.PropertyField(data.FindProperty(nameof(keyId)),
                    new GUIContent("keyId", "应用用此标识查找内容密钥。以英文字母或数字开头，可使用字母、数字、_、. 和 -，最长 256 字符。"));

                EditorGUILayout.Space(6f);
                EditorGUILayout.PropertyField(exemptions, new GUIContent("公有依赖豁免",
                    "填写明确允许公开交付的依赖资产 GUID。使用 32 位小写十六进制，所属依赖由正式构建核对。"), true);
            }

            if (exemptions.hasMultipleDifferentValues)
            {
                EditorGUILayout.LabelField("所选 Schema 的豁免列表不同。", EditorStyles.wordWrappedMiniLabel);
            }

            if (!isReadOnly && data.ApplyModifiedProperties())
            {
                foreach (EncryptedBundleGroupSchema schema in selected)
                {
                    schema.SetDirty(true);
                }
            }

            if (!data.isEditingMultipleObjects && data.targetObject is EncryptedBundleGroupSchema current && current)
            {
                int issues = InspectDependencies(current.PublicDependencyGuids, exemptions.isExpanded);
                current.DrawConfigurationCheck(exemptions.isExpanded ? 0 : issues);
            }
        }

        private static bool IsReadOnly(EncryptedBundleGroupSchema schema)
        {
            var group = schema.Group;
            return (schema.hideFlags & HideFlags.NotEditable) != 0
                || group && (group.ReadOnly || (group.hideFlags & HideFlags.NotEditable) != 0);
        }

        private static int InspectDependencies(string[] guids, bool showDetails)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            int issues = 0;
            if (guids == null)
            {
                return issues;
            }

            for (var index = 0; index < guids.Length; index++)
            {
                string guid = guids[index];
                string path = null;
                string issue;
                try
                {
                    EncryptedBundleBinding.Hex(guid, 32, "public asset GUID");
                    path = AssetDatabase.GUIDToAssetPath(guid);
                    if (!seen.Add(guid))
                    {
                        issue = "GUID 重复。";
                    }
                    else
                    {
                        issue = string.IsNullOrEmpty(path) ? "无法定位资产。" : null;
                    }
                }
                catch (InvalidDataException)
                {
                    issue = string.IsNullOrEmpty(guid) ? "请填写 GUID。" : "GUID 应为 32 位小写十六进制。";
                }

                if (issue != null)
                {
                    issues++;
                }

                if (showDetails)
                {
                    DrawDependency(index, guid, path, issue);
                }
            }

            return issues;
        }

        private static void DrawDependency(int index, string guid, string path, string issue)
        {
            if (!string.IsNullOrEmpty(path))
            {
                using var row = new EditorGUILayout.HorizontalScope();
                EditorGUILayout.LabelField(new GUIContent($"[{index}] {Path.GetFileName(path)}", $"{path}\nGUID {guid}"));
                if (GUILayout.Button(new GUIContent("定位", path), GUILayout.Width(50f)))
                {
                    EditorGUIUtility.PingObject(AssetDatabase.LoadMainAssetAtPath(path));
                }
            }

            if (issue != null)
            {
                EditorGUILayout.HelpBox($"[{index}] {issue}", MessageType.Warning);
            }
        }

        private void DrawConfigurationCheck(int dependencyIssues)
        {
            EditorGUILayout.Space(6f);
            EditorGUILayout.LabelField("配置检查", EditorStyles.boldLabel);
            string buildStatus = "尚未绑定分组";
            if (Group)
            {
                var bundle = Group.Schemas.OfType<BundledAssetGroupSchema>()
                    .FirstOrDefault(schema => schema && schema.GetType() == typeof(BundledAssetGroupSchema));
                if (!bundle)
                {
                    buildStatus = "缺少 BundledAssetGroupSchema";
                }
                else if (!EncryptedDeliveryWorkbenchExtension.UsesProvider(
                    bundle.AssetBundleProviderType, typeof(EncryptedAssetBundleProvider)))
                {
                    buildStatus = "缺少 EncryptedAssetBundleProvider";
                }
                else
                {
                    bool isIncluded = EncryptedContentBuilder.IsIncludedInBuild(Group, bundle);
#if YL_ADDRESSABLES_5
                    isIncluded &= IsEnabled;
#endif
                    buildStatus = isIncluded ? "加密构建开关已启用" : "当前未参与加密构建";
                }
            }

            EditorGUILayout.LabelField(new GUIContent("分组状态",
                "只读取分组和 Schema 的构建开关及 Bundle Provider。正式构建负责验证依赖和交付制品。"));
            EditorGUILayout.LabelField(buildStatus, EditorStyles.wordWrappedLabel);

            if (string.IsNullOrWhiteSpace(KeyId))
            {
                EditorGUILayout.HelpBox("请填写 keyId。", MessageType.Warning);
            }
            else
            {
                try
                {
                    EncryptedBundleBinding.Token(KeyId, "keyId");
                }
                catch (InvalidDataException)
                {
                    EditorGUILayout.HelpBox("keyId 格式无效。以字母或数字开头，可使用英文字母、数字、_、. 和 -，最长 256 字符。",
                        MessageType.Warning);
                }
            }

            if (DeliveryMode != EncryptedBundleDeliveryMode.Embedded && DeliveryMode != EncryptedBundleDeliveryMode.RemoteHttps)
            {
                EditorGUILayout.HelpBox("请选择 Embedded 或 RemoteHttps。", MessageType.Warning);
            }

            if (dependencyIssues != 0)
            {
                EditorGUILayout.HelpBox($"公有依赖豁免有 {dependencyIssues} 项问题。展开列表查看。", MessageType.Warning);
            }
        }
    }

    /// <summary>从工作台直接定位到配置资产时，沿用分组面板的字段标签。</summary>
    [CustomEditor(typeof(EncryptedBundleGroupSchema)), CanEditMultipleObjects]
    internal sealed class EncryptedBundleGroupSchemaEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            using (new EditorGUI.DisabledScope(true))
            {
                EditorGUILayout.PropertyField(serializedObject.FindProperty("m_Script"), new GUIContent("脚本"));
            }
            EditorGUILayout.Space(6f);
            EncryptedBundleGroupSchema.DrawFields(serializedObject);
        }
    }
}
