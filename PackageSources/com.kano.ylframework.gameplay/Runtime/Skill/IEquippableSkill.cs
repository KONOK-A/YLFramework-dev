using System.Collections.Generic;
using YLFramework.Foundation;

namespace YLFramework.Skill
{
    /// <summary>由角色实现，向技能管理器提供装备记录和发起施放的许可。</summary>
    /// <remarks>宿主退出时调用 <see cref="SkillManager.CloseHost"/>。普通 C# 对象没有自动销毁通知。</remarks>
    public interface IEquippableSkill
    {

        /// <summary>宿主按技能 ID 保存的实例。预先初始化并始终返回同一字典，通过 SkillManager 增删。</summary>
        Dictionary<int, SkillBase> Skills
        {
            get;
        }


        /// <summary>读取技能的释放状态或尝试施放时，先向宿主查询许可。</summary>
        /// <returns>允许继续检查时为 true。返回 false 会跳过技能自身的条件和并行检查。</returns>
        bool CanRelease();

    }

}
