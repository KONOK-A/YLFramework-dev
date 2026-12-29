using UnityEngine;
using UnityEngine.UI;
using YLFramework.UI;

namespace YLFramework.Samples.UIList
{
    /// <summary>普通列表行。每轮绑定结束时同时撤销按钮和任务通知，允许同一对象直接改画下一条任务。</summary>
    public sealed class QuestRow : MonoBehaviour
    {
        [SerializeField] private Button toggle;
        [SerializeField] private Text number;
        [SerializeField] private Text route;
        [SerializeField] private Text state;
        [SerializeField] private Image marker;

        internal void Bind(UIListItem item, Quest quest)
        {
            number.text = $"{quest.Number:0000}";
            route.text = quest.Route;
            RenderState();
            quest.Changed += RenderState;
            toggle.onClick.AddListener(quest.Toggle);
            item.OnUnbind(() =>
            {
                quest.Changed -= RenderState;
                if (toggle)
                {
                    toggle.onClick.RemoveListener(quest.Toggle);
                }
            });

            void RenderState()
            {
                if (item.IsCurrent)
                {
                    state.text = quest.IsDone ? "DONE" : "OPEN";
                    marker.color = quest.IsDone ? new Color32(107, 229, 193, 255) : new Color32(247, 186, 91, 255);
                    state.color = marker.color;
                }
            }
        }
    }
}
