using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.UI;

namespace YLFramework.Core
{
    /// <summary>按原生 Dropdown 实例处理它生成的列表和遮挡物，包括挂到根 Canvas 的对象。</summary>
    internal static class PanelDropdownPopup
    {
        private static readonly NativePopup _ugui = new NativePopup(typeof(Dropdown));
        private static readonly Type _tmpType = Type.GetType("TMPro.TMP_Dropdown, Unity.TextMeshPro");
        private static readonly NativePopup _tmp = _tmpType == null ? null : new NativePopup(_tmpType);
        private static readonly HashSet<Selectable> _closing = new HashSet<Selectable>();

        internal static RectTransform GetTemplate(Selectable control) => control is Dropdown dropdown ? dropdown.template : For(control)?.ReadTemplate(control);

        internal static void GetPresentation(Selectable control, out GameObject list, out GameObject blocker)
        {
            var popup = For(control);
            list = popup?.ReadList(control);
            blocker = popup?.ReadBlocker(control);
        }

        /// <summary>让原生临时对象当帧退出命中，并保留 Dropdown 的原生退役逻辑和当前 EventSystem 选择。</summary>
        internal static void Close(Selectable control)
        {
            var popup = For(control);
            if (popup == null || !_closing.Add(control))
            {
                return;
            }

            try
            {
                var list = popup.ReadList(control);
                var blocker = popup.ReadBlocker(control);
                if (!list && !blocker)
                {
                    return;
                }

                var panel = control.GetComponentInParent<PanelBase>(true);
                var session = panel ? panel.Session : null;
                var root = control.GetComponentInParent<UIRootContext>(true);
                bool IsCurrent() => control && control.GetComponentInParent<PanelBase>(true) == panel &&
                    (!panel || ReferenceEquals(panel.Session, session)) && control.GetComponentInParent<UIRootContext>(true) == root;
                bool IsSamePresentation() => IsCurrent() && ReferenceEquals(popup.ReadList(control), list) &&
                    ReferenceEquals(popup.ReadBlocker(control), blocker);

                // Destroy 可能延迟，先同步停用精确的生成对象。停用回调可能改变归属或退役旧列表。
                if (blocker)
                {
                    blocker.SetActive(false);
                }

                if (!IsSamePresentation())
                {
                    return;
                }

                if (list)
                {
                    list.SetActive(false);
                }

                // 遮挡物已由 Hide 移除时，留给原生退役。旧版 Dropdown 的延迟协程不保存句柄，
                // 此时提早清空列表会允许 Show 在旧协程结束前新建列表，随后被旧协程误清理。
                if (blocker && IsSamePresentation())
                {
                    popup.Retire(control, blocker, list);
                }
            }
            finally
            {
                _closing.Remove(control);
            }
        }

        private static NativePopup For(Selectable control)
        {
            if (!control)
            {
                return null;
            }

            if (control is Dropdown)
            {
                return _ugui;
            }

            return _tmpType != null && _tmpType.IsInstanceOfType(control) ? _tmp : null;
        }

        private sealed class NativePopup
        {
            private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
            private readonly FieldInfo _list;
            private readonly FieldInfo _blocker;
            private readonly FieldInfo _template;
            private readonly MethodInfo _destroyList;
            private readonly MethodInfo _destroyBlocker;
            private readonly string _name;

            internal NativePopup(Type type)
            {
                _name = type.FullName;
                _list = type.GetField("m_Dropdown", PrivateInstance);
                _blocker = type.GetField("m_Blocker", PrivateInstance);
                _template = type.GetField("m_Template", PrivateInstance);
                _destroyList = type.GetMethod("ImmediateDestroyDropdownList", PrivateInstance, null, Type.EmptyTypes, null);
                _destroyBlocker = type.GetMethod("DestroyBlocker", PrivateInstance, null, new[] { typeof(GameObject) }, null);
            }

            internal GameObject ReadList(Selectable control) => ReadObject(control, _list, "m_Dropdown");
            internal GameObject ReadBlocker(Selectable control) => ReadObject(control, _blocker, "m_Blocker");
            internal RectTransform ReadTemplate(Selectable control)
            {
                if (_template == null || _template.FieldType != typeof(RectTransform))
                {
                    throw LayoutError("m_Template");
                }

                return (RectTransform)_template.GetValue(control);
            }

            private GameObject ReadObject(Selectable control, FieldInfo field, string member)
            {
                if (field == null || field.FieldType != typeof(GameObject))
                {
                    throw LayoutError(member);
                }

                return (GameObject)field.GetValue(control);
            }

            internal void Retire(Selectable control, GameObject blocker, GameObject list)
            {
                if (_destroyBlocker == null || _destroyBlocker.ReturnType != typeof(void))
                {
                    throw LayoutError("DestroyBlocker");
                }
                if (_destroyList == null || _destroyList.ReturnType != typeof(void))
                {
                    throw LayoutError("ImmediateDestroyDropdownList");
                }

                // Hide 会调用 Select，把其他根已有的选择或新模态的选择抢回给下层控件。
                // 先撤销旧 blocker 引用，防止列表退役的原生回调重复结算它。
                _blocker.SetValue(control, null);
                try
                {
                    if (list)
                    {
                        _destroyList.Invoke(control, null);
                    }
                }
                finally
                {
                    if (blocker && !ReferenceEquals(ReadBlocker(control), blocker))
                    {
                        _destroyBlocker.Invoke(control, new object[] { blocker });
                    }
                }
            }

            private InvalidOperationException LayoutError(string member) =>
                new InvalidOperationException($"{_name}.{member} 不符合 UI 模态下拉适配的原生布局。请检查 UGUI/TMP 版本及 Player 裁剪配置。");
        }
    }
}
