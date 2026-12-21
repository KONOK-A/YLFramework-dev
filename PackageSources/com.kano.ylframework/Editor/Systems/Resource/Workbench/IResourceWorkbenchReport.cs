using UnityEngine.UIElements;

namespace YLFramework.Editor.Resource
{
    /// <summary>工作台为每次扩展检查提供的临时报告，用于追加交付状态和普通构建提示。</summary>
    /// <remarks>仅在 <see cref="IResourceWorkbenchExtension.InspectDelivery"/> 回调内使用。报告的显示级别不参与构建预检。</remarks>
    public interface IResourceWorkbenchReport
    {
        /// <summary>按添加顺序在扩展卡片中显示一条状态，可附带资产定位入口。</summary>
        /// <param name="label">非空白的状态名称。</param>
        /// <param name="value">展示给使用者的状态内容，传入 null 时显示占位符。</param>
        /// <param name="severity">状态的显示级别。None 表示就绪，Warning 和 Error 分别显示警告与阻断样式。</param>
        /// <param name="assetPath">可选的 Assets/ 或 Packages/ 路径，使用正斜杠。无法按 GUID 确认时省略定位按钮。</param>
        /// <exception cref="System.ArgumentException">状态名称为 null、空串或纯空白。</exception>
        void AddRow(string label, string value, HelpBoxMessageType severity, string assetPath = null);

        /// <summary>在普通全量构建、内容更新及确认界面追加提示。</summary>
        /// <param name="text">非空白的提示正文。</param>
        /// <param name="severity">控制提示样式。即使使用 Error，也不会阻止构建。</param>
        /// <exception cref="System.ArgumentException">提示正文为 null、空串或纯空白。</exception>
        void AddBuildNotice(string text, HelpBoxMessageType severity);
    }
}
