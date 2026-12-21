
using UnityEngine;

namespace YLFramework.StateMachine
{
    /// <summary>由节点反射创建并驱动的普通 C# 状态脚本基类。</summary>
    /// <remarks>派生类须提供公开无参构造函数，构造时尚未注入宿主和共享数据。基类各回调为空，重写时无需调用基类。
    /// 节点重新进入会复用脚本实例，应在每次退出时解除本轮订阅。</remarks>
    public abstract class FsmState
    {

        #region 字段
        /// <summary>
        /// 驱动当前实例的组件，在脚本构造完成后、首次回调前赋值。
        /// </summary>
        public FsmController Controller;

        /// <summary>
        /// 此脚本所属的运行时节点；并非整个控制器唯一的当前状态。
        /// </summary>
        public FsmStateNode CurrentStateInfo;

        /// <summary>
        /// 节点创建时从控制器取得的共享数据引用，后续修改控制器属性不会自动重新绑定。
        /// </summary>
        public object UserData;

        /// <summary>
        /// 最近一次同父层切换记录的来源状态名，首次进入时可能为空。
        /// </summary>
        public string LastState;

        /// <summary>在 <see cref="OnExit"/> 中读取本次过渡的目标状态名，显式自环时为当前状态名。</summary>
        /// <remarks>关闭时没有目标，退出脚本收到空字符串。每次进入节点前也会清空此值。</remarks>
        public string NextState;

        #endregion


        #region 属性

        /// <summary>取得宿主组件的 Transform；控制器不存在时返回 null。</summary>
        public Transform Transform => Controller != null ? Controller.transform : null;

        #endregion

        #region 方法

        /// <summary>
        /// 同一运行节点中的每条脚本绑定各自最多调用一次，在首次执行该脚本的 OnEnter 前调用。
        /// </summary>
        /// <remarks>调用前即记录已创建；回调抛错或重入都不会撤销记录，尚未轮到的脚本留待下次进入。</remarks>
        public virtual void OnCreate()
        {

        }

        /// <summary>
        /// 每次进入此节点时按脚本配置顺序调用；前序回调使节点退出或重新进入时中断旧轮次。
        /// </summary>
        public virtual void OnEnter()
        {

        }

        /// <summary>退出节点时按绑定顺序清理已调用过 OnCreate 的脚本，即使本轮 OnEnter 尚未开始。</summary>
        /// <remarks>在 OnCreate 或 OnEnter 中同步切换状态时，退出可先于该回调返回。若退出抛错，仍尝试其余脚本的退出，再传播首个异常。</remarks>
        public virtual void OnExit()
        {
        }

        /// <summary>
        /// 宿主 Update 阶段向仍在运行的节点转发逻辑更新；并非 Unity 自动调用此普通对象。
        /// </summary>
        public virtual void OnUpdate()
        {
        }

        /// <summary>
        /// 宿主 FixedUpdate 阶段向仍在运行的节点转发固定步长逻辑更新。
        /// </summary>
        public virtual void OnFixedUpdate()
        {
        }

        /// <summary>
        /// 宿主 LateUpdate 阶段向仍在运行的节点转发后置逻辑更新。
        /// </summary>
        public virtual void OnLateUpdate()
        {
        }
        #endregion
    }

}
