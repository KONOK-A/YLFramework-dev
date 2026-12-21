namespace YLFramework.Equipment
{
    /// <summary>一次 Equip 请求完成后的挂接结果，不表示装备对象的所有权发生转移。</summary>
    public enum EquipState
    {
        /// <summary>装备通知完成后，本次挂接仍有效且未请求释放。</summary>
        Success = 0,
        /// <summary>宿主拒绝，或本次挂接在生命周期回调中被取消。</summary>
        CannotEquip = 1,
        /// <summary>实例已挂接、已有穿戴者，或目标宿主列表中已包含同一引用。</summary>
        AlreadyEquipped = 2
    }

    /// <summary>单件装备。定义只读共享；实例状态由实现类维护，归还后不得继续使用旧引用。</summary>
    /// <remarks>管理器只为自己创建的对象调用加载和卸载钩子。直接挂接的外部对象由提供者保活并最终释放。</remarks>
    public interface IEquipment
    {
        /// <summary>当前穿戴者，由管理器设置和清除；实现方应保留管理器写入的关联。</summary>
        IEquippable Equipper
        {
            get; set;
        }
        /// <summary>共享装备定义，不用于存放本实例的耐久、冷却等可变业务状态。</summary>
        EquipmentConfigData EquipmentData
        {
            get; set;
        }
        /// <summary>自有实例每次取得后初始化，此时穿戴者为空且共享定义已赋值。Prefab 的 Awake 或 OnEnable 可能更早执行。</summary>
        void OnLoaded();
        /// <summary>自有实例归还前、清空共享定义前清理本次状态。OnLoaded 抛错时也会尝试调用，须能处理部分初始化。</summary>
        void OnUnloaded();
        /// <summary>实例已加入列表并设置穿戴者后调用，在此应用装备效果。抛错或重入卸下时仍会尝试调用 OnUnequip。</summary>
        void OnEquip();
        /// <summary>实例已从列表移除、尚未清空穿戴者时调用。实现方应撤销已施加的效果，不能假定 OnEquip 已正常结束。</summary>
        void OnUnequip();
    }
}
