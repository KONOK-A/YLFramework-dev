using System;
using UnityEngine;
using YLFramework.Resource;

namespace YLFramework.DataAssets
{
    /// <summary>为每种具体配置提供一个显式加载的共享实例，不自动创建或登记到根名称表。</summary>
    /// <typeparam name="T">以自身类型封闭此基类的配置资产类型。</typeparam>
    /// <remarks>在主线程调用 LoadAsync，借读结束后由发起方释放句柄或调用 Release。</remarks>
    public class SingletonScriptableObjectConfigs<T> : ScriptableObject where T : SingletonScriptableObjectConfigs<T>
    {
        private static ScriptableObjectAsset<T> _current;
        /// <summary>借读显式加载且租约仍有效的配置；未加载或已释放时为空，不自动加载或创建。</summary>
        public static T Instance => _current != null && _current.IsValid ? _current.Asset : null;

        /// <summary>启动本类型唯一的加载，失败或失效的旧句柄会先释放。</summary>
        /// <param name="resource">负责取得独立租约的资源系统。</param>
        /// <param name="address">配置资产的精确地址。</param>
        /// <returns>用于等待、检查错误并结束本次借用的句柄，成功后可通过 Instance 借读。</returns>
        /// <exception cref="ArgumentNullException">资源系统为 null。</exception>
        /// <exception cref="ResourceException">地址未初始化。</exception>
        /// <exception cref="InvalidOperationException">已有有效或在途的加载、本域正在清理或不在主线程。</exception>
        public static ScriptableObjectAsset<T> LoadAsync(ResourceSystem resource, ResourceAddress address)
        {
            if (_current != null && !_current.IsDisposed && (!_current.IsDone || _current.IsValid))
            {
                throw new InvalidOperationException($"Singleton DataAssets '{typeof(T).FullName}' is already loading or loaded. Release it first.");
            }

            _current?.Dispose();
            var next = new ScriptableObjectAsset<T>();
            // 在启动请求前发布占位句柄，允许同步完成或重入释放。旧回调只可清除自己对应的实例。
            _current = next;
            try
            {
                next.Start(resource, address, onReleased: () =>
                {
                    if (ReferenceEquals(_current, next))
                    {
                        _current = null;
                    }
                });
            }
            catch
            {
                if (ReferenceEquals(_current, next))
                {
                    _current = null;
                }

                throw;
            }
            return next;
        }

        /// <summary>清除当前单例入口并释放其加载句柄，不关闭资源系统。</summary>
        public static void Release()
        {
            var owned = _current;
            _current = null;
            owned?.Dispose();
        }
    }
}
