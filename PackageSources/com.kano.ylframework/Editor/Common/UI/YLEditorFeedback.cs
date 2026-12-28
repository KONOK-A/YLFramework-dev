using System;
using UnityEditor;
using UnityEngine.UIElements;

namespace YLFramework.Editor.Common
{
    /// <summary>所属内容区域内的折叠帮助和短时操作提示。</summary>
    internal static class YLEditorFeedback
    {
        private const string ToastName = "workbench-copy-feedback";
        internal const string Scope = "yl-feedback-scope";

        internal enum FeedbackKind
        {
            Success,
            Info,
            Warning,
            Error
        }

        internal static void AddSectionHelp(VisualElement section, VisualElement heading, string name, string description)
        {
            int index = section.IndexOf(heading);
            var header = new VisualElement();
            header.AddToClassList("yl-help-heading");
            heading.RemoveFromHierarchy();
            heading.AddToClassList("yl-help-heading-content");
            header.Add(heading);
            section.Insert(index, header);

            var note = new Label(description) { name = name + "-note", enableRichText = false };
            note.AddToClassList("yl-inline-help");
            note.style.display = DisplayStyle.None;
            section.Insert(index + 1, note);

            var button = new Button { name = name, tooltip = "展开说明" };
            button.Add(new YLEditorIcon("circle-question-mark", 16));
            button.AddToClassList("yl-help-button");
            button.clicked += () =>
            {
                bool isOpening = note.style.display.value == DisplayStyle.None;
                note.style.display = isOpening ? DisplayStyle.Flex : DisplayStyle.None;
                button.EnableInClassList("yl-help-button-open", isOpening);
                button.tooltip = isOpening ? "收起说明" : "展开说明";
                if (isOpening && !YLEditorInteraction.IsKeyboard(button))
                {
                    YLEditorInteraction.Enter(note, "yl-help-enter");
                }
                else
                {
                    YLEditorInteraction.CancelEnter(note, "yl-help-enter");
                }
            };
            header.Add(button);
        }

        internal static void CopyToClipboard(VisualElement origin, string text, string confirmation, Action<string> write = null)
        {
            if (write == null)
            {
                EditorGUIUtility.systemCopyBuffer = text;
            }
            else
            {
                write(text);
            }
            ShowToast(origin, confirmation);
        }

        internal static void ShowToast(VisualElement origin, string message) =>
            ShowToast(origin, message, FeedbackKind.Success);

        internal static void ShowToast(VisualElement origin, string message, FeedbackKind kind)
        {
            var host = origin;
            for (var current = origin; current != null; current = current.hierarchy.parent)
            {
                if (current.ClassListContains("yl-shell"))
                {
                    host = current;
                    break;
                }
                // 独立视图可以指定局部根；若已挂入窗口，优先使用窗口的提示区。
                if (current.ClassListContains(Scope))
                {
                    host = current;
                }
            }
            var label = host.Q<Label>(ToastName);
            if (label?.userData is not Toast toast)
            {
                toast = new Toast(host);
            }
            toast.Show(message, kind);
        }

        internal static void DismissToast(VisualElement host)
        {
            if (host?.Q<Label>(ToastName)?.userData is Toast toast)
            {
                toast.Hide();
            }
        }

        private sealed class Toast
        {
            private const string Leaving = "yl-toast-leaving";
            private const int HoldMilliseconds = 2000;
            private const int FadeMilliseconds = 90;
            private readonly Label _label;
            private readonly IVisualElementScheduledItem _leave;
            private readonly IVisualElementScheduledItem _hide;

            internal Toast(VisualElement host)
            {
                _label = new Label { name = ToastName, enableRichText = false, pickingMode = PickingMode.Ignore, userData = this };
                _label.AddToClassList("yl-copy-feedback");
                _label.style.position = Position.Absolute;
                _leave = _label.schedule.Execute(Leave);
                _hide = _label.schedule.Execute(Hide);
                _leave.Pause();
                _hide.Pause();
                _label.RegisterCallback<DetachFromPanelEvent>(_ => Hide());
                host.Add(_label);
            }

            internal void Show(string message, FeedbackKind kind)
            {
                _hide.Pause();
                _label.RemoveFromClassList(Leaving);
                _label.EnableInClassList("yl-feedback-info", kind == FeedbackKind.Info);
                _label.EnableInClassList("yl-feedback-warning", kind == FeedbackKind.Warning);
                _label.EnableInClassList("yl-feedback-error", kind == FeedbackKind.Error);
                _label.text = message;
                _label.style.display = DisplayStyle.Flex;
                _leave.ExecuteLater(HoldMilliseconds);
            }

            private void Leave()
            {
                if (YLEditorInteraction.IsReduced(_label))
                {
                    Hide();
                    return;
                }
                _label.AddToClassList(Leaving);
                _hide.ExecuteLater(FadeMilliseconds);
            }

            internal void Hide()
            {
                _leave.Pause();
                _hide.Pause();
                _label.style.display = DisplayStyle.None;
                _label.RemoveFromClassList(Leaving);
            }
        }
    }
}
