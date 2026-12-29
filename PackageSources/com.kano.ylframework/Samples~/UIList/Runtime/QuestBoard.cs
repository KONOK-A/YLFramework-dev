using System;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using YLFramework.UI;

namespace YLFramework.Samples.UIList
{
    /// <summary>只使用场景中的 Canvas 与 EventSystem，以同一份任务和绘制方法演示普通及虚拟列表。</summary>
    public sealed class QuestBoard : MonoBehaviour
    {
        [SerializeField] private YLFramework.UI.UIList list;
        [SerializeField] private EventSystem input;
        [SerializeField] private Button first;
        [SerializeField] private Button last;
        [SerializeField] private Text count;
        [SerializeField] private Text status;
        [SerializeField, Min(1)] private int questCount = 1000;

        private int _activeCount = -1;
        private int _createdCount = -1;

        private void Start()
        {
            // 这个场景不启动 Module。使用场景自有的 EventSystem，输入包仍为可选依赖。
#if ENABLE_LEGACY_INPUT_MANAGER
            input.gameObject.AddComponent<StandaloneInputModule>();
#else
            Type moduleType = Type.GetType("UnityEngine.InputSystem.UI.InputSystemUIInputModule, Unity.InputSystem",
                throwOnError: true);
            input.gameObject.AddComponent(moduleType);
#endif
            var quests = new Quest[questCount];
            for (int i = 0; i < quests.Length; i++)
            {
                quests[i] = new Quest(i + 1);
            }

            list.Refresh(quests, DrawQuest);
            count.text = $"{list.Count:N0} contracts";
            first.onClick.AddListener(() => list.ScrollTo(0, 0.35f));
            last.onClick.AddListener(() => list.ScrollTo(list.Count - 1, 0.35f));
            input.SetSelectedGameObject(first.gameObject);
        }

        private static void DrawQuest(UIListItem item, Quest quest)
        {
            item.View.GetComponent<QuestRow>().Bind(item, quest);
        }

        private void LateUpdate()
        {
            if (_activeCount != list.ActiveCount || _createdCount != list.CreatedCount)
            {
                _activeCount = list.ActiveCount;
                _createdCount = list.CreatedCount;
                status.text = $"{_activeCount} active   /   {_createdCount} created";
            }
        }
    }

    internal sealed class Quest
    {
        private static readonly string[] _routes =
        {
            "Scout the salt flats", "Map the north ridge", "Light the watchtower",
            "Supply the outpost", "Find the lost caravan", "Cross the amber pass"
        };

        internal int Number
        {
            get;
        }
        internal string Route => _routes[(Number - 1) % _routes.Length];
        internal bool IsDone
        {
            get; private set;
        }
        internal event Action Changed;

        internal Quest(int number) => Number = number;

        internal void Toggle()
        {
            IsDone = !IsDone;
            Changed?.Invoke();
        }
    }
}
