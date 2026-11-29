using UnityEngine;

namespace YLFramework.Core
{

    /// <summary>按当前 Canvas 与自身尺寸等比设置背景缩放，覆盖倍率不低于 1，不修改锚点或尺寸。</summary>
    [DisallowMultipleComponent]
    public class BackgroundAdaptation : MonoBehaviour
    {
        private RectTransform _rect;
        private string _lastError;

        /// <summary>重新计算 cover；依赖或尺寸无效时保留原缩放、报告一次错误并返回 false。</summary>
        public bool Refresh()
        {
            if (!_rect)
            {
                _rect = GetComponent<RectTransform>();
            }

            if (!_rect)
            {
                return Reject("BackgroundAdaptation requires a RectTransform.");
            }

            var canvas = GetComponentInParent<Canvas>();
            if (!canvas || canvas.transform == transform)
            {
                return Reject("BackgroundAdaptation requires a parent Canvas.");
            }

            var canvasRect = canvas.transform as RectTransform;
            if (!canvasRect)
            {
                return Reject("BackgroundAdaptation requires a Canvas RectTransform.");
            }

            var viewport = canvasRect.rect;
            var content = _rect.rect;
            if (!IsPositiveFinite(viewport.size) || !IsPositiveFinite(content.size))
            {
                return Reject("BackgroundAdaptation requires positive finite Canvas and content sizes.");
            }

            // 先把 Canvas 四角变换到内容缩放前的局部坐标，再从内容 pivot 计算覆盖倍率。
            var canvasToParent = _rect.parent.worldToLocalMatrix * canvasRect.localToWorldMatrix;
            var inverseRotation = Quaternion.Inverse(_rect.localRotation);
            var pivot = _rect.localPosition;
            float scale = 1;
            for (int i = 0; i < 4; i++)
            {
                var corner = new Vector3((i & 1) == 0 ? viewport.xMin : viewport.xMax,
                    (i & 2) == 0 ? viewport.yMin : viewport.yMax);
                var local = inverseRotation * (canvasToParent.MultiplyPoint3x4(corner) - pivot);
                float horizontal = RequiredScale(local.x, content.xMin, content.xMax);
                float vertical = RequiredScale(local.y, content.yMin, content.yMax);
                scale = Mathf.Max(scale, Mathf.Max(horizontal, vertical));
            }

            if (!IsFinite(scale) || canvasToParent.determinant == 0)
            {
                return Reject("BackgroundAdaptation cover scale is not finite.");
            }

            var target = new Vector3(scale, scale, scale);
            if (_rect.localScale != target)
            {
                _rect.localScale = target;
            }

            _lastError = null;
            return true;
        }

        /// <summary>保留最近的校验失败原因，同一连续错误不重复报告。</summary>
        private bool Reject(string error)
        {
            if (_lastError != error)
            {
                Debug.LogError(error, this);
            }

            _lastError = error;
            return false;
        }

        /// <summary>检查 Canvas 与内容尺寸能否参与有限的覆盖比例计算。</summary>
        private static bool IsPositiveFinite(Vector2 value) => value.x > 0 && value.y > 0 &&
            !float.IsInfinity(value.x) && !float.IsInfinity(value.y);

        private static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

        private static float RequiredScale(float coordinate, float min, float max)
        {
            if (!IsFinite(coordinate))
            {
                return float.PositiveInfinity;
            }

            if (coordinate < 0)
            {
                return min < 0 ? coordinate / min : float.PositiveInfinity;
            }

            return coordinate == 0 ? 0 : max > 0 ? coordinate / max : float.PositiveInfinity;
        }

        /// <summary>启用时按当前父 Canvas 更新背景覆盖。</summary>
        private void OnEnable() => Refresh();
        /// <summary>在 LateUpdate 重新读取当前尺寸并应用覆盖倍率。</summary>
        private void LateUpdate() => Refresh();
        /// <summary>启用期间换父级后改用新的 Canvas 计算背景覆盖。</summary>
        private void OnTransformParentChanged()
        {
            if (isActiveAndEnabled)
            {
                Refresh();
            }
        }
    }
}
