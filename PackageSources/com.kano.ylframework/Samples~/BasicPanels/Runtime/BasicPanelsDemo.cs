using System;
using System.Collections;
using UnityEngine;
using UnityEngine.UI;
using YLFramework.Core;

namespace YLFramework.Samples.BasicPanels
{
    /// <summary>启动样例模块，在同一窗口先后展示记录 A 和 B，演示旧的关闭回调为什么不能关闭新内容。</summary>
    /// <remarks>打开 BasicPanels.unity 并进入 Play，等启动完成后依次点击 Open A、Present B、Run A callback。
    /// 预期看到 False，B 继续显示。两个窗口都直接引用预制体，无需启动资源服务。</remarks>
    public sealed class BasicPanelsDemo : MonoBehaviour
    {
        [SerializeField] private UIRootContext panelRoot;
        [SerializeField] private RecordPanel recordPrefab;
        [SerializeField] private GuidePanel guidePrefab;
        [SerializeField] private Button openRecordButton;
        [SerializeField] private Button openGuideButton;
        [SerializeField] private Text status;

        private SampleModule _module;
        private Func<bool> _closeRecordA;

        internal sealed class SampleModule : Module
        {
            internal BasicPanelsDemo Demo
            {
                get;
            }

            internal SampleModule(BasicPanelsDemo demo) => Demo = demo;

        }

        private IEnumerator Start()
        {
            _module = new SampleModule(this) { PanelRoot = panelRoot };
            var startup = ModuleManager.StartUpModule(_module);
            yield return startup;

            if (!this)
            {
                yield break;
            }
            if (startup.Exception != null)
            {
                status.text = "Sample module failed to start. See the Console.";
                Debug.LogException(startup.Exception, this);
                yield break;
            }

            // 等到请求完成时，模块可能已被其他回调关闭或重启。只给本轮启动仍有效的界面开放入口。
            if (!startup.IsCurrent)
            {
                yield break;
            }
            openRecordButton.interactable = true;
            openGuideButton.interactable = true;
            status.text = "Ready to open record A.";
        }

        /// <summary>启动完成后由 Open A 按钮调用，显示记录 A 并保存仅能关闭本次展示的回调。</summary>
        public void OpenRecordA()
        {
            var record = _module.OpenPanel(recordPrefab, new RecordPanelArgs(
                "Record A", "The first display saves a close callback for this record.", true));

            // 延迟动作在提交时捕获句柄，执行时不从可复用的 Panel 组件重新取句柄。
            PanelHandle handle = record.CaptureHandle();
            _closeRecordA = handle.TryClose;
        }

        /// <summary>启动完成后从同一模块打开无参的操作说明窗口。</summary>
        public void OpenGuide() => _module.OpenPanel(guidePrefab);

        internal void PresentRecordB() => _module.OpenPanel(recordPrefab, new RecordPanelArgs(
            "Record B", "The same window now displays a different record. Run A's saved callback.", false));

        internal bool TryCloseRecordA() => _closeRecordA();

        internal void ReportClosed(bool closed)
        {
            status.text = $"Current record closed: {closed}.";
            _closeRecordA = null;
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
