using System;
using System.Collections;
using System.Collections.Generic;

namespace YLFramework.Tables
{
    /// <summary>为自定义数据表提供增删、清空、释放和枚举入口，实际存储与索引由子类维护。</summary>
    /// <typeparam name="TDataItem">表中数据项的类型。</typeparam>
    /// <remarks>
    /// <para>基类不接管数据项的生命周期。子类若负责释放数据项，应单独说明所有权。</para>
    /// <para>各钩子同步执行，异常直接传播。写入次序、索引一致性和重入保护由子类负责，基类不回滚。</para>
    /// </remarks>
    public abstract class Table<TDataItem> : IEnumerable<TDataItem>, IDisposable
    {
        /// <summary>
        /// 添加数据项，转发到 <see cref="OnAdd"/>。
        /// 基类不校验 null、不去重，是否允许重复由子类存储决定。
        /// </summary>
        /// <param name="item">要添加的数据项。</param>
        public void Add(TDataItem item)
        {
            OnAdd(item);
        }

        /// <summary>
        /// 移除数据项，转发到 <see cref="OnRemove"/>。
        /// 不存在的项如何处理由子类决定，基类不做存在性校验。
        /// </summary>
        /// <param name="item">要移除的数据项。</param>
        public void Remove(TDataItem item)
        {
            OnRemove(item);
        }

        /// <summary>
        /// 清空表数据，转发到 <see cref="OnClear"/>。
        /// 基类不改变可用状态；子类应按清空后可复用的约定实现，与 <see cref="Dispose"/> 的释放职责区分。
        /// </summary>
        public void Clear()
        {
            OnClear();
        }

        /// <summary>
        /// 数据项数量。默认通过枚举统计，复杂度 O(n)；子类可用自有存储覆写为 O(1)。
        /// </summary>
        public virtual int Count
        {
            get
            {
                var count = 0;
                foreach (var _ in this)
                {
                    count++;
                }

                return count;
            }
        }

        /// <summary>添加时写入子类存储并同步更新相关索引。</summary>
        /// <param name="item">调用方提交的原始数据项，空值与重复项策略由子类决定。</param>
        protected abstract void OnAdd(TDataItem item);

        /// <summary>移除数据时同步更新索引，由子类决定如何处理缺失项。</summary>
        /// <param name="item">待移除的数据项。</param>
        protected abstract void OnRemove(TDataItem item);

        /// <summary>清空存储和关联索引，保持表可复用。例如可调用索引的 Clear 归还内部列表。</summary>
        protected abstract void OnClear();

        /// <summary>由子类提供数据项的枚举入口。</summary>
        /// <returns>遍历当前存储的枚举器，顺序及修改限制由具体存储决定。</returns>
        public abstract IEnumerator<TDataItem> GetEnumerator();

        /// <summary>将非泛型枚举入口转发到子类提供的泛型枚举器。</summary>
        IEnumerator IEnumerable.GetEnumerator()
        {
            return GetEnumerator();
        }

        /// <summary>调用派生类的 <see cref="OnDispose"/> 释放表，每次调用都会执行该钩子。</summary>
        /// <remarks>基类不记录释放状态，也不直接释放数据项。派生类应处理重复调用，并明确数据项的清理责任及释放后能否继续使用表。</remarks>
        public void Dispose()
        {
            OnDispose();
        }

        /// <summary>释放子类持有的存储和索引，每次 Dispose 都会调用，需自行处理重复释放。</summary>
        protected abstract void OnDispose();
    }
}
