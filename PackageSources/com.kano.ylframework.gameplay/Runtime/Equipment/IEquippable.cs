using System.Collections.Generic;

namespace YLFramework.Equipment
{
    /// <summary>为装备管理器提供穿戴许可和装备列表。宿主退出时调用 <see cref="EquipmentManager.CloseHost"/>。</summary>
    public interface IEquippable
    {
        /// <summary>由宿主稳定持有的已初始化装备列表，通过管理器增删而非直接改动。</summary>
        List<IEquipment> Equipments
        {
            get;
        }
        /// <summary>在挂接前判断是否允许装备；管理器不会代为实现部位、数量或属性条件。</summary>
        /// <param name="equipment">待挂接的运行实例，不是配置定义。</param>
        /// <returns>允许尝试挂接时返回 true。检查期间关闭宿主仍会阻止挂接。</returns>
        /// <remarks>检查时实例尚未加入列表，不可替换列表或对同一实例再次请求挂接。</remarks>
        bool CanEquip(IEquipment equipment);
    }
}
