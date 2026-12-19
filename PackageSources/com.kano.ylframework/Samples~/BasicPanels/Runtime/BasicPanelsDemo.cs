using System;
using System.Collections;
using UnityEngine;
using UnityEngine.UI;
using YLFramework.Core;

namespace YLFramework.Samples.BasicPanels
{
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

            if (!startup.IsCurrent)
            {
                yield break;
            }
            openRecordButton.interactable = true;
            openGuideButton.interactable = true;
            status.text = "Ready to open record A.";
        }

        public void OpenRecordA()
        {
            var record = _module.OpenPanel(recordPrefab, new RecordPanelArgs(
                "Record A", "The first display saves a close callback for this record.", true));

            // 延迟动作在提交时捕获句柄，执行时不从可复用的 Panel 组件重新取句柄。
            PanelHandle handle = record.CaptureHandle();
            _closeRecordA = handle.TryClose;
        }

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
