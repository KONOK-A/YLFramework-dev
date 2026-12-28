using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;

namespace YLFramework.Integrations.HybridCLR.Editor
{
    public sealed partial class HybridCLRWindow
    {
        private void BuildResult()
        {
            _resultTitle = null;
            _copyReport = null;
            _staleRow.Clear();
            _staleRow.style.display = DisplayStyle.None;
            _stale = null;
            _inspectionWarnings = null;
            _resultPane.Clear();
            _resultPane.RemoveFromClassList("hybrid-history");
            _resultPane.scrollOffset = Vector2.zero;
            var result = _result;
            var card = AddCard(_resultPane);
            if (result == null)
            {
                AddText(card, "执行检查、登记或构建后，结果会显示在这里。", "yl-card-copy");
                return;
            }

            var row = AddRow(card, "hybrid-result-header");
            _resultTitle = AddText(row, result.Status, "yl-card-title");
            _resultTitle.tooltip = result.ProfilePath;
            _copyReport = AddButton(row, "hybrid-copy", "复制报告", () =>
            {
                if (profile && profile == result.Profile && ReferenceEquals(_result, result))
                {
                    result.RefreshProfileState();
                    YLEditorFeedback.CopyToClipboard(row, FormatResult(result), "已复制完整报告");
                }
            });
            _stale = AddText(_staleRow, "", "yl-warning");
            _stale.name = "hybrid-stale";
            if (result.CanRecheck)
            {
                AddButton(_staleRow, "hybrid-recheck", "重新检查", () =>
                {
                    if (profile && profile == result.Profile && ReferenceEquals(_result, result))
                    {
                        RunCheck(result.Kind);
                    }
                }, primary: true).tooltip = result.Kind == Operation.Inspect ? "重新检查构建输入" : "重新检查原生构建环境";
            }

            if (result.Error != null)
            {
                AddText(card, result.Error.Message, "yl-error");
                AddDiagnostics(result);
            }
            else if (result.Inspection != null)
            {
                AddInspection(card, result.Inspection);
            }
            else if (result.Report != null)
            {
                AddBuildResult(card, result);
            }
            else if (result.Kind == Operation.Register)
            {
                AddText(card, "已登记生成条目。请手动保存对应分组和设置。", "yl-card-copy");
            }
        }

        private void AddInspection(VisualElement card, HybridCLRProfileInspection inspection)
        {
            // 路径、资源与基座检查可能遇到同一前置错误。仅合并视图，复制报告仍保留每条诊断。
            foreach (var error in inspection.Errors.Distinct(StringComparer.Ordinal))
            {
                AddText(card, error, "yl-error");
            }
            if (inspection.Warnings.Count > 0)
            {
                string warnings = string.Join("\n", inspection.Warnings.Distinct(StringComparer.Ordinal));
                _inspectionWarnings = AddText(card, warnings, "yl-warning");
            }

            if (inspection.Assemblies.Length == 0 && !inspection.HasSucceeded)
            {
                return;
            }
            var assemblies = AddCard(_resultPane);
            AddText(assemblies, "程序集", "yl-card-title");
            string names = inspection.Assemblies.Length == 0 ? "无可用程序集结果" : string.Join("、", inspection.Assemblies);
            AddText(assemblies, names, "yl-card-copy");
            if (inspection.Dependencies.Length > 0)
            {
                AddText(assemblies, "包含的热更依赖", "yl-card-title");
                AddText(assemblies, string.Join("、", inspection.Dependencies), "yl-card-copy");
            }
        }

        private void AddBuildResult(VisualElement card, OperationResult result)
        {
            var report = result.Report;
            var firstFailure = report.Stages.FirstOrDefault(stage => !stage.HasSucceeded);
            if (firstFailure != null)
            {
                string failure = StageLabel(firstFailure.Name) + "失败";
                string reason = firstFailure.Error.Message;
                AddText(card, failure == result.Status ? reason : $"{failure}\n{reason}", "yl-error");
            }
            if (report.Stages.Count > 0)
            {
                var stages = AddCard(_resultPane);
                AddText(stages, "已执行阶段", "yl-card-title");
                foreach (var stage in report.Stages)
                {
                    AddText(stages, FormatStage(stage), stage.HasSucceeded ? "yl-card-copy" : "yl-error");
                }
            }

            var outputs = GetOutputs(result);
            if (outputs.Count > 0)
            {
                var files = AddCard(_resultPane);
                AddText(files, report.HasSucceeded ? "构建输出" : "部分输出", "yl-card-title");
                foreach (var output in outputs)
                {
                    AddText(files, output.Label, "yl-muted");
                    var row = AddRow(files, "hybrid-output");
                    AddText(row, output.Value, "hybrid-path").tooltip = output.Value;
                    AddButton(row, "hybrid-copy-output", "复制",
                        () => YLEditorFeedback.CopyToClipboard(row, output.Value, "已复制" + output.Label))
                        .tooltip = "复制" + output.Label;
                }
            }

            if (firstFailure != null || report.Stages.Any(stage => stage.Diagnostics.Count > 0))
            {
                AddDiagnostics(result);
            }
        }

        private void AddDiagnostics(OperationResult result)
        {
            var detail = new Foldout { text = "异常与诊断", value = false, name = "hybrid-diagnostics" };
            detail.RegisterValueChangedCallback(evt =>
            {
                if (evt.newValue && detail.childCount == 0)
                {
                    AddText(detail, FormatDiagnostics(result), "yl-card-copy");
                }
            });
            AddCard(_resultPane).Add(detail);
        }

        private static List<(string Label, string Value)> GetOutputs(OperationResult result)
        {
            var report = result.Report;
            var resource = report.ResourceBuild;
            var outputs = new List<(string Label, string Value)>();
            Add("代码包 ID", report.Manifest?.CodePackageId);
            Add("Player 路径", report.PlayerBuild != null ? report.PlayerBuild.summary.outputPath : null);
            Add("Addressables 配置 ID", resource?.ProfileId);
            Add("Addressables 输出路径", resource?.Result?.OutputPath);
            Add("Addressables 内容状态文件", resource?.ContentStatePath);
            Add(result.Kind == Operation.BuildUpdate ? "使用的冻结基线目录" : "冻结基线目录", report.BaselineDirectory);
            return outputs;

            void Add(string label, string value)
            {
                if (!string.IsNullOrEmpty(value))
                {
                    outputs.Add((label, value));
                }
            }
        }

        private static string FormatResult(OperationResult result)
        {
            var text = new StringBuilder(result.Status);
            text.AppendLine().Append("配置  ").AppendLine(result.ProfileName);
            text.AppendLine(result.ProfilePath);
            if (result.IsStale)
            {
                text.AppendLine(result.StaleReason);
            }

            if (result.Inspection != null)
            {
                foreach (var error in result.Inspection.Errors)
                {
                    text.Append("错误  ").AppendLine(error);
                }

                foreach (var warning in result.Inspection.Warnings)
                {
                    text.Append("警告  ").AppendLine(warning);
                }

                text.Append("程序集  ").AppendLine(string.Join("、", result.Inspection.Assemblies));
                if (result.Inspection.Dependencies.Length > 0)
                {
                    text.Append("包含的热更依赖  ").AppendLine(string.Join("、", result.Inspection.Dependencies));
                }
            }

            if (result.Report != null)
            {
                foreach (var stage in result.Report.Stages)
                {
                    text.AppendLine(FormatStage(stage, includeId: true));
                }

                var outputs = GetOutputs(result);
                if (outputs.Count > 0)
                {
                    text.AppendLine(result.Report.HasSucceeded ? "构建输出" : "部分输出");
                    foreach (var (label, value) in outputs)
                    {
                        text.Append(label).Append("  ").AppendLine(value);
                    }
                }
            }

            string diagnostics = FormatDiagnostics(result);
            if (diagnostics.Length != 0)
            {
                text.AppendLine().AppendLine("异常与诊断").AppendLine(diagnostics);
            }

            return text.ToString().TrimEnd();
        }

        private static string FormatDiagnostics(OperationResult result)
        {
            if (result.Error != null)
            {
                return result.Error.ToString();
            }

            var text = new StringBuilder();
            if (result.Report != null)
            {
                foreach (var stage in result.Report.Stages)
                {
                    if (stage.Error == null && stage.Diagnostics.Count == 0)
                    {
                        continue;
                    }

                    text.AppendLine(FormatStage(stage, includeId: true));
                    if (stage.Error != null)
                    {
                        text.AppendLine(stage.Error.ToString());
                    }

                    foreach (var diagnostic in stage.Diagnostics)
                    {
                        text.AppendLine(diagnostic);
                    }
                }
            }

            return text.ToString().TrimEnd();
        }

        private static string FormatStage(HybridCLRBuildStageResult stage, bool includeId = false)
        {
            string label = StageLabel(stage.Name);
            if (includeId && label != stage.Name)
            {
                label += $" [{stage.Name}]";
            }

            return label + (stage.HasSucceeded ? "  ·  成功" : "  ·  失败");
        }

        private static string StageLabel(string name) => name switch
        {
            "Preflight" => "原生构建环境检查",
            "PlayerPreflight" => "Player 构建选项检查",
            "Compile" => "编译程序集",
            "Il2CppDef" => "生成 Il2CppDef",
            "LinkXml" => "生成 link.xml",
            "EmptyMethodBridge" => "生成空 MethodBridge",
            "StripAot" => "裁剪 AOT 程序集",
            "FullMethodBridge" => "生成完整 MethodBridge",
            "Manifest" => "生成代码清单",
            "PayloadCommit" => "写入代码资产",
            "AddressablesContent" => "构建 Addressables 内容",
            "Player" => "构建原生 Player",
            "Baseline" => "冻结基线",
            "ReadBaseline" => "读取冻结基线",
            "PatchCompatibility" => "校验补丁兼容性",
            "AddressablesContentUpdate" => "构建 Addressables 内容更新",
            _ => name
        };

        private enum Page
        {
            Profile,
            Build,
            Result
        }

        private enum Operation
        {
            Inspect,
            Preflight,
            Register,
            BuildBase,
            BuildUpdate
        }

        private sealed class OperationResult
        {
            private readonly string _inputState;
            private readonly string _baseState;
            private readonly bool _saved;
            private readonly bool _baseSaved;

            public HybridCLRBuildProfile Profile
            {
                get;
            }
            public string ProfileName
            {
                get;
            }
            public string ProfilePath
            {
                get;
            }
            public Operation Kind
            {
                get;
            }
            public HybridCLRProfileInspection Inspection
            {
                get; set;
            }
            public HybridCLRBuildReport Report
            {
                get; set;
            }
            public Exception Error
            {
                get; set;
            }
            internal bool CanRecheck => Kind is Operation.Inspect or Operation.Preflight;
            public bool IsStale => !string.IsNullOrEmpty(StaleReason);
            internal string StaleReason
            {
                get; private set;
            }

            internal bool HasSucceeded => Error == null &&
                (Inspection?.HasSucceeded ?? Report?.HasSucceeded ?? Kind == Operation.Register);

            public string Status
            {
                get
                {
                    string title = Kind switch
                    {
                        Operation.Inspect => "构建输入检查",
                        Operation.Preflight => "原生构建环境检查",
                        Operation.Register => "资源登记",
                        Operation.BuildBase => "新基座构建",
                        _ => "内容更新构建"
                    };
                    if (!HasSucceeded)
                    {
                        return title + "失败";
                    }

                    return title + (Kind is Operation.Inspect or Operation.Preflight ? "通过" : "完成");
                }
            }

            public OperationResult(Operation kind, HybridCLRBuildProfile profile)
            {
                Kind = kind;
                Profile = profile;
                ProfileName = profile.name;
                ProfilePath = AssetDatabase.GetAssetPath(profile);
                _inputState = EditorJsonUtility.ToJson(profile);
                _baseState = BaseState();
                _saved = EditorUtility.IsPersistent(profile) && !EditorUtility.IsDirty(profile);
                _baseSaved = HasSavedBase(profile);
            }

            public void RefreshProfileState()
            {
                // 被引用资产的字段变化不会改变当前配置的 JSON。检查本身还会读取保存状态。
                bool saved = EditorUtility.IsPersistent(Profile) && !EditorUtility.IsDirty(Profile);
                if (ProfilePath != AssetDatabase.GetAssetPath(Profile) || _inputState != EditorJsonUtility.ToJson(Profile))
                {
                    StaleReason = "配置已修改，此结果来自修改前的配置。";
                }
                else if (_baseState != BaseState())
                {
                    StaleReason = "基座配置已修改，此结果来自修改前的配置。";
                }
                else if (CanRecheck && (_saved != saved || _baseSaved != HasSavedBase(Profile)))
                {
                    StaleReason = "保存状态已变化，请重新检查。";
                }
                else
                {
                    StaleReason = string.Empty;
                }
            }

            private string BaseState()
            {
                return Kind != Operation.Register && Profile.baseProfile
                    ? EditorJsonUtility.ToJson(Profile.baseProfile) : null;
            }
        }
    }
}
