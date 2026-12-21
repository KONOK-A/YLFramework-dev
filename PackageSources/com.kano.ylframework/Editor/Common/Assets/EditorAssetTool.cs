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
        public static Texture2D GetTexture2D(string projectName, string assetName)
        {
            if (string.IsNullOrEmpty(projectName) || string.IsNullOrEmpty(assetName))
            {
                return null;
            }

            var resolve = PreviewResolver ?? throw new InvalidOperationException("尚未配置资源预览解析器。");
            var asset = resolve(projectName, assetName);
            if (!asset)
            {
                throw new InvalidOperationException("该资源地址未匹配到可预览的资产。");
            }

            return asset is Texture2D texture ? texture : AssetPreview.GetAssetPreview(asset) ?? AssetPreview.GetMiniThumbnail(asset);
        }

        /// <summary>为编辑器控件创建图标内容，无可用图片时使用替代图标。</summary>
        /// <param name="projectName">资源所属项目的标识。</param>
        /// <param name="assetName">项目内的逻辑路径。</param>
        /// <returns>新建的 GUIContent，图片由资产或编辑器持有。地址为空时直接使用替代图标。</returns>
        /// <remarks>参数或解析状态异常会显示在提示中，其他异常继续传播。</remarks>
        public static GUIContent GetTextureGuiContent(string projectName, string assetName)
        {
            try
            {
                return new GUIContent(GetTexture2D(projectName, assetName) ?? EditorGUIUtility.IconContent("BuildSettings.Broadcom").image);
            }
            catch (ArgumentException error)
            {
                return Unresolved(error);
            }
            catch (InvalidOperationException error)
            {
                return Unresolved(error);
            }
        }

        /// <summary>将无法解析的原因附到替代图标上，供 Inspector 提示而非隐藏错误。</summary>
        private static GUIContent Unresolved(Exception error) => new GUIContent(
            EditorGUIUtility.IconContent("BuildSettings.Broadcom").image, "资源预览失败。" + error.Message);
    }
}
