using System.Collections;
using UnityEngine;
using UnityEngine.UI;
using YLFramework.Core;
using YLFramework.UI;

namespace YLFramework.Samples.Dialog
{
    /// <summary>在同一个场景模块中使用正式对话框和换肤副本，等待本次选择后再决定下一步。</summary>
    public sealed class DialogDemo : MonoBehaviour
    {
        [SerializeField] private UIRootContext panelRoot;
        [SerializeField] private DialogPanel dialogPrefab;
        [SerializeField] private DialogPanel signalPrefab;
        [SerializeField] private string title = "Leave camp?";
        [SerializeField] private string message = "Spend one ration to start the expedition.";
        [SerializeField] private string confirmLabel = "Depart";
        [SerializeField] private string cancelLabel = "Stay";
        [SerializeField] private Button notice;
        [SerializeField] private Button confirm;
        [SerializeField] private Button sequence;
        [SerializeField] private Button timeout;
        [SerializeField] private Button customSkin;
        [SerializeField] private Text status;

        private ExpeditionModule _module;

        private sealed class ExpeditionModule : Module
        {
        }

        private void Start()
        {
            _module = ModuleManager.Start<ExpeditionModule>();
            _module.PanelRoot = panelRoot;
            notice.onClick.AddListener(() => StartCoroutine(ShowNotice()));
            confirm.onClick.AddListener(() => StartCoroutine(Ask(dialogPrefab)));
            sequence.onClick.AddListener(() => StartCoroutine(Ask(dialogPrefab, showReceipt: true)));
            timeout.onClick.AddListener(() => StartCoroutine(ShowNotice(autoClose: true)));
            customSkin.onClick.AddListener(() => StartCoroutine(Ask(signalPrefab)));
            notice.Select();
        }

        private IEnumerator Ask(DialogPanel prefab, bool showReceipt = false)
        {
            var request = DialogPanel.Confirm(_module, prefab, title, message,
                confirmText: confirmLabel, cancelText: cancelLabel);
            yield return request;

            if (!Report(request) || !showReceipt || request.Result != DialogResult.Confirmed)
            {
                yield break;
            }

            // 不在窗口移除或关闭通知中重入开窗。下一帧还要确认原业务上下文有效。
            yield return null;
            if (this && _module.State == ModuleState.Running && panelRoot && panelRoot.isActiveAndEnabled)
            {
                yield return ShowNotice();
            }
        }

        private IEnumerator ShowNotice(bool autoClose = false)
        {
            var request = DialogPanel.Message(_module, dialogPrefab,
                autoClose ? "Signal fading" : "Expedition ready",
                autoClose ? "This signal will close in 3 seconds." : "The north trail is clear. Follow the ridge.",
                confirmText: "Got it");
            if (autoClose)
            {
                StartCoroutine(CloseLater(request.Handle));
            }

            yield return request;
            Report(request);
        }

        private static IEnumerator CloseLater(PanelHandle display)
        {
            yield return new WaitForSecondsRealtime(3f);
            display.TryClose();
        }

        private bool Report(DialogRequest request)
        {
            if (request.Exception != null)
            {
                status.text = "Failed. See Console.";
                Debug.LogException(request.Exception, this);
                return false;
            }

            status.text = request.Result.ToString();
            return true;
        }

        private void OnDestroy()
        {
            if (_module?.State == ModuleState.Running)
            {
                _module.Close();
            }
        }
    }
}
