using System;
using UnityEngine;
using UnityEngine.UI;

namespace YLFramework.Core
{
    /// <summary>参考分辨率与宽高匹配的唯一配置入口，不改变 CanvasScaler 的缩放模式。</summary>
    [ExecuteInEditMode]
    [RequireComponent(typeof(CanvasScaler))]
    [DisallowMultipleComponent]
    public class AutomaticAdaptationCanvasScaler : MonoBehaviour
    {
        // 旧资源没有此字段，首次读取时采用其 CanvasScaler 已有配置。
        [SerializeField] private Vector2 referenceResolution;
        [SerializeField] private bool automaticMatch = true;
        [SerializeField, Range(0, 1)] private float manualMatch;
        private CanvasScaler _scaler;
        private Canvas _canvas;
        private string _lastError;

        /// <summary>设计参考分辨率，宽高均须为有限正数。赋值后立即尝试刷新。</summary>
        /// <exception cref="ArgumentException">传入非法分辨率。</exception>
        public Vector2 ReferenceResolution
        {
            get
            {
                AdoptExistingConfiguration();
                return referenceResolution;
            }
            set => Configure(value, automaticMatch, ManualMatch);
        }

        /// <summary>自动选择宽或高匹配；关闭后使用 ManualMatch。</summary>
        public bool AutomaticMatch
        {
            get => automaticMatch;
            set => Configure(ReferenceResolution, value, ManualMatch);
        }

        /// <summary>手动匹配权重，0 匹配宽度，1 匹配高度。自动匹配时仍保留此值。</summary>
        /// <exception cref="ArgumentException">数值不在 0 到 1 之间或为 NaN。</exception>
        public float ManualMatch
        {
            get
            {
                AdoptExistingConfiguration();
                return manualMatch;
            }
            set => Configure(ReferenceResolution, automaticMatch, value);
        }

        /// <summary>一次提交根的适配配置；非法参数不会改变已有配置。</summary>
        /// <param name="referenceResolution">设计画布的像素宽高，均须为有限正数。</param>
        /// <param name="automaticMatch">为 true 时，显示区域比设计画布宽则匹配高度，否则匹配宽度。</param>
        /// <param name="manualMatch">关闭自动匹配时使用的宽高权重。即使自动匹配也须在 0 到 1 之间。</param>
        /// <remarks>通过参数校验后保存配置并尝试刷新。组件缺失等刷新失败不会撤销已保存的配置。</remarks>
        /// <exception cref="ArgumentException">参考分辨率或手动权重无效。</exception>
        public void Configure(Vector2 referenceResolution, bool automaticMatch, float manualMatch)
        {
            if (!IsPositiveFinite(referenceResolution))
            {
                throw new ArgumentException("Reference resolution must contain positive finite values.", nameof(referenceResolution));
            }

            if (float.IsNaN(manualMatch) || manualMatch < 0 || manualMatch > 1)
            {
                throw new ArgumentException("Manual match must be between 0 and 1.", nameof(manualMatch));
            }

            this.referenceResolution = referenceResolution;
            this.automaticMatch = automaticMatch;
            this.manualMatch = manualMatch;
            Refresh();
        }

        /// <summary>重新应用配置；依赖或尺寸无效时报告一次错误并返回 false。</summary>
        /// <returns>缩放器已采用目标配置时为 true，缺少依赖或尺寸、权重无效时为 false。</returns>
        public bool Refresh()
        {
            AdoptExistingConfiguration();
            if (!_scaler || !_canvas)
            {
                return Reject("AutomaticAdaptationCanvasScaler requires a Canvas and CanvasScaler.");
            }

            if (!IsPositiveFinite(referenceResolution) || float.IsNaN(manualMatch) || manualMatch < 0 || manualMatch > 1)
            {
                return Reject("AutomaticAdaptationCanvasScaler requires a positive finite reference resolution and a manual match between 0 and 1.");
            }

            float match = manualMatch;
            if (automaticMatch)
            {
                // 与已安装 CanvasScaler 使用同一显示尺寸，避免参考分辨率更新后沿用旧 match。
                Vector2 size = _canvas.renderingDisplaySize;
                int display = _canvas.targetDisplay;
                if (display > 0 && display < Display.displays.Length)
                {
                    size = new Vector2(Display.displays[display].renderingWidth, Display.displays[display].renderingHeight);
                }

                if (!IsPositiveFinite(size))
                {
                    return Reject("AutomaticAdaptationCanvasScaler requires a positive finite rendering size.");
                }

                match = size.x / size.y > referenceResolution.x / referenceResolution.y ? 1 : 0;
            }
            if (_scaler.referenceResolution != referenceResolution)
            {
                _scaler.referenceResolution = referenceResolution;
            }

            if (_scaler.matchWidthOrHeight != match)
            {
                _scaler.matchWidthOrHeight = match;
            }

            _lastError = null;
            return true;
        }

        /// <summary>缓存本对象组件；参考分辨率仍为旧资源零值时，承接 CanvasScaler 现有分辨率和匹配值。</summary>
        private void AdoptExistingConfiguration()
        {
            if (!_scaler)
            {
                _scaler = GetComponent<CanvasScaler>();
            }

            if (!_canvas)
            {
                _canvas = GetComponent<Canvas>();
            }

            if (referenceResolution.x == 0 && referenceResolution.y == 0 && _scaler)
            {
                referenceResolution = _scaler.referenceResolution;
                manualMatch = _scaler.matchWidthOrHeight;
            }
        }

        /// <summary>记录最近一次校验错误并返回失败，相同连续错误不重复写日志。</summary>
        private bool Reject(string error)
        {
            if (_lastError != error)
            {
                Debug.LogError(error, this);
            }

            _lastError = error;
            return false;
        }

        /// <summary>排除不可用于分辨率和比例计算的非正、NaN 或无限尺寸。</summary>
        private static bool IsPositiveFinite(Vector2 value) => value.x > 0 && value.y > 0 &&
            !float.IsInfinity(value.x) && !float.IsInfinity(value.y);

        /// <summary>唤醒时承接旧资源配置，不强制切换缩放模式。</summary>
        private void Awake() => AdoptExistingConfiguration();
        private void OnEnable() => Refresh();
        /// <summary>持续响应显示尺寸或 Inspector 配置变化，编辑模式也沿用同一刷新入口。</summary>
        private void Update() => Refresh();
        private void OnRectTransformDimensionsChange()
        {
            if (isActiveAndEnabled)
            {
                Refresh();
            }
        }
    }
}
