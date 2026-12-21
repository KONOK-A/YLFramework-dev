using System;
using UnityEngine;
using UnityEngine.UI;

namespace YLFramework.Core
{
    /// <summary>将 UI 根的层级容器和模态遮罩映射到场景对象。渲染和缩放沿用根对象上的组件配置。</summary>
    [DisallowMultipleComponent]
    public sealed class UIRootContext : MonoBehaviour
    {
        private const string MissingLayerZeroMessage = "缺少 Layer 0。请在 Inspector 中将 uiLayers 的大小设为至少 1，再把本 UI 根下的层容器绑定到 uiLayers[0].root。";

        /// <summary>根内一个显式层的容器和可选遮罩绑定，不自动创建缺失对象。</summary>
        [Serializable]
        public sealed class Layer
        {
            /// <summary>属于本根的明确层容器，不能自动回退到根 Transform。</summary>
            public Transform root;
            /// <summary>是否为该层模态提供遮罩；开启时必须有有效 maskImage。</summary>
            public bool enableMask;
            /// <summary>本层明确的遮罩，显隐与顺序由有效模态会话派生。</summary>
            public Image maskImage;
        }
        [SerializeField] private Canvas canvas;
        [SerializeField] private GraphicRaycaster graphicRaycaster;
        [SerializeField] private Layer[] uiLayers = Array.Empty<Layer>();
        private bool _registerOnStart;

        /// <summary>原生根 Canvas；相机、渲染模式和 SortingLayer 直接配置在该组件。</summary>
        public Canvas Canvas => canvas ? canvas : GetComponent<Canvas>();
        internal GraphicRaycaster Raycaster => graphicRaycaster ? graphicRaycaster : GetComponent<GraphicRaycaster>();
        internal bool HasValidComponents
        {
            get
            {
                var rootCanvas = Canvas;
                var rootRaycaster = Raycaster;
                return rootCanvas && rootCanvas.gameObject == gameObject && rootRaycaster && rootRaycaster.gameObject == gameObject;
            }
        }
        internal bool IsValid => this && HasValidComponents && gameObject.scene.IsValid() && gameObject.scene.isLoaded;
        internal bool IsAvailable => IsValid && isActiveAndEnabled && Canvas.isActiveAndEnabled;
        internal bool OwnsLayer(Transform container) => container && container != transform &&
            container.IsChildOf(transform) && container.GetComponentInParent<UIRootContext>(true) == this;
        internal bool OwnsMask(Transform container, Image mask) => OwnsLayer(container) && mask && mask.transform != container &&
            mask.transform.IsChildOf(container) && mask.GetComponentInParent<UIRootContext>(true) == this;

        private bool IsValidLayer(Layer layer) => layer != null && OwnsLayer(layer.root) &&
            (layer.maskImage ? OwnsMask(layer.root, layer.maskImage) : !layer.enableMask);

        private int FindInvalidLayerIndex()
        {
            if (uiLayers == null || uiLayers.Length == 0)
            {
                return 0;
            }

            for (int index = 0; index < uiLayers.Length; index++)
            {
                if (!IsValidLayer(uiLayers[index]))
                {
                    return index;
                }
            }

            return -1;
        }

        private string FormatLayerError(int index, string details) =>
            $"UIRootContext「{name}」的 Panel Layer {index} 不可用。{details}";

        private string DescribeInvalidLayerBinding(int index) => index == 0 && !uiLayers[0]?.root
            ? MissingLayerZeroMessage
            : $"Layer {index} 的层容器或必需遮罩缺失、已销毁或不属于该根。";

        internal bool HasValidStructure => IsValid && FindInvalidLayerIndex() < 0;

        /// <summary>检查根以及全部层、必需遮罩的存活和归属，不修复失效结构。</summary>
        internal void ValidateStructure(int? requestedLayer = null)
        {
            ValidateRoot(requestedLayer);
            int invalidLayer = FindInvalidLayerIndex();
            if (invalidLayer >= 0)
            {
                throw new InvalidOperationException(FormatLayerError(requestedLayer ?? invalidLayer, DescribeInvalidLayerBinding(invalidLayer)));
            }
        }
        /// <summary>校验原生组件、场景及非空层映射，供只需根级前置条件的操作使用。</summary>
        internal void ValidateRoot(int? requestedLayer = null)
        {
            if (!IsValid)
            {
                throw new InvalidOperationException("UIRootContext 必须在同一对象上有存活 Canvas/GraphicRaycaster，并属于已加载场景。");
            }

            if (uiLayers == null || uiLayers.Length == 0)
            {
                throw new InvalidOperationException(FormatLayerError(requestedLayer ?? 0, MissingLayerZeroMessage));
            }
        }
        /// <summary>返回明确配置的层容器。缺层、已销毁层或跨根引用均报错，不补层也不回退。</summary>
        /// <param name="index">从 0 开始的本根层索引。即使查询其他层，也需要有效的第 0 层。</param>
        /// <returns>该层绑定的容器，仍由当前 UI 根管理。</returns>
        /// <exception cref="InvalidOperationException">根组件或场景无效，或未配置任何层。</exception>
        /// <exception cref="ArgumentOutOfRangeException">索引越界、第 0 层或指定层的容器及遮罩绑定无效。</exception>
        public Transform GetLayer(int index)
        {
            ValidateRoot(index);
            if (!IsValidLayer(uiLayers[0]))
            {
                throw new ArgumentOutOfRangeException(nameof(index), index, FormatLayerError(index, DescribeInvalidLayerBinding(0)));
            }

            if (index < 0 || index >= uiLayers.Length)
            {
                throw new ArgumentOutOfRangeException(nameof(index), index,
                    FormatLayerError(index, $"该根的 Layer 索引范围为 [0, {uiLayers.Length - 1}]。请检查窗口的 Layer 设置。"));
            }

            if (index != 0 && !IsValidLayer(uiLayers[index]))
            {
                throw new ArgumentOutOfRangeException(nameof(index), index, FormatLayerError(index, DescribeInvalidLayerBinding(index)));
            }

            return uiLayers[index].root;
        }

        internal bool IsMask(GameObject target)
        {
            if (uiLayers != null)
            {
                foreach (var layer in uiLayers)
                {
                    if (layer?.maskImage && layer.maskImage.gameObject == target)
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        /// <summary>运行时补取本对象组件引用并登记实际根，不接管其场景或对象寿命。</summary>
        private void OnEnable()
        {
            if (!Application.isPlaying)
            {
                return;
            }

            if (!canvas)
            {
                canvas = GetComponent<Canvas>();
            }

            if (!graphicRaycaster)
            {
                graphicRaycaster = GetComponent<GraphicRaycaster>();
            }

            _registerOnStart = !gameObject.scene.isLoaded;
            if (!_registerOnStart)
            {
                PanelManager.RegisterRoot(this);
            }
        }

        /// <summary>场景反序列化期间 OnEnable 早于场景加载完成，首帧补登记该根。</summary>
        private void Start()
        {
            if (_registerOnStart)
            {
                _registerOnStart = false;
                PanelManager.RegisterRoot(this);
            }
        }
        /// <summary>停用时隐藏根内遮罩并重新协调面板；保留登记和会话以便恢复。</summary>
        private void OnDisable()
        {
            if (uiLayers != null)
            {
                foreach (var layer in uiLayers)
                {
                    if (isActiveAndEnabled)
                    {
                        break;
                    }

                    if (layer != null && OwnsMask(layer.root, layer.maskImage))
                    {
                        layer.maskImage.gameObject.SetActive(false);
                    }
                }
            }

            PanelManager.RootChanged();
        }
        /// <summary>根销毁时撤销登记，由协调器处理失去根的面板会话。</summary>
        private void OnDestroy() => PanelManager.UnregisterRoot(this);

        /// <summary>按每层最高有效可见模态刷新遮罩，并把遮罩顺序放在该面板之前。</summary>
        internal void RefreshMasks()
        {
            if (uiLayers == null)
            {
                return;
            }

            ulong revision = PanelManager.DisplayRevision;
            for (int i = 0; i < uiLayers.Length && PanelManager.DisplayRevision == revision; i++)
            {
                var layer = uiLayers[i];
                if (layer == null || !OwnsMask(layer.root, layer.maskImage))
                {
                    continue;
                }

                var mask = layer.maskImage;
                var modal = layer.enableMask && IsAvailable ? PanelManager.GetLayerModal(this, i) : null;
                bool show = modal;
                if (mask.gameObject.activeSelf != show)
                {
                    mask.gameObject.SetActive(show);
                }

                if (!mask || PanelManager.DisplayRevision != revision)
                {
                    continue;
                }

                mask.raycastTarget = show;
                if (!show || !mask || !modal || !modal.IsLoaded || PanelManager.DisplayRevision != revision)
                {
                    continue;
                }

                var maskCanvas = mask.GetComponent<Canvas>();
                if (!maskCanvas)
                {
                    maskCanvas = mask.gameObject.AddComponent<Canvas>();
                }

                if (!mask || !maskCanvas || PanelManager.DisplayRevision != revision)
                {
                    continue;
                }

                if (!mask.GetComponent<GraphicRaycaster>())
                {
                    mask.gameObject.AddComponent<GraphicRaycaster>();
                }

                if (maskCanvas && PanelManager.DisplayRevision == revision && !maskCanvas.overrideSorting)
                {
                    maskCanvas.overrideSorting = true;
                }
                if (maskCanvas && PanelManager.DisplayRevision == revision && Canvas && maskCanvas.sortingLayerID != Canvas.sortingLayerID)
                {
                    maskCanvas.sortingLayerID = Canvas.sortingLayerID;
                }
                if (maskCanvas && PanelManager.DisplayRevision == revision && modal && maskCanvas.sortingOrder != modal.SortingOrder - 1)
                {
                    maskCanvas.sortingOrder = modal.SortingOrder - 1;
                }
            }
        }
    }
}
