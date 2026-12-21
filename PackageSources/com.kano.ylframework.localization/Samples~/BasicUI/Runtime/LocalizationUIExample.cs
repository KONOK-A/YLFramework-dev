using System.Collections;
using UnityEngine;
using UnityEngine.Localization.Settings;
using UnityEngine.ResourceManagement.AsyncOperations;
using UnityEngine.UI;
using YLFramework.Binding;

namespace YLFramework.Localization.Samples
{
    /// <summary>打开 LocalizationDemo 场景后，用英语和法语切换同一组文本、图标和计数显示。</summary>
    /// <remarks>启用时等待官方初始化，停用时结束本组绑定。语言选择影响项目中使用同一 Locale 的其他界面。</remarks>
    public sealed class LocalizationUIExample : MonoBehaviour
    {
        [SerializeField] private LocalizationGroup group;
        [SerializeField] private LocalizeText counter;
        [SerializeField] private Text status;
        private readonly BindableProperty<int> _count = new BindableProperty<int>(5);
        private Coroutine _initializationRoutine;
        private bool _isInitialized;

        private void OnEnable()
        {
            group.StateChanged += ShowState;
            _initializationRoutine = StartCoroutine(Initialize());
        }

        private IEnumerator Initialize()
        {
            if (!LocalizationSettings.HasSettings)
            {
                status.text = "Configure official Localization Settings first.";
                yield break;
            }

            var initialization = LocalizationSettings.InitializationOperation;
            yield return initialization;
            if (initialization.Status != AsyncOperationStatus.Succeeded)
            {
                status.text = initialization.OperationException?.Message ?? "Localization initialization failed.";
                yield break;
            }

            _isInitialized = true;
            RestartBindings();
        }

        /// <summary>将当前计数加一，已绑定的 Smart String 会自动更新，无需改写翻译表。</summary>
        public void Increase() => _count.Value++;
        /// <summary>初始化后用当前计数开启新一轮绑定，旧请求返回时不能覆盖新显示。初始化前调用无效果。</summary>
        public void RestartBindings()
        {
            if (_isInitialized)
            {
                group.BeginSession(owner: null, configure: _ => counter.StringBinding.BindVariable("count", _count));
            }
        }
        /// <summary>选择项目已配置的英语 Locale。尚未初始化或找不到 en 时保留现状。</summary>
        public void English() => SelectLocale("en");
        /// <summary>选择项目已配置的法语 Locale。尚未初始化或找不到 fr 时保留现状。</summary>
        public void French() => SelectLocale("fr");

        private void SelectLocale(string code)
        {
            if (!_isInitialized)
            {
                return;
            }

            var locale = LocalizationSettings.AvailableLocales.GetLocale(code);
            if (locale)
            {
                LocalizationSettings.SelectedLocale = locale;
            }
        }

        private void ShowState(LocalizationGroupState state)
        {
            status.text = state == LocalizationGroupState.Failed ? group.Error?.Message : "Content: " + state;
        }

        private void OnDisable()
        {
            // 停止本组件的等待即可，官方初始化可能还有其他使用者。单独解除本组件订阅并结束本轮显示。
            if (_initializationRoutine != null)
            {
                StopCoroutine(_initializationRoutine);
            }

            _initializationRoutine = null;
            _isInitialized = false;
            group.StateChanged -= ShowState;
            group.EndSession();
        }
    }
}
