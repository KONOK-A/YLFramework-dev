using System;
using System.Collections.Generic;
using UnityEngine;
using YLFramework.Singletons;

namespace YLFramework.Pooling
{
    /// <summary>按字符串键缓存场景实例的主线程单例，空池分配返回 null，不自动加载或创建对象。</summary>
    /// <remarks>
    /// 缓存跟随 DontDestroyOnLoad 宿主，不接管预制体或 AssetBundle 的资产引用。
    /// 创建缓存桶时，层级回调如果通过 InitOneGoData 或 Recycle 再次请求创建同名桶，会抛出 <see cref="InvalidOperationException"/>。
    /// </remarks>
    [MonoSingletonPath("YLFramework/Pool/GameObjectPool")]
    public class GameObjectPool : MonoBehaviour, ISingleton
    {
        /// <summary>按需取得场景实例缓存宿主。无缓存且处于非播放模式或退出阶段时返回 null。</summary>
        public static GameObjectPool Instance => MonoSingletonProperty<GameObjectPool>.Instance;

        private readonly Dictionary<string, GameObjectPoolData> _pools = new();
        // 键存在表示桶正在创建。层级回调中的 Clear 会将值置为 true，阻止登记已取消的桶。
        private readonly Dictionary<string, bool> _creationCancelledByKey = new();
        private readonly object _identity = new();
        private static readonly List<WeakReference<GameObjectPool>> _sessionHosts = new();
        private SafeObjectPool<GameObjectPoolData> _dataPool;
        private GameObjectPoolData _creationRoot;
        private bool _isDestroyed;
        private bool _isResetting;

        /// <summary>登记会话重置入口，清理禁用 Domain Reload 时可能保留的宿主缓存。</summary>
        static GameObjectPool()
        {
            SingletonSessionState.RegisterSessionReset(ResetHosts);
        }

        /// <summary>逐个关闭仍存活宿主的旧桶并汇总异常，随后允许宿主重新取得本轮 Data 池。</summary>
        private static void ResetHosts()
        {
            List<Exception> errors = null;
            for (var i = _sessionHosts.Count - 1; i >= 0; i--)
            {
                if (!_sessionHosts[i].TryGetTarget(out var host) || !host)
                {
                    _sessionHosts.RemoveAt(i);
                    continue;
                }
                host._isResetting = true;
                try
                {
                    host.ClearAll();
                }
                catch (Exception error)
                {
                    (errors ??= new List<Exception>()).Add(error);
                }
                finally
                {
                    host._dataPool = null;
                    host._isResetting = false;
                }
            }
            if (errors != null)
            {
                throw new AggregateException(errors);
            }
        }

        /// <summary>保留单例初始化入口；宿主登记与跨场景保留由 Awake 完成。</summary>
        public void OnSingletonInit()
        {
        }

        /// <summary>保留宿主根层级并登记弱引用，使会话重置可找到直接创建或被单例接纳的宿主。</summary>
        private void Awake()
        {
            // 路径根被预先建立或宿主被直接收养时，也保证缓存跨场景存活。
            DontDestroyOnLoad(transform.root.gameObject);
            _sessionHosts.Add(new WeakReference<GameObjectPool>(this));
        }

        /// <summary>禁止再创建桶，关闭当前缓存，并在清理失败时仍通知单例入口宿主已销毁。</summary>
        private void OnDestroy()
        {
            _isDestroyed = true;
            try
            {
                ClearAll();
            }
            finally
            {
                MonoSingletonProperty<GameObjectPool>.NotifyDestroyed(this);
            }
        }

        /// <summary>阻止已销毁或会话重置中的宿主继续创建桶或借出对象。</summary>
        private void ThrowIfDestroyed()
        {
            if (_isDestroyed || _isResetting || !this)
            {
                throw new ObjectDisposedException(nameof(GameObjectPool));
            }
        }

        /// <summary>在修改桶之前校验名称、容量以及可被该容量容纳的非负预热目标。</summary>
        private static void ValidateInitialization(string key, int capacity, int target)
        {
            GameObjectPoolData.ValidateKey(key);
            GameObjectPoolData.ValidateCapacity(capacity);
            if (target < 0 || (capacity >= 0 && target > capacity))
            {
                throw new ArgumentOutOfRangeException(nameof(target));
            }
        }

        /// <summary>校验场景实例与稳定归属，并排除宿主自身及祖先，避免归还时破坏缓存层级。</summary>
        private void ValidateInput(string key, GameObject obj)
        {
            GameObjectPoolData.ValidateInstance(obj);
            GameObjectPoolData.ValidateOwner(obj, _identity, key);
            if (this && transform.IsChildOf(obj.transform))
            {
                throw new ArgumentException("不能将池宿主或其祖先归还到对象池。", nameof(obj));
            }
        }

        /// <summary>复用有效桶或从 Data 池借用并初始化新桶；同 key 重入或创建中被清理时不发布该桶。</summary>
        private GameObjectPoolData GetOrCreate(string key, int capacity = -1)
        {
            ThrowIfDestroyed();
            if (_creationCancelledByKey.ContainsKey(key))
            {
                throw new InvalidOperationException("不能在层级回调中重入创建同一 key 的桶。");
            }

            if (_pools.TryGetValue(key, out var data))
            {
                if (data.IsLive(data.CurrentLifetime))
                {
                    return data;
                }

                _pools.Remove(key);
                _dataPool.Recycle(data);
            }
            var owner = _dataPool ??= SafeObjectPool<GameObjectPoolData>.Instance;
            _creationCancelledByKey.Add(key, false);
            data = null;
            try
            {
                data = owner.Allocate();
                data.CacheOwner = owner;
                data.Init(key, transform, capacity, _identity);
                ThrowIfDestroyed();
                if (_creationCancelledByKey[key])
                {
                    throw new ObjectDisposedException(nameof(GameObjectPoolData));
                }

                _pools.Add(key, data);
                return data;
            }
            catch (Exception error)
            {
                if (data != null)
                {
                    try
                    {
                        owner.Discard(data);
                    }
                    catch (Exception cleanup)
                    {
                        throw new AggregateException(error, cleanup);
                    }
                }

                throw;
            }
            finally
            {
                _creationCancelledByKey.Remove(key);
            }
        }

        /// <summary>
        /// 设置空闲容量并按目标空闲数量补齐；-1 无限，0 禁缓存。非法输入在修改桶之前抛错。
        /// Prefab 仅在本次调用中使用，不保留资产引用；预热在失活根下创建。
        /// </summary>
        /// <param name="keyName">非空的稳定桶名称。</param>
        /// <param name="maxCapacity">空闲实例上限，-1 表示不限，不能小于 -1。</param>
        /// <param name="prefab">本次补齐使用的克隆源；defaultQuantity 为正时必须提供。</param>
        /// <param name="defaultQuantity">目标空闲总数，不是新增数量；必须非负且不超过有限容量。</param>
        /// <exception cref="ArgumentException">桶名称为 null 或空字符串。</exception>
        /// <exception cref="ArgumentOutOfRangeException">容量小于 -1、目标为负或目标超过有限容量。</exception>
        /// <exception cref="ArgumentNullException">需要预热但未提供有效克隆源。</exception>
        /// <exception cref="ObjectDisposedException">宿主已销毁、正在重置，或初始化期间桶已关闭。</exception>
        public void InitOneGoData(string keyName, int maxCapacity = -1, GameObject prefab = null, int defaultQuantity = 0)
        {
            ValidateInitialization(keyName, maxCapacity, defaultQuantity);
            if (defaultQuantity > 0 && !prefab)
            {
                throw new ArgumentNullException(nameof(prefab));
            }

            var data = GetOrCreate(keyName, maxCapacity);
            data.MaxCapacity = maxCapacity;
            if (defaultQuantity > 0)
            {
                data.Prewarm(prefab, defaultQuantity);
            }
        }

        /// <summary>以调用时的预制体名称选择桶并设置容量。同名来源共用一个桶，实例借出后改名不改变归属。</summary>
        /// <param name="prefab">克隆源及桶名称来源，不能为 null 或已销毁对象。</param>
        /// <param name="maxCapacity">空闲实例上限，-1 表示不限，0 禁止缓存。</param>
        /// <param name="defaultQuantity">目标空闲总数，必须非负且不超过有限容量。</param>
        /// <exception cref="ArgumentNullException">克隆源为空或已销毁。</exception>
        /// <exception cref="ArgumentException">克隆源名称为空。</exception>
        /// <exception cref="ArgumentOutOfRangeException">容量小于 -1、目标为负或目标超过有限容量。</exception>
        /// <exception cref="ObjectDisposedException">宿主已销毁、正在重置，或初始化期间桶已关闭。</exception>
        public void InitOneGoData(GameObject prefab, int maxCapacity = -1, int defaultQuantity = 0)
        {
            if (!prefab)
            {
                throw new ArgumentNullException(nameof(prefab));
            }

            InitOneGoData(prefab.name, maxCapacity, prefab, defaultQuantity);
        }

        /// <summary>以数组长度为目标空闲总数，用传入的场景实例补齐指定缓存。</summary>
        /// <param name="keyName">标识同一组实例的非空名称。</param>
        /// <param name="maxCapacity">空闲实例上限。-1 表示不限，有限容量不得小于数组长度。</param>
        /// <param name="gameObjects">本组借出或尚未登记的场景实例。null 按空数组处理。</param>
        /// <remarks>
        /// 已有缓存计入目标。空引用、已销毁对象和重复项都计入数组长度，但不会补入额外实例。
        /// 已缓存的实例不重复入队，超过目标的有效归还对象会被销毁。
        /// <para>先校验参数及归属，再修改缓存和输入。生命周期回调出错时，已完成的操作不会成批回滚。</para>
        /// </remarks>
        /// <exception cref="ArgumentException">名称为空，或输入包含资产、缓存根、宿主及其祖先等不能归还的对象。</exception>
        /// <exception cref="ArgumentOutOfRangeException">容量小于 -1，或有限容量小于数组长度。</exception>
        /// <exception cref="InvalidOperationException">实例已归属其他宿主或其他键，或创建缓存时重入创建同名缓存。</exception>
        /// <exception cref="ObjectDisposedException">宿主已销毁、正在重置，或初始化期间桶已关闭。</exception>
        public void InitOneGoData(string keyName, int maxCapacity, GameObject[] gameObjects)
        {
            GameObjectPoolData.ValidateKey(keyName);
            GameObjectPoolData.ValidateCapacity(maxCapacity);
            var unique = new List<GameObject>();
            var seen = new HashSet<GameObject>();
            if (gameObjects != null)
            {
                foreach (var obj in gameObjects)
                {
                    if (!obj || !seen.Add(obj))
                    {
                        continue;
                    }

                    ValidateInput(keyName, obj);
                    unique.Add(obj);
                }
            }
            var target = gameObjects?.Length ?? 0;
            ValidateInitialization(keyName, maxCapacity, target);
            var data = GetOrCreate(keyName, maxCapacity);
            var lifetime = data.CurrentLifetime;
            data.MaxCapacity = maxCapacity;
            foreach (var obj in unique)
            {
                if (!data.IsLive(lifetime))
                {
                    throw new ObjectDisposedException(nameof(GameObjectPoolData));
                }
                // 名称仅供层级识别；实例路由由不可变归属决定。
                if (obj)
                {
                    obj.name = keyName;
                }

                data.Recycle(obj, target, lifetime);
            }
        }

        /// <summary>用已有实例初始化无限容量桶；显式数组入口避免与 Prefab 可选参数重载歧义。</summary>
        /// <param name="keyName">非空的稳定桶名称。</param>
        /// <param name="gameObjects">用来补齐的场景实例。数组长度为目标空闲总数，null 按空数组处理，超出目标的有效独占输入会被销毁。</param>
        /// <exception cref="ArgumentException">名称为空，或输入包含无法接纳的场景对象或资产。</exception>
        /// <exception cref="InvalidOperationException">实例已归属其他宿主或其他键。</exception>
        /// <exception cref="ObjectDisposedException">宿主已销毁、正在重置，或初始化期间桶已关闭。</exception>
        public void InitOneGoData(string keyName, GameObject[] gameObjects) => InitOneGoData(keyName, -1, gameObjects);

        /// <summary>从指定桶取得，空桶返回 null；parent 为 null 时回到当前活动场景。</summary>
        /// <param name="keyName">非空的稳定桶名称。</param>
        /// <param name="parent">借出后的父节点，不能位于任何缓存根层级内。</param>
        /// <returns>已完成层级设置的借出实例；桶不存在或无可交付实例时为 null。</returns>
        /// <exception cref="ArgumentException">桶名称为空，或尝试借出时目标位于缓存层级内或活动场景无效。</exception>
        /// <exception cref="ObjectDisposedException">宿主已销毁或正在重置。</exception>
        public GameObject Allocate(string keyName, Transform parent = null)
        {
            GameObjectPoolData.ValidateKey(keyName);
            ThrowIfDestroyed();
            return _pools.TryGetValue(keyName, out var data) ? data.Allocate(parent) : null;
        }

        // 从非激活层级创建，调用方可以在首次 Awake 和 OnEnable 之前接管原始层级。
        internal GameObject InstantiateInactive(GameObject prefab)
        {
            ThrowIfDestroyed();
            if (!prefab.activeSelf)
            {
                return Instantiate(prefab);
            }

            // 只有活动模板需要暂存。所有模板共享一个非激活根，实际归还时才为来源创建缓存桶。
            _creationRoot ??= new GameObjectPoolData();
            if (!_creationRoot.RootTransform)
            {
                _creationRoot.OnRecycle();
                _creationRoot.Init("Inactive Prefabs", transform, 0);
            }

            var instance = Instantiate(prefab, _creationRoot.RootTransform, false);
            instance.SetActive(false);
            return instance;
        }

        /// <summary>按稳定归属归还；首次接纳未登记实例时才使用对象名称作为 key。</summary>
        /// <param name="go">待交给池的场景实例。忽略 null 或已销毁对象。归还后停止使用，即使容量不足而未缓存。</param>
        /// <exception cref="ArgumentException">首次接纳时名称为空，或输入不是可归还的场景实例。</exception>
        /// <exception cref="InvalidOperationException">已登记的实例属于另一个宿主。</exception>
        public void Recycle(GameObject go)
        {
            if (!go)
            {
                return;
            }

            Recycle(GameObjectPoolData.TryGetLifetime(go, out var lifetime) ? lifetime.Key : go.name, go);
        }

        /// <summary>按名称归还本组借出的实例，也可接收未登记的场景实例。</summary>
        /// <param name="keyName">非空的桶名称；已登记实例必须与原归属一致。</param>
        /// <param name="obj">待归还的场景实例，null 或已销毁对象返回 false。</param>
        /// <returns>进入空闲缓存时为 true。重复归还、借还过程中重入或未能缓存时为 false。</returns>
        /// <remarks>满池或原缓存已关闭时会销毁归还的实例，即使返回 false 也不要继续使用。
        /// 不要保留并再次归还旧引用，它无法区分同一实例的多次借用。</remarks>
        /// <exception cref="ArgumentException">名称为空，或输入不是可归还的场景实例。</exception>
        /// <exception cref="InvalidOperationException">实例已归属其他宿主或其他键，或创建缓存时重入创建同名缓存。</exception>
        /// <exception cref="ObjectDisposedException">需访问宿主时宿主已销毁或正在重置，或创建缓存期间该缓存被关闭。</exception>
        public bool Recycle(string keyName, GameObject obj)
        {
            GameObjectPoolData.ValidateKey(keyName);
            if (!obj)
            {
                return false;
            }

            ValidateInput(keyName, obj);
            if (GameObjectPoolData.TryGetLifetime(obj, out var lifetime) && lifetime.IsClosed)
            {
                return GameObjectPoolData.ReturnToClosedLifetime(obj);
            }

            return GetOrCreate(keyName).Recycle(obj);
        }

        /// <summary>存活的空闲实例数量；查询不创建桶或宿主。</summary>
        /// <param name="keyName">要查询的非空桶名称。</param>
        /// <returns>剔除已销毁实例后的空闲数量，桶不存在时返回 0。</returns>
        /// <exception cref="ArgumentException">桶名称为 null 或空字符串。</exception>
        public int GetCachedCount(string keyName)
        {
            GameObjectPoolData.ValidateKey(keyName);
            return _pools.TryGetValue(keyName, out var data) ? data.Count : 0;
        }

        /// <summary>先摘桶，再销毁空闲实例与缓存节点；借出对象保留，晚归还时退休。</summary>
        /// <param name="keyName">要清理的非空桶名称。若桶仍在创建则阻止本次创建完成。</param>
        /// <exception cref="ArgumentException">桶名称为 null 或空字符串。</exception>
        public void Clear(string keyName)
        {
            GameObjectPoolData.ValidateKey(keyName);
            if (_creationCancelledByKey.ContainsKey(keyName))
            {
                _creationCancelledByKey[keyName] = true;
            }

            if (!_pools.TryGetValue(keyName, out var data))
            {
                return;
            }

            _pools.Remove(keyName);
            _dataPool.Recycle(data);
        }

        /// <summary>摘除所有当前桶再逐项关闭；回调新建的桶保留，宿主销毁时禁止新建。</summary>
        /// <exception cref="AggregateException">关闭一个或多个已登记桶失败，全部尝试后汇总。</exception>
        public void ClearAll()
        {
            foreach (var key in new List<string>(_creationCancelledByKey.Keys))
            {
                _creationCancelledByKey[key] = true;
            }

            _creationRoot?.OnRecycle();
            if (_pools.Count == 0)
            {
                return;
            }

            var snapshot = new List<GameObjectPoolData>(_pools.Values);
            _pools.Clear();
            List<Exception> errors = null;
            foreach (var data in snapshot)
            {
                try
                {
                    _dataPool.Recycle(data);
                }
                catch (Exception error)
                {
                    (errors ??= new List<Exception>()).Add(error);
                }
            }
            if (errors != null)
            {
                throw new AggregateException(errors);
            }
        }
    }
}
