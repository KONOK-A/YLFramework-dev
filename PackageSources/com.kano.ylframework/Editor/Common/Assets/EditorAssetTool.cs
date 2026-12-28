using System;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace YLFramework.Editor.Common
{
    /// <summary>通过可配置的地址解析器取得编辑器图标和缩略图，无需启动运行时资源系统。</summary>
    public class EditorAssetTool
    {
        /// <summary>按项目标识和项目内路径返回可借用主资产的共享解析器。</summary>
        /// <remarks>Resource 编辑器初始化时仅在此处为空时安装默认解析器，按完整地址匹配工程默认 Addressables 设置。
        /// 如需临时覆盖，请保存并恢复原委托。清空后将停用解析，GUI 入口会显示替代图标。</remarks>
        public static Func<string, string, Object> PreviewResolver
        {
            get; set;
        }

        /// <summary>优先借用原纹理，否则尝试获取资产预览或小图标。调用方不应销毁返回的图片。</summary>
        /// <param name="projectName">资源所属项目的标识。</param>
        /// <param name="assetName">项目内的逻辑路径。</param>
        /// <returns>可用图片。任一参数为 null 或空串，或 Unity 未提供可用图片时返回 null。</returns>
        /// <exception cref="ArgumentException">默认解析器收到的非空项目标识或路径格式无效。</exception>
        /// <exception cref="InvalidOperationException">解析器或默认设置缺失、地址未唯一匹配或资产不可用。</exception>
        public static Texture2D GetTexture2D(string projectName, string assetName) =>
            ResolveTexture(projectName, assetName, out _);

        private static Texture2D ResolveTexture(string projectName, string assetName, out Object asset)
        {
            asset = null;
            if (string.IsNullOrEmpty(projectName) || string.IsNullOrEmpty(assetName))
            {
                return null;
            }

            var resolve = PreviewResolver ?? throw new InvalidOperationException("尚未配置资源预览解析器。");
            asset = resolve(projectName, assetName);
            if (!asset)
            {
                throw new InvalidOperationException("该资源地址未匹配到可预览的资产。");
            }

            if (asset is Texture2D texture)
            {
                return texture;
            }
            var preview = AssetPreview.GetAssetPreview(asset);
            return preview ? preview : AssetPreview.GetMiniThumbnail(asset);
        }

        /// <summary>为编辑器控件创建图标内容，无可用图片时使用替代图标。</summary>
        /// <param name="projectName">资源所属项目的标识。</param>
        /// <param name="assetName">项目内的逻辑路径。</param>
        /// <returns>新建的 GUIContent，图片由资产或编辑器持有。地址为空时直接使用替代图标。</returns>
        /// <remarks>参数或解析状态异常会显示在提示中，其他异常继续传播。</remarks>
        public static GUIContent GetTextureGuiContent(string projectName, string assetName)
        {
            if (string.IsNullOrEmpty(projectName) || string.IsNullOrEmpty(assetName))
            {
                return new GUIContent(EditorGUIUtility.IconContent("DefaultAsset Icon").image);
            }
            return GetIconPreview(projectName, assetName).ToGUIContent();
        }

        // 缩略图可能由 Unity 生成，既不是定位目标，也不由调用方释放。
        internal readonly struct IconPreview
        {
            internal readonly Object Asset;
            internal readonly Texture2D Image;
            internal readonly string Error;

            internal IconPreview(Object asset, Texture2D image, string error = null)
            {
                Asset = asset;
                Image = image;
                Error = error;
            }

            internal bool IsEmpty => !Asset && Error == null;
            internal string Hint => Error ?? (IsEmpty ? "未设置图标" : Image ? null : "暂无可用预览");

            internal GUIContent ToGUIContent()
            {
                if (IsEmpty)
                {
                    return new GUIContent("—", Hint);
                }
                var fallback = Error == null ? "DefaultAsset Icon" : "console.warnicon.sml";
                return new GUIContent(Image ? Image : EditorGUIUtility.IconContent(fallback).image, Hint);
            }
        }

        internal static IconPreview GetIconPreview(string project, string path)
        {
            if (string.IsNullOrEmpty(project) && string.IsNullOrEmpty(path))
            {
                return default;
            }
            if (string.IsNullOrEmpty(project) || string.IsNullOrEmpty(path))
            {
                return new IconPreview(null, null, "请补全图标的 Project ID 和项目内路径。");
            }
            try
            {
                var image = ResolveTexture(project, path, out var asset);
                return new IconPreview(asset, image);
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException)
            {
                return new IconPreview(null, null, "资源预览失败。" + error.Message);
            }
        }
    }
}
