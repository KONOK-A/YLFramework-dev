using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace YLFramework.Extensions
{

    /// <summary>
    /// 将另一个 Animator 的部分参数及当前层状态复制到目标 Animator，不更换动画控制器资源。
    /// </summary>
    public static class AnimatorExtensions
    {
        /// <summary>将源 Animator 的参数和各层当前状态同步到目标，再用 Time.deltaTime 推进目标一次。</summary>
        /// <param name="animator">接收参数和状态并立即执行一次 Update 的目标 Animator。</param>
        /// <param name="other">提供参数和状态的源 Animator。</param>
        /// <remarks>复制 Float、Int、Bool 参数，按目标层索引复制权重、当前状态和归一化时间。
        /// 双方的参数、层和状态需兼容。Trigger 和过渡进度不会复制。</remarks>
        public static void Sync(this Animator animator, Animator other)
        {
            foreach (var parameter in other.parameters)
            {
                int hash = parameter.nameHash;
                switch (parameter.type)
                {
                    case AnimatorControllerParameterType.Float:
                        animator.SetFloat(hash, other.GetFloat(hash));
                        break;
                    case AnimatorControllerParameterType.Int:
                        animator.SetInteger(hash, other.GetInteger(hash));
                        break;
                    case AnimatorControllerParameterType.Bool:
                        animator.SetBool(hash, other.GetBool(hash));
                        break;
                }
            }
            int layerCount = animator.layerCount;
            for (int i = 0; i < layerCount; i++)
            {
                animator.SetLayerWeight(i, other.GetLayerWeight(i));
                AnimatorStateInfo info = other.GetCurrentAnimatorStateInfo(i);
                animator.Play(info.fullPathHash, i, info.normalizedTime);
            }
            animator.Update(Time.deltaTime);
        }
    }
}
