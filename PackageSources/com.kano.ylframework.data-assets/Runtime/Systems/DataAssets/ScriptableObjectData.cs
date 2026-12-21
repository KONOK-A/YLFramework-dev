using System;
using UnityEngine;
using YLFramework.Excel;
using YLFramework.Resource;

namespace YLFramework.DataAssets
{
    /// <summary>配置条目的图标定位信息，仅描述资源项目与地址，不持有加载结果。</summary>
    [Serializable]
    public class IconInfo
    {
        /// <summary>图标所在 YL Resource 项目的显式标识。</summary>
        [Tooltip("图标的 Project ID，对应 ResourceAddress.ProjectId。例如 Addressables 地址 game/ui/icons/sword.png 中的 game。")]
        public string projectName;
        /// <summary>图标在资源目录中的逻辑地址。</summary>
        [Tooltip("图标在当前 Project ID 下登记的 Addressables 逻辑路径，对应 ResourceAddress.Path。例如 ui/icons/sword.png。")]
        public string iconName;

        /// <summary>用项目标识与项目内路径构造地址，不加载图标。</summary>
        /// <param name="address">成功时为图标资源地址，任一字段为空时为默认值。</param>
        /// <returns>构造成功时为 true，任一字段为 null 或空串时为 false。</returns>
        /// <exception cref="ArgumentException">两个字段均非空，但标识或路径不符合 ResourceAddress 格式。</exception>
        public bool TryGetAddress(out ResourceAddress address)
        {
            address = default;
            if (string.IsNullOrEmpty(projectName) || string.IsNullOrEmpty(iconName))
            {
                return false;
            }

            address = new ResourceAddress(projectName, iconName);
            return true;
        }
    }

    /// <summary>配置定义；查询返回借读引用，不在运行时修改共享资产。</summary>
    public class ScriptableObjectData : ScriptableObject
    {
        /// <summary>所属配置根；编辑器据此结合实际资产位置判断条目所有权。</summary>
        [HideInInspector, ExcelIgnore]
        public ScriptableObjectConfigs parent;
        /// <summary>根内唯一的业务 ID，不以文件名或列表槽位作为查询键。</summary>
        [Tooltip("此配置根内唯一的业务 ID。")]
        public int id;
        /// <summary>供显示与精确名称查询使用的配置名称，不等同于资产对象名。</summary>
        [ExcelColumnName("config_name")] public string configName;
        /// <summary>条目的图标定位信息，由使用方另行取得图片资源。</summary>
        public IconInfo icon = new IconInfo();
        /// <summary>条目说明，编辑器列表将其用作名称提示。</summary>
        [TextArea(3, 10)]
        [ExcelColumnName("des")] public string description;

        /// <summary>校验条目时使有效父根的查询缓存失效，派生类更新字段后应调用基类实现。</summary>
        protected virtual void OnValidate()
        {
            if (parent)
            {
                parent.ClearCache();
            }
        }
    }
}
