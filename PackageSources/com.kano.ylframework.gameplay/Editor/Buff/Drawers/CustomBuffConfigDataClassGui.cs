using System.Collections.Generic;
using UnityEditor;
using YLFramework.Attributes;
using YLFramework.Editor.Domain;
using YLFramework.Buff;

namespace YLFramework.Editor.Buff
{
    /// <summary>为 Buff 配置选择运行脚本，同步类型全名与 GUID。</summary>
    public class CustomBuffConfigDataClassGui : CustomPropertyGui
    {
        private readonly DomainScriptField _field = new();

        /// <summary>绘制 Buff 运行脚本选择与定位控件，选择时同步脚本 GUID。</summary>
        /// <param name="buffClassFullNameProperty">当前定义的运行类型全名字段。</param>
        public override void OnPropertyGui(SerializedProperty buffClassFullNameProperty) =>
            _field.Draw(buffClassFullNameProperty, nameof(BuffConfigData.buffClassGuid),
                typeof(BuffBase), " Buff ", "无");

        /// <summary>列出派生脚本，保留抽象类型。</summary>
        /// <returns>包含 BuffBase 子类的脚本列表，不含基类本身，未校验构造函数。</returns>
        public static List<MonoScript> GetAllStatesType() => DomainScriptIndex.DerivedScripts(typeof(BuffBase));

        /// <summary>打开 GUID 对应的资产。</summary>
        /// <param name="guid">目标资产的 GUID。没有对应路径时不执行打开操作。</param>
        public static void OpenAsset(string guid) => DomainRootInspectorGUI.OpenAsset(guid);

        /// <summary>定位 GUID 对应的资产。</summary>
        /// <param name="guid">要在 Project 中选中的资产 GUID。无法解析路径时保留当前选择。</param>
        public static void SelectAsset(string guid) => DomainRootInspectorGUI.SelectAsset(guid);
    }
}
