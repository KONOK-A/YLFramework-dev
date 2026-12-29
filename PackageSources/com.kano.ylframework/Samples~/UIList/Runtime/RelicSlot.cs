using System;
using UnityEngine;
using UnityEngine.UI;
using YLFramework.UI;

namespace YLFramework.Samples.UIList
{
    /// <summary>背包中的普通格子。颜色由物品 ID 决定，选中标记与按钮随本轮绘制更新。</summary>
    public sealed class RelicSlot : MonoBehaviour
    {
        [SerializeField] private Text number;
        [SerializeField] private Image gem;
        [SerializeField] private GameObject highlight;
        [SerializeField] private Button button;

        private static readonly Color32[] _colors =
        {
            new(117, 223, 206, 255), new(246, 187, 94, 255), new(169, 151, 245, 255), new(233, 133, 124, 255)
        };

        internal void Bind(UIListItem item, int id, Action<int> select)
        {
            number.text = $"#{id}";
            gem.color = _colors[(id - 1001) % _colors.Length];
            highlight.SetActive(item.IsSelected);
            button.onClick.AddListener(Select);
            item.OnUnbind(() =>
            {
                if (button)
                {
                    button.onClick.RemoveListener(Select);
                }
            });

            void Select()
            {
                if (item.IsCurrent)
                {
                    select(item.Index);
                }
            }
        }
    }
}
