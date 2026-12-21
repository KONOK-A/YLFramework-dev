using System;
using System.IO;
using System.Xml.Linq;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.PackageManager;
using UnityEditor.UnityLinker;

namespace YLFramework.Editor.Core
{
    internal sealed class PanelInputLinker : IUnityLinkerProcessor
    {
        public int callbackOrder => 0;

        public string GenerateAdditionalLinkXmlFile(BuildReport report, UnityLinkerBuildPipelineData data)
        {
            var package = PackageInfo.FindForAssembly(typeof(PanelInputLinker).Assembly);
            if (package == null)
            {
                throw new InvalidOperationException("Cannot locate the YLFramework package for UI input preservation.");
            }

            // 从处理器所在的安装包显式提供保留规则，避免依赖开发工程的磁盘布局。
            var path = Path.Combine(package.resolvedPath, "Runtime/Core/UI/Input/link.xml");
#if ENABLE_INPUT_SYSTEM
            return path;
#else
            // 未启用新版输入时，仅从本次构建的临时副本移除对应规则，保留包内原件和其他输入规则。
            var document = XDocument.Load(path);
            foreach (var assembly in document.Root.Elements("assembly"))
            {
                if ((string)assembly.Attribute("fullname") == "Unity.InputSystem")
                {
                    assembly.Remove();
                    break;
                }
            }

            var generatedPath = Path.GetFullPath("Temp/YLFramework-PanelInput-link.xml");
            document.Save(generatedPath);
            return generatedPath;
#endif
        }

#if !UNITY_2023_1_OR_NEWER
        public void OnBeforeRun(BuildReport report, UnityLinkerBuildPipelineData data)
        {
        }

        public void OnAfterRun(BuildReport report, UnityLinkerBuildPipelineData data)
        {
        }
#endif
    }
}
