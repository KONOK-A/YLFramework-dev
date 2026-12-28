using System;
using System.Runtime.CompilerServices;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using YLFramework.Editor.Common;
using YLFramework.Overlap;

[assembly: InternalsVisibleTo("YLFramework.Overlap.Tests.EditMode")]

namespace YLFramework.Editor.Overlap
{
    [CustomEditor(typeof(OverlapDetector2D)), CanEditMultipleObjects]
    internal sealed class OverlapDetector2DInspector : OverlapDetectorInspector
    {
    }

    [CustomEditor(typeof(OverlapDetector3D)), CanEditMultipleObjects]
    internal sealed class OverlapDetector3DInspector : OverlapDetectorInspector
    {
    }

    internal abstract class OverlapDetectorInspector : UnityEditor.Editor
    {
        private const string ProjectionError = "二维中心手柄已禁用。本地 XY 到世界 XY 的投影不可逆或精度不稳定。点查询仍可使用，可在 Inspector 中编辑局部中心。";
        private const string AreaTooltip = "每对相邻节点构成世界 XY 轴对齐边界框（AABB）。路径不闭合，缺失或零宽高的节点对会跳过，非有限坐标或边界溢出会使结果无效。";
        private const string Shape2DTooltip = "使用组件的局部 XY。体积轴必须保持在世界 XY 平面，圆形、胶囊和扇区要求均匀 XY 缩放。";
        private const string Shape3DTooltip = "使用组件的局部坐标。圆形几何要求均匀 XYZ 缩放。扇区和圆锥使用保守凸体近似，查询需要播放模式，支持 BoxCollider、SphereCollider 和 CapsuleCollider 目标。";

        private static readonly GUIContent[] _triggerOptions =
        {
            new GUIContent(nameof(QueryTriggerInteraction.Ignore), "忽略触发器。"),
            new GUIContent(nameof(QueryTriggerInteraction.Collide), "包含触发器。")
        };
        private static readonly int[] _triggerValues =
        {
            (int)QueryTriggerInteraction.Ignore, (int)QueryTriggerInteraction.Collide
        };
        private static readonly GUIContent[] _samplingOptions =
        {
            new GUIContent(nameof(OverlapSamplingMode.Manual), "由调用方显式采样。"),
            new GUIContent(nameof(OverlapSamplingMode.Update), "逐帧按缩放时间采样。"),
            new GUIContent(nameof(OverlapSamplingMode.FixedUpdate), "在物理更新中按固定步长采样。"),
            new GUIContent(nameof(OverlapSamplingMode.UnscaledUpdate), "逐帧按未缩放时间采样。")
        };
        private static readonly int[] _samplingValues =
        {
            (int)OverlapSamplingMode.Manual, (int)OverlapSamplingMode.Update, (int)OverlapSamplingMode.FixedUpdate,
            (int)OverlapSamplingMode.UnscaledUpdate
        };
        private static readonly GUIContent[] _capsuleDirections =
        {
            new GUIContent("竖直"), new GUIContent("水平")
        };
        private static readonly int[] _capsuleDirectionValues =
        {
            (int)CapsuleDirection2D.Vertical, (int)CapsuleDirection2D.Horizontal
        };

        internal readonly struct Diagnostics
        {
            internal readonly int Count;
            internal readonly int RawCount;
            internal readonly int LastCompleteCount;
            internal readonly int Capacity;
            internal readonly OverlapQueryStatus Status;
            internal readonly OverlapQueryInvalidationReason Reason;
            internal readonly string Error;

            internal Diagnostics(int count, int rawCount, int lastComplete, int capacity,
                OverlapQueryStatus status, OverlapQueryInvalidationReason reason, string error)
            {
                Count = count;
                RawCount = rawCount;
                LastCompleteCount = lastComplete;
                Capacity = capacity;
                Status = status;
                Reason = reason;
                Error = error;
            }
        }

        private bool _singleTarget;
        private Vector3 _centerHandleOffset;
        private bool _showGeometry = true;
        private bool _showSampling = true;
        private bool _showFilter = true;
        private bool _showCapacity;
        private bool _showEvents;
        private bool _showContacts;
        private bool _showPreviewCandidates;
        private int _child;
        private int _previewCapacity = 32;
        private bool _cast;
        private Vector3 _direction = Vector3.right;
        private float _distance = 3;
        private bool _autoSample;
        private float _previewFrequency = 2;
        private double _nextSample;
        private string _previewStatus;
        private MessageType _previewMessageType;
        private Collider2D[] _raw2D;
        private Collider2D[] _accepted2D;
        private RaycastHit2D[] _hits2D;
        private OverlapQueryWorkspace2D _workspace2D;
        private Collider[] _raw3D;
        private Collider[] _accepted3D;
        private RaycastHit[] _hits3D;
        private OverlapQueryWorkspace3D _workspace3D;
        private int _rawCount;
        private int _acceptedCount;
        private int _hitCount;
        private bool TwoD => target is OverlapDetector2D;
        private Component Detector => (Component)target;
        private bool HasSingleSceneSelection => _singleTarget && target && !EditorUtility.IsPersistent(target) &&
            Selection.count == 1 && Selection.Contains(Detector.gameObject);

        private void OnEnable()
        {
            // SceneView 按单个目标调用 OnSceneGUI，回调中不能再读取 targets。
            _singleTarget = targets.Length == 1;
            // 预览独占工作区。取消选择或退出播放时，即使 Inspector 仍锁定此对象也应释放私有三维场景。
            EditorApplication.update += AutoSample;
            Selection.selectionChanged += ReleaseUnselectedWorkspace;
            EditorApplication.playModeStateChanged += PlayModeChanged;
        }

        private void OnDisable()
        {
            EditorApplication.update -= AutoSample;
            Selection.selectionChanged -= ReleaseUnselectedWorkspace;
            EditorApplication.playModeStateChanged -= PlayModeChanged;
            ClearPreview();
            _workspace2D?.Dispose();
            _workspace2D = null;
            ReleaseWorkspace3D();
        }

        private void ReleaseWorkspace3D()
        {
            _workspace3D?.Dispose();
            _workspace3D = null;
        }

        private void ReleaseUnselectedWorkspace()
        {
            if (!HasSingleSceneSelection)
            {
                ReleaseWorkspace3D();
            }
        }

        private void PlayModeChanged(PlayModeStateChange state)
        {
            if (state == PlayModeStateChange.ExitingPlayMode)
            {
                ReleaseWorkspace3D();
            }
        }

        internal static Diagnostics ReadDiagnostics(Component detector)
        {
            if (detector is OverlapDetector2D two)
            {
                var query = two.LastQuery;
                return new Diagnostics(query.Count, query.RawCount, two.LastComplete.Count, two.BufferCapacity,
                    query.Status, query.InvalidationReason, two.ConfigurationError);
            }
            var three = (OverlapDetector3D)detector;
            var result = three.LastQuery;
            return new Diagnostics(result.Count, result.RawCount, three.LastComplete.Count, three.BufferCapacity,
                result.Status, result.InvalidationReason, three.ConfigurationError);
        }

        internal static OverlapShape2D World2D(OverlapDetector2D detector, int index) =>
            detector.TryGetWorldShape(index, out var shape) ? shape :
                throw new InvalidOperationException("区域节点缺失，已跳过此相邻节点对。");

        internal static OverlapShape3D World3D(OverlapDetector3D detector, int index) =>
            detector.Composite.ToWorld(index, detector.transform.localToWorldMatrix);

        internal static string ValidateConfiguration(Component detector)
        {
            try
            {
                using var data = new SerializedObject(detector);
                OverlapDetectionGeometry.ValidateFrequency(data.FindProperty("frequency").floatValue);
                OverlapDetectionGeometry.ValidateMode((OverlapSamplingMode)data.FindProperty("samplingMode").intValue);
                OverlapDetectionGeometry.ValidateCapacity(data.FindProperty("initialCapacity").intValue,
                    data.FindProperty("maxCapacity").intValue);
                if (detector is OverlapDetector2D two)
                {
                    _ = two.Filter;
                    OverlapQueryWorkspace2D.ValidateConfiguration(two.MaxShapesPerCollider, two.MaxVerticesPerShape, two.GeometryTolerance);
                    int count = two.InputShapeCount;
                    two.ValidateAreaNodes();
                    for (int i = 0; i < count; i++)
                    {
                        two.TryGetWorldShape(i, out _);
                    }
                    if (two.Filter.ContactFilter.useTriggers && !Physics2D.queriesHitTriggers)
                    {
                        return "项目已关闭全局二维触发器查询，工具会遵循该设置（TriggerQueriesDisabled）。";
                    }
                }
                else
                {
                    var three = (OverlapDetector3D)detector;
                    _ = three.Filter;
                    OverlapQueryWorkspace3D.ValidateConfiguration(three.RequestedBoundaryError, three.MaxSegments, three.MaxParts, three.MaxHierarchyDepth);
                    for (int i = 0; i < three.Composite.Count; i++)
                    {
                        World3D(three, i);
                    }
                }
                return string.Empty;
            }
            catch (ArgumentException error)
            {
                return DescribeArgumentError(error);
            }
            catch (InvalidOperationException error)
            {
                return DescribeConfigurationError(error.Message);
            }
        }

        private static string DescribeArgumentError(ArgumentException error)
        {
            var description = error.ParamName switch
            {
                "frequency" => "采样频率必须为有限正数。",
                "mode" => "采样模式无效。",
                "initialCapacity" => "初始容量必须大于零且不超过最大容量。",
                "triggerInteraction" => "触发器处理方式无效。请选择 Ignore（忽略）或 Collide（包含）。",
                "contactFilter" when error.Message.StartsWith("Depth", StringComparison.Ordinal)
                    => "最小深度不得大于最大深度，两者均不得为 NaN。",
                "contactFilter" => "最小法线角不得大于最大法线角，角度须在 0° 至 360° 内。",
                "Area local node" => "区域节点的局部坐标必须有限。",
                "Area world node" => "区域节点的世界坐标必须有限。",
                "kind" => "子形状类型无效。",
                "innerRadius" => "内半径必须有限且在零与外半径之间。",
                "angleDegrees" => "张角须大于 0° 且不超过 360°。",
                "capsuleDirection" => "胶囊方向无效。",
                "size" when error.Message.StartsWith("The capsule", StringComparison.Ordinal)
                    => "胶囊轴向长度不得小于直径。",
                "size" => "尺寸必须为有限正数。",
                "radius" or "outerRadius" or "height" => "半径、长度或厚度必须为有限正数。",
                "center" or "point1" or "point2" => "形状坐标必须有限。",
                "angle" or "rotationDegrees" => "旋转角度必须有限。",
                "orientation" => "朝向必须由有效的四元数表示。",
                "shape" => "形状配置无效。",
                "maxShapesPerCollider" => "每个碰撞体的最大形状数无效。",
                "maxVerticesPerShape" => "每个形状的最大顶点数无效。",
                "geometryTolerance" => "几何容差无效。",
                "requestedBoundaryError" => "预期边界误差无效。",
                "maxSegments" => "最大分段数无效。",
                "maxParts" => "最大凸体数无效。",
                "maxHierarchyDepth" => "最大层级深度无效。",
                "previewCapacity" => "预览缓冲容量必须大于零。",
                "direction" => "扫掠方向必须有限且非零。",
                "distance" => "扫掠距离无效。",
                "index" => "请选择一个现有的子形状或区域节点对。",
                _ => null
            };
            return description == null ? "参数校验失败 · " + error.Message : description + $"（{error.ParamName}）";
        }

        private static string DescribeConfigurationError(string error) => error switch
        {
            "Composite cannot be null." => "局部形状并集不能为空。",
            "Local shapes cannot be null." => "局部子形状数组不能为空。",
            "Area positions cannot be null." => "区域局部坐标数组不能为空。",
            "Area transforms cannot be null." => "区域 Transform 节点数组不能为空。",
            "Unknown Area node source." => "区域节点来源无效。",
            "The local-to-world transform must be nonsingular." => "局部到世界的变换必须可逆。",
            "Sheared local geometry cannot be represented by an exact physics shape." => "局部几何发生剪切，无法表示为精确的物理形状。",
            "2D volume axes must remain in the XY plane." => "二维几何的各轴必须位于 XY 平面内。",
            "Circles, capsules and sectors require uniform XY scale, not an elliptical bound."
                => "圆形、胶囊和扇区要求 X、Y 轴缩放比例一致。",
            "Round geometry requires uniform XYZ scale, not an ellipsoidal bound." => "圆形几何要求 X、Y、Z 轴缩放比例一致。",
            "RequiresPlayMode: curved 3D sampling does not create Edit-mode physics scenes."
                => "三维曲面采样需要播放模式（RequiresPlayMode）。",
            _ => "配置诊断 · " + error
        };

        private static string DescribeReason(OverlapQueryInvalidationReason reason) => reason switch
        {
            OverlapQueryInvalidationReason.None => "None · 无失效原因",
            OverlapQueryInvalidationReason.InvalidScene => "InvalidScene · 物理场景无效",
            OverlapQueryInvalidationReason.TriggerQueriesDisabled => "TriggerQueriesDisabled · 触发器查询已禁用",
            OverlapQueryInvalidationReason.WorkspaceRequired => "WorkspaceRequired · 需要工作区",
            OverlapQueryInvalidationReason.UnsupportedGeometry => "UnsupportedGeometry · 不支持此几何",
            OverlapQueryInvalidationReason.GeometryBudgetExceeded => "GeometryBudgetExceeded · 超过几何预算",
            OverlapQueryInvalidationReason.InvalidGeometry => "InvalidGeometry · 几何无效",
            OverlapQueryInvalidationReason.UnsupportedCast => "UnsupportedCast · 不支持此形状的扫掠",
            OverlapQueryInvalidationReason.RequiresPlayMode => "RequiresPlayMode · 三维曲面查询需要播放模式",
            OverlapQueryInvalidationReason.CookingFailed => "CookingFailed · 凸体烘焙失败",
            _ => reason.ToString()
        };

        private static string DescribeStatus(OverlapQueryStatus status) => status switch
        {
            OverlapQueryStatus.Complete => "Complete · 完整",
            OverlapQueryStatus.MayBeTruncated => "MayBeTruncated · 可能已截断",
            OverlapQueryStatus.Invalidated => "Invalidated · 无效",
            _ => status.ToString()
        };

        private static string DescribePreview(OverlapQueryStatus status, OverlapQueryInvalidationReason reason,
            int count, int rawCount)
        {
            string result = $"{DescribeStatus(status)}（Count {count} / RawCount {rawCount}）";
            return reason == OverlapQueryInvalidationReason.None ? result : result + "\n" + DescribeReason(reason);
        }

        public override void OnInspectorGUI()
        {
            if (!target)
            {
                return;
            }

            serializedObject.Update();
            var inspected = targets;
            bool hasPrefabAsset = Array.Exists(inspected, EditorUtility.IsPersistent);

            using (new EditorGUI.DisabledScope(true))
            {
                DrawField(serializedObject.FindProperty("m_Script"), "脚本");
            }
            if (DrawSection("几何", ref _showGeometry))
            {
                DrawGeometry(hasPrefabAsset);
            }
            DrawSection("采样", ref _showSampling, hasPrefabAsset, DrawSampling);
            DrawSection("过滤", ref _showFilter, hasPrefabAsset, DrawFilter);
            DrawSection("容量与几何预算", ref _showCapacity, hasPrefabAsset, DrawCapacity);
            DrawSection("事件", ref _showEvents, hasPrefabAsset, DrawEvents);
            if (!hasPrefabAsset && serializedObject.ApplyModifiedProperties())
            {
                ClearPreview();
                SceneView.RepaintAll();
            }

            string configurationError = string.Empty;
            foreach (var item in inspected)
            {
                if (!item)
                {
                    continue;
                }

                configurationError = ValidateConfiguration((Component)item);
                if (configurationError.Length > 0)
                {
                    string message = inspected.Length == 1 ? configurationError : $"{item.name} · {configurationError}";
                    EditorGUILayout.HelpBox(message, MessageType.Error);
                    break;
                }
            }
            if (hasPrefabAsset)
            {
                EditorGUILayout.HelpBox("共享 Prefab 资产在此处为只读。可进入 Prefab 模式或选择场景实例编辑。",
                    MessageType.Info);
                return;
            }
            if (inspected.Length != 1)
            {
                EditorGUILayout.HelpBox("多选可编辑序列化设置。运行诊断、预览和手柄需要单选实例。", MessageType.Info);
                return;
            }

            DrawRuntimeStatus();
            DrawPreview(configurationError.Length == 0);
        }

        private void DrawRuntimeStatus()
        {
            EditorGUILayout.Space(6f);
            EditorGUILayout.LabelField("运行状态", EditorStyles.boldLabel);
            bool isPlaying = Application.isPlaying;
            var two = target as OverlapDetector2D;
            var three = target as OverlapDetector3D;
            bool isRunning = TwoD ? two.IsRunning : three.IsRunning;
            bool isSampling = TwoD ? two.IsSampling : three.IsSampling;
            if (isPlaying)
            {
                var diagnostic = ReadDiagnostics(Detector);
                string status = diagnostic.Status == OverlapQueryStatus.Invalidated &&
                    diagnostic.Reason == OverlapQueryInvalidationReason.None && string.IsNullOrEmpty(diagnostic.Error)
                    ? "尚无可靠结果"
                    : DescribeStatus(diagnostic.Status);
                EditorGUILayout.LabelField("运行 / 采样中", (isRunning ? "是" : "否") + " / " + (isSampling ? "是" : "否"));
                EditorGUILayout.LabelField("最近查询", status, EditorStyles.wordWrappedLabel);
                if (diagnostic.Reason != OverlapQueryInvalidationReason.None)
                {
                    EditorGUILayout.LabelField("失效原因", DescribeReason(diagnostic.Reason), EditorStyles.wordWrappedLabel);
                }
                EditorGUILayout.LabelField(new GUIContent("Count", "最近尝试的唯一有效目标数。"),
                    new GUIContent(diagnostic.Count.ToString()));
                EditorGUILayout.LabelField(new GUIContent("RawCount", "最近尝试的原生命中累加数，包含子形状之间的重复命中。"),
                    new GUIContent(diagnostic.RawCount.ToString()));
                EditorGUILayout.LabelField(new GUIContent("LastComplete", "上次完整提交的接触数，当前结果无效或可能截断时仍保留。"),
                    new GUIContent(diagnostic.LastCompleteCount.ToString()));
                EditorGUILayout.LabelField("已分配缓冲容量", diagnostic.Capacity.ToString());
                if (!string.IsNullOrEmpty(diagnostic.Error))
                {
                    EditorGUILayout.HelpBox(DescribeConfigurationError(diagnostic.Error), MessageType.Error);
                }
                if (three && three.GeometryWorkspace != null)
                {
                    var workspace = three.GeometryWorkspace;
                    DrawGeometryStatistics(workspace);
                    if (workspace.GeometryReason != OverlapQueryInvalidationReason.None)
                    {
                        EditorGUILayout.HelpBox(DescribeReason(workspace.GeometryReason), MessageType.Warning);
                    }
                    if (workspace.CookingError.Length != 0)
                    {
                        EditorGUILayout.HelpBox("原生凸体烘焙 · " + workspace.CookingError, MessageType.Error);
                    }
                }
            }
            else
            {
                EditorGUILayout.LabelField("运行诊断在 Play Mode 更新。");
            }

            if (isPlaying)
            {
                EditorGUILayout.LabelField("完整采样可能派发接触事件。", EditorStyles.wordWrappedMiniLabel);
            }
            using (new EditorGUI.DisabledScope(!isPlaying || !isRunning || isSampling ||
                !((MonoBehaviour)Detector).isActiveAndEnabled))
            {
                if (GUILayout.Button(new GUIContent("采样并更新接触",
                        "立即采样当前运行中的检测器。完整结果会更新接触状态并派发事件。")))
                {
                    if (TwoD)
                    {
                        two.Sample();
                    }
                    else
                    {
                        three.Sample();
                    }
                }
            }
            if (!isPlaying)
            {
                return;
            }

            _showContacts = EditorGUILayout.Foldout(_showContacts,
                new GUIContent("上次完整目标", "最近一次完整采样提交的目标。查询无效或截断时仍保留。"), true);
            if (_showContacts)
            {
                using var indent = new EditorGUI.IndentLevelScope();
                if (TwoD)
                {
                    foreach (var contact in two.LastComplete)
                    {
                        DrawReference("标识 " + contact.Identity, contact.Target);
                    }
                }
                else
                {
                    foreach (var contact in three.LastComplete)
                    {
                        DrawReference("标识 " + contact.Identity, contact.Target);
                    }
                }
            }
        }

        private static void DrawGeometryStatistics(OverlapQueryWorkspace3D workspace)
        {
            const string SegmentTooltip = "当前扇区或圆锥的细分段数。";
            const string PartTooltip = "当前工作区中的凸体数量。";
            const string CookTooltip = "当前工作区累计发起的凸体烘焙次数。";
            const string ErrorTooltip = "按细分几何计算的边界偏差上限，以世界单位计。";
            string error = workspace.GeneratedBoundaryError.ToString();
            var summary = new GUIContent(
                $"分段 {workspace.SegmentCount} · 凸体 {workspace.PartCount} · 烘焙 {workspace.CookCount} · 误差 {error}",
                $"{SegmentTooltip}\n{PartTooltip}\n{CookTooltip}\n{ErrorTooltip}");

            // 给 Inspector 的内边距和纵向滚动条留出空间。
            const float InspectorGutterPoints = 40f;
            float valueWidth = EditorGUIUtility.currentViewWidth - EditorGUIUtility.labelWidth - InspectorGutterPoints;
            if (EditorStyles.label.CalcSize(summary).x <= valueWidth)
            {
                EditorGUILayout.LabelField(new GUIContent("几何统计", summary.tooltip), summary);
                return;
            }

            EditorGUILayout.LabelField(new GUIContent("分段数", SegmentTooltip),
                new GUIContent(workspace.SegmentCount.ToString()));
            EditorGUILayout.LabelField(new GUIContent("凸体数", PartTooltip),
                new GUIContent(workspace.PartCount.ToString()));
            EditorGUILayout.LabelField(new GUIContent("烘焙次数", CookTooltip),
                new GUIContent(workspace.CookCount.ToString()));
            EditorGUILayout.LabelField(new GUIContent("细分边界误差", ErrorTooltip), new GUIContent(error));
        }

        private void DrawPreview(bool hasValidConfiguration)
        {
            EditorGUILayout.Space(6f);
            EditorGUILayout.LabelField("编辑器预览", EditorStyles.boldLabel);
            bool usesArea = TwoD && ((OverlapDetector2D)target).UsesArea;
            using (var changed = new EditorGUI.ChangeCheckScope())
            {
                var childLabel = usesArea
                    ? new GUIContent("区域相邻节点对", "从 0 开始。索引 i 预览以第 i 和第 i+1 个节点为对角点的世界 XY 矩形。")
                    : new GUIContent("子形状 / 中心手柄", "从 0 开始。指定要预览的子形状，也决定场景中显示哪个中心手柄。");
                _child = EditorGUILayout.IntField(childLabel, _child);
                _previewCapacity = EditorGUILayout.IntField(new GUIContent("预览缓冲容量",
                    "编辑器预览单次查询的缓冲槽位数，须为正数。填满时结果可能被截断。"), _previewCapacity);
                _cast = EditorGUILayout.Toggle(new GUIContent("Cast", "额外扫掠当前子形状并显示命中。"), _cast);
                if (_cast)
                {
                    var directionLabel = new GUIContent("世界扫掠方向",
                        "用世界坐标填写有限、非零向量。2D 使用 X 和 Y。方向会自动归一化。");
                    if (TwoD)
                    {
                        Vector2 direction = EditorGUILayout.Vector2Field(directionLabel, _direction);
                        _direction = new Vector3(direction.x, direction.y, _direction.z);
                    }
                    else
                    {
                        _direction = EditorGUILayout.Vector3Field(directionLabel, _direction);
                    }
                    _distance = EditorGUILayout.FloatField(new GUIContent("世界扫掠距离",
                        "沿指定方向扫掠的最大距离，以世界单位计。允许 0，须为有限非负数。"), _distance);
                }
                if (changed.changed)
                {
                    ClearPreview();
                    SceneView.RepaintAll();
                }
            }

            bool requiresPlayMode = false;
            bool supportsCast = true;
            if (hasValidConfiguration && _child >= 0)
            {
                if (TwoD)
                {
                    var detector = (OverlapDetector2D)target;
                    if (!usesArea && _child < detector.InputShapeCount)
                    {
                        var shape = World2D(detector, _child);
                        if (!TryLocalCenter2D(detector.transform.localToWorldMatrix, shape.Center, out _))
                        {
                            EditorGUILayout.HelpBox(ProjectionError, MessageType.Warning);
                        }
                        supportsCast = shape.Kind != OverlapShapeKind2D.Sector;
                    }
                }
                else
                {
                    var detector = (OverlapDetector3D)target;
                    if (_child < detector.Composite.Count && World3D(detector, _child).NeedsWorkspace)
                    {
                        requiresPlayMode = !Application.isPlaying;
                        supportsCast = false;
                    }
                }
            }
            if (requiresPlayMode)
            {
                EditorGUILayout.HelpBox(DescribeReason(OverlapQueryInvalidationReason.RequiresPlayMode), MessageType.Info);
            }
            if (_cast && !supportsCast)
            {
                EditorGUILayout.HelpBox("UnsupportedCast · 此形状只支持重叠查询。", MessageType.Info);
            }

            _autoSample = EditorGUILayout.Toggle(new GUIContent("选中时自动采样", "按下方频率刷新编辑器预览。"), _autoSample);
            if (_autoSample)
            {
                _previewFrequency = EditorGUILayout.FloatField(new GUIContent("每秒预览次数",
                    "选中对象时自动刷新预览的频率，须为有限正数。"), _previewFrequency);
                if (!OverlapShape3D.IsFinite(_previewFrequency) || _previewFrequency <= 0)
                {
                    EditorGUILayout.HelpBox("预览频率必须为有限正数，自动采样已暂停。", MessageType.Error);
                }
            }
            using (new EditorGUI.DisabledScope(!hasValidConfiguration || requiresPlayMode || !HasSingleSceneSelection))
            {
                if (GUILayout.Button(_previewStatus == null ? "查询预览" : "更新预览"))
                {
                    SamplePreview();
                    SceneView.RepaintAll();
                }
            }
            if (_previewStatus == null)
            {
                EditorGUILayout.LabelField("暂无预览结果。");
                return;
            }
            EditorGUILayout.HelpBox(_previewStatus, _previewMessageType);
            if (_rawCount > 0)
            {
                DrawPreviewCandidates();
            }
        }

        private void DrawPreviewCandidates()
        {
            _showPreviewCandidates = EditorGUILayout.Foldout(_showPreviewCandidates,
                new GUIContent($"原始候选（{_rawCount}）",
                    "候选遵循原生过滤规则。绿色表示有效，橙色可能源于区域外、忽略、刚体分组或结果无效。"), true);
            if (!_showPreviewCandidates)
            {
                return;
            }
            using var indent = new EditorGUI.IndentLevelScope();
            for (int i = 0; i < _rawCount; i++)
            {
                UnityEngine.Object item = TwoD ? _raw2D[i] : (UnityEngine.Object)_raw3D[i];
                bool accepted = false;
                for (int j = 0; j < _acceptedCount; j++)
                {
                    accepted |= item == (TwoD ? _accepted2D[j] : (UnityEngine.Object)_accepted3D[j]);
                }
                DrawReference(accepted ? "有效" : "未纳入", item);
            }
        }

        private static void DrawReference(string label, UnityEngine.Object item)
        {
            using var disabled = new EditorGUI.DisabledScope(true);
            EditorGUILayout.ObjectField(label, item, typeof(UnityEngine.Object), true);
        }

        private void AutoSample()
        {
            if (!_autoSample || !HasSingleSceneSelection || EditorApplication.isCompiling || EditorApplication.isUpdating ||
                !OverlapShape3D.IsFinite(_previewFrequency) || _previewFrequency <= 0 || EditorApplication.timeSinceStartup < _nextSample)
            {
                return;
            }
            _nextSample = EditorApplication.timeSinceStartup + 1d / _previewFrequency;
            SamplePreview();
            Repaint();
            SceneView.RepaintAll();
        }

        private static bool DrawSection(string title, ref bool show)
        {
            EditorGUILayout.Space(4f);
            show = EditorGUILayout.BeginFoldoutHeaderGroup(show, title);
            EditorGUILayout.EndFoldoutHeaderGroup();
            return show;
        }

        private static void DrawSection(string title, ref bool show, bool isReadOnly, Action draw)
        {
            if (DrawSection(title, ref show))
            {
                using var disabled = new EditorGUI.DisabledScope(isReadOnly);
                draw();
            }
        }

        private void DrawGeometry(bool isReadOnly)
        {
            if (!TwoD)
            {
                DrawComposite(Shape3DTooltip, isReadOnly);
                return;
            }

            var source = serializedObject.FindProperty("areaSource");
            using (new EditorGUI.DisabledScope(isReadOnly))
            {
                DrawField(source, "几何输入",
                    tooltip: "局部形状并集使用下方的形状列表。两种区域模式都按相邻节点生成矩形，可用局部坐标或 Transform 指定节点。");
            }
            if (source.hasMultipleDifferentValues)
            {
                EditorGUILayout.LabelField("统一几何输入后可编辑节点或子形状。", EditorStyles.wordWrappedLabel);
                return;
            }
            switch (source.intValue)
            {
                case 0:
                    DrawComposite(Shape2DTooltip, isReadOnly);
                    break;
                case 1:
                    DrawArea("areaPositions", "区域局部坐标", isReadOnly);
                    break;
                case 2:
                    DrawArea("areaTransforms", "区域 Transform 节点", isReadOnly);
                    break;
            }
        }

        private void DrawArea(string path, string title, bool isReadOnly)
        {
            var nodes = serializedObject.FindProperty(path);
            if (!isReadOnly)
            {
                DrawField(nodes, title, true, AreaTooltip);
                return;
            }
            if (!DrawReadOnlyFoldout(nodes, title, AreaTooltip))
            {
                return;
            }
            using var disabled = new EditorGUI.DisabledScope(true);
            using var indent = new EditorGUI.IndentLevelScope();
            DrawField(nodes.FindPropertyRelative("Array.size"), "节点数");
            for (int i = 0; i < nodes.arraySize; i++)
            {
                DrawField(nodes.GetArrayElementAtIndex(i), $"节点 {i}");
            }
        }

        private static bool DrawReadOnlyFoldout(SerializedProperty property, string title, string tooltip)
        {
            // 折叠状态属于 Inspector 界面，在只读资产上也可查看属性子项。
            property.isExpanded = EditorGUILayout.Foldout(property.isExpanded, new GUIContent(title, tooltip), true);
            return property.isExpanded;
        }

        private void DrawSampling()
        {
            DrawNativeEnum(serializedObject.FindProperty("samplingMode"), "采样模式", _samplingOptions, _samplingValues,
                "Manual 由调用方触发，Update 按帧，FixedUpdate 按物理步长，UnscaledUpdate 使用未缩放时间。");
            DrawField(serializedObject.FindProperty("frequency"), "采样频率（次/秒）",
                tooltip: "自动模式按此频率累计时间，每次更新最多采样一次。Manual 由调用方触发。");
            DrawField(serializedObject.FindProperty("runOnEnable"), "启用时开始检测",
                tooltip: "勾选后由 OnEnable 调用 StartDetection。关闭时，可在代码里显式启动。");
        }

        private void DrawFilter()
        {
            if (TwoD)
            {
                DrawContactFilter(serializedObject.FindProperty("contactFilter"));
            }
            else
            {
                DrawField(serializedObject.FindProperty("layerMask"), "检测层");
                DrawNativeEnum(serializedObject.FindProperty("triggerInteraction"), "触发器处理方式",
                    _triggerOptions, _triggerValues, "Ignore 忽略触发器，Collide 包含触发器。");
            }
            DrawField(serializedObject.FindProperty("ignoredCollider"), "忽略的碰撞体",
                tooltip: "从结果中排除指定的单个 Collider 或 Collider2D。");
            DrawField(serializedObject.FindProperty("ignoredRoot"), "忽略的根对象",
                tooltip: "排除该 Transform 自身及其所有子对象上的碰撞体。可填自身根节点来忽略整组碰撞体。");
            DrawField(serializedObject.FindProperty("groupByRigidbody"), "按刚体分组",
                tooltip: "同一刚体上的多个碰撞体合并为一个接触目标。没有附属刚体的碰撞体仍各自计数。");
            DrawField(serializedObject.FindProperty("sortByDistance"), "按距离排序",
                tooltip: "单形状重叠查询按形状中心到目标世界 AABB 的距离排序。Cast 使用命中距离。");
        }

        private void DrawCapacity()
        {
            DrawField(serializedObject.FindProperty("initialCapacity"), "初始容量",
                tooltip: "检测器首次分配的查询缓冲槽位数。须为正数且不超过最大容量。");
            DrawField(serializedObject.FindProperty("maxCapacity"), "最大容量",
                tooltip: "允许运行时扩展时的缓冲槽位上限。到达上限仍溢出时，本次结果可能截断。");
            DrawField(serializedObject.FindProperty("growBuffer"), "允许扩展缓冲",
                tooltip: "原生缓冲填满时可能截断。有界扩展后重新查询整个几何输入。");
            if (TwoD)
            {
                DrawField(serializedObject.FindProperty("maxShapesPerCollider"), "每碰撞体最大形状数",
                    tooltip: "二维扇区提取候选碰撞体几何前检查预算，超出时本次查询无效。");
                DrawField(serializedObject.FindProperty("maxVerticesPerShape"), "每形状最大顶点数",
                    tooltip: "二维扇区允许提取的单个候选物理形状顶点数。超过上限会使本次查询无效。");
                DrawField(serializedObject.FindProperty("geometryTolerance"), "几何容差",
                    tooltip: "二维扇区的几何容差，以世界单位计。");
            }
            else
            {
                DrawField(serializedObject.FindProperty("requestedBoundaryError"), "预期边界误差",
                    tooltip: "三维曲面的预期细分误差，以世界单位计。原生烘焙、浮点和相切另有误差。");
                DrawField(serializedObject.FindProperty("maxSegments"), "最大分段数",
                    tooltip: "3D 扇区或圆锥达到预期边界误差时允许使用的分段上限。预算不足返回 GeometryBudgetExceeded。");
                DrawField(serializedObject.FindProperty("maxParts"), "最大凸体数",
                    tooltip: "单个 3D 扇区或圆锥近似可生成的凸体上限。预算不足返回 GeometryBudgetExceeded。");
                DrawField(serializedObject.FindProperty("maxHierarchyDepth"), "最大层级深度",
                    tooltip: "3D 曲面查询复制候选碰撞体时允许读取的 Transform 链长度，包含碰撞体自身。");
            }
        }

        private void DrawEvents()
        {
            DrawEvent("enteredEvent", "进入时", "一次完整采样提交后，对新出现的接触目标触发。");
            DrawEvent("stayedEvent", "持续接触时", "对连续两次完整采样中都存在的目标触发。");
            DrawEvent("exitedEvent", "离开时",
                "目标从完整结果中移除或检测器释放接触时触发。ExitReason 表示离开原因。");
        }

        private void DrawEvent(string propertyPath, string label, string tooltip)
        {
            DrawField(serializedObject.FindProperty(propertyPath), label, true);
            if (Event.current.type == EventType.Repaint)
            {
                // UnityEvent 的原生 IMGUI Drawer 只保留标题文本。
                var header = EditorGUI.IndentedRect(GUILayoutUtility.GetLastRect());
                header.height = EditorGUIUtility.singleLineHeight;
                GUI.Label(header, new GUIContent(string.Empty, tooltip), GUIStyle.none);
            }
        }

        private static void DrawContactFilter(SerializedProperty property)
        {
            DrawPropertyHeading(property, "原生接触过滤");
            using var child = property.Copy();
            using var end = property.GetEndProperty();
            using var indent = new EditorGUI.IndentLevelScope();
            if (!child.NextVisible(true))
            {
                return;
            }
            do
            {
                if (SerializedProperty.EqualContents(child, end))
                {
                    break;
                }
                var (label, tooltip) = child.name switch
                {
                    "useTriggers" => ("包含触发器", "勾选后可命中 Trigger Collider。需要项目启用 Physics2D.queriesHitTriggers。"),
                    "useLayerMask" => ("启用层过滤", "勾选后，查询范围限定为「检测层」中选中的 Layer。"),
                    "layerMask" => ("检测层", "启用层过滤时使用的 LayerMask。"),
                    "useDepth" => ("启用深度过滤", "按目标的世界 Z 坐标筛选。深度以世界单位计。"),
                    "useOutsideDepth" => ("包含深度范围外", "启用深度过滤后，勾选此项会保留最小和最大深度之外的目标。"),
                    "minDepth" => ("最小深度", "目标世界 Z 的下限。启用深度过滤时生效。"),
                    "maxDepth" => ("最大深度", "目标世界 Z 的上限。启用深度过滤时生效。"),
                    "useNormalAngle" => ("启用法线角过滤", "按 2D Cast 的命中法线角度筛选。重叠查询仅校验此角度配置。"),
                    "useOutsideNormalAngle" => ("包含法线角范围外", "启用法线角过滤后，勾选此项会保留角度范围之外的 Cast 命中。"),
                    "minNormalAngle" => ("最小法线角", "2D Cast 法线角度的下限。取值 0° 至 360°，0° 沿 +X，90° 沿 +Y。"),
                    "maxNormalAngle" => ("最大法线角", "2D Cast 法线角度的上限。取值 0° 至 360°，且须大于或等于下限。"),
                    _ => (child.displayName, null)
                };
                DrawField(child, label, true, tooltip);
            } while (child.NextVisible(false));
        }

        private static bool DrawField(SerializedProperty property, string label, bool includeChildren = false,
            string tooltip = null) =>
            EditorGUILayout.PropertyField(property, new GUIContent(label, tooltip ?? property.tooltip), includeChildren);

        private static void DrawPropertyHeading(SerializedProperty property, string text)
        {
            var rect = EditorGUILayout.GetControlRect();
            using var scope = new EditorGUI.PropertyScope(rect, new GUIContent(text, property.tooltip), property);
            EditorGUI.showMixedValue = false;
            EditorGUI.LabelField(rect, scope.content, EditorStyles.boldLabel);
        }

        private static void DrawNativeEnum(SerializedProperty property, string label, GUIContent[] options,
            int[] values, string tooltip = null)
        {
            var rect = EditorGUILayout.GetControlRect();
            int value = property.intValue;
            bool hasInvalidValue = !property.hasMultipleDifferentValues && Array.IndexOf(values, value) < 0;
            using (var scope = new EditorGUI.PropertyScope(rect, new GUIContent(label, tooltip ?? property.tooltip), property))
            {
                using var change = new EditorGUI.ChangeCheckScope();
                int selected = EditorGUI.IntPopup(rect, scope.content, value, options, values);
                if (change.changed)
                {
                    property.intValue = selected;
                    return;
                }
            }

            if (hasInvalidValue)
            {
                EditorGUILayout.HelpBox($"「{label}」当前保存的是无效值 {value}。", MessageType.Warning);
            }
        }

        private void DrawComposite(string tooltip, bool isReadOnly)
        {
            var composite = serializedObject.FindProperty("composite");
            bool expanded = isReadOnly
                ? DrawReadOnlyFoldout(composite, "局部形状并集", tooltip)
                : DrawField(composite, "局部形状并集", tooltip: tooltip);
            if (!expanded)
            {
                return;
            }

            using var disabled = new EditorGUI.DisabledScope(isReadOnly);
            using var indent = new EditorGUI.IndentLevelScope();
            var shapes = composite.FindPropertyRelative("shapes");
            DrawField(shapes.FindPropertyRelative("Array.size"), "子形状数");
            for (int i = 0; i < shapes.arraySize; i++)
            {
                using var box = new EditorGUILayout.VerticalScope(EditorStyles.helpBox);
                var child = shapes.GetArrayElementAtIndex(i);
                DrawPropertyHeading(child, $"子形状 {i}");
                var kind = child.FindPropertyRelative("kind");
                DrawField(kind, "形状类型");
                if (TwoD)
                {
                    DrawShape2D(child, kind);
                }
                else
                {
                    DrawShape3D(child, kind);
                }
            }
        }

        private static void DrawShape2D(SerializedProperty child, SerializedProperty kind)
        {
            DrawField(child.FindPropertyRelative("center"), "中心");
            if (kind.hasMultipleDifferentValues)
            {
                EditorGUILayout.LabelField("统一类型后可编辑对应尺寸。", EditorStyles.wordWrappedLabel);
                return;
            }
            switch ((OverlapShapeKind2D)kind.intValue)
            {
                case OverlapShapeKind2D.Circle:
                    DrawField(child.FindPropertyRelative("radius"), "半径");
                    break;
                case OverlapShapeKind2D.Box:
                case OverlapShapeKind2D.Capsule:
                    DrawField(child.FindPropertyRelative("size"), "尺寸");
                    DrawField(child.FindPropertyRelative("angle"), "旋转角度");
                    if ((OverlapShapeKind2D)kind.intValue == OverlapShapeKind2D.Capsule)
                    {
                        DrawNativeEnum(child.FindPropertyRelative("direction"), "胶囊方向",
                            _capsuleDirections, _capsuleDirectionValues, "胶囊长轴在形状局部坐标中的方向。旋转角度会转动整个胶囊。");
                    }
                    break;
                case OverlapShapeKind2D.Sector:
                    DrawField(child.FindPropertyRelative("outerRadius"), "外半径");
                    DrawField(child.FindPropertyRelative("innerRadius"), "内半径");
                    DrawField(child.FindPropertyRelative("angleDegrees"), "张角（度）",
                        tooltip: "360° 表示圆环或圆盘。");
                    DrawField(child.FindPropertyRelative("rotationDegrees"), "旋转角度");
                    break;
            }
        }

        private static void DrawShape3D(SerializedProperty child, SerializedProperty kind)
        {
            if (kind.hasMultipleDifferentValues)
            {
                if (ShareLocalPosition(kind))
                {
                    DrawField(child.FindPropertyRelative("center"), "局部位置");
                }
                EditorGUILayout.LabelField("统一类型后可编辑对应尺寸。", EditorStyles.wordWrappedLabel);
                return;
            }
            var type = (OverlapShapeKind3D)kind.intValue;
            if (type == OverlapShapeKind3D.Capsule)
            {
                DrawField(child.FindPropertyRelative("point1"), "端点 1");
                DrawField(child.FindPropertyRelative("point2"), "端点 2");
                DrawField(child.FindPropertyRelative("radius"), "半径");
                return;
            }

            DrawField(child.FindPropertyRelative("center"), type == OverlapShapeKind3D.Cone ? "顶点" : "中心");
            switch (type)
            {
                case OverlapShapeKind3D.Box:
                    DrawField(child.FindPropertyRelative("size"), "尺寸");
                    DrawField(child.FindPropertyRelative("orientation"), "朝向");
                    break;
                case OverlapShapeKind3D.Sphere:
                    DrawField(child.FindPropertyRelative("radius"), "半径");
                    break;
                case OverlapShapeKind3D.Sector:
                    DrawField(child.FindPropertyRelative("radius"), "外半径");
                    DrawField(child.FindPropertyRelative("orientation"), "朝向",
                        tooltip: "扇区位于形状局部 XZ 平面，局部 +Z 是扇区的中间方向。");
                    DrawField(child.FindPropertyRelative("height"), "厚度（Y 轴）",
                        tooltip: "沿形状局部 Y 轴的总厚度，从中心向两侧各延伸一半。");
                    DrawField(child.FindPropertyRelative("innerRadius"), "内半径");
                    DrawField(child.FindPropertyRelative("angleDegrees"), "张角（度）",
                        tooltip: "360° 表示圆环或圆盘。");
                    break;
                case OverlapShapeKind3D.Cone:
                    DrawField(child.FindPropertyRelative("radius"), "底面半径");
                    DrawField(child.FindPropertyRelative("orientation"), "朝向",
                        tooltip: "以顶点为基准旋转圆锥。形状局部 +Z 指向底面中心。");
                    DrawField(child.FindPropertyRelative("height"), "长度（+Z）",
                        tooltip: "从顶点沿形状局部 +Z 到底面中心的距离。");
                    break;
            }
        }

        private static bool ShareLocalPosition(SerializedProperty mixedKind)
        {
            foreach (var item in mixedKind.serializedObject.targetObjects)
            {
                if (!item)
                {
                    return false;
                }

                using var single = new SerializedObject(item);
                var kind = single.FindProperty(mixedKind.propertyPath);
                if (kind == null || (OverlapShapeKind3D)kind.intValue is not
                    (OverlapShapeKind3D.Box or OverlapShapeKind3D.Sphere or OverlapShapeKind3D.Sector or OverlapShapeKind3D.Cone))
                {
                    return false;
                }
            }
            return true;
        }

        internal void SamplePreview()
        {
            // 只查询选中的子形状，预览不调用检测器 Sample，以免修改已提交接触或触发业务事件。
            ClearPreview();
            if (!HasSingleSceneSelection)
            {
                SetPreviewError("请单选一个场景或 Prefab 模式中的实例，再查询预览。");
                return;
            }
            string error = ValidateConfiguration(Detector);
            if (error.Length != 0)
            {
                SetPreviewError("Invalidated · " + error);
                return;
            }
            try
            {
                if (_previewCapacity <= 0)
                {
                    throw new ArgumentOutOfRangeException("previewCapacity");
                }
                if (TwoD)
                {
                    SamplePreview2D();
                }
                else
                {
                    SamplePreview3D();
                }
            }
            catch (ArgumentException failure)
            {
                SetPreviewError("Invalidated · " + DescribeArgumentError(failure));
            }
            catch (IndexOutOfRangeException)
            {
                SetPreviewError("Invalidated · 请选择一个现有的子形状或区域节点对。");
            }
        }

        private void SamplePreview2D()
        {
            var detector = (OverlapDetector2D)target;
            if (detector.InputShapeCount == 0 || _child >= 0 && _child < detector.InputShapeCount &&
                !detector.TryGetWorldShape(_child, out _))
            {
                _previewStatus = "Complete · 空结果。当前输入无几何，或区域节点对缺失或退化。";
                return;
            }

            var shape = World2D(detector, _child);
            var filter = detector.Filter;
            if (_raw2D == null || _raw2D.Length != _previewCapacity)
            {
                _raw2D = new Collider2D[_previewCapacity];
                _accepted2D = new Collider2D[_previewCapacity];
                _hits2D = new RaycastHit2D[_previewCapacity];
            }

            var scene = detector.gameObject.scene.GetPhysicsScene2D();
            var broad = shape;
            if (shape.Kind == OverlapShapeKind2D.Sector)
            {
                if (_workspace2D != null && (_workspace2D.MaxShapesPerCollider != detector.MaxShapesPerCollider ||
                    _workspace2D.MaxVerticesPerShape != detector.MaxVerticesPerShape ||
                    _workspace2D.GeometryTolerance != detector.GeometryTolerance))
                {
                    _workspace2D.Dispose();
                    _workspace2D = null;
                }
                if (_workspace2D == null)
                {
                    _workspace2D = new OverlapQueryWorkspace2D(detector.MaxShapesPerCollider,
                        detector.MaxVerticesPerShape, detector.GeometryTolerance);
                }
                if (!_workspace2D.TryBroadRadius(shape.OuterRadius, out float radius))
                {
                    SetPreviewError("InvalidGeometry · 粗筛半径非有限。");
                    return;
                }
                broad = OverlapShape2D.Circle(shape.Center, radius);
            }

            // 原始候选保留原生接触过滤，另一次查询才执行扇区求交、忽略与分组，便于分辨被剔除的对象。
            var raw = OverlapQuery2D.Query(scene, broad, new OverlapFilter2D(filter.ContactFilter), _raw2D);
            var accepted = OverlapQuery2D.Query(scene, shape, filter, _accepted2D, _workspace2D);
            _rawCount = raw.Count;
            _acceptedCount = accepted.Count;
            RecordPreviewQuery("重叠", accepted.Status, accepted.InvalidationReason, accepted.Count, accepted.RawCount);

            if (_cast)
            {
                var cast = OverlapQuery2D.Cast(scene, shape, _direction, _distance, filter, _hits2D);
                _hitCount = cast.Count;
                RecordPreviewQuery("Cast", cast.Status, cast.InvalidationReason, cast.Count, cast.RawCount);
            }
        }

        private void SamplePreview3D()
        {
            var detector = (OverlapDetector3D)target;
            var shape = World3D(detector, _child);
            var filter = detector.Filter;
            if (shape.NeedsWorkspace && !Application.isPlaying)
            {
                ReleaseWorkspace3D();
                SetPreviewError(DescribeReason(OverlapQueryInvalidationReason.RequiresPlayMode));
                return;
            }

            if (_raw3D == null || _raw3D.Length != _previewCapacity)
            {
                _raw3D = new Collider[_previewCapacity];
                _accepted3D = new Collider[_previewCapacity];
                _hits3D = new RaycastHit[_previewCapacity];
            }

            var scene = detector.gameObject.scene.GetPhysicsScene();
            var broad = shape;
            if (shape.NeedsWorkspace)
            {
                if (_workspace3D != null && (_workspace3D.RequestedBoundaryError != detector.RequestedBoundaryError ||
                    _workspace3D.MaxSegments != detector.MaxSegments ||
                    _workspace3D.MaxParts != detector.MaxParts ||
                    _workspace3D.MaxHierarchyDepth != detector.MaxHierarchyDepth))
                {
                    ReleaseWorkspace3D();
                }
                if (_workspace3D == null)
                {
                    _workspace3D = new OverlapQueryWorkspace3D(detector.RequestedBoundaryError,
                        detector.MaxSegments, detector.MaxParts, detector.MaxHierarchyDepth);
                }
                var reason = _workspace3D.Prepare(shape);
                if (reason != OverlapQueryInvalidationReason.None)
                {
                    SetPreviewError(DescribeReason(reason));
                    if (_workspace3D.CookingError.Length > 0)
                    {
                        _previewStatus += "\n" + _workspace3D.CookingError;
                    }
                    return;
                }
                broad = _workspace3D.BroadShape;
            }

            // 曲面查询先对包围盒取候选。预览中单独保留这些原对象，用来与凸部件筛选后的结果对照。
            var raw = OverlapQuery3D.Query(scene, broad,
                new OverlapFilter3D(filter.LayerMask, filter.TriggerInteraction), _raw3D);
            var accepted = OverlapQuery3D.Query(scene, shape, filter, _accepted3D, _workspace3D);
            _rawCount = raw.Count;
            _acceptedCount = accepted.Count;
            RecordPreviewQuery("重叠", accepted.Status, accepted.InvalidationReason, accepted.Count, accepted.RawCount);

            if (_cast)
            {
                var cast = OverlapQuery3D.Cast(scene, shape, _direction, _distance, filter, _hits3D);
                _hitCount = cast.Count;
                RecordPreviewQuery("Cast", cast.Status, cast.InvalidationReason, cast.Count, cast.RawCount);
            }
        }

        private void RecordPreviewQuery(string title, OverlapQueryStatus status, OverlapQueryInvalidationReason reason,
            int count, int rawCount)
        {
            string result = $"{title} · {DescribePreview(status, reason, count, rawCount)}";
            _previewStatus = _previewStatus == null ? result : _previewStatus + "\n" + result;
            if (status == OverlapQueryStatus.Invalidated)
            {
                _previewMessageType = MessageType.Error;
            }
            else if (status == OverlapQueryStatus.MayBeTruncated && _previewMessageType != MessageType.Error)
            {
                _previewMessageType = MessageType.Warning;
            }
        }

        private void SetPreviewError(string error)
        {
            _previewStatus = error;
            _previewMessageType = MessageType.Error;
        }

        private void ClearPreview()
        {
            _rawCount = _acceptedCount = _hitCount = 0;
            foreach (var array in new Array[] { _raw2D, _accepted2D, _hits2D, _raw3D, _accepted3D, _hits3D })
            {
                if (array != null)
                {
                    Array.Clear(array, 0, array.Length);
                }
            }
            _previewStatus = null;
            _previewMessageType = MessageType.Info;
        }

        internal static void MoveCenter(Component detector, int index, Vector3 world)
        {
            if (EditorUtility.IsPersistent(detector))
            {
                throw new InvalidOperationException("共享 Prefab 资产无法通过 Scene 手柄编辑。");
            }
            Vector3 local;
            if (detector is OverlapDetector2D two)
            {
                if (two.UsesArea)
                {
                    throw new InvalidOperationException("请通过位置或 Transform 引用编辑区域节点。");
                }
                if (!TryLocalCenter2D(detector.transform.localToWorldMatrix, world, out var projected))
                {
                    throw new InvalidOperationException(ProjectionError);
                }
                if (((Vector2)world).Equals(World2D(two, index).Center))
                {
                    return;
                }
                local = projected;
            }
            else
            {
                local = detector.transform.worldToLocalMatrix.MultiplyPoint3x4(world);
            }
            using var data = new SerializedObject(detector);
            data.Update();
            var shape = data.FindProperty("composite.shapes").GetArrayElementAtIndex(index);
            if (detector is OverlapDetector2D)
            {
                shape.FindPropertyRelative("center").vector2Value = local;
            }
            else if ((OverlapShapeKind3D)shape.FindPropertyRelative("kind").intValue == OverlapShapeKind3D.Capsule)
            {
                var first = shape.FindPropertyRelative("point1");
                var second = shape.FindPropertyRelative("point2");
                // 胶囊按两个球帽中心序列化，同时平移两端才能保留原有长度和轴向。
                Vector3 delta = local - (first.vector3Value * 0.5f + second.vector3Value * 0.5f);
                first.vector3Value += delta;
                second.vector3Value += delta;
            }
            else
            {
                shape.FindPropertyRelative("center").vector3Value = local;
            }
            data.ApplyModifiedProperties();
        }

        internal static void SetRoundDimensions(OverlapDetector3D detector, int index, float radius, float innerRadius,
            float angleDegrees, float height)
        {
            if (EditorUtility.IsPersistent(detector))
            {
                throw new InvalidOperationException("共享 Prefab 资产无法通过 Scene 手柄编辑。");
            }
            var old = detector.Composite.GetShape(index);
            if (old.Kind == OverlapShapeKind3D.Sector)
            {
                _ = OverlapShape3D.Sector(old.Center, old.Orientation, radius, angleDegrees, height, innerRadius);
            }
            else if (old.Kind == OverlapShapeKind3D.Cone)
            {
                _ = OverlapShape3D.Cone(old.Center, old.Orientation, height, radius);
            }
            else
            {
                throw new InvalidOperationException("所选子形状不是三维曲面区域。");
            }
            using var data = new SerializedObject(detector);
            data.Update();
            var child = data.FindProperty("composite.shapes").GetArrayElementAtIndex(index);
            child.FindPropertyRelative("radius").floatValue = radius;
            child.FindPropertyRelative("height").floatValue = height;
            if (old.Kind == OverlapShapeKind3D.Sector)
            {
                child.FindPropertyRelative("innerRadius").floatValue = innerRadius;
                child.FindPropertyRelative("angleDegrees").floatValue = angleDegrees;
            }
            data.ApplyModifiedProperties();
        }

        internal static bool ApplyRoundHandlePoints(OverlapDetector3D detector, int index, Vector3? radiusPoint,
            Vector3? heightPoint, Vector3? innerPoint, Vector3? aperturePoint)
        {
            if (!radiusPoint.HasValue && !heightPoint.HasValue && !innerPoint.HasValue && !aperturePoint.HasValue)
            {
                return false;
            }
            var old = detector.Composite.GetShape(index);
            var shape = World3D(detector, index);
            Vector3 forward = shape.Orientation * Vector3.forward, up = shape.Orientation * Vector3.up;
            Vector3 radial = shape.Kind == OverlapShapeKind3D.Cone ? shape.Orientation * Vector3.right : forward;
            Vector3 baseCenter = shape.Kind == OverlapShapeKind3D.Cone ? shape.Center + forward * shape.Height : shape.Center;
            Vector3 heightAxis = shape.Kind == OverlapShapeKind3D.Cone ? forward : up;
            float heightFactor = shape.Kind == OverlapShapeKind3D.Cone ? 1 : 0.5f;
            float scale = shape.Radius / old.Radius;
            // 只反算被拖动的维度。未拖动的值若往返转换，薄环或接近整周的开口可能因浮点舍入而失效。
            float radius = radiusPoint.HasValue ? Vector3.Dot(radiusPoint.Value - baseCenter, radial) / scale : old.Radius;
            float height = heightPoint.HasValue ? Vector3.Dot(heightPoint.Value - shape.Center, heightAxis) / (heightFactor * scale) : old.Height;
            float inner = old.InnerRadius, angle = old.AngleDegrees;
            if (shape.Kind == OverlapShapeKind3D.Sector && innerPoint.HasValue)
            {
                inner = Vector3.Dot(innerPoint.Value - shape.Center, radial) / scale;
            }
            if (shape.Kind == OverlapShapeKind3D.Sector && aperturePoint.HasValue)
            {
                var local = Quaternion.Inverse(shape.Orientation) * (aperturePoint.Value - shape.Center);
                angle = Mathf.Abs(Mathf.Atan2(local.x, local.z) * Mathf.Rad2Deg) * 2;
            }
            if (!OverlapShape3D.IsFinite(radius) || radius <= 0 || !OverlapShape3D.IsFinite(height) || height <= 0 ||
                shape.Kind == OverlapShapeKind3D.Sector && (!OverlapShape3D.IsFinite(inner) || inner < 0 || inner >= radius ||
                    !OverlapShape3D.IsFinite(angle) || angle <= 0 || angle > 360))
            {
                return false;
            }
            SetRoundDimensions(detector, index, radius, inner, angle, height);
            return true;
        }

        private static bool TryLocalCenter2D(Matrix4x4 matrix, Vector2 world, out Vector2 local)
        {
            local = default;
            double a = matrix.m00, b = matrix.m01, c = matrix.m10, d = matrix.m11;
            double determinant = a * d - b * c;
            double norm = Math.Max(Math.Abs(a) + Math.Abs(b), Math.Abs(c) + Math.Abs(d));
            double adjugateNorm = Math.Max(Math.Abs(d) + Math.Abs(b), Math.Abs(c) + Math.Abs(a));
            // 按矩阵相对条件判断逆变换是否可靠。只看行列式绝对值会把均匀缩小和接近共线混在一起。
            const double DeterminantTolerance = 8d * 1.1920928955078125e-7d;
            if (!(Math.Abs(determinant) > DeterminantTolerance * norm * adjugateNorm))
            {
                return false;
            }
            double x = (double)world.x - matrix.m03;
            double y = (double)world.y - matrix.m13;
            local = new Vector2((float)((d * x - b * y) / determinant), (float)((a * y - c * x) / determinant));
            return OverlapShape3D.IsFinite(local.x) && OverlapShape3D.IsFinite(local.y);
        }

        private void DrawCenterHandle(Vector3 center)
        {
            // Center 模式下物体和形状的移动轴可能重合。错开操作点，拖动中固定偏移以免跳变。
            var camera = Camera.current.transform;
            float size = HandleUtility.GetHandleSize(center);
            if (GUIUtility.hotControl == 0)
            {
                var tool = UnityEditor.Tools.current;
                _centerHandleOffset = Vector3.zero;
                if ((tool == Tool.Move || tool == Tool.Transform) && !UnityEditor.Tools.hidden)
                {
                    var origin = HandleUtility.WorldToGUIPoint(center);
                    var pivot = HandleUtility.WorldToGUIPoint(UnityEditor.Tools.handlePosition);
                    var axis = HandleUtility.WorldToGUIPoint(center + camera.right * size);
                    if ((pivot - origin).sqrMagnitude < (axis - origin).sqrMagnitude)
                    {
                        _centerHandleOffset = -(camera.right + camera.up) * (size * 1.1f);
                    }
                }
            }

            var handle = center + _centerHandleOffset;
            if (_centerHandleOffset != Vector3.zero)
            {
                using var guide = new Handles.DrawingScope(Color.cyan);
                Handles.DrawDottedLine(center, handle, 4);
                Handles.Label(handle - (camera.right * 0.65f + camera.up * 0.16f) * size, "形状中心", EditorStyles.helpBox);
            }
            using var change = new EditorGUI.ChangeCheckScope();
            var moved = Handles.PositionHandle(handle, Quaternion.identity);
            if (change.changed)
            {
                // 未拖动的分量保持原值，尤其避免二维形状只拖 Z 时产生浮点误差和空撤销。
                MoveCenter(Detector, _child, _centerHandleOffset == Vector3.zero ? moved : center + (moved - handle));
                ClearPreview();
            }
        }

        // Unity 从具体的 2D/3D Inspector 类型查找可继承的回调。
        internal void OnSceneGUI()
        {
            if (!HasSingleSceneSelection || ValidateConfiguration(Detector).Length != 0)
            {
                return;
            }
            if (TwoD && ((OverlapDetector2D)target).UsesArea)
            {
                return;
            }
            int count = TwoD ? ((OverlapDetector2D)target).InputShapeCount : ((OverlapDetector3D)target).Composite.Count;
            if (_child < 0 || _child >= count)
            {
                return;
            }
            Vector3 center = TwoD ? (Vector3)World2D((OverlapDetector2D)target, _child).Center : World3D((OverlapDetector3D)target, _child).Center;
            if (TwoD && !TryLocalCenter2D(Detector.transform.localToWorldMatrix, center, out _))
            {
                Handles.Label(center, ProjectionError);
            }
            else
            {
                DrawCenterHandle(center);
            }
            using var scope = new Handles.DrawingScope(Color.cyan);
            if (!TwoD)
            {
                var detector = (OverlapDetector3D)target;
                var shape = World3D(detector, _child);
                if (shape.NeedsWorkspace)
                {
                    Vector3 forward = shape.Orientation * Vector3.forward, up = shape.Orientation * Vector3.up;
                    Vector3 radial = shape.Kind == OverlapShapeKind3D.Cone ? shape.Orientation * Vector3.right : forward;
                    Vector3 baseCenter = shape.Kind == OverlapShapeKind3D.Cone ? shape.Center + forward * shape.Height : shape.Center;
                    EditorGUI.BeginChangeCheck();
                    var radiusPoint = Handles.Slider(baseCenter + radial * shape.Radius, radial);
                    bool radiusChanged = EditorGUI.EndChangeCheck();
                    var heightAxis = shape.Kind == OverlapShapeKind3D.Cone ? forward : up;
                    float heightFactor = shape.Kind == OverlapShapeKind3D.Cone ? 1 : 0.5f;
                    EditorGUI.BeginChangeCheck();
                    var heightPoint = Handles.Slider(shape.Center + heightAxis * (shape.Height * heightFactor), heightAxis);
                    bool heightChanged = EditorGUI.EndChangeCheck();
                    Vector3? innerPoint = null, aperturePoint = null;
                    if (shape.Kind == OverlapShapeKind3D.Sector)
                    {
                        EditorGUI.BeginChangeCheck();
                        var movedInner = Handles.Slider(shape.Center + radial * shape.InnerRadius, radial);
                        if (EditorGUI.EndChangeCheck())
                        {
                            innerPoint = movedInner;
                        }
                        Vector3 edge = Quaternion.Euler(0, shape.AngleDegrees * 0.5f, 0) * Vector3.forward;
                        Vector3 tangent = shape.Orientation * Vector3.Cross(Vector3.up, edge);
                        EditorGUI.BeginChangeCheck();
                        var movedAperture = Handles.Slider(shape.Center + shape.Orientation * edge * shape.Radius, tangent);
                        if (EditorGUI.EndChangeCheck())
                        {
                            aperturePoint = movedAperture;
                        }
                    }
                    if (ApplyRoundHandlePoints(detector, _child, radiusChanged ? radiusPoint : (Vector3?)null,
                        heightChanged ? heightPoint : (Vector3?)null, innerPoint, aperturePoint))
                    {
                        ClearPreview();
                    }
                }
            }
            Vector3 direction = TwoD ? new Vector3(_direction.x, _direction.y, 0) : _direction;
            if (_cast && OverlapShape3D.IsFinite(_distance) && _distance >= 0 && direction.sqrMagnitude > 0 &&
                OverlapShape3D.IsFinite(direction.sqrMagnitude) &&
                (TwoD ? World2D((OverlapDetector2D)target, _child).Kind != OverlapShapeKind2D.Sector : !World3D((OverlapDetector3D)target, _child).NeedsWorkspace))
            {
                Vector3 offset = direction.normalized * _distance;
                Handles.DrawDottedLine(center, center + offset, 4);
                if (TwoD)
                {
                    Draw(World2D((OverlapDetector2D)target, _child), offset);
                }
                else
                {
                    Draw(World3D((OverlapDetector3D)target, _child), offset);
                }
                Handles.Label(center + offset, "所选子形状的扫掠终点");
            }
            for (int i = 0; i < _hitCount; i++)
            {
                Vector3 point = TwoD ? (Vector3)_hits2D[i].point : _hits3D[i].point;
                Vector3 normal = TwoD ? (Vector3)_hits2D[i].normal : _hits3D[i].normal;
                float distance = TwoD ? _hits2D[i].distance : _hits3D[i].distance;
                Handles.DrawLine(point, point + normal * 0.3f);
                Handles.Label(point, "原生命中距离 " + distance);
            }
            for (int i = 0; i < _rawCount; i++)
            {
                bool accepted = false;
                for (int j = 0; j < _acceptedCount; j++)
                {
                    accepted |= TwoD ? _raw2D[i] == _accepted2D[j] : _raw3D[i] == _accepted3D[j];
                }
                using var color = new Handles.DrawingScope(accepted ? Color.green : new Color(1, 0.5f, 0));
                if (TwoD && _raw2D[i])
                {
                    Handles.DrawWireCube(_raw2D[i].bounds.center, _raw2D[i].bounds.size);
                }
                else if (!TwoD && _raw3D[i])
                {
                    Handles.DrawWireCube(_raw3D[i].bounds.center, _raw3D[i].bounds.size);
                }
            }
        }

        [DrawGizmo(GizmoType.Selected)]
        private static void DrawSelected2D(OverlapDetector2D detector, GizmoType _) => DrawSelected(detector);

        [DrawGizmo(GizmoType.Selected)]
        private static void DrawSelected3D(OverlapDetector3D detector, GizmoType _) => DrawSelected(detector);

        private static void DrawSelected(Component detector)
        {
            string error = ValidateConfiguration(detector);
            if (error.Length != 0)
            {
                Handles.Label(detector.transform.position, "几何或配置无效 · " + error);
                return;
            }
            using var scope = new Handles.DrawingScope(Color.green, Matrix4x4.identity);
            if (detector is OverlapDetector2D two)
            {
                for (int i = 0; i < two.InputShapeCount; i++)
                {
                    if (two.TryGetWorldShape(i, out var shape))
                    {
                        Draw(shape, Vector3.zero);
                    }
                }
            }
            else
            {
                var three = (OverlapDetector3D)detector;
                for (int i = 0; i < three.Composite.Count; i++)
                {
                    Draw(World3D(three, i), Vector3.zero, three.RequestedBoundaryError);
                }
            }
        }

        private static void Draw(OverlapShape2D shape, Vector3 offset)
        {
            using var scope = new Handles.DrawingScope(Matrix4x4.TRS((Vector3)shape.Center + offset,
                Quaternion.Euler(0, 0, shape.Angle), Vector3.one));
            switch (shape.Kind)
            {
                case OverlapShapeKind2D.Point:
                    Handles.Label(Vector3.zero, "点");
                    break;
                case OverlapShapeKind2D.Circle:
                    Handles.DrawWireDisc(Vector3.zero, Vector3.forward, shape.Radius);
                    break;
                case OverlapShapeKind2D.Box:
                    Handles.DrawWireCube(Vector3.zero, shape.Size);
                    break;
                case OverlapShapeKind2D.Capsule:
                    HandlesExtensions.DrawCapsule2D(Vector3.zero, shape.Size, shape.CapsuleDirection);
                    break;
                case OverlapShapeKind2D.Sector:
                    if (shape.AngleDegrees == 360)
                    {
                        Handles.DrawWireDisc(Vector3.zero, Vector3.forward, shape.OuterRadius);
                        if (shape.InnerRadius > 0)
                        {
                            Handles.DrawWireDisc(Vector3.zero, Vector3.forward, shape.InnerRadius);
                        }
                    }
                    else
                    {
                        Vector3 start = Quaternion.Euler(0, 0, -shape.AngleDegrees * 0.5f) * Vector3.right;
                        Vector3 end = Quaternion.Euler(0, 0, shape.AngleDegrees * 0.5f) * Vector3.right;
                        Handles.DrawWireArc(Vector3.zero, Vector3.forward, start, shape.AngleDegrees, shape.OuterRadius);
                        if (shape.InnerRadius > 0)
                        {
                            Handles.DrawWireArc(Vector3.zero, Vector3.forward, start, shape.AngleDegrees, shape.InnerRadius);
                        }
                        Handles.DrawLine(start * shape.InnerRadius, start * shape.OuterRadius);
                        Handles.DrawLine(end * shape.InnerRadius, end * shape.OuterRadius);
                    }
                    break;
            }
        }

        private static void Draw(OverlapShape3D shape, Vector3 offset, float requestedError = 0)
        {
            if (shape.NeedsWorkspace)
            {
                using var scope = new Handles.DrawingScope(Matrix4x4.TRS(shape.Center + offset, shape.Orientation, Vector3.one));
                if (shape.Kind == OverlapShapeKind3D.Cone)
                {
                    var center = Vector3.forward * shape.Height;
                    Handles.DrawWireDisc(center, Vector3.forward, shape.Radius);
                    Handles.DrawDottedLine(Vector3.zero, center, 4);
                    foreach (var radial in new[] { Vector3.up, Vector3.down, Vector3.left, Vector3.right })
                    {
                        Handles.DrawLine(Vector3.zero, center + radial * shape.Radius);
                    }
                    if (requestedError > 0)
                    {
                        Handles.DrawWireDisc(center, Vector3.forward, shape.Radius + requestedError);
                    }
                }
                else
                {
                    var firstEdge = Quaternion.Euler(0, -shape.AngleDegrees * 0.5f, 0) * Vector3.forward;
                    var lastEdge = Quaternion.Euler(0, shape.AngleDegrees * 0.5f, 0) * Vector3.forward;
                    foreach (float y in new[] { -shape.Height * 0.5f, shape.Height * 0.5f })
                    {
                        var center = Vector3.up * y;
                        Handles.DrawWireArc(center, Vector3.up, firstEdge, shape.AngleDegrees, shape.Radius);
                        if (shape.InnerRadius > 0)
                        {
                            Handles.DrawWireArc(center, Vector3.up, firstEdge, shape.AngleDegrees, shape.InnerRadius);
                        }
                        if (requestedError > 0)
                        {
                            Handles.DrawWireArc(center, Vector3.up, firstEdge, shape.AngleDegrees, shape.Radius + requestedError);
                            if (shape.InnerRadius > requestedError)
                            {
                                Handles.DrawWireArc(center, Vector3.up, firstEdge, shape.AngleDegrees, shape.InnerRadius - requestedError);
                            }
                        }
                        if (shape.AngleDegrees < 360)
                        {
                            Handles.DrawLine(center + firstEdge * shape.InnerRadius, center + firstEdge * shape.Radius);
                            Handles.DrawLine(center + lastEdge * shape.InnerRadius, center + lastEdge * shape.Radius);
                        }
                    }
                    foreach (var radial in new[] { firstEdge, lastEdge })
                    {
                        Handles.DrawLine(radial * shape.Radius - Vector3.up * (shape.Height * 0.5f), radial * shape.Radius + Vector3.up * (shape.Height * 0.5f));
                        if (shape.InnerRadius > 0)
                        {
                            Handles.DrawLine(radial * shape.InnerRadius - Vector3.up * (shape.Height * 0.5f), radial * shape.InnerRadius + Vector3.up * (shape.Height * 0.5f));
                        }
                    }
                }
                Handles.Label(Vector3.zero, "理想曲面与预期细分包络，实际接触面由 Unity 原生烘焙生成");
                return;
            }
            if (shape.Kind == OverlapShapeKind3D.Box)
            {
                using var scope = new Handles.DrawingScope(Matrix4x4.TRS(shape.Center + offset, shape.Orientation, Vector3.one));
                Handles.DrawWireCube(Vector3.zero, shape.Size);
                return;
            }
            if (shape.Kind == OverlapShapeKind3D.Sphere)
            {
                Sphere(shape.Center + offset, shape.Radius);
                return;
            }
            Vector3 first = shape.Point1 + offset;
            Vector3 second = shape.Point2 + offset;
            Vector3 axis = second - first;
            if (axis.sqrMagnitude == 0)
            {
                Sphere(first, shape.Radius);
                return;
            }
            axis.Normalize();
            Vector3 side = Vector3.Cross(axis, Mathf.Abs(axis.y) < 0.9f ? Vector3.up : Vector3.right).normalized;
            Vector3 other = Vector3.Cross(axis, side);
            Handles.DrawWireDisc(first, axis, shape.Radius);
            Handles.DrawWireDisc(second, axis, shape.Radius);
            foreach (var radial in new[] { side, -side, other, -other })
            {
                Handles.DrawLine(first + radial * shape.Radius, second + radial * shape.Radius);
            }
            Handles.DrawWireArc(first, side, other, -180, shape.Radius);
            Handles.DrawWireArc(first, other, side, 180, shape.Radius);
            Handles.DrawWireArc(second, side, other, 180, shape.Radius);
            Handles.DrawWireArc(second, other, side, -180, shape.Radius);
        }

        private static void Sphere(Vector3 center, float radius)
        {
            Handles.DrawWireDisc(center, Vector3.up, radius);
            Handles.DrawWireDisc(center, Vector3.right, radius);
            Handles.DrawWireDisc(center, Vector3.forward, radius);
        }
    }
}
