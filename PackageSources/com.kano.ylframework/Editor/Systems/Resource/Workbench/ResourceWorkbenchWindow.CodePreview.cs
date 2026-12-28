using System;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.UIElements;
using YLFramework.Editor.Common;
using static YLFramework.Editor.Resource.ResourceWorkbenchAuthoringView;
using static YLFramework.Editor.Resource.ResourceDeliveryChecks;

namespace YLFramework.Editor.Resource
{
    public sealed partial class ResourceWorkbenchWindow
    {
        private sealed partial class DeliveryView
        {
            private static VisualElement PathRow(VisualElement parent)
            {
                var row = Styled(new VisualElement(), "yl-form-row");
                parent.Add(row);
                return row;
            }

            private static TextField PathField(VisualElement row, string caption, string name, string value, string tooltip)
            {
                var field = Styled(new TextField(caption) { name = name, value = value, tooltip = tooltip }, "yl-form-field");
                // Unity 6 的内部文本控件会消费提示事件。由整个路径框按需显示当前值和用途。
                field.RegisterCallback<TooltipEvent>(evt =>
                {
                    evt.tooltip = string.IsNullOrWhiteSpace(field.value) ? field.tooltip : field.tooltip + "\n" + field.value;
                    evt.rect = field.worldBound;
                    evt.StopImmediatePropagation();
                }, TrickleDown.TrickleDown);
                row.Add(field);
                return field;
            }

            private TextField ArchiveField(VisualElement parent, bool isUpdate)
            {
                var row = PathRow(parent);
                var field = PathField(row, isUpdate ? "历史归档 (.bin)" : "新归档 (.bin)",
                    isUpdate ? "workbench-update-path" : "workbench-full-path",
                    isUpdate ? _session.UpdateArchivePath : _session.FullArchivePath,
                    isUpdate ? "填写目标 Player 对应的可信历史 .bin 状态归档。" : "填写即将新建的 .bin 状态归档路径。");
                field.SetEnabled(_settings);
                field.RegisterValueChangedCallback(evt =>
                {
                    if (isUpdate)
                    {
                        _session.UpdateArchivePath = evt.newValue;
                    }
                    else
                    {
                        _session.FullArchivePath = evt.newValue;
                    }
                    var pending = _window._pendingDeliveryBuild;
                    if (pending?.Session != _session || pending.IsUpdate != isUpdate)
                    {
                        ReportBuildStatus(isUpdate, null);
                    }
                    UpdateBuildActions();
                });
                AddAction(row, isUpdate ? "workbench-update-browse" : "workbench-full-browse", "选择…",
                    () => BrowseArchive(field, isUpdate))
                    .SetEnabled(_settings);
                return field;
            }

            private void BrowseReferenceDirectory(TextField field)
            {
                TryShow(_generationMessage, () =>
                {
                    var initial = Directory.Exists(field.value) ? Path.GetFullPath(field.value) : Application.dataPath;
                    var folder = EditorUtility.OpenFolderPanel("选择输出目录或上级目录", initial, "");
                    if (string.IsNullOrEmpty(folder))
                    {
                        return;
                    }

                    field.value = ReferenceDirectoryAssetPath(folder);
                });
            }

            private void LocateReferenceDirectory()
            {
                var asset = FindReferenceDirectory();
                if (asset)
                {
                    EditorGUIUtility.PingObject(asset);
                }
                else
                {
                    UpdateDirectoryLocation();
                }
            }

            private UnityEngine.Object FindReferenceDirectory()
            {
                var path = _window.referenceDirectory;
                if (string.IsNullOrWhiteSpace(path))
                {
                    return null;
                }

                try
                {
                    var relative = ReferenceDirectoryAssetPath(path);
                    return AssetDatabase.IsValidFolder(relative) ? AssetDatabase.LoadMainAssetAtPath(relative) : null;
                }
                catch (Exception error) when (error is ArgumentException or NotSupportedException or IOException or InvalidOperationException)
                {
                    // 保留正在编辑的路径，由预览报告具体问题。
                    return null;
                }
            }

            private void UpdateDirectoryLocation()
            {
                _locateDirectory.SetEnabled(FindReferenceDirectory());
                _locateDirectory.tooltip = _locateDirectory.enabledSelf ? null : "请选择 Assets 下已导入的输出目录。";
            }

            private ResourceCodeGenerator.ReferencePreview ReviewedCode(string key) =>
                key != null && _session.ReviewedCodeByDirectory.TryGetValue(key, out var code) ? code : null;

            private void PreviewCode() => TryShow(_generationMessage, () =>
            {
                var directory = _window.referenceDirectory;
                ShowCodeReview(ReviewDirectory(directory), ResourceCodeGenerator.PreviewReferences(_settings, directory));
            });

            private void WriteCode() => TryShow(_generationMessage, () =>
            {
                var directory = _window.referenceDirectory;
                var latest = ResourceCodeGenerator.PreviewReferences(_settings, directory);
                if (latest.State == ResourceCodeGenerator.ReferenceState.Blocked)
                {
                    RenderCode(ReviewDirectory(directory), latest);
                    return;
                }

                var key = ResourceReferenceOutput.NormalizeDirectory(directory);
                // 首次可以直接生成。若同一目录已有预览，源码或输出文件变化时先显示最新预览，等待再次确认。
                var reviewed = ReviewedCode(key);
                if (reviewed != null && !SamePreview(reviewed, latest))
                {
                    ShowChangedCodeReview(key, reviewed, latest);
                    return;
                }

                bool changed;
                try
                {
                    changed = ResourceCodeGenerator.GenerateReviewedReferences(directory, latest);
                }
                catch (Exception error) when (error is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException)
                {
                    var current = ResourceCodeGenerator.PreviewReferences(_settings, directory);
                    if (error is ResourceReferenceOutput.OutputChangedException || !SamePreview(latest, current))
                    {
                        ShowChangedCodeReview(key, latest, current);
                        return;
                    }
                    throw;
                }

                // 在 Refresh 触发编译和重建窗口之前显示写入结果。
                _session.ReviewedCodeByDirectory.Remove(key);
                RenderCode(key, ResourceCodeGenerator.PreviewReferences(_settings, directory));
                ShowMessage(_generationMessage, changed ? "已写入常量代码，等待 Unity 编译。" : "常量与现有文件一致。");
                if (changed)
                {
                    EditorApplication.delayCall += () => AssetDatabase.Refresh();
                }
                UpdateDirectoryLocation();
            });

            private void ShowCodeReview(string key, ResourceCodeGenerator.ReferencePreview preview)
            {
                if (key != null && preview.State != ResourceCodeGenerator.ReferenceState.Blocked)
                {
                    _session.ReviewedCodeByDirectory[key] = preview;
                }
                RenderCode(key, preview, expand: true);
            }

            private void ShowChangedCodeReview(string key, ResourceCodeGenerator.ReferencePreview previous,
                ResourceCodeGenerator.ReferencePreview preview)
            {
                ShowCodeReview(key, preview);
                if (preview.State != ResourceCodeGenerator.ReferenceState.Blocked)
                {
                    var reason = previous.OutputFingerprint != preview.OutputFingerprint || previous.Source == preview.Source
                        ? "受管输出已变化。"
                        : "待生成的常量代码已变化。";
                    ShowMessage(_generationMessage, reason + "已更新预览。核对后再次选择生成并写入代码。", isNeutral: true);
                }
            }

            private void RenderCode(string key, ResourceCodeGenerator.ReferencePreview preview, bool expand = false)
            {
                if (!_directoryComparer.Equals(_previewDirectory, key))
                {
                    _code?.RemoveFromHierarchy();
                    _code = null;
                    _codeSource = null;
                    _codeHighlight = null;
                    _codeText = null;
                    _isCodeExpanded = false;
                    _previewDirectory = key;
                }

                var state = preview?.State;
                var isBlocked = state == ResourceCodeGenerator.ReferenceState.Blocked;
                ShowMessage(_generationMessage, preview?.Message, isError: isBlocked);
                var status = state switch
                {
                    null => "尚未预览",
                    ResourceCodeGenerator.ReferenceState.New => "将新建文件",
                    ResourceCodeGenerator.ReferenceState.Changed => "将更新文件",
                    ResourceCodeGenerator.ReferenceState.Unchanged => "与现有文件一致",
                    _ => "生成受阻"
                };
                _codeSummary.text = preview != null
                    ? $"地址 {preview.AddressCount} 个 · 标签 {preview.LabelCount} 个 · {status}" : status;

                var sourceText = preview?.Source;
                var hasSource = !string.IsNullOrEmpty(sourceText);
                var unavailable = isBlocked ? "处理受阻项后再预览代码。" : "请先预览代码。";
                _toggleCode.tooltip = hasSource ? null : unavailable;
                _toggleCode.SetEnabled(hasSource);
                _copyCode.tooltip = hasSource ? null : unavailable;
                _copyCode.SetEnabled(hasSource);
                if (!hasSource)
                {
                    _code?.RemoveFromHierarchy();
                    _toggleCode.text = ShowCode;
                    _toggleCode.RemoveFromClassList("yl-disclosure-open");
                    return;
                }

                if (_code == null)
                {
                    CreateCodePreview();
                }
                if (_codeText != sourceText)
                {
                    _codeText = sourceText;
                    // Unity 2022 即使关闭转义解析也会解码 Unicode 序列。成对的反斜杠会按字面显示并保留原生选区。
                    _codeSource.text = sourceText.Replace(@"\", @"\\");
                    RefreshCodeHighlight();
                }
                if (_code.parent == null)
                {
                    _preview.Add(_code);
                }
                SetCodeExpanded((expand && !isBlocked) || _isCodeExpanded);
            }

            private void SetCodeExpanded(bool isExpanded)
            {
                _isCodeExpanded = isExpanded;
                _code.style.display = isExpanded ? DisplayStyle.Flex : DisplayStyle.None;
                _toggleCode.text = isExpanded ? "收起代码" : ShowCode;
                _toggleCode.EnableInClassList("yl-disclosure-open", isExpanded);
            }

            private void CreateCodePreview()
            {
                _code = new ScrollView { name = "workbench-reference-code" };
                _code.AddToClassList("yl-delivery-code");
                RevealWhenShown(_code, () => _isCodeExpanded);
                var source = Styled(LiteralLabel(""), "yl-delivery-code-text");
                source.parseEscapeSequences = true;
                source.selection.isSelectable = true;
                source.RegisterCallback<CustomStyleResolvedEvent>(evt =>
                {
                    // 只读 Label 绘制选区时读取 selectionColor，需在主题变化时同步 USS 颜色。
                    if (evt.customStyle.TryGetValue(_selectionColor, out var color))
                    {
#pragma warning disable CS0618
                        source.selection.selectionColor = color;
#pragma warning restore CS0618
                    }

                    if (_codeSource == source && _isCodeHighlightDark != _window.rootVisualElement.ClassListContains("yl-dark"))
                    {
                        RefreshCodeHighlight();
                    }
                });
                _codeSource = source;
                _codeHighlight = Styled(new Label
                {
                    name = "workbench-reference-code-highlight",
                    enableRichText = true,
                    parseEscapeSequences = true,
                    pickingMode = PickingMode.Ignore
                }, "yl-delivery-code-highlight");
#if UNITY_6000_2_OR_NEWER
                // Advanced Text 的默认换行会折叠缩进，减少原生选择和复制中的字符。
                source.style.whiteSpace = WhiteSpace.PreWrap;
                _codeHighlight.style.whiteSpace = WhiteSpace.PreWrap;
#endif
                var codeText = new VisualElement();
                codeText.Add(source);
                codeText.Add(_codeHighlight);
                _code.Add(codeText);
            }

            private void RefreshCodeHighlight()
            {
                _isCodeHighlightDark = _window.rootVisualElement.ClassListContains("yl-dark");
                var source = _codeText;
                var markup = new StringBuilder(source.Length);
                var position = 0;
                foreach (var token in CSharpSyntax.Tokenize(source))
                {
                    AppendCodeLiteral(markup, source, position, token.Start);
                    var color = CSharpCodePalette.ColorFor(token.Kind, _isCodeHighlightDark);
                    markup.Append("<color=#").Append(ColorUtility.ToHtmlStringRGB(color)).Append('>');
                    position = token.Start + token.Length;
                    AppendCodeLiteral(markup, source, token.Start, position);
                    markup.Append("</color>");
                }
                AppendCodeLiteral(markup, source, position, source.Length);
                _codeHighlight.text = markup.ToString();
            }

            private static void AppendCodeLiteral(StringBuilder markup, string source, int start, int end)
            {
                if (start == end)
                {
                    return;
                }

                markup.Append("<noparse>");
                for (var index = start; index < end; index++)
                {
                    if (source[index] == '\\')
                    {
                        markup.Append(source, start, index - start).Append(@"\\");
                    }
                    else if (source[index] == '<')
                    {
                        // 将左尖括号和后续原文字面片段隔开，避免 C# 字符串被当成富文本标签。
                        markup.Append(source, start, index + 1 - start).Append("</noparse><noparse>");
                    }
                    else
                    {
                        continue;
                    }
                    start = index + 1;
                }
                markup.Append(source, start, end - start).Append("</noparse>");
            }
        }
    }
}
