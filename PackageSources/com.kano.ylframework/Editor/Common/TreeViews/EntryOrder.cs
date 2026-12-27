using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace YLFramework.Editor.Common
{
    /// <summary>平面条目按原始槽位重排。旧公开树与独立窗口沿用同一写入和撤销规则。</summary>
    internal static class EntryOrder
    {
        internal static bool Matches<T>(IList<T> rows, IList<T> original) where T : class
        {
            if (original == null || rows.Count != original.Count)
            {
                return false;
            }
            for (int i = 0; i < rows.Count; i++)
            {
                if (!ReferenceEquals(rows[i], original[i]))
                {
                    return false;
                }
            }
            return true;
        }

        // 调用方在提交前核过权限、列表和升序去重的源槽位。未产生顺序变化时不登记 Undo。
        internal static int Move<T>(ScriptableObject owner, IList<T> rows, int[] slots, int insertion) where T : class
        {
            var reordered = new List<T>(rows);
            for (int i = slots.Length - 1; i >= 0; i--)
            {
                reordered.RemoveAt(slots[i]);
            }

            // 插入点对应移除前的列表，减去落点之前已抽走的槽位数。
            int destination = insertion - slots.Count(i => i < insertion);
            reordered.InsertRange(destination, slots.Select(i => rows[i]));
            if (Matches(rows, reordered))
            {
                return -1;
            }

            Undo.IncrementCurrentGroup();
            Undo.RegisterCompleteObjectUndo(owner, "调整列表顺序");
            rows.Clear();
            foreach (var item in reordered)
            {
                rows.Add(item);
            }
            EditorUtility.SetDirty(owner);
            return destination;
        }
    }
}
