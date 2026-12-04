using System;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using YLFramework.Editor.Resource;

namespace YLFramework.Integrations.HybridCLR.Editor
{
    /// <summary>编排 Addressables 原生基座及内容更新构建。</summary>
    public sealed class HybridCLRWindow : EditorWindow
    {
        [SerializeField] private HybridCLRBuildProfile profile;
        private Vector2 _scroll;
        private string _message;
        private MessageType _messageType;
        private HybridCLRBuildReport _report;

        [MenuItem("YLFramework/HybridCLR 构建", false, 11)]
        private static void Open() => GetWindow<HybridCLRWindow>();

        private void OnEnable()
        {
            titleContent = new GUIContent("YL HybridCLR 构建");
            minSize = new Vector2(360, 240);
        }

        private void OnGUI()
        {
            using var scroll = new EditorGUILayout.ScrollViewScope(_scroll);
            _scroll = scroll.scrollPosition;
            EditorGUILayout.HelpBox("请使用格式版本为 2 的构建配置和 Addressables 正式条目。" +
                "内容更新依赖兼容的冻结原生基座。代码加载后如需更新，请重启应用。", MessageType.Info);
            if (GUILayout.Button("打开 HybridCLR 官方设置"))
            {
                SettingsService.OpenProjectSettings("Project/HybridCLR Settings");
            }
            if (GUILayout.Button("打开资源工作台"))
            {
                ResourceWorkbenchWindow.OpenWorkbench();
            }
            profile = (HybridCLRBuildProfile)EditorGUILayout.ObjectField(
                "构建配置", profile, typeof(HybridCLRBuildProfile), false);
            if (GUILayout.Button("新建 Addressables 构建配置"))
            {
                var path = EditorUtility.SaveFilePanelInProject(
                    "新建 HybridCLR 构建配置", "HybridCLRBuildProfile", "asset", "请选择新配置的保存路径。");
                if (!string.IsNullOrEmpty(path))
                {
                    Run(() => profile = HybridCLRProfileTools.Create(path));
                }
            }
            if (profile)
            {
                using (var data = new SerializedObject(profile))
                {
                    HybridCLRBuildProfileInspector.DrawProfile(data);
                }
                if (GUILayout.Button("保存当前配置"))
                {
                    Run(() => AssetDatabase.SaveAssetIfDirty(profile));
                }
                if (GUILayout.Button("检查构建输入（只读）"))
                {
                    Run(() =>
                    {
                        var result = HybridCLRProfileTools.Inspect(profile);
                        _message = string.Join("\n", result.Errors.Concat(result.Warnings)) +
                            "\n程序集：" + string.Join("、", result.Assemblies);
                        _messageType = result.HasSucceeded ? MessageType.Info : MessageType.Error;
                    });
                }
                if (GUILayout.Button("登记已生成的 Addressables 条目"))
                {
                    Run(() =>
                    {
                        HybridCLRProfileTools.MapGeneratedResources(profile);
                        _message = "已登记生成条目。请手动保存对应的 Addressables 分组和设置。内容构建尚未执行。";
                        _messageType = MessageType.Info;
                    });
                }
                if (GUILayout.Button("检查原生构建环境"))
                {
                    Run(() => _report = HybridCLRBuildPipeline.Validate(profile));
                }
                if (GUILayout.Button("构建新原生基座及 Addressables 内容"))
                {
                    var path = EditorUtility.SaveFilePanel("新建 Windows 原生 Player", "", "YLHybridCLR.exe", "exe");
                    if (!string.IsNullOrEmpty(path) && EditorUtility.DisplayDialog("构建新基座",
                        "将构建正式 Addressables 内容和原生 Player，并冻结一份新基线。输出必须使用新建的本地路径。",
                        "构建", "取消"))
                    {
                        Run(() => _report = HybridCLRBuildPipeline.BuildBasePlayer(profile, new BuildPlayerOptions
                        {
                            target = profile.target,
                            targetGroup = BuildTargetGroup.Standalone,
                            subtarget = (int)StandaloneBuildSubtarget.Player,
                            scenes = EditorBuildSettings.scenes.Where(scene => scene.enabled).Select(scene => scene.path).ToArray(),
                            options = profile.development ? BuildOptions.Development : BuildOptions.None,
                            locationPathName = Path.GetFullPath(path)
                        }));
                    }
                }
                if (GUILayout.Button("基于冻结基座构建内容更新") &&
                    EditorUtility.DisplayDialog("构建内容更新",
                        "将编译代码、校验冻结基座的原生兼容性，并使用归档的 Addressables 内容状态在本地构建更新。" +
                        "运行中的应用需要重启以加载更新后的代码。", "构建更新", "取消"))
                {
                    Run(() => _report = HybridCLRBuildPipeline.PublishPatch(profile));
                }
            }
            if (!string.IsNullOrEmpty(_message))
            {
                EditorGUILayout.HelpBox(_message, _messageType);
            }
            if (_report != null)
            {
                EditorGUILayout.HelpBox(FormatReport(_report), _report.HasSucceeded ? MessageType.Info : MessageType.Error);
            }
        }

        private static string FormatReport(HybridCLRBuildReport report)
        {
            var text = new StringBuilder();
            foreach (var stage in report.Stages)
            {
                var label = stage.Name switch
                {
                    "Preflight" => "原生构建环境检查",
                    "PlayerPreflight" => "Player 构建选项检查",
                    "Compile" => "编译程序集",
                    "Il2CppDef" => "生成 IL2CPP 配置",
                    "LinkXml" => "生成 link.xml",
                    "EmptyMethodBridge" => "生成空方法桥接",
                    "StripAot" => "裁剪 AOT 程序集",
                    "FullMethodBridge" => "生成完整方法桥接",
                    "Manifest" => "生成代码清单",
                    "PayloadCommit" => "提交代码载荷",
                    "AddressablesContent" => "构建 Addressables 内容",
                    "Player" => "构建原生 Player",
                    "Baseline" => "冻结基线",
                    "ReadBaseline" => "读取冻结基线",
                    "PatchCompatibility" => "校验补丁兼容性",
                    "AddressablesContentUpdate" => "构建 Addressables 内容更新",
                    _ => stage.Name
                };
                text.Append(label).AppendLine(stage.HasSucceeded ? "：成功" : "：失败");
                if (stage.Error != null)
                {
                    text.AppendLine(stage.Error.ToString());
                }
            }
            if (report.Manifest != null)
            {
                text.Append("代码包 ID：").AppendLine(report.Manifest.CodePackageId);
            }
            if (report.ResourceBuild != null)
            {
                var build = report.ResourceBuild;
                text.AppendLine(build.IsContentUpdate ? "Addressables 内容更新" : "Addressables 全量构建");
                text.Append("构建目标：").Append(build.Target).Append("  配置 ID：").AppendLine(build.ProfileId);
                text.Append("输出路径：").AppendLine(build.Result.OutputPath);
                text.Append("内容状态文件：").AppendLine(build.ContentStatePath);
            }
            if (report.BaselineDirectory != null)
            {
                text.Append("冻结基线目录：").AppendLine(report.BaselineDirectory);
            }
            return text.ToString().TrimEnd();
        }

        private void Run(Action action)
        {
            try
            {
                action();
            }
            catch (Exception error) when (!(error is ExitGUIException))
            {
                _message = error.ToString();
                _messageType = MessageType.Error;
            }
        }
    }
}
