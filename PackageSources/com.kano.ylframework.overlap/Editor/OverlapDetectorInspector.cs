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

        private int _child;
        private int _previewCapacity = 32;
        private bool _cast;
        private Vector3 _direction = Vector3.right;
        private float _distance = 3;
        private bool _autoSample;
        private float _previewFrequency = 2;
        private double _nextSample;
        private bool _showContacts;
        private string _previewStatus = "尚未采样。编辑器预览与运行时接触数据相互独立。";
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
        private static readonly GUIContent[] _triggerOptions =
        {
            new GUIContent("使用全局设置"), new GUIContent("忽略触发器"), new GUIContent("包含触发器")
        };
        private static readonly GUIContent[] _capsuleDirections =
        {
            new GUIContent("竖直"), new GUIContent("水平")
        };
        private const string ProjectionError = "二维中心手柄已禁用。本地 XY 到世界 XY 的投影不可逆或精度不稳定。点查询仍可使用，可在 Inspector 中编辑局部中心。";
        private bool TwoD => target is OverlapDetector2D;
        private Component Detector => (Component)target;

        private void OnEnable()
        {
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
            if (!target || !Selection.Contains(Detector.gameObject))
                ReleaseWorkspace3D();
        }

        private void PlayModeChanged(PlayModeStateChange state)
        {
            if (state == PlayModeStateChange.ExitingPlayMode)
                ReleaseWorkspace3D();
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
                "triggerInteraction" => "触发器处理方式必须明确选择忽略或包含。",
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
            OverlapQueryInvalidationReason.None => "无",
            OverlapQueryInvalidationReason.InvalidScene => "物理场景无效（InvalidScene）",
            OverlapQueryInvalidationReason.TriggerQueriesDisabled => "触发器查询已禁用（TriggerQueriesDisabled）",
            OverlapQueryInvalidationReason.WorkspaceRequired => "需要工作区（WorkspaceRequired）",
            OverlapQueryInvalidationReason.UnsupportedGeometry => "不支持此几何（UnsupportedGeometry）",
            OverlapQueryInvalidationReason.GeometryBudgetExceeded => "超过几何预算（GeometryBudgetExceeded）",
            OverlapQueryInvalidationReason.InvalidGeometry => "几何无效（InvalidGeometry）",
            OverlapQueryInvalidationReason.UnsupportedCast => "不支持扫掠（UnsupportedCast）",
            OverlapQueryInvalidationReason.RequiresPlayMode => "需要播放模式（RequiresPlayMode）",
            OverlapQueryInvalidationReason.CookingFailed => "凸体烘焙失败（CookingFailed）",
            _ => reason.ToString()
        };

        private static string DescribeQuery(OverlapQueryStatus status, OverlapQueryInvalidationReason reason)
        {
            return status switch
            {
                OverlapQueryStatus.Complete => "完整",
                OverlapQueryStatus.MayBeTruncated => "可能已截断",
                OverlapQueryStatus.Invalidated when reason == OverlapQueryInvalidationReason.None => "尚无可靠结果",
                OverlapQueryStatus.Invalidated => "无效 · " + DescribeReason(reason),
                _ => status.ToString()
            };
        }

        private static string DescribePreview(OverlapQueryStatus status, OverlapQueryInvalidationReason reason, int count, int rawCount)
            => $"{DescribeQuery(status, reason)}（有效数 / 原始数 {count}/{rawCount}）";

        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            using (new EditorGUI.DisabledScope(EditorUtility.IsPersistent(target)))
            {
                if (TwoD)
                {
                    var source = serializedObject.FindProperty("areaSource");
                    DrawField(source, "几何输入");
                    if (source.hasMultipleDifferentValues || source.intValue == 0)
                        DrawComposite2D();
                    if (source.hasMultipleDifferentValues || source.intValue == 1)
                        DrawField(serializedObject.FindProperty("areaPositions"), "区域局部坐标", true);
                    if (source.hasMultipleDifferentValues || source.intValue == 2)
                        DrawField(serializedObject.FindProperty("areaTransforms"), "区域 Transform 节点", true);
                    if (source.hasMultipleDifferentValues || source.intValue != 0)
                        EditorGUILayout.HelpBox("区域由相邻节点构成世界 XY 轴对齐边界框（AABB），路径不会闭合。缺失 Transform 或宽高为零的节点对会跳过。空路径或全部退化时会提交完整空结果。节点坐标非有限或边界溢出时，结果无效。请在此处编辑节点。", MessageType.Info);
                }
                else
                {
                    DrawComposite3D();
                }
                DrawSettings();
                if (serializedObject.ApplyModifiedProperties())
                {
                    ClearPreview();
                }
            }
            if (targets.Length != 1)
            {
                EditorGUILayout.HelpBox(EditorUtility.IsPersistent(target) ?
                    "共享 Prefab 资产为只读。请选中场景实例或进入 Prefab 模式编辑。" :
                    "多选可编辑序列化设置。使用手柄、查看接触或预览时，请单选一个场景实例。", MessageType.Info);
                return;
            }
            if (EditorUtility.IsPersistent(target))
            {
                EditorGUILayout.HelpBox("共享 Prefab 资产在此处为只读。请进入 Prefab 模式或选中实例编辑几何。", MessageType.Info);
                return;
            }
            string error = ValidateConfiguration(Detector);
            if (error.Length != 0)
            {
                EditorGUILayout.HelpBox(error, MessageType.Error);
            }
            var diagnostic = ReadDiagnostics(Detector);
            EditorGUILayout.LabelField("实际运行状态", EditorStyles.boldLabel);
            bool isRunning = TwoD ? ((OverlapDetector2D)target).IsRunning : ((OverlapDetector3D)target).IsRunning;
            bool isSampling = TwoD ? ((OverlapDetector2D)target).IsSampling : ((OverlapDetector3D)target).IsSampling;
            EditorGUILayout.LabelField("运行 / 采样中", (isRunning ? "是" : "否") + " / " + (isSampling ? "是" : "否"));
            EditorGUILayout.LabelField("最近查询", DescribeQuery(diagnostic.Status, diagnostic.Reason), EditorStyles.wordWrappedLabel);
            EditorGUILayout.LabelField("有效数 / 原始数", diagnostic.Count + " / " + diagnostic.RawCount);
            EditorGUILayout.LabelField("已分配缓冲容量", diagnostic.Capacity.ToString());
            EditorGUILayout.LabelField("上次完整接触数（借用）", diagnostic.LastCompleteCount.ToString());
            EditorGUILayout.HelpBox("LastComplete 保留上一次提交的完整结果。最近一次观测仍可能不完整或无效。RawCount 包含相同目标在多个子形状中的重复命中。", MessageType.Info);
            if (TwoD)
            {
                var two = (OverlapDetector2D)target;
                EditorGUILayout.HelpBox("扇区工作区 · 每个碰撞体最多 " + two.MaxShapesPerCollider + " 个形状 · 每个形状最多 " +
                    two.MaxVerticesPerShape + " 个顶点 · 容差 " + two.GeometryTolerance +
                    " 世界单位。不支持的几何或提取前超出预算时，本次观测无效。", MessageType.Info);
            }
            else
            {
                var three = (OverlapDetector3D)target;
                var workspace = three.GeometryWorkspace;
                EditorGUILayout.HelpBox("三维曲面使用生成的保守凸体近似。目标支持 BoxCollider、SphereCollider、CapsuleCollider，请配置业务目标所在的层。" +
                    "预期细分误差 " + three.RequestedBoundaryError + "，分段数 / 凸体数上限 " + three.MaxSegments + "/" + three.MaxParts +
                    "。误差不包含原生烘焙、浮点和相切误差。新的曲面查询需要播放模式。", MessageType.Info);
                if (workspace != null)
                {
                    EditorGUILayout.LabelField("分段 / 凸体 / 烘焙 / 误差",
                        $"{workspace.SegmentCount} / {workspace.PartCount} / {workspace.CookCount} / {workspace.GeneratedBoundaryError}");
                    EditorGUILayout.LabelField("几何诊断", DescribeReason(workspace.GeometryReason), EditorStyles.wordWrappedLabel);
                    if (workspace.CookingError.Length != 0)
                        EditorGUILayout.HelpBox("原生凸体烘焙诊断 · " + workspace.CookingError, MessageType.Error);
                }
            }
            if (!string.IsNullOrEmpty(diagnostic.Error))
            {
                EditorGUILayout.HelpBox(DescribeConfigurationError(diagnostic.Error), MessageType.Error);
            }
            using (new EditorGUI.DisabledScope(!Application.isPlaying))
            {
                if (GUILayout.Button("对运行中的检测器采样一次"))
                {
                    if (TwoD)
                        ((OverlapDetector2D)target).Sample();
                    else
                        ((OverlapDetector3D)target).Sample();
                }
            }
            _showContacts = EditorGUILayout.Foldout(_showContacts, "上次完整目标（借用）", true);
            if (_showContacts)
            {
                if (TwoD)
                {
                    foreach (var contact in ((OverlapDetector2D)target).LastComplete)
                    {
                        EditorGUILayout.ObjectField("标识 " + contact.Identity, contact.Target, typeof(UnityEngine.Object), true);
                    }
                }
                else
                {
                    foreach (var contact in ((OverlapDetector3D)target).LastComplete)
                    {
                        EditorGUILayout.ObjectField("标识 " + contact.Identity, contact.Target, typeof(UnityEngine.Object), true);
                    }
                }
            }
            EditorGUILayout.LabelField("选中子形状预览（仅编辑器）", EditorStyles.boldLabel);
            EditorGUI.BeginChangeCheck();
            _child = EditorGUILayout.IntField(TwoD && ((OverlapDetector2D)target).UsesArea ? "区域相邻节点对" : "子形状 / 中心手柄", _child);
            if (TwoD && !((OverlapDetector2D)target).UsesArea && error.Length == 0 && _child >= 0 && _child < ((OverlapDetector2D)target).InputShapeCount &&
                !TryLocalCenter2D(Detector.transform.localToWorldMatrix, World2D((OverlapDetector2D)target, _child).Center, out _))
            {
                EditorGUILayout.HelpBox(ProjectionError, MessageType.Warning);
            }
            _previewCapacity = EditorGUILayout.IntField("预览缓冲容量", _previewCapacity);
            _cast = EditorGUILayout.Toggle("绘制并采样扫掠（Cast）", _cast);
            if (TwoD && !((OverlapDetector2D)target).UsesArea && error.Length == 0 && _child >= 0 && _child < ((OverlapDetector2D)target).InputShapeCount &&
                World2D((OverlapDetector2D)target, _child).Kind == OverlapShapeKind2D.Sector)
            {
                EditorGUILayout.HelpBox("扇区、环形扇区和圆环不支持扫掠（Cast）。预览仅查询和绘制重叠区域，无法判断扇区扫掠、可见性或遮挡。", MessageType.Info);
            }
            _direction = EditorGUILayout.Vector3Field("世界扫掠方向（二维取 XY）", _direction);
            _distance = EditorGUILayout.FloatField("世界扫掠距离", _distance);
            bool requiresPlayMode = !TwoD && error.Length == 0 && _child >= 0 && _child < ((OverlapDetector3D)target).Composite.Count &&
                World3D((OverlapDetector3D)target, _child).NeedsWorkspace && !Application.isPlaying;
            if (requiresPlayMode)
                EditorGUILayout.HelpBox("三维曲面查询需要播放模式（RequiresPlayMode）。编辑模式仍可编辑几何、尺寸并撤销手柄修改。扇区和圆锥不支持扫掠（Cast）。", MessageType.Info);
            if (EditorGUI.EndChangeCheck())
            {
                ClearPreview();
                SceneView.RepaintAll();
            }
            _autoSample = EditorGUILayout.Toggle("选中时自动采样", _autoSample);
            _previewFrequency = EditorGUILayout.FloatField("每秒预览次数", _previewFrequency);
            if (!OverlapShape3D.IsFinite(_previewFrequency) || _previewFrequency <= 0)
            {
                EditorGUILayout.HelpBox("预览频率必须为有限正数，已暂停自动采样。", MessageType.Error);
            }
            using (new EditorGUI.DisabledScope(error.Length != 0 || requiresPlayMode || !Selection.Contains(Detector.gameObject)))
            {
                if (GUILayout.Button("采样所选子形状 / 扫掠一次"))
                {
                    SamplePreview();
                }
            }
            EditorGUILayout.HelpBox("上次预览结果 · " + _previewStatus, MessageType.Info);
            EditorGUILayout.LabelField(TwoD ?
                "原始候选遵循原生分层、触发器和深度规则。扇区使用外圆收集候选。橙色表示处于区域外、被忽略或纳入刚体分组。" :
                "原始候选遵循原生规则。曲面区域使用扩张后的边界框收集候选。橙色表示几何未通过、被忽略、已分组或输出无效，请查看状态。", EditorStyles.wordWrappedLabel);
            for (int i = 0; i < _rawCount; i++)
            {
                UnityEngine.Object item = TwoD ? _raw2D[i] : (UnityEngine.Object)_raw3D[i];
                bool accepted = false;
                for (int j = 0; j < _acceptedCount; j++)
                {
                    accepted |= item == (TwoD ? _accepted2D[j] : (UnityEngine.Object)_accepted3D[j]);
                }
                EditorGUILayout.ObjectField(accepted ? "有效" : TwoD ? "区域外 / 忽略 / 已分组" : "未纳入（见状态）", item, typeof(UnityEngine.Object), true);
            }
        }

        private void AutoSample()
        {
            if (!_autoSample || targets.Length != 1 || !target || EditorUtility.IsPersistent(target) ||
                !Selection.Contains(Detector.gameObject) || EditorApplication.isCompiling || EditorApplication.isUpdating ||
                !OverlapShape3D.IsFinite(_previewFrequency) || _previewFrequency <= 0 || EditorApplication.timeSinceStartup < _nextSample)
            {
                return;
            }
            _nextSample = EditorApplication.timeSinceStartup + 1d / _previewFrequency;
            SamplePreview();
            Repaint();
            SceneView.RepaintAll();
        }

        private void DrawSettings()
        {
            using var property = serializedObject.GetIterator();
            if (!property.NextVisible(true))
            {
                return;
            }
            do
            {
                if (property.name is "m_Script" or "composite" or "areaSource" or "areaPositions" or "areaTransforms")
                {
                    continue;
                }
                if (property.name == "contactFilter")
                {
                    DrawContactFilter(property);
                    continue;
                }
                if (property.name == "triggerInteraction")
                {
                    DrawNativeEnum(property, "触发器处理方式", _triggerOptions);
                    continue;
                }
                var label = property.name switch
                {
                    "samplingMode" => "采样模式",
                    "frequency" => "采样频率",
                    "initialCapacity" => "初始容量",
                    "maxCapacity" => "最大容量",
                    "growBuffer" => "允许扩展缓冲",
                    "runOnEnable" => "启用时开始检测",
                    "enteredEvent" => "进入时",
                    "stayedEvent" => "持续接触时",
                    "exitedEvent" => "离开时",
                    "layerMask" => "检测层",
                    "ignoredCollider" => "忽略的碰撞体",
                    "ignoredRoot" => "忽略的根对象",
                    "groupByRigidbody" => "按刚体分组",
                    "sortByDistance" => "按距离排序",
                    "maxShapesPerCollider" => "每碰撞体最大形状数",
                    "maxVerticesPerShape" => "每形状最大顶点数",
                    "geometryTolerance" => "几何容差",
                    "requestedBoundaryError" => "预期边界误差",
                    "maxSegments" => "最大分段数",
                    "maxParts" => "最大凸体数",
                    "maxHierarchyDepth" => "最大层级深度",
                    _ => property.displayName
                };
                DrawField(property, label, true);
            } while (property.NextVisible(false));
        }

        private static void DrawContactFilter(SerializedProperty property)
        {
            if (!DrawField(property, "接触过滤条件"))
            {
                return;
            }
            using var child = property.Copy();
            using var end = property.GetEndProperty();
            using var indent = new EditorGUI.IndentLevelScope();
            if (!child.NextVisible(true))
            {
                return;
            }
            while (!SerializedProperty.EqualContents(child, end))
            {
                var label = child.name switch
                {
                    "useTriggers" => "包含触发器",
                    "useLayerMask" => "启用层过滤",
                    "layerMask" => "检测层",
                    "useDepth" => "启用深度过滤",
                    "useOutsideDepth" => "包含深度范围外",
                    "minDepth" => "最小深度",
                    "maxDepth" => "最大深度",
                    "useNormalAngle" => "启用法线角过滤",
                    "useOutsideNormalAngle" => "包含法线角范围外",
                    "minNormalAngle" => "最小法线角",
                    "maxNormalAngle" => "最大法线角",
                    _ => child.displayName
                };
                DrawField(child, label, true);
                if (!child.NextVisible(false))
                {
                    break;
                }
            }
        }

        private static bool DrawField(SerializedProperty property, string label, bool includeChildren = false) =>
            EditorGUILayout.PropertyField(property, new GUIContent(label, property.tooltip), includeChildren);

        private static void DrawNativeEnum(SerializedProperty property, string text, GUIContent[] options)
        {
            var rect = EditorGUILayout.GetControlRect();
            using var scope = new EditorGUI.PropertyScope(rect, new GUIContent(text, property.tooltip), property);
            using var change = new EditorGUI.ChangeCheckScope();
            int selected = EditorGUI.Popup(rect, scope.content, property.hasMultipleDifferentValues ? -1 : property.enumValueIndex, options);
            if (change.changed)
            {
                property.enumValueIndex = selected;
            }
        }

        private void DrawComposite2D()
        {
            var composite = serializedObject.FindProperty("composite");
            EditorGUILayout.PropertyField(composite, new GUIContent("局部形状并集"), false);
            if (!composite.isExpanded)
            {
                return;
            }
            var shapes = composite.FindPropertyRelative("shapes");
            EditorGUILayout.PropertyField(shapes.FindPropertyRelative("Array.size"), new GUIContent("子形状数"));
            for (int i = 0; i < shapes.arraySize; i++)
            {
                using var box = new EditorGUILayout.VerticalScope(EditorStyles.helpBox);
                var child = shapes.GetArrayElementAtIndex(i);
                var kind = child.FindPropertyRelative("kind");
                EditorGUILayout.PropertyField(kind, new GUIContent("子形状 " + i));
                DrawField(child.FindPropertyRelative("center"), "中心");
                switch ((OverlapShapeKind2D)kind.intValue)
                {
                    case OverlapShapeKind2D.Circle:
                        DrawField(child.FindPropertyRelative("radius"), "半径");
                        break;
                    case OverlapShapeKind2D.Box:
                    case OverlapShapeKind2D.Capsule:
                        DrawField(child.FindPropertyRelative("size"), "尺寸");
                        EditorGUILayout.PropertyField(child.FindPropertyRelative("angle"), new GUIContent("旋转角度"));
                        if ((OverlapShapeKind2D)kind.intValue == OverlapShapeKind2D.Capsule)
                        {
                            DrawNativeEnum(child.FindPropertyRelative("direction"), "胶囊方向", _capsuleDirections);
                        }
                        break;
                    case OverlapShapeKind2D.Sector:
                        DrawField(child.FindPropertyRelative("outerRadius"), "外半径");
                        DrawField(child.FindPropertyRelative("innerRadius"), "内半径");
                        EditorGUILayout.PropertyField(child.FindPropertyRelative("angleDegrees"), new GUIContent("张角（度）"));
                        DrawField(child.FindPropertyRelative("rotationDegrees"), "旋转角度");
                        break;
                }
            }
        }

        private void DrawComposite3D()
        {
            var composite = serializedObject.FindProperty("composite");
            EditorGUILayout.PropertyField(composite, new GUIContent("局部形状并集"), false);
            if (!composite.isExpanded)
                return;
            var shapes = composite.FindPropertyRelative("shapes");
            EditorGUILayout.PropertyField(shapes.FindPropertyRelative("Array.size"), new GUIContent("子形状数"));
            for (int i = 0; i < shapes.arraySize; i++)
            {
                using var box = new EditorGUILayout.VerticalScope(EditorStyles.helpBox);
                var child = shapes.GetArrayElementAtIndex(i);
                var kind = child.FindPropertyRelative("kind");
                EditorGUILayout.PropertyField(kind, new GUIContent("子形状 " + i));
                var type = (OverlapShapeKind3D)kind.intValue;
                if (type == OverlapShapeKind3D.Capsule)
                {
                    DrawField(child.FindPropertyRelative("point1"), "端点 1");
                    DrawField(child.FindPropertyRelative("point2"), "端点 2");
                    DrawField(child.FindPropertyRelative("radius"), "半径");
                    continue;
                }
                EditorGUILayout.PropertyField(child.FindPropertyRelative("center"), new GUIContent(type == OverlapShapeKind3D.Cone ? "顶点" : "中心"));
                if (type == OverlapShapeKind3D.Box)
                {
                    DrawField(child.FindPropertyRelative("size"), "尺寸");
                    DrawField(child.FindPropertyRelative("orientation"), "朝向");
                }
                else
                {
                    EditorGUILayout.PropertyField(child.FindPropertyRelative("radius"), new GUIContent(type == OverlapShapeKind3D.Cone ? "底面半径" : type == OverlapShapeKind3D.Sector ? "外半径" : "半径"));
                    if (type == OverlapShapeKind3D.Sector || type == OverlapShapeKind3D.Cone)
                    {
                        var orientation = child.FindPropertyRelative("orientation");
                        EditorGUI.BeginChangeCheck();
                        var euler = EditorGUILayout.Vector3Field("旋转角度", orientation.quaternionValue.eulerAngles);
                        if (EditorGUI.EndChangeCheck())
                            orientation.quaternionValue = Quaternion.Euler(euler);
                        EditorGUILayout.PropertyField(child.FindPropertyRelative("height"), new GUIContent(type == OverlapShapeKind3D.Cone ? "长度（+Z）" : "厚度（+Y）"));
                        if (type == OverlapShapeKind3D.Sector)
                        {
                            DrawField(child.FindPropertyRelative("innerRadius"), "内半径");
                            EditorGUILayout.PropertyField(child.FindPropertyRelative("angleDegrees"), new GUIContent("张角（360° 为圆环或圆盘）"));
                        }
                    }
                }
            }
        }

        internal void SamplePreview()
        {
            ClearPreview();
            if (targets.Length != 1 || EditorUtility.IsPersistent(target) || !Selection.Contains(Detector.gameObject))
            {
                _previewStatus = "请单选一个场景或 Prefab 模式中的实例，再进行显式采样。";
                return;
            }
            string error = ValidateConfiguration(Detector);
            if (error.Length != 0)
            {
                _previewStatus = "无效 · " + error;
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
                    var detector = (OverlapDetector2D)target;
                    if (detector.InputShapeCount == 0 || _child >= 0 && _child < detector.InputShapeCount &&
                        !detector.TryGetWorldShape(_child, out _))
                    {
                        _previewStatus = "完整空结果。当前输入无几何，或缺少区域相邻节点对。";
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
                            _workspace2D.MaxVerticesPerShape != detector.MaxVerticesPerShape || _workspace2D.GeometryTolerance != detector.GeometryTolerance))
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
                            _previewStatus = "无效 · 粗筛半径非有限（InvalidGeometry）。";
                            return;
                        }
                        broad = OverlapShape2D.Circle(shape.Center, radius);
                    }
                    var raw = OverlapQuery2D.Query(scene, broad, new OverlapFilter2D(filter.ContactFilter), _raw2D);
                    var accepted = OverlapQuery2D.Query(scene, shape, filter, _accepted2D, _workspace2D);
                    _rawCount = raw.Count;
                    _acceptedCount = accepted.Count;
                    _previewStatus = DescribePreview(accepted.Status, accepted.InvalidationReason, accepted.Count, accepted.RawCount);
                    if (_cast)
                    {
                        var cast = OverlapQuery2D.Cast(scene, shape, _direction, _distance, filter, _hits2D);
                        _hitCount = cast.Count;
                        _previewStatus += "\n扫掠 · " + DescribePreview(cast.Status, cast.InvalidationReason, cast.Count, cast.RawCount);
                    }
                }
                else
                {
                    var detector = (OverlapDetector3D)target;
                    var shape = World3D(detector, _child);
                    var filter = detector.Filter;
                    if (shape.NeedsWorkspace && !Application.isPlaying)
                    {
                        ReleaseWorkspace3D();
                        _previewStatus = "无效 · 此查询需要播放模式（RequiresPlayMode）。未创建编辑器物理场景。";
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
                            _workspace3D.MaxSegments != detector.MaxSegments || _workspace3D.MaxParts != detector.MaxParts ||
                            _workspace3D.MaxHierarchyDepth != detector.MaxHierarchyDepth))
                            ReleaseWorkspace3D();
                        if (_workspace3D == null)
                            _workspace3D = new OverlapQueryWorkspace3D(detector.RequestedBoundaryError,
                            detector.MaxSegments, detector.MaxParts, detector.MaxHierarchyDepth);
                        var reason = _workspace3D.Prepare(shape);
                        if (reason != OverlapQueryInvalidationReason.None)
                        {
                            _previewStatus = DescribeQuery(OverlapQueryStatus.Invalidated, reason);
                            return;
                        }
                        broad = _workspace3D.BroadShape;
                    }
                    var raw = OverlapQuery3D.Query(scene, broad, new OverlapFilter3D(filter.LayerMask, filter.TriggerInteraction), _raw3D);
                    var accepted = OverlapQuery3D.Query(scene, shape, filter, _accepted3D, _workspace3D);
                    _rawCount = raw.Count;
                    _acceptedCount = accepted.Count;
                    _previewStatus = DescribePreview(accepted.Status, accepted.InvalidationReason, accepted.Count, accepted.RawCount);
                    if (_cast)
                    {
                        var cast = OverlapQuery3D.Cast(scene, shape, _direction, _distance, filter, _hits3D);
                        _hitCount = cast.Count;
                        _previewStatus += "\n扫掠 · " + DescribePreview(cast.Status, cast.InvalidationReason, cast.Count, cast.RawCount);
                    }
                }
            }
            catch (ArgumentException failure)
            {
                _previewStatus = "无效 · " + DescribeArgumentError(failure);
            }
            catch (IndexOutOfRangeException)
            {
                _previewStatus = "无效 · 请选择一个现有的并集子形状。";
            }
        }

        private void ClearPreview()
        {
            _rawCount = _acceptedCount = _hitCount = 0;
            foreach (var array in new Array[] { _raw2D, _accepted2D, _hits2D, _raw3D, _accepted3D, _hits3D })
            {
                if (array != null)
                    Array.Clear(array, 0, array.Length);
            }
            _previewStatus = "暂无预览结果。采样参数变化后需要重新采样。";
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
                    throw new InvalidOperationException("请通过位置或 Transform 引用编辑区域节点。");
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
                throw new InvalidOperationException("共享 Prefab 资产无法通过 Scene 手柄编辑。");
            var old = detector.Composite.GetShape(index);
            if (old.Kind == OverlapShapeKind3D.Sector)
                _ = OverlapShape3D.Sector(old.Center, old.Orientation, radius, angleDegrees, height, innerRadius);
            else if (old.Kind == OverlapShapeKind3D.Cone)
                _ = OverlapShape3D.Cone(old.Center, old.Orientation, height, radius);
            else
                throw new InvalidOperationException("所选子形状不是三维曲面区域。");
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
                return false;
            var old = detector.Composite.GetShape(index);
            var shape = World3D(detector, index);
            Vector3 forward = shape.Orientation * Vector3.forward, up = shape.Orientation * Vector3.up;
            Vector3 radial = shape.Kind == OverlapShapeKind3D.Cone ? shape.Orientation * Vector3.right : forward;
            Vector3 baseCenter = shape.Kind == OverlapShapeKind3D.Cone ? shape.Center + forward * shape.Height : shape.Center;
            Vector3 heightAxis = shape.Kind == OverlapShapeKind3D.Cone ? forward : up;
            float heightFactor = shape.Kind == OverlapShapeKind3D.Cone ? 1 : 0.5f;
            float scale = shape.Radius / old.Radius;
            float radius = radiusPoint.HasValue ? Vector3.Dot(radiusPoint.Value - baseCenter, radial) / scale : old.Radius;
            float height = heightPoint.HasValue ? Vector3.Dot(heightPoint.Value - shape.Center, heightAxis) / (heightFactor * scale) : old.Height;
            float inner = old.InnerRadius, angle = old.AngleDegrees;
            if (shape.Kind == OverlapShapeKind3D.Sector && innerPoint.HasValue)
                inner = Vector3.Dot(innerPoint.Value - shape.Center, radial) / scale;
            if (shape.Kind == OverlapShapeKind3D.Sector && aperturePoint.HasValue)
            {
                var local = Quaternion.Inverse(shape.Orientation) * (aperturePoint.Value - shape.Center);
                angle = Mathf.Abs(Mathf.Atan2(local.x, local.z) * Mathf.Rad2Deg) * 2;
            }
            if (!OverlapShape3D.IsFinite(radius) || radius <= 0 || !OverlapShape3D.IsFinite(height) || height <= 0 ||
                shape.Kind == OverlapShapeKind3D.Sector && (!OverlapShape3D.IsFinite(inner) || inner < 0 || inner >= radius ||
                    !OverlapShape3D.IsFinite(angle) || angle <= 0 || angle > 360))
                return false;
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
            // Relative inverse conditioning for float matrix inputs, independent of world scale.
            const double tolerance = 8d * 1.1920928955078125e-7d;
            if (!(Math.Abs(determinant) > tolerance * norm * adjugateNorm))
            {
                return false;
            }
            double x = (double)world.x - matrix.m03;
            double y = (double)world.y - matrix.m13;
            local = new Vector2((float)((d * x - b * y) / determinant), (float)((a * y - c * x) / determinant));
            return OverlapShape3D.IsFinite(local.x) && OverlapShape3D.IsFinite(local.y);
        }

        private void OnSceneGUI()
        {
            if (targets.Length != 1 || EditorUtility.IsPersistent(target) || !Selection.Contains(Detector.gameObject) || ValidateConfiguration(Detector).Length != 0)
            {
                return;
            }
            if (TwoD && ((OverlapDetector2D)target).UsesArea)
                return;
            int count = TwoD ? ((OverlapDetector2D)target).InputShapeCount : ((OverlapDetector3D)target).Composite.Count;
            if (_child < 0 || _child >= count)
                return;
            Vector3 center = TwoD ? (Vector3)World2D((OverlapDetector2D)target, _child).Center : World3D((OverlapDetector3D)target, _child).Center;
            if (TwoD && !TryLocalCenter2D(Detector.transform.localToWorldMatrix, center, out _))
            {
                Handles.Label(center, ProjectionError);
            }
            else
            {
                EditorGUI.BeginChangeCheck();
                Vector3 moved = Handles.PositionHandle(center, Quaternion.identity);
                if (EditorGUI.EndChangeCheck())
                {
                    MoveCenter(Detector, _child, moved);
                    ClearPreview();
                }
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
                            innerPoint = movedInner;
                        Vector3 edge = Quaternion.Euler(0, shape.AngleDegrees * 0.5f, 0) * Vector3.forward;
                        Vector3 tangent = shape.Orientation * Vector3.Cross(Vector3.up, edge);
                        EditorGUI.BeginChangeCheck();
                        var movedAperture = Handles.Slider(shape.Center + shape.Orientation * edge * shape.Radius, tangent);
                        if (EditorGUI.EndChangeCheck())
                            aperturePoint = movedAperture;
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
                    Draw(World2D((OverlapDetector2D)target, _child), offset);
                else
                    Draw(World3D((OverlapDetector3D)target, _child), offset);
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
                    Handles.DrawWireCube(_raw2D[i].bounds.center, _raw2D[i].bounds.size);
                else if (!TwoD && _raw3D[i])
                    Handles.DrawWireCube(_raw3D[i].bounds.center, _raw3D[i].bounds.size);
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
                    if (two.TryGetWorldShape(i, out var shape))
                        Draw(shape, Vector3.zero);
            }
            else
            {
                var three = (OverlapDetector3D)detector;
                for (int i = 0; i < three.Composite.Count; i++)
                    Draw(World3D(three, i), Vector3.zero, three.RequestedBoundaryError);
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
                        Handles.DrawLine(Vector3.zero, center + radial * shape.Radius);
                    if (requestedError > 0)
                        Handles.DrawWireDisc(center, Vector3.forward, shape.Radius + requestedError);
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
                            Handles.DrawWireArc(center, Vector3.up, firstEdge, shape.AngleDegrees, shape.InnerRadius);
                        if (requestedError > 0)
                        {
                            Handles.DrawWireArc(center, Vector3.up, firstEdge, shape.AngleDegrees, shape.Radius + requestedError);
                            if (shape.InnerRadius > requestedError)
                                Handles.DrawWireArc(center, Vector3.up, firstEdge, shape.AngleDegrees, shape.InnerRadius - requestedError);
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
                            Handles.DrawLine(radial * shape.InnerRadius - Vector3.up * (shape.Height * 0.5f), radial * shape.InnerRadius + Vector3.up * (shape.Height * 0.5f));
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
