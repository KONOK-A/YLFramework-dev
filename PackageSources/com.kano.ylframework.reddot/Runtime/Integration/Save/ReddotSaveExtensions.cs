using System;
using System.Threading;
using System.Threading.Tasks;
using YLFramework.Save;

namespace YLFramework.RedDots
{
    /// <summary>用已有 <see cref="SaveStore"/> 读写红点已读快照，不切换槽位或修改运行时红点。</summary>
    /// <remarks>需安装 Save 选装包。业务在主线程显式导出或导入快照，本扩展只校验数据并读写存档，不创建或释放存储实例。</remarks>
    public static class ReddotSaveExtensions
    {
        /// <summary>读取并校验已读快照，保留缓存标记和备份来源，不修复主文件或写入默认值。</summary>
        /// <param name="store">已打开的存储实例。</param>
        /// <param name="name">不含扩展名的合法存档文件名。</param>
        /// <param name="slotId">已登记的槽号，省略时在调用开始时读取当前选择。</param>
        /// <param name="cancellationToken">排队及读盘前后的取消信号。</param>
        /// <returns>等待后得到通过校验的快照及来源。主备都缺失时状态为 Missing，值为 null。</returns>
        /// <remarks>缓存命中时仍会校验原实例。快照校验发生在存储读取后，失败不会触发第二次备份回退。</remarks>
        /// <exception cref="ArgumentNullException">存储实例为 null。</exception>
        /// <exception cref="ArgumentException">文件名无效。</exception>
        /// <exception cref="InvalidOperationException">未指定也未选中槽，或对象缓存类型不匹配。</exception>
        /// <exception cref="System.Collections.Generic.KeyNotFoundException">目标槽未登记。</exception>
        /// <exception cref="System.IO.InvalidDataException">存档损坏或快照结构无效。</exception>
        /// <exception cref="OperationCanceledException">等待或读取时观察到取消。</exception>
        public static async Task<SaveReadResult<ReddotReadSnapshot>> ReadReddotSnapshotAsync(this SaveStore store,
            string name, int? slotId = null, CancellationToken cancellationToken = default)
        {
            if (store == null)
            {
                throw new ArgumentNullException(nameof(store));
            }
            var result = await store.ReadObjectAsync<ReddotReadSnapshot>(name, slotId, cancellationToken).ConfigureAwait(false);
            if (result.Status != SaveReadStatus.Missing)
            {
                result.Value.Validate();
            }
            return result;
        }

        /// <summary>校验已导出的快照，在调用线程捕获 JSON，再按槽排队写入。</summary>
        /// <param name="store">已打开的存储实例。</param>
        /// <param name="value">要保存的快照原实例，成功后也由存储缓存此对象。</param>
        /// <param name="name">不含扩展名的合法存档文件名。</param>
        /// <param name="slotId">已登记的槽号，省略时使用排队前选中的槽。</param>
        /// <param name="cancellationToken">提交前可取消，提交后不再改报取消。</param>
        /// <returns>存档提交并更新缓存后完成的任务。快照校验、选择、预取消和序列化错误会在返回任务前抛出。</returns>
        /// <exception cref="ArgumentNullException">存储实例或快照为 null。</exception>
        /// <exception cref="System.IO.InvalidDataException">快照未通过校验。</exception>
        /// <exception cref="ArgumentException">文件名无效。</exception>
        /// <exception cref="InvalidOperationException">未指定也未选中槽。</exception>
        /// <exception cref="System.Collections.Generic.KeyNotFoundException">目标槽未登记。</exception>
        /// <exception cref="SaveRecoveryRequiredException">索引或对象需要先显式恢复。</exception>
        /// <exception cref="OperationCanceledException">提交前观察到取消。</exception>
        public static Task SaveReddotSnapshotAsync(this SaveStore store, ReddotReadSnapshot value,
            string name, int? slotId = null, CancellationToken cancellationToken = default)
        {
            if (store == null)
            {
                throw new ArgumentNullException(nameof(store));
            }
            if (value == null)
            {
                throw new ArgumentNullException(nameof(value));
            }
            value.Validate();
            return store.SaveObjectAsync(value, name, slotId, cancellationToken);
        }
    }
}
