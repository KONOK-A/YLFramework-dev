using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using YLFramework.DataAssets;
using Controller = YLFramework.Editor.DataAssets.ScriptableObjectConfigsController;

namespace YLFramework.Editor.DataAssets
{
    /// <summary>公开树和配置窗口共用的可见选区命令。执行时再次核对菜单打开时的源槽及对象。</summary>
    internal sealed class DataAssetSelection
    {
        private readonly ScriptableObjectConfigs _root;
        private readonly (int Slot, ScriptableObjectData Data)[] _rows;

        internal DataAssetSelection(ScriptableObjectConfigs root, IEnumerable<int> slots)
        {
            _root = root;
            _rows = slots.OrderBy(slot => slot).Select(slot => (slot, root.configs[slot])).ToArray();
        }

        internal bool HasData => _rows.All(row => row.Data);
        internal bool CanDelete => _rows.All(row => Controller.IsOwned(_root, row.Data));

        private void RequireCurrent()
        {
            if (!Controller.CanEditRoot(_root) || _root.configs == null || _rows.Any(row =>
                row.Slot >= _root.configs.Count || !ReferenceEquals(_root.configs[row.Slot], row.Data)))
            {
                throw new InvalidOperationException("条目列表已变更，请重新选择。");
            }
        }

        internal void Unlink()
        {
            RequireCurrent();
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            try
            {
                // 倒序移除，保持下一次校验看到的仍是菜单打开时的槽位。
                foreach (var row in _rows.Reverse())
                {
                    Controller.RemoveReference(_root, row.Slot, row.Data);
                }
            }
            finally
            {
                Undo.CollapseUndoOperations(group);
            }
        }

        internal void CopyTo(List<ScriptableObjectData> copies)
        {
            RequireCurrent();
            foreach (var row in _rows)
            {
                copies.Add(Controller.CopyData(_root, row.Data));
            }
        }

        internal void Delete()
        {
            RequireCurrent();
            if (!CanDelete)
            {
                throw new InvalidOperationException("所选条目已变更。请重新选择要删除的自有条目。");
            }
            var assets = _rows.Select(row => row.Data).Distinct().ToArray();
            int files = assets.Count(AssetDatabase.IsMainAsset);
            string warning = files > 0 ? $"其中 {files} 个独立文件将被永久删除，无法撤销。" : "根内子资产删除可撤销。";
            if (!EditorUtility.DisplayDialog("删除条目资产",
                $"从配表「{_root.name}」删除 {assets.Length} 个资产及其所有登记？{warning}", "删除", "取消"))
            {
                return;
            }

            RequireCurrent();
            foreach (var data in assets)
            {
                Controller.DeleteData(_root, data, confirmed: true);
            }
        }
    }
}
