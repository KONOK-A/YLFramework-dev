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

        /// <inheritdoc />
        public override void OnPropertyGui(SerializedProperty buffClassFullNameProperty) =>
            _field.Draw(buffClassFullNameProperty, nameof(BuffConfigData.buffClassGuid),
                typeof(BuffBase), " Buff ", "无");

        /// <summary>列出派生脚本，保留抽象类型。</summary>
        public static List<MonoScript> GetAllStatesType() => DomainScriptIndex.DerivedScripts(typeof(BuffBase));

        /// <summary>打开 GUID 对应的资产。</summary>
        public static void OpenAsset(string guid) => DomainRootInspectorGUI.OpenAsset(guid);

        /// <summary>定位 GUID 对应的资产。</summary>
        public static void SelectAsset(string guid) => DomainRootInspectorGUI.SelectAsset(guid);
    }
}
