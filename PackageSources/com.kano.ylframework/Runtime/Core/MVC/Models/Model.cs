using System;
using UnityEngine;
using YLFramework.Core.RoslynAnalyzers;

namespace YLFramework.Core
{

    /// <summary>由单个 Module 按具体类型与业务 ID 持有的数据对象，不随 View 关闭而退出。</summary>
    [ProtectedHierarchy(typeof(MonoBehaviour), typeof(View))]
    public abstract class Model
    {
        private long _id = -1;
        internal bool IsInitializing;
        internal bool IsExiting;
        [NonSerialized] internal object Registration;

        #region 属性

        /// <summary>同一具体类型下的业务 ID。-1 表示注册时自动分配，正常移除后保留分配结果。</summary>
        /// <exception cref="InvalidOperationException">试图改变仍在登记中的 ID。</exception>
        public long Id
        {
            get => _id;
            set
            {
                if (Module != null && value != _id)
                {
                    throw new InvalidOperationException("Cannot change the ID of a registered Model.");
                }

                _id = value;
            }
        }

        /// <summary>初始化及退出期间仍可访问的所属模块。尚未登记或已解除登记时为 null。</summary>
        public Module Module
        {
            get; internal set;
        }

        #endregion

        #region 方法


        /// <summary>每次登记时初始化一次。此时可查询自身，抛错会触发 OnExit 并撤销登记。基类实现为空。</summary>
        protected virtual void OnInit()
        {
        }

        /// <summary>正常移除或初始化失败时清理本次登记的状态。基类实现为空，抛错也会解除归属。</summary>
        protected virtual void OnExit()
        {
        }

        internal void InvokeInit() => OnInit();

        internal void InvokeExit() => OnExit();

        #endregion


    }

}
