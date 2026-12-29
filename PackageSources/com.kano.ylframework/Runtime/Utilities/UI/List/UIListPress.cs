using UnityEngine;
using UnityEngine.EventSystems;

namespace YLFramework.UI
{
    // 新输入模块可能在发送 PointerUp 之前就已确定 click 目标。
    // 按压中换数据时淘汰这一实例，旧目标不可能接到新条目的监听。
    [AddComponentMenu("")]
    [DisallowMultipleComponent]
    internal sealed class UIListPress : MonoBehaviour, IPointerDownHandler, IPointerUpHandler, ICanvasRaycastFilter
    {
        internal UIListRow Row;

        // 模板已有的 PointerDown 可能先于本组件换绑。只记录 uGUI 命中，不干预射线筛选。
        public bool IsRaycastLocationValid(Vector2 screenPoint, Camera eventCamera)
        {
            Row.HitFrame = Time.frameCount;
            Row.InvalidHitFrame = -1;
            return true;
        }

        public void OnPointerDown(PointerEventData eventData)
        {
            // ExecuteEvents 在派发前已取得处理器快照。选中回调淘汰旧行后仍可能收到本次按下。
            if (!Row.IsCurrent || Row.InvalidHitFrame == Time.frameCount)
            {
                eventData.eligibleForClick = false;
                var system = EventSystem.current;
                if (system && !system.alreadySelecting && system.currentSelectedGameObject == gameObject)
                {
                    system.SetSelectedGameObject(null);
                }
                return;
            }

            if (eventData.button == PointerEventData.InputButton.Left)
            {
                Row.PressCount++;
            }
        }

        public void OnPointerUp(PointerEventData eventData)
        {
            if (eventData.button == PointerEventData.InputButton.Left && Row.PressCount > 0)
            {
                Row.PressCount--;
                // 输入模块可能已决定随后派发 Click。松开回调内再换项时仍需隔离旧实例。
                Row.ReleasedFrame = Time.frameCount;
            }
        }
    }
}
