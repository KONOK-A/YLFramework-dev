using System;
using System.ComponentModel;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEngine;

namespace YLFramework.Resource.Encryption.Editor
{
    /// <summary>配置分组的加密交付方式。这里只保存密钥标识。</summary>
    [DisplayName("加密资源包交付")]
    public sealed class EncryptedBundleGroupSchema : AddressableAssetGroupSchema
    {
        [SerializeField] private string _keyId = "";
        [SerializeField] private string[] _publicDependencyGuids = Array.Empty<string>();
        [SerializeField] private EncryptedBundleDeliveryMode _deliveryMode = EncryptedBundleDeliveryMode.RemoteHttps;

        /// <summary>How this group's ciphertext is delivered in the fixed release.</summary>
        public EncryptedBundleDeliveryMode DeliveryMode => _deliveryMode;
        internal string KeyId => _keyId;
        internal string[] PublicDependencyGuids => _publicDependencyGuids;

        /// <summary>在 Addressables 分组中编辑交付配置，沿用序列化属性的撤销与数组编辑行为。</summary>
        public override void OnGUI()
        {
            using var data = new SerializedObject(this);
            DrawFields(data);
        }

        internal static void DrawFields(SerializedObject data)
        {
            data.Update();
            using (new EditorGUI.DisabledScope(true))
            {
                EditorGUILayout.PropertyField(data.FindProperty("m_Group"), new GUIContent("所属分组"));
            }
#if YL_ADDRESSABLES_5
            EditorGUILayout.PropertyField(data.FindProperty("m_SchemaIsEnabled"), new GUIContent("启用加密交付"));
#endif
            EditorGUILayout.PropertyField(data.FindProperty(nameof(_keyId)),
                new GUIContent("密钥标识", "填写应用用于查找密钥的 keyId。密钥由应用提供。"));
            EditorGUILayout.PropertyField(data.FindProperty(nameof(_publicDependencyGuids)),
                new GUIContent("公开依赖 GUID", "逐项填写允许公开交付的依赖资产 GUID。"), true);
            EditorGUILayout.PropertyField(data.FindProperty(nameof(_deliveryMode)), new GUIContent("交付方式"));
            EditorGUILayout.HelpBox("Embedded 随应用安装。RemoteHttps 从 HTTPS 发布目录下载到专用缓存。", MessageType.Info);
            if (data.ApplyModifiedProperties())
            {
                foreach (EncryptedBundleGroupSchema schema in data.targetObjects)
                {
                    schema.SetDirty(true);
                }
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
            EncryptedBundleGroupSchema.DrawFields(serializedObject);
        }
    }
}
