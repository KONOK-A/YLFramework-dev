using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using YLFramework.Core;

namespace YLFramework.Samples.PanelTransitions
{
    /// <summary>在场景主模块内反复展示遗物，区分有动画的主动退场、直接关闭和模块退出。</summary>
    public sealed class TransitionsDemo : MonoBehaviour
    {
        [SerializeField] private UIRootContext panelRoot;
        [SerializeField] private RelicPanel relicPrefab;
        [SerializeField] private CoverPanel coverPrefab;
        [SerializeField] private Button replay;
        [SerializeField] private Button fadeOut;
        [SerializeField] private Button pause;
        [SerializeField] private Text pauseLabel;
        [SerializeField] private Button toggleVisibility;
        [SerializeField] private Button cover;
        [SerializeField] private Button closeNow;
        [SerializeField] private Button endModule;
        [SerializeField] private Text status;

        private GalleryModule _module;
        private RelicPanel _panel;
        private int _displayNumber;
        private float? _scaleBeforePause;

        private sealed class GalleryModule : Module
        {
        }

        private void Start()
        {
            replay.onClick.AddListener(Replay);
            fadeOut.onClick.AddListener(FadeOut);
            pause.onClick.AddListener(ToggleTime);
            toggleVisibility.onClick.AddListener(ToggleVisibility);
            cover.onClick.AddListener(Cover);
            closeNow.onClick.AddListener(CloseNow);
            endModule.onClick.AddListener(EndModule);
            Replay();
            SelectReplayIfNeeded();
        }

        private void SelectReplayIfNeeded()
        {
            var system = EventSystem.current;
            if (system && !system.currentSelectedGameObject && replay.IsInteractable())
            {
                replay.Select();
            }
        }

        private void Replay()
        {
            if (_module?.State != ModuleState.Running)
            {
                _module = ModuleManager.Start<GalleryModule>();
                _module.PanelRoot = panelRoot;
            }
            _panel = _module.OpenPanel(relicPrefab, ++_displayNumber);
        }

        private void FadeOut() => _panel.Exit();

        private void ToggleTime()
        {
            if (_scaleBeforePause.HasValue)
            {
                ReleasePause();
            }
            else if (Time.timeScale > 0f)
            {
                _scaleBeforePause = Time.timeScale;
                Time.timeScale = 0f;
            }
        }

        private void ReleasePause()
        {
            // 不解除外部已设置的暂停，也不覆盖其他逻辑在暂停后指定的新倍率。
            if (_scaleBeforePause.HasValue && Time.timeScale == 0f)
            {
                Time.timeScale = _scaleBeforePause.Value;
            }
            _scaleBeforePause = null;
        }

        private void ToggleVisibility()
        {
            if (_panel.IsVisible)
            {
                _panel.Hide();
            }
            else
            {
                _panel.Show();
            }
        }

        private void Cover()
        {
            _module.OpenPanel(coverPrefab, overrides: new PanelOverrides { Modal = true, CoversRoot = true });
        }

        private void CloseNow() => _panel.Close();

        private void EndModule()
        {
            ReleasePause();
            if (_module?.State == ModuleState.Running)
            {
                _module.Close();
            }
        }

        private void LateUpdate()
        {
            bool isRunning = _module?.State == ModuleState.Running;
            bool isLoaded = _panel && _panel.IsLoaded;
            bool isVisible = isLoaded && _panel.IsVisible;
            if (_scaleBeforePause.HasValue && (Time.timeScale != 0f || !isRunning))
            {
                ReleasePause();
            }
            pauseLabel.text = _scaleBeforePause.HasValue ? "Resume" : "Pause time";
            // uGUI 禁用当前选中的按钮时会清除焦点。只接回这次更新丢失的选择。
            var system = EventSystem.current;
            var selected = system ? system.currentSelectedGameObject : null;
            pause.interactable = isRunning && (_scaleBeforePause.HasValue || Time.timeScale > 0f);
            fadeOut.interactable = isVisible;
            toggleVisibility.interactable = isLoaded;
            closeNow.interactable = isLoaded;
            cover.interactable = isRunning;
            endModule.interactable = isRunning;
            if (selected && system == EventSystem.current)
            {
                SelectReplayIfNeeded();
            }
            status.text = !isRunning ? "Module ended" :
                !isLoaded ? "Panel closed" :
                isVisible ? "Preview active" : "Preview suspended";
        }

        private void OnDisable() => ReleasePause();

        private void OnDestroy() => EndModule();
    }
}
