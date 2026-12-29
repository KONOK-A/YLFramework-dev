using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.Events;

namespace YLFramework.Editor.Core
{
    internal static class UIBindingDiagnostics
    {
        private const string CallsPath = ".m_PersistentCalls.m_Calls";

        internal static void Check(MonoBehaviour component, Action<string, string> report)
        {
            using var data = new SerializedObject(component);
            using var property = data.GetIterator();
            var visited = new HashSet<long>();
            var owners = new Stack<(int Depth, int PathLength, Type Type)>();
            owners.Push((-1, 0, component.GetType()));
            bool enter = true;
            while (property.Next(enter))
            {
                while (owners.Peek().Depth >= property.depth)
                {
                    owners.Pop();
                }
                if (property.depth == 0 && UIBindingPreview.FindField(component.GetType(), property.name) == null)
                {
                    enter = false;
                    continue;
                }
                enter = property.propertyType == SerializedPropertyType.Generic;
                if (property.propertyType == SerializedPropertyType.ManagedReference &&
                    visited.Add(property.managedReferenceId) && property.managedReferenceValue is object instance)
                {
                    // 子类可能独有事件字段。只在该引用的子树内从实际类型继续解析。
                    owners.Push((property.depth, property.propertyPath.Length, instance.GetType()));
                    enter = true;
                }
                if (property.propertyType == SerializedPropertyType.ObjectReference &&
                    !property.objectReferenceValue && property.objectReferenceInstanceIDValue != 0)
                {
                    report(property.propertyPath, "引用已失效，请在 Inspector 中重新指定或清除。");
                }
                if (property.isArray && property.name == "m_Calls" &&
                    property.propertyPath.EndsWith(CallsPath, StringComparison.Ordinal))
                {
                    var owner = owners.Peek();
                    CheckListeners(owner.Type, owner.PathLength, property, report);
                }
            }
        }

        private static void CheckListeners(Type owner, int ownerPathLength, SerializedProperty calls,
            Action<string, string> report)
        {
            string path = calls.propertyPath.Substring(0, calls.propertyPath.Length - CallsPath.Length);
            Type eventType = path.Length == ownerPathLength ? owner :
                EventType(owner, ownerPathLength == 0 ? path : path.Substring(ownerPathLength + 1));
            if (eventType == null || !typeof(UnityEventBase).IsAssignableFrom(eventType))
            {
                return;
            }

            for (int i = 0; i < calls.arraySize; i++)
            {
                using var call = calls.GetArrayElementAtIndex(i);
                string method = call.FindPropertyRelative("m_MethodName").stringValue;
                if (string.IsNullOrEmpty(method))
                {
                    continue;
                }

                var target = call.FindPropertyRelative("m_Target");
                var receiver = target.objectReferenceValue;
                if (!receiver && target.objectReferenceInstanceIDValue != 0)
                {
                    continue; // 通用引用检查会报告此路径。
                }

                string typeName = call.FindPropertyRelative("m_TargetAssemblyTypeName").stringValue;
                Type type = receiver ? receiver.GetType() : Resolve(typeName);
                var parameters = ParameterTypes(call, eventType);
                if (type == null || !HasMethod(type, method, parameters, staticOnly: !receiver))
                {
                    string reason = receiver ? $"找不到匹配的 {method} 方法" : $"缺少 {method} 的有效目标";
                    report($"{path}[{i}]", $"UnityEvent {reason}，请重新选择持久监听或移除该项。");
                }
            }
        }

        private static Type EventType(Type owner, string path)
        {
            foreach (string part in path.Replace(".Array.data[", "[").Split('.'))
            {
                var field = UIBindingPreview.FindField(owner, part.Split('[')[0]);
                if (field == null)
                {
                    return null;
                }
                owner = UIBindingPreview.ElementType(field.FieldType);
            }
            return owner;
        }

        private static Type Resolve(string name) => string.IsNullOrEmpty(name) ? null : Type.GetType(name, false);

        private static Type[] ParameterTypes(SerializedProperty call, Type eventType)
        {
            switch ((PersistentListenerMode)call.FindPropertyRelative("m_Mode").intValue)
            {
                case PersistentListenerMode.EventDefined:
                    for (var type = eventType; type != null; type = type.BaseType)
                    {
                        if (type == typeof(UnityEvent))
                        {
                            return Type.EmptyTypes;
                        }
                        if (type.IsGenericType && type.GetGenericTypeDefinition().Namespace == typeof(UnityEvent).Namespace)
                        {
                            return type.GetGenericArguments();
                        }
                    }
                    return null;
                case PersistentListenerMode.Void:
                    return Type.EmptyTypes;
                case PersistentListenerMode.Int:
                    return new[] { typeof(int) };
                case PersistentListenerMode.Float:
                    return new[] { typeof(float) };
                case PersistentListenerMode.String:
                    return new[] { typeof(string) };
                case PersistentListenerMode.Bool:
                    return new[] { typeof(bool) };
                case PersistentListenerMode.Object:
                    string name = call.FindPropertyRelative("m_Arguments.m_ObjectArgumentAssemblyTypeName").stringValue;
                    Type argument = Resolve(name);
                    return argument == null ? null : new[] { argument };
                default:
                    return null;
            }
        }

        // 空目标也可能是合法静态方法。若参数类型已不可解析，仅判断同名方法是否还在。
        private static bool HasMethod(Type type, string method, Type[] arguments, bool staticOnly)
        {
            if (arguments != null)
            {
                MethodInfo match;
                try
                {
                    match = UnityEventBase.GetValidMethodInfo(type, method, arguments);
                }
                catch (AmbiguousMatchException)
                {
                    // Unity 同样无法从这些重载中选出唯一的持久监听。
                    return false;
                }

                // 反射默认绑定器允许部分数值扩展，UnityAction 委托仍需参数类型兼容。
                return match != null && match.ReturnType == typeof(void) && !match.ContainsGenericParameters &&
                    (!staticOnly || match.IsStatic) && match.GetParameters()
                        .Zip(arguments, (parameter, arg) => parameter.ParameterType.IsAssignableFrom(arg)).All(ok => ok);
            }

            var flags = BindingFlags.DeclaredOnly | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            if (!staticOnly)
            {
                flags |= BindingFlags.Instance;
            }
            for (; type != null; type = type.BaseType)
            {
                foreach (var candidate in type.GetMethods(flags))
                {
                    if (candidate.Name == method && candidate.ReturnType == typeof(void) && !candidate.ContainsGenericParameters)
                    {
                        return true;
                    }
                }
            }
            return false;
        }
    }
}
