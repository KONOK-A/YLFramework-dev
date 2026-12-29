using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using YLFramework.Events;
using YLFramework.Pooling;

namespace YLFramework.UI
{
    public sealed partial class UIList
    {
        private readonly Dictionary<int, UIListRow> _rows = new();
        private readonly List<int> _leaving = new();
        private readonly List<Button> _buttons = new();
        private ObjectPool<UIListRow> _pool;
        private uint? _displayedSourceVersion;
        private bool _isUpdating;
        private bool _pending;
        private int _firstDirty = int.MaxValue;
        private int _lastDirty = -1;

        private void RequestUpdate(int first, int last)
        {
            // 绘制或解绑可能同步修改集合，之前的下标区间已不再可靠。
            _firstDirty = _isUpdating ? 0 : Math.Min(first, _firstDirty);
            _lastDirty = _isUpdating ? int.MaxValue : Math.Max(last, _lastDirty);
            RequestLayout();
        }

        private void RequestLayout()
        {
            _pending = true;
            if (_isUpdating)
            {
                return;
            }

            List<Exception> errors = null;
            _isUpdating = true;
            try
            {
                while (_pending)
                {
                    _pending = false;
                    int first = _firstDirty;
                    int last = _lastDirty;
                    _firstDirty = int.MaxValue;
                    _lastDirty = -1;
                    var source = _source;
                    try
                    {
                        // 临时停用保留同源展示。显式换源时旧实例立即解绑，新源留到启用再绘制。
                        if (source == null || (!isActiveAndEnabled && _displayedSourceVersion != SourceVersion))
                        {
                            _displayedSourceVersion = SourceVersion;
                            _keys.Clear();
                            _indices.Clear();
                            ResetLayout();
                            RecycleOutside(0, 0, ref errors);
                        }
                        else if (isActiveAndEnabled)
                        {
                            UpdateLayout(first, last);
                            // 中断时新旧行可能并存。若此时停用，下一轮须连同未重绘的旧行一起回收。
                            _displayedSourceVersion = _lastDirty < 0 ? SourceVersion : null;
                        }
                    }
                    catch (Exception error)
                    {
                        (errors ??= new List<Exception>()).Add(error);
                        if (_source == source)
                        {
                            Clear();
                        }
                    }
                }
            }
            finally
            {
                _isUpdating = false;
                if (_isDestroyed)
                {
                    _pool?.Dispose();
                    _pool = null;
                }
            }
            SubscriptionCleanup.ThrowErrors(errors);
        }

        private UIListRow CreateRow()
        {
            var root = Instantiate(itemPrefab, content, false);
            var row = new UIListRow(this, root);
            CreatedCount++;
            root.anchorMin = Vector2.up;
            root.anchorMax = Vector2.up;
            root.pivot = Vector2.up;
            root.GetComponentsInChildren(true, _buttons);
            foreach (var button in _buttons)
            {
                var press = button.GetComponent<UIListPress>();
                if (!press)
                {
                    press = button.gameObject.AddComponent<UIListPress>();
                }
                press.Row = row;
            }
            _buttons.Clear();
            return row;
        }

        private static void ResetRow(UIListRow row)
        {
            row.Unbind();
            if (row.View)
            {
                row.View.gameObject.SetActive(false);
            }
        }

        private static void DestroyRow(UIListRow row)
        {
            if (row.View)
            {
                row.View.gameObject.SetActive(false);
                Destroy(row.View.gameObject);
            }
        }

        private static bool MustDiscard(UIListRow row)
        {
            if (row.PressCount > 0 || row.ReleasedFrame == Time.frameCount || !row.View)
            {
                return true;
            }

            // Button.OnPointerDown 会先同步派发 Select，之后才轮到同物体上的 UIListPress。
            // 派发期间不能重入设置焦点，换项时须阻止尚未记下的按压或导航传给新数据。
            var system = EventSystem.current;
            if (!system || !system.alreadySelecting)
            {
                return false;
            }
            var selected = system.currentSelectedGameObject;
            return selected && selected.transform.IsChildOf(row.View);
        }

        private void Release(int index, UIListRow row, bool discard)
        {
            _rows.Remove(index);
            ForgetFocus(row);
            if (discard)
            {
                _pool.Discard(row);
            }
            else
            {
                _pool.Recycle(row);
            }
        }

        private void RecycleOutside(int first, int end, ref List<Exception> errors)
        {
            _leaving.Clear();
            foreach (var pair in _rows)
            {
                if (pair.Key < first || pair.Key >= end)
                {
                    _leaving.Add(pair.Key);
                }
            }

            foreach (int index in _leaving)
            {
                try
                {
                    var leaving = _rows[index];
                    Release(index, leaving, MustDiscard(leaving));
                }
                catch (Exception error)
                {
                    (errors ??= new List<Exception>()).Add(error);
                }
            }
        }

        private static void ForgetFocus(UIListRow row)
        {
            var system = EventSystem.current;
            if (row.HitFrame == Time.frameCount || (system && system.alreadySelecting))
            {
                // 换绑只撤销此前的命中。同一帧重新发起的射线可正常选择新行。
                row.InvalidHitFrame = Time.frameCount;
            }
            if (!system || !row.View || system.alreadySelecting)
            {
                return;
            }
            var selected = system.currentSelectedGameObject;
            if (selected && selected.transform.IsChildOf(row.View))
            {
                system.SetSelectedGameObject(null);
            }
        }

        private void UpdateRows(int first, int end, int firstDirty, int lastDirty)
        {
            List<Exception> errors = null;
            RecycleOutside(first, end, ref errors);
            SubscriptionCleanup.ThrowErrors(errors);
            _pool ??= new ObjectPool<UIListRow>(CreateRow, reset: ResetRow, onDiscard: DestroyRow, maxPoolSize: -1);
            for (int index = first; index < end && _lastDirty < 0; index++)
            {
                bool dirty = index >= firstDirty && index <= lastDirty;
                if (_rows.TryGetValue(index, out var row))
                {
                    if (!dirty && row.IsCurrent && row.WasSelected == IsRowSelected(index))
                    {
                        Position(row.View, index);
                        continue;
                    }

                    if (!row.View || (dirty && MustDiscard(row)))
                    {
                        Release(index, row, discard: true);
                        row = null;
                    }
                    else
                    {
                        if (dirty)
                        {
                            ForgetFocus(row);
                        }
                        try
                        {
                            row.Unbind();
                        }
                        catch
                        {
                            // 仍在借用中的实例重绑失败时也必须永久淘汰。解绑动作已分离，不会重试。
                            _rows.Remove(index);
                            _pool.Discard(row);
                            throw;
                        }
                    }
                }
                if (_lastDirty >= 0)
                {
                    break;
                }

                if (row == null)
                {
                    row = _pool.Allocate();
                    _rows.Add(index, row);
                }
                Position(row.View, index);
                if (!row.View.gameObject.activeSelf)
                {
                    row.View.gameObject.SetActive(true);
                }
                if (_lastDirty < 0)
                {
                    _source.Draw(row.Begin(index));
                }
            }
        }
    }
}
