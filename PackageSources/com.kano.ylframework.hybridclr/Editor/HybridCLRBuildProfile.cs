using System;
using UnityEditor;
using UnityEditor.AddressableAssets.Settings;
using UnityEngine;

namespace YLFramework.Integrations.HybridCLR.Editor
{
    /// <summary>Addressables 代码交付与原生基座的显式编排输入，不复制官方 Entries/Labels/Profiles。</summary>
    [CreateAssetMenu(menuName = "YLFramework/HybridCLR 构建配置", fileName = "HybridCLRBuildProfile", order = 20)]
    public sealed class HybridCLRBuildProfile : ScriptableObject
    {
        /// <summary>Addressables 构建配置的格式版本。</summary>
        [Tooltip("当前 Addressables 构建配置的格式版本必须是 2。")]
        public int schemaVersion = 2;
        /// <summary>代码分组和基座共用的项目默认设置。须启用远端 Catalog，且禁止随 Player 重新构建内容。</summary>
        [Tooltip("请选择项目当前使用的官方 Addressables 设置。")]
        public AddressableAssetSettings addressableSettings;
        /// <summary>接收生成资产的可写代码分组。须参与构建、发布地址、使用非本地加载路径并允许更新内容。</summary>
        [Tooltip("请选择属于这份 Addressables 设置的可写分组，用于登记生成的代码资产。")]
        public AddressableAssetGroup codeGroup;
        /// <summary>用于生成代码地址和校验代码清单归属的热更新项目标识。</summary>
        [Tooltip("projectId 用于生成 Addressables 代码地址。加载时会校验代码清单中的 ProjectId。")]
        public string projectId;
        /// <summary>原生构建目标，只接受与当前活动平台一致的 Windows x64。</summary>
        [Tooltip("请选择与当前活动平台匹配的 Windows x64 目标。")]
        public BuildTarget target = BuildTarget.StandaloneWindows64;
        /// <summary>写入清单的基座兼容标识。共享基座的配置和运行时加载器须使用同一值。</summary>
        [Tooltip("代码内容与冻结基座的兼容性标识。绑定基座后须使用所属配置的相同值。")]
        public string appContentCompatibilityId = "aa-base-v2";
        /// <summary>须与当前 Editor 和 Player 选项完全匹配的 Development Build 标记。</summary>
        [Tooltip("须与当前 Unity 构建设置和 Player 的 Development Build 选项一致。")]
        public bool development;
        /// <summary>本配置拥有的 Assets 相对生成根，只交付规范 .bytes/.json 代码资源。</summary>
        [Tooltip("指向 Assets 下由当前配置持有的生成目录，用于保存 .bytes 和 .json 代码资产。")]
        public string generatedAssetDirectory;
        /// <summary>持久冻结基线目录；新基座不得覆盖已有目录，也不得位于 Assets、Packages、Library 或 Temp 内。</summary>
        [Tooltip("请输入 Assets、Packages、Library 和 Temp 之外的持久目录。构建新基座时须使用全新路径。")]
        public string baselineDirectory;
        /// <summary>项目入口的精确程序集名，发布时包含其热更依赖闭包；空集合表示官方全量登记。</summary>
        [Tooltip("留空发布官方登记的全部程序集；指定入口时自动包含其热更依赖，不改变全局原生登记。")]
        public string[] hotUpdateAssemblies = Array.Empty<string>();
        /// <summary>显式共享的直接基座拥有者；绑定后仅发布补丁，原生登记仍以拥有者的冻结基线为准。</summary>
        [Tooltip("可选：显式复用另一个配置拥有的原生基座。只允许一层绑定，基座目录与兼容身份必须一致。")]
        public HybridCLRBuildProfile baseProfile;
    }

    [CustomEditor(typeof(HybridCLRBuildProfile)), CanEditMultipleObjects]
    internal sealed class HybridCLRBuildProfileInspector : UnityEditor.Editor
    {
        public override void OnInspectorGUI() => DrawProfile(serializedObject);

        private static void DrawProfile(SerializedObject profile)
        {
            profile.Update();
            using var property = profile.GetIterator();
            var enterChildren = true;
            while (property.NextVisible(enterChildren))
            {
                enterChildren = false;
                DrawProperty(property);
            }

            profile.ApplyModifiedProperties();
        }

        // 构建窗口和独立 Inspector 共用字段文案及 Unity 的序列化控件。
        internal static void DrawProperty(SerializedProperty property)
        {
            var label = property.name switch
            {
                "m_Script" => "脚本",
                nameof(HybridCLRBuildProfile.schemaVersion) => "配置格式版本",
                nameof(HybridCLRBuildProfile.addressableSettings) => "Addressables 设置",
                nameof(HybridCLRBuildProfile.codeGroup) => "代码分组",
                nameof(HybridCLRBuildProfile.projectId) => "Project ID",
                nameof(HybridCLRBuildProfile.target) => "构建目标",
                nameof(HybridCLRBuildProfile.appContentCompatibilityId) => "内容兼容性 ID",
                nameof(HybridCLRBuildProfile.development) => "Development Build",
                nameof(HybridCLRBuildProfile.generatedAssetDirectory) => "生成资产目录",
                nameof(HybridCLRBuildProfile.baselineDirectory) => "冻结基线目录",
                nameof(HybridCLRBuildProfile.hotUpdateAssemblies) => "热更新程序集",
                nameof(HybridCLRBuildProfile.baseProfile) => "基座所属配置",
                _ => property.displayName
            };
            using var scriptReadOnly = new EditorGUI.DisabledScope(property.name == "m_Script");
            EditorGUILayout.PropertyField(property, new GUIContent(label, property.tooltip), true);
        }
    }
}
