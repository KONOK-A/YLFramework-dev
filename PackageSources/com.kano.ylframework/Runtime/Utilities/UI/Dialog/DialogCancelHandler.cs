using System;
using UnityEngine;
using UnityEngine.EventSystems;

namespace YLFramework.UI
{
    // EventSystem 将 Cancel 直接发给选中对象，普通 Button 不会向父节点转发。
    [AddComponentMenu("")]
    internal sealed class DialogCancelHandler : MonoBehaviour, ICancelHandler
    {
        internal Action Cancel;

        // ExecuteEvents 已取出的组件仍可能在本帧被调用。立即解除旧委托，不让下一次展示复用这个处理器。
        internal void Retire()
        {
            Cancel = null;
            enabled = false;
            Destroy(this);
        }

        public void OnCancel(BaseEventData eventData)
        {
            if (!eventData.used && Cancel != null)
            {
                eventData.Use();
                Cancel();
            }
        }
    }
}
