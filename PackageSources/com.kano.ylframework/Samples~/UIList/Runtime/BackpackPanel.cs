using System.Collections;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using YLFramework.Binding;
using YLFramework.Core;
using YLFramework.UI;

namespace YLFramework.Samples.UIList
{
    /// <summary>以独立的集合绑定每个角色的背包，按本次展示、当前数据源和物品 ID 复核延迟确认。</summary>
    public sealed class BackpackPanel : Panel<string>
    {
        [SerializeField] private YLFramework.UI.UIList list;
        [SerializeField] private Text title;
        [SerializeField] private Text selection;
        [SerializeField] private Button remove;
        [SerializeField] private Button reopen;
        [SerializeField] private Button switchPack;
        [SerializeField] private Button move;
        [SerializeField] private Button reset;

        private BindableList<int> _items;
        private string _owner;
        private int _selectedId;

        private BackpackDemo Demo => ((BackpackDemo.InventoryModule)Module).Demo;

        private enum WhileWaiting
        {
            NoChange,
            Reopen,
            SwitchSource,
            Reorder
        }

        /// <summary>在物理实例上注册一次按钮操作，调用时读取当前会话。基类实现为空。</summary>
        protected override void Awake()
        {
            remove.onClick.AddListener(() => AskToRemove(WhileWaiting.NoChange));
            reopen.onClick.AddListener(() => AskToRemove(WhileWaiting.Reopen));
            switchPack.onClick.AddListener(() => AskToRemove(WhileWaiting.SwitchSource));
            move.onClick.AddListener(() => AskToRemove(WhileWaiting.Reorder));
            reset.onClick.AddListener(() => Demo.Open("A"));
        }

        /// <summary>每次打开都准备一份新的内存数据。打开期间不触发其他窗口命令。</summary>
        /// <param name="args">角色标记 A 或 B。</param>
        protected override void OnOpen(string args) => BindPack(args);

        internal void SelectDefaultIfNeeded()
        {
            var system = EventSystem.current;
            if (system && !system.currentSelectedGameObject && HasFocus && reset.IsInteractable())
            {
                reset.Select();
            }
        }

        private void BindPack(string owner)
        {
            _owner = owner;
            title.text = $"Pack {owner}";
            _items = new BindableList<int>();
            for (int id = 1001; id <= 1012; id++)
            {
                _items.Add(id);
            }
            list.Bind(_items, DrawSlot, id => id.ToString());
            Select(0);
        }

        private void DrawSlot(UIListItem item, int id)
        {
            item.View.GetComponent<RelicSlot>().Bind(item, id, Select);
        }

        private void Select(int index)
        {
            bool hasItems = _items.Count != 0;
            remove.interactable = hasItems;
            move.interactable = _items.Count > 1;
            bool canSwitch = hasItems && _owner == "A";
            switchPack.interactable = canSwitch;
            reopen.interactable = canSwitch;
            if (hasItems)
            {
                _selectedId = _items[index];
                list.SetSelected(index);
                selection.text = $"Selected   /   #{_selectedId}";
            }
            else
            {
                selection.text = "Empty pack";
            }
        }

        private void AskToRemove(WhileWaiting change)
        {
            if (IsLoaded && !IsInputBlocked && _items.Count > 0)
            {
                Demo.StartCoroutine(RemoveAfterChoice(change));
            }
        }

        private IEnumerator RemoveAfterChoice(WhileWaiting change)
        {
            // 每次 BindPack 都创建新集合，所以集合引用同时标识这一次绑定。重排不会改变它。
            var demo = Demo;
            PanelHandle display = CaptureHandle();
            var source = _items;
            int id = _selectedId;
            var request = demo.Ask(_owner, id);

            // 模拟等待期间角色切换或背包整理。对话框始终询问之前的那件物品。
            switch (change)
            {
                case WhileWaiting.Reopen:
                    demo.Open("B");
                    break;
                case WhileWaiting.SwitchSource:
                    BindPack("B");
                    break;
                case WhileWaiting.Reorder:
                    int index = source.IndexOf(id);
                    source.Move(index, (index + 1) % source.Count);
                    break;
            }

            // 换包会禁用原按钮。对话框关闭后，只有仍在展示这份数据的背包可以补回焦点。
            var displayedItems = _items;
            yield return request;
            if (change is (WhileWaiting.Reopen or WhileWaiting.SwitchSource) && ReferenceEquals(displayedItems, _items))
            {
                SelectDefaultIfNeeded();
            }
            if (request.Exception != null)
            {
                Debug.LogException(request.Exception, demo);
                demo.Report("Failed. See Console.");
                yield break;
            }
            if (request.Result != DialogResult.Confirmed)
            {
                demo.Report(request.Result.ToString());
                yield break;
            }
            if (!display.IsValid || !ReferenceEquals(source, _items))
            {
                demo.Report("Pack changed. Nothing removed.");
                yield break;
            }

            // 按稳定 ID 在原集合中重新查找，不使用提问时的下标或格子实例。
            if (source.Remove(id))
            {
                Select(0);
                SelectDefaultIfNeeded();
                demo.Report($"Removed #{id} from pack {_owner}.");
            }
            else
            {
                demo.Report("Item already gone.");
            }
        }

        /// <summary>正常退出或打开回滚时释放本次列表绑定，集合由样例业务持有。</summary>
        protected override void OnRemove()
        {
            _items = null;
            if (list)
            {
                list.Clear();
            }
        }
    }
}
