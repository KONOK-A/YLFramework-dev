using System;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.AddressableAssets;
using UnityEngine.UI;
using YLFramework.Resource;

namespace YLFramework.Editor.Resource
{
    /// <summary>按图片来源展示 ResourceImage 配置，并提供运行时请求状态与显式刷新入口。</summary>
    [CustomEditor(typeof(ResourceImage)), CanEditMultipleObjects]
    internal sealed class ResourceImageEditor : UnityEditor.Editor
    {
        private static readonly GUIContent[] _sourceLabels =
        {
            new GUIContent(nameof(ResourceImage.ImageSource.Location)),
            new GUIContent(nameof(ResourceImage.ImageSource.Catalog)),
            new GUIContent(nameof(ResourceImage.ImageSource.Atlas))
        };
        private static readonly int[] _sourceValues =
        {
            (int)ResourceImage.ImageSource.Location,
            (int)ResourceImage.ImageSource.Catalog,
            (int)ResourceImage.ImageSource.Atlas
        };

        private bool _showError;

        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            using (new EditorGUI.DisabledScope(true))
            {
                EditorGUILayout.PropertyField(serializedObject.FindProperty("m_Script"), new GUIContent("脚本"));
            }

            // 多选时保留共同字段的编辑能力，跳过只适用于单个实例的运行状态和加载操作。
            var image = serializedObject.isEditingMultipleObjects ? null : target as ResourceImage;
            EditorGUILayout.Space(6f);
            EditorGUILayout.LabelField("显示目标", EditorStyles.boldLabel);
            var graphic = DrawTarget(image);

            EditorGUILayout.Space(6f);
            EditorGUILayout.LabelField("图片来源", EditorStyles.boldLabel);
            var source = serializedObject.FindProperty("source");
            EditorGUILayout.IntPopup(source, _sourceLabels, _sourceValues, new GUIContent("来源",
                "Location 使用 URL 或本地文件。Catalog 使用 Address 或 AssetReference。Atlas 从 SpriteAtlas 选择 Sprite。"));
            if (source.hasMultipleDifferentValues)
            {
                EditorGUILayout.HelpBox("统一来源后可编辑对应的来源字段。", MessageType.Info);
            }
            else
            {
                switch ((ResourceImage.ImageSource)source.intValue)
                {
                    case ResourceImage.ImageSource.Location:
                        DrawLocation(image);
                        break;
                    case ResourceImage.ImageSource.Catalog:
                        DrawCatalog(image, graphic, isAtlas: false);
                        break;
                    case ResourceImage.ImageSource.Atlas:
                        DrawCatalog(image, graphic, isAtlas: true);
                        break;
                    default:
                        EditorGUILayout.HelpBox("请选择支持的图片来源。", MessageType.Warning);
                        break;
                }
            }

            EditorGUILayout.Space(6f);
            EditorGUILayout.LabelField("加载选项", EditorStyles.boldLabel);
            EditorGUILayout.PropertyField(serializedObject.FindProperty("loadOnEnable"),
                new GUIContent("启用时加载", "组件启用且已填写来源时发起请求。加载需要已启动的 ResourceSystem。"));
            EditorGUILayout.PropertyField(serializedObject.FindProperty("setNativeSize"),
                new GUIContent("使用原始尺寸", "图片加载后按原始尺寸调整显示对象。由 LayoutGroup 管理尺寸时通常关闭。"));
            serializedObject.ApplyModifiedProperties();

            if (IsPlayingTarget(image))
            {
                DrawRuntime(image);
            }
        }

        public override bool RequiresConstantRepaint() =>
            !serializedObject.isEditingMultipleObjects && IsPlayingTarget(target as ResourceImage);

        private static bool IsPlayingTarget(ResourceImage image) =>
            image && !EditorUtility.IsPersistent(image) && image.gameObject.scene.IsValid()
            && Application.IsPlaying(image.gameObject);

        private Graphic DrawTarget(ResourceImage image)
        {
            var targetProperty = serializedObject.FindProperty("target");
            EditorGUILayout.PropertyField(targetProperty,
                new GUIContent("显示组件", "选择 Image 或 RawImage。留空时尝试使用同一 GameObject 上的 Graphic。"));
            if (!image)
            {
                return null;
            }

            var explicitTarget = targetProperty.objectReferenceValue as Graphic;
            var graphic = explicitTarget ? explicitTarget : image.GetComponent<Graphic>();
            if (!(graphic is Image) && !(graphic is RawImage))
            {
                EditorGUILayout.HelpBox("请选择 Image 或 RawImage 作为显示组件。", MessageType.Warning);
                return null;
            }

            if (!explicitTarget)
            {
                EditorGUILayout.LabelField("自动使用", graphic is Image ? nameof(Image) : nameof(RawImage));
            }

            return graphic;
        }

        private void DrawLocation(ResourceImage image)
        {
            var location = serializedObject.FindProperty("location");
            EditorGUILayout.PropertyField(location, new GUIContent("URL / 本地文件",
                "填写完整 HTTP(S) URL 或 PNG/JPEG 的绝对路径。URL 保留大小写及查询参数，WebGL Player 只支持 URL。"));
            if (!image)
            {
                return;
            }

            string value = location.stringValue;
            if (string.IsNullOrWhiteSpace(value))
            {
                EditorGUILayout.HelpBox("请填写 URL 或本地图片路径。", MessageType.Info);
                return;
            }

            if (Path.IsPathFullyQualified(value))
            {
                if (EditorUserBuildSettings.activeBuildTarget == BuildTarget.WebGL)
                {
                    EditorGUILayout.HelpBox("WebGL Player 只支持 HTTP(S) URL。", MessageType.Warning);
                }

                return;
            }

            // 这里只核对 Provider 可接受的输入形状。文件和网络由实际请求检查。
            if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)
                || uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps
                || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0)
            {
                EditorGUILayout.HelpBox("请填写绝对本地路径，或填写无用户名、密码和 # 片段的 HTTP(S) URL。",
                    MessageType.Warning);
            }
        }

        private void DrawCatalog(ResourceImage image, Graphic graphic, bool isAtlas)
        {
            var assetReference = serializedObject.FindProperty("assetReference");
            var address = serializedObject.FindProperty("address");
            EditorGUILayout.PropertyField(assetReference, new GUIContent("AssetReference",
                isAtlas ? "选择主 SpriteAtlas 资产。通过下方 Sprite 名称选择图集条目。"
                    : "有效的 AssetReference 优先。子 Sprite 可使用 Unity 的子对象选择。"));
            EditorGUILayout.PropertyField(address, new GUIContent("Address",
                "填写精确的 Addressables 地址。没有有效 AssetReference 时，使用此地址。"));
            if (isAtlas)
            {
                var spriteName = serializedObject.FindProperty("spriteName");
                EditorGUILayout.PropertyField(spriteName,
                    new GUIContent("Sprite 名称", "填写 SpriteAtlas 中唯一的 Sprite 名称。Atlas 来源只支持 Image。"));
                if (image)
                {
                    if (graphic is RawImage)
                    {
                        EditorGUILayout.HelpBox("Atlas 来源的显示组件必须是 Image。", MessageType.Warning);
                    }

                    if (string.IsNullOrWhiteSpace(spriteName.stringValue))
                    {
                        EditorGUILayout.HelpBox("请填写图集中的 Sprite 名称。", MessageType.Warning);
                    }
                }
            }

            if (!image)
            {
                return;
            }

            var reference = assetReference.boxedValue as AssetReference;
            // 与运行时的选择顺序一致。即使 Address 仍有值，有效的引用也优先，工作台应定位它所属的主资产。
            bool usesReference = reference != null && reference.RuntimeKeyIsValid();
            string addressValue = address.stringValue;
            if (!usesReference && string.IsNullOrWhiteSpace(addressValue))
            {
                EditorGUILayout.HelpBox("请选择 AssetReference 或填写 Address。", MessageType.Info);
                return;
            }

            if (isAtlas && usesReference && !string.IsNullOrEmpty(reference.SubObjectName))
            {
                EditorGUILayout.HelpBox("请选择主 SpriteAtlas 资产，再填写图集中的 Sprite 名称。", MessageType.Warning);
            }
            else if (!isAtlas && graphic is RawImage && reference is AssetReferenceAtlasedSprite && usesReference)
            {
                EditorGUILayout.HelpBox("RawImage 需要 Texture。请选择纹理资源，或改用 Image 显示 Sprite。",
                    MessageType.Warning);
            }

            EditorGUILayout.LabelField("生效输入", usesReference ? "AssetReference" : "Address");
            string guid = usesReference ? reference.AssetGUID : null;
            string tooltip = usesReference ? guid : addressValue;
            if (usesReference && !string.IsNullOrEmpty(reference.SubObjectName))
            {
                tooltip += " · " + reference.SubObjectName;
            }
            if (GUILayout.Button(new GUIContent("在资源工作台中定位", tooltip)))
            {
                serializedObject.ApplyModifiedProperties();
                ResourceWorkbenchWindow.OpenForAddress(usesReference ? null : addressValue, guid);
            }
        }

        private void DrawRuntime(ResourceImage image)
        {
            EditorGUILayout.Space(6f);
            EditorGUILayout.LabelField("运行状态", EditorStyles.boldLabel);
            string status = image.Status switch
            {
                ResourceRequestStatus.Pending => "加载中",
                ResourceRequestStatus.Succeeded => "已加载",
                ResourceRequestStatus.Failed => "加载失败",
                ResourceRequestStatus.Invalidated => "会话已失效",
                _ => "无活动请求"
            };
            EditorGUILayout.LabelField(new GUIContent("最近请求"), new GUIContent(status, image.Status.ToString()));
            if (image.Error != null)
            {
                _showError = EditorGUILayout.Foldout(_showError, "错误详情", true);
                if (_showError)
                {
                    EditorGUILayout.HelpBox(image.Error.Kind + "\n" + image.Error.Message, MessageType.Error);
                }
            }

            bool canReload = image.isActiveAndEnabled;
            using (new EditorGUI.DisabledScope(!canReload))
            {
                var reload = canReload ? "重新加载" : "启用物体和组件后可重新加载";
                if (GUILayout.Button(new GUIContent(reload, "根据当前来源重新发起请求。")))
                {
                    image.Refresh();
                }
            }

            EditorGUILayout.Space(6f);
            EditorGUILayout.LabelField("清空所有来源会释放当前请求与图片。", EditorStyles.wordWrappedMiniLabel);
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.FlexibleSpace();
                if (GUILayout.Button(new GUIContent("清空所有图片输入",
                        "清空 URL、本地文件、Address 和 AssetReference。仍显示当前图片时恢复占位图。"),
                        EditorStyles.miniButton))
                {
                    image.Clear();
                }
            }
        }
    }
}
