namespace YLFramework.Events
{
    /// <summary>
    /// <see cref="IUnregisterList"/> 的扩展：批量收集与统一注销。
    /// </summary>
    public static class RegisterListExtension
    {
        /// <summary>
        /// 把一个注销句柄加入集合。
        /// </summary>
        /// <param name="self">要加入的注销句柄。</param>
        /// <param name="owner">目标集合。</param>
        public static void AddToUnregisterList(this IUnregister self, IUnregisterList owner)
        {
            owner.UnregisterList.Add(self);
        }

        /// <summary>
        /// 摘出当前全部句柄再按顺序注销，回调中新加入的句柄留给下一轮。
        /// 若某个句柄抛异常，异常立即向上传播，本次快照中剩余句柄不再注销；
        /// 集合已被清空，不会在下次调用时重复注销旧句柄。
        /// </summary>
        /// <param name="self">目标集合。</param>
        public static void UnregisterAll(this IUnregisterList self)
        {
            var list = self.UnregisterList;
            if (list.Count == 0)
            {
                return;
            }

            var snapshot = SubscriptionCleanup.DetachAll(list);
            foreach (var subscription in snapshot)
            {
                subscription?.Unregister();
            }
        }

        /// <summary>
        /// 尝试注销本轮全部句柄，保留失败项及回调中新加入项，最后统一报告异常。
        /// 需要在某项失败后继续处理其他句柄时使用。
        /// </summary>
        /// <param name="self">持有待注销句柄的对象，列表必须可清空和重新添加。</param>
        /// <exception cref="System.AggregateException">多次注销失败。仅一次失败时抛出原异常。</exception>
        public static void UnregisterAllRetainingFailures(this IUnregisterList self)
        {
            SubscriptionCleanup.ReleaseAll(self.UnregisterList, token => token?.Unregister());
        }
    }
}
