using UnityEngine.UIElements;

namespace YLFramework.Editor.Resource
{
    /// <summary>工作台托管的交付状态行和普通构建提示。</summary>
    public interface IResourceWorkbenchReport
    {
        /// <summary>添加一条状态；有效的项目资产路径可用于用户点击定位。</summary>
        void AddRow(string label, string value, HelpBoxMessageType severity, string assetPath = null);

        /// <summary>在普通构建区和确认界面添加提示，不改变构建条件。</summary>
        void AddBuildNotice(string text, HelpBoxMessageType severity);
    }
}
