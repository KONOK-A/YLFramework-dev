using UnityEngine;
using UnityEngine.UI;
using YLFramework.Core;
using YLFramework.UI;

namespace YLFramework.Samples.UIList
{
    /// <summary>为背包和删除确认绑定同一个模块、同一个 UI 根。所有数据只保留在本次运行中。</summary>
    public sealed class BackpackDemo : MonoBehaviour
    {
        [SerializeField] private UIRootContext panelRoot;
        [SerializeField] private BackpackPanel backpackPrefab;
        [SerializeField] private DialogPanel dialogPrefab;
        [SerializeField] private Text status;

        private InventoryModule _module;

        internal sealed class InventoryModule : Module
        {
            internal BackpackDemo Demo
            {
                get; set;
            }
        }

        private void Start()
        {
            _module = ModuleManager.Start<InventoryModule>();
            _module.PanelRoot = panelRoot;
            _module.Demo = this;
            Open("A");
        }

        internal void Open(string owner)
        {
            var panel = _module.OpenPanel(backpackPrefab, owner);
            panel.SelectDefaultIfNeeded();
            Report($"Opened pack {owner}.");
        }

        internal DialogRequest Ask(string owner, int id)
        {
            return DialogPanel.Confirm(_module, dialogPrefab, $"Remove #{id}?",
                $"Discard this relic from pack {owner}?", confirmText: "Remove", cancelText: "Keep");
        }

        internal void Report(string message) => status.text = message;

        private void OnDestroy()
        {
            if (_module?.State == ModuleState.Running)
            {
                _module.Close();
            }
        }
    }
}
