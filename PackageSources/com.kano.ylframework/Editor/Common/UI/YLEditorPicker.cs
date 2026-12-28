using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;

namespace YLFramework.Editor.Common
{
    /// <summary>原生选择弹窗的搜索、列表选择和键盘操作。提交前由调用方重新校验目标。</summary>
    internal static class YLEditorPicker
    {
        // 从类名向外逐段扩展，窄栏也能看出两个同名脚本的区别。
        internal static string ShortTypeName(Type type, Type[] candidates, ISet<string> reservedNames = null)
        {
            string caption = type.Name;
            int start = type.FullName.Length - caption.Length;
            while (start > 0 && (reservedNames?.Contains(caption) == true ||
                candidates.Any(other => other != type &&
                    (other.FullName == caption || other.FullName.EndsWith("." + caption, StringComparison.Ordinal) ||
                     other.FullName.EndsWith("+" + caption, StringComparison.Ordinal)))))
            {
                int prefixEnd = start - 2;
                start = prefixEnd < 0 ? 0 :
                    Math.Max(type.FullName.LastIndexOf('.', prefixEnd), type.FullName.LastIndexOf('+', prefixEnd)) + 1;
                caption = type.FullName.Substring(start);
            }
            return caption;
        }

        // 勾号只表示原绑定。保留空槽，键盘高亮在候选间移动时文字不移位。
        internal static YLEditorIcon CreateCurrentMark(string name)
        {
            var mark = new YLEditorIcon("check", 16) { name = name };
            SetCurrentMark(mark, false);
            return mark;
        }

        internal static void SetCurrentMark(YLEditorIcon mark, bool isCurrent)
        {
            mark.style.visibility = isCurrent ? Visibility.Visible : Visibility.Hidden;
        }

        // 只按名称保存引用时，重名判断必须覆盖筛选前的全部定义。
        internal static HashSet<string> DuplicateNames(IEnumerable<string> names)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var duplicates = new HashSet<string>(StringComparer.Ordinal);
            foreach (string name in names)
            {
                if (!seen.Add(name))
                {
                    duplicates.Add(name);
                }
            }
            return duplicates;
        }

        internal static string CandidateIssue(string name, bool validType, HashSet<string> duplicates)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                return "缺少名称";
            }
            if (!validType)
            {
                return "无效类型";
            }
            return duplicates.Contains(name) ? "重名" : null;
        }

        internal static VisualElement Add(VisualElement root, string name, string hint, BaseListView list,
            Action<string> filter, Action<int> submit, Action close, Func<int, bool> canSelect = null)
        {
            var content = new VisualElement { name = name };
            content.style.flexGrow = 1;
            content.style.minHeight = 0;
            root.Add(content);
            if (!YLEditorTheme.Apply(content))
            {
                return null;
            }
            // PopupWindow 在接管焦点前调用 OnOpen，此时仍可读取来源窗口的局部主题。
            var source = EditorWindow.focusedWindow;
            var owner = source ? source.rootVisualElement : null;
            if (owner != null && owner.ClassListContains("yl-shell"))
            {
                YLEditorTheme.SetDark(content, owner.ClassListContains("yl-dark"));
                YLEditorInteraction.InheritInput(content, owner);
            }
            var bar = new VisualElement();
            bar.AddToClassList("yl-topbar");
            content.Add(bar);
            var search = YLEditorSearch.Add(bar, name + "-search", hint);
            search.tooltip = "方向键移动候选，Enter 确认高亮项，Esc 取消。";
            search.parent.style.flexGrow = 1;
            search.parent.style.minWidth = 0;
            search.parent.style.maxWidth = StyleKeyword.None;
            int implicitFirst = -1;
            int previous = -1;
            var heldEnter = KeyCode.None;
            search.RegisterValueChangedCallback(evt =>
            {
                list.SetSelectionWithoutNotify(Array.Empty<int>());
                filter(evt.newValue);
                ShowCandidate();
            });
            list.name = name + "-list";
            list.style.minHeight = 0;
            list.style.flexGrow = 1;
            list.selectionType = SelectionType.Single;
            list.showAlternatingRowBackgrounds = AlternatingRowBackground.ContentOnly;
            YLEditorInteraction.BindCollection(list);
            content.Add(list);
            // 调用端在 Add 返回后才填充初始候选。首帧在列表完成布局时补上高亮，排序时保留调用端恢复的选项。
            list.RegisterCallback<GeometryChangedEvent>(_ => ShowCandidate());
            if (list is MultiColumnListView table)
            {
                // 排序回调先按身份恢复旧选择。若它已被移除，列表尺寸不变也需要显示新的 Enter 目标。
                table.columnSortingChanged += ShowCandidate;
            }
            if (canSelect != null)
            {
                // 原生列表仍会选中禁用内容的外层行。恢复之前的高亮，点击的屏幕位置不会命中它。
                list.selectionChanged += _ =>
                {
                    int index = list.selectedIndex;
                    if (index < 0 || CanSelect(index))
                    {
                        previous = index;
                        return;
                    }
                    list.SetSelectionWithoutNotify(CanSelect(previous) ? new[] { previous } : Array.Empty<int>());
                };
            }
            list.RegisterCallback<ClickEvent>(evt =>
            {
                int index = list.selectedIndex;
                if (evt.button == 0 && CanSelect(index) &&
                    list.GetRootElementForIndex(index)?.worldBound.Contains(evt.position) == true)
                {
                    Submit(index);
                }
            });
            content.RegisterCallback<KeyUpEvent>(evt =>
            {
                if (heldEnter == evt.keyCode)
                {
                    heldEnter = KeyCode.None;
                }
            }, TrickleDown.TrickleDown);
            content.RegisterCallback<KeyDownEvent>(evt =>
            {
                if (!string.IsNullOrEmpty(Input.compositionString))
                {
                    return;
                }
                // “新建脚本”等其他按钮保留自己的提交语义。Esc 仍可从弹窗内任何控件退出。
                if (evt.keyCode != KeyCode.Escape && (evt.target is not VisualElement target ||
                    target != search && !search.Contains(target) && target != list && !list.Contains(target)))
                {
                    return;
                }
                int count = list.itemsSource.Count;
                switch (evt.keyCode)
                {
                    case KeyCode.Escape:
                        close();
                        break;
                    case KeyCode.UpArrow:
                    case KeyCode.DownArrow:
                        if (count == 0)
                        {
                            return;
                        }
                        // 隐式高亮只预示 Enter 的目标，第一次按方向键仍停在首个可选项。
                        int step = evt.keyCode == KeyCode.DownArrow ? 1 : -1;
                        int next = list.selectedIndex == implicitFirst || list.selectedIndex < 0
                            ? FindCandidate(0, 1) : FindCandidate(list.selectedIndex + step, step);
                        implicitFirst = -1;
                        if (next >= 0)
                        {
                            list.selectedIndex = next;
                            YLEditorInteraction.RevealSelectedItem(list);
                        }
                        break;
                    case KeyCode.Return:
                    case KeyCode.KeypadEnter:
                        // 失效后可能立即显示另一条候选。按住同一个 Enter 不能连续确认两个不同的对象。
                        if (count > 0 && heldEnter != evt.keyCode)
                        {
                            heldEnter = evt.keyCode;
                            int selected = list.selectedIndex < 0 ? FindCandidate(0, 1) : list.selectedIndex;
                            if (CanSelect(selected))
                            {
                                Submit(selected);
                            }
                        }
                        break;
                    default:
                        return;
                }
                evt.StopImmediatePropagation();
#if !UNITY_6000_0_OR_NEWER
                evt.PreventDefault();
#endif
            }, TrickleDown.TrickleDown);
            search.schedule.Execute(search.Focus);
            return content;

            void Submit(int index)
            {
                submit(index);
                if (list.panel != null)
                {
                    // 目标失效而弹窗仍在时，刷新后的列表可能不触发布局事件。
                    ShowCandidate();
                }
            }

            bool CanSelect(int index) => index >= 0 && index < list.itemsSource.Count &&
                (canSelect == null || canSelect(index));

            int FindCandidate(int start, int step)
            {
                for (int index = start; index >= 0 && index < list.itemsSource.Count; index += step)
                {
                    if (CanSelect(index))
                    {
                        return index;
                    }
                }
                return -1;
            }

            void ShowCandidate()
            {
                if (CanSelect(list.selectedIndex))
                {
                    return;
                }

                implicitFirst = FindCandidate(0, 1);
                previous = implicitFirst;
                if (implicitFirst >= 0)
                {
                    list.SetSelectionWithoutNotify(new[] { implicitFirst });
                    list.ScrollToItem(implicitFirst);
                }
            }
        }
    }
}
