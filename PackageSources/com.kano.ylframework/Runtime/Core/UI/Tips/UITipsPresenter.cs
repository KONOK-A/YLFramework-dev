using System;
using System.Collections.Generic;
using UnityEngine;
using YLFramework.Pooling;

namespace YLFramework.Core
{
    /// <summary>管理当前根的短提示实例池。每次展示由调用方指定的 Module 挂接，停用或销毁时结束活动提示。</summary>
    public sealed class UITipsPresenter : MonoBehaviour
    {
        [SerializeField] private GameObject uiTipItemPrefab;
        [SerializeField] private RectTransform leftTopTipRoot;
        [SerializeField] private RectTransform leftDownTipRoot;
        [SerializeField] private RectTransform rightTopTipRoot;
        [SerializeField] private RectTransform rightDownTipRoot;
        [SerializeField] private RectTransform middleTipRoot;
        [SerializeField] private Transform uiTipItemPool;
        private ObjectPool<UITipsItem> _pool;
        private readonly Dictionary<UITipsItem, UITipHandle> _activeTips = new Dictionary<UITipsItem, UITipHandle>();
        private bool _isEnding;
        private bool _isCleanupRunning;
        /// <summary>当前仍登记在本 Presenter 的提示借用数，不等于实际可见数。</summary>
        public int ActiveCount => _activeTips.Count;

        /// <summary>从池取得提示并由指定 Module 挂载，使用 unscaled 时间；零时长在本调用内完成。</summary>
        /// <remarks>必须预先绑定提示 Prefab、对应位置和池容器；完成回调在归还或丢弃借用后调用，异常可向外传播。</remarks>
        /// <param name="owner">接受本次提示会话的启动中或运行中模块。</param>
        /// <param name="content">交给提示文本组件显示的内容。</param>
        /// <param name="position">使用已配置的容器，默认居中。</param>
        /// <param name="duration">不受时间缩放影响的持续秒数，默认 2 秒。0 表示在返回前完成。</param>
        /// <param name="fade">为 true 时在时长的首尾各四分之一淡入、淡出。</param>
        /// <param name="textColor">覆盖本次文字颜色，null 沿用模板颜色。</param>
        /// <param name="sprite">借用的背景图，未传入或已销毁时使用模板背景。</param>
        /// <param name="completed">本次结束时同步通知，可能早于 Show 返回。回调中通过句柄读取结果，组件可能已被复用。</param>
        /// <returns>本次展示的句柄。需要提前结束时调用 Dispose。</returns>
        /// <exception cref="ArgumentNullException">模块为 null。</exception>
        /// <exception cref="ArgumentOutOfRangeException">位置无效，或时长为负数、NaN 或无穷大。</exception>
        /// <exception cref="InvalidOperationException">模块或宿主不可用，或提示模板、位置、池容器等绑定不完整。</exception>
        public UITipHandle Show(Module owner, string content, UITipPos position = UITipPos.Middle, float duration = 2,
            bool fade = true, Color? textColor = null, Sprite sprite = null, Action<UITipHandle> completed = null)
        {
            ViewManager.EnsureOwner(owner);
            if (_isEnding || !isActiveAndEnabled)
            {
                throw new InvalidOperationException("Tips host is not active.");
            }

            if (float.IsNaN(duration) || float.IsInfinity(duration) || duration < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(duration));
            }

            var parent = position switch
            {
                UITipPos.Middle => middleTipRoot,
                UITipPos.LeftTop => leftTopTipRoot,
                UITipPos.LeftDown => leftDownTipRoot,
                UITipPos.RightTop => rightTopTipRoot,
                UITipPos.RightDown => rightDownTipRoot,
                _ => throw new ArgumentOutOfRangeException(nameof(position))
            };
            if (!parent || !uiTipItemPool || !uiTipItemPrefab)
            {
                throw new InvalidOperationException("Tips prefab, position and pool root must be configured.");
            }

            if (_pool == null)
            {
                _pool = new ObjectPool<UITipsItem>(() =>
                {
                    var instance = Instantiate(uiTipItemPrefab, uiTipItemPool);
                    instance.SetActive(false);
                    var item = instance.GetComponent<UITipsItem>();
                    if (item)
                    {
                        return item;
                    }

                    Destroy(instance);
                    throw new InvalidOperationException("Tips prefab has no formal UITipsItem.");
                }, reset: item =>
                {
                    if (item)
                    {
                        item.transform.SetParent(uiTipItemPool, false);
                    }
                },
                    onDiscard: item =>
                    {
                        if (item)
                        {
                            Destroy(item.gameObject);
                        }
                    });
            }

            var tip = _pool.Allocate();
            while (!ReferenceEquals(tip, null) && !tip)
            {
                _pool.Discard(tip);
                tip = _pool.Allocate();
            }
            var handle = new UITipHandle(tip, completed);
            _activeTips.Add(tip, handle);
            try
            {
                tip.transform.SetParent(parent, false);
                if (!tip || handle.IsDone)
                {
                    throw new InvalidOperationException("Tips host ended before the item was attached.");
                }

                owner.AttachPanel(tip, new UITipArgs(this, handle, content, duration, fade, textColor, sprite));
                if (!handle.IsDone && _isEnding)
                {
                    handle.Finish(UITipResult.HostEnded);
                }
                else if (!handle.IsDone && tip && ReferenceEquals(tip.Session, handle.Session))
                {
                    tip.gameObject.SetActive(true);
                    if (duration == 0)
                    {
                        handle.Finish(UITipResult.Completed);
                    }
                }

                return handle;
            }
            catch
            {
                // 初始化回滚不派发 OnClosed；业务通知抛错后已归还的项不能被旧 catch 再次丢弃。
                if (_activeTips.TryGetValue(tip, out var current) && ReferenceEquals(current, handle))
                {
                    _activeTips.Remove(tip);
                    handle.End();
                    handle.Callback = null;
                    try
                    {
                        _pool.Discard(tip);
                    }
                    finally
                    {
                        CompleteEnd();
                    }
                }
                throw;
            }
        }

        /// <summary>仅接收仍匹配的原借用，先归还或丢弃物理项，再通知该句柄的回调。</summary>
        internal void Return(UITipsItem tip, UITipHandle handle)
        {
            if (handle == null || !_activeTips.TryGetValue(tip, out var current) || !ReferenceEquals(current, handle))
            {
                return;
            }

            _activeTips.Remove(tip);
            try
            {
                if (tip && !_isEnding)
                {
                    _pool.Recycle(tip);
                }
                else
                {
                    _pool.Discard(tip);
                }
            }
            finally
            {
                try
                {
                    handle.Notify();
                }
                finally
                {
                    CompleteEnd();
                }
            }
        }

        /// <summary>Presenter 停用时结束活动提示，不让它们继续占用会话或池借用。</summary>
        private void OnDisable() => End();
        /// <summary>Presenter 销毁时补走结束入口，重复生命周期通知由结束标记拦住。</summary>
        private void OnDestroy() => End();
        /// <summary>允许清理完成后的宿主再次显示提示，不在尚未结束的清理栈中重新开放。</summary>
        private void OnEnable()
        {
            if (!_isCleanupRunning && _activeTips.Count == 0)
            {
                _isEnding = false;
            }
        }
        /// <summary>逐一结束活动提示并处理未归还借用，再释放池；单个提示的清理错误汇总后报告。</summary>
        private void End()
        {
            if (_isEnding)
            {
                return;
            }

            _isEnding = true;
            _isCleanupRunning = true;
            var errors = new List<Exception>();
            foreach (var handle in new List<UITipHandle>(_activeTips.Values))
            {
                var tip = handle.Item;
                if (tip.IsRemoving || tip.IsInitializing || tip.IsAttaching || (handle.IsDone && tip.AwaitsReturn(handle)))
                {
                    // 加载、移除或全局 ViewRemoved 仍在栈上，原调用会继续归还借用。
                    continue;
                }

                try
                {
                    handle.Finish(UITipResult.HostEnded);
                }
                catch (Exception error)
                {
                    errors.Add(error);
                }

                try
                {
                    // 无会话或项已失效时，由宿主兜底丢弃原借用。
                    if (_activeTips.TryGetValue(tip, out var current) && ReferenceEquals(current, handle))
                    {
                        handle.End();
                        if (handle.Session == null)
                        {
                            handle.Callback = null;
                        }

                        Return(tip, handle);
                    }
                }
                catch (Exception error)
                {
                    errors.Add(error);
                }
            }
            _isCleanupRunning = false;
            try
            {
                CompleteEnd();
            }
            catch (Exception error)
            {
                errors.Add(error);
            }

            if (errors.Count != 0)
            {
                Debug.LogException(new AggregateException("Tips host cleanup failed.", errors));
            }
        }

        /// <summary>最后一个活动借用完成清理才关闭池，可在宿主已重新启用时恢复入口。</summary>
        private void CompleteEnd()
        {
            if (!_isEnding || _isCleanupRunning || _activeTips.Count != 0)
            {
                return;
            }

            var pool = _pool;
            _pool = null;
            try
            {
                pool?.Dispose();
            }
            finally
            {
                if (this && isActiveAndEnabled)
                {
                    _isEnding = false;
                }
            }
        }
    }
}
