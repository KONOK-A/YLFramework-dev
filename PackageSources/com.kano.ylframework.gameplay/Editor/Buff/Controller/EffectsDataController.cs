using System.Collections;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using YLFramework.Foundation;
using YLFramework.Attributes;
using YLFramework.Buff;
using YLFramework.Editor.Common;


namespace YLFramework.Editor.Buff
{
    /// <summary>创建效果定义资产并登记到 Buff 项目设置，供效果列表与选择器使用。</summary>
    public class EffectsDataController
    {

        /// <summary>创建并选中效果资产，再登记到 Buff 设置。登记失败时不会自动删除已创建的文件。</summary>
        /// <param name="scriptableObject">尚未持久化的 EffectData 实例，ID 和显示名由外层创建流程赋值。</param>
        /// <param name="path">Assets 下的目标目录，缺失时创建并刷新资产数据库。</param>
        /// <param name="ping">是否在 Project 窗口中高亮。</param>
        /// <param name="preName">候选文件名；为空时使用实例类型名。</param>
        public static void CreateAsset(ScriptableObject scriptableObject, string path, bool ping = true, string preName = null)
        {
            if (!System.IO.Directory.Exists(path))
            {
                BuffSystemSettings.Instance.VerifyFileVersion();
                System.IO.Directory.CreateDirectory(path);
                AssetDatabase.Refresh();
            }

            string name = GetName(string.IsNullOrEmpty(preName) ? scriptableObject.GetType().Name : preName, path);
            string assetPath = AssetDatabase.GenerateUniqueAssetPath($"{path.TrimEnd('/')}/{name}.asset");
            BuffSystemSettings.Instance.VerifyFileVersion();
            AssetDatabase.CreateAsset(scriptableObject, assetPath);
            Selection.activeObject = scriptableObject;


            EffectData currentEffectData = scriptableObject as EffectData;
            BuffSystemSettings.Instance.AddEffectData(currentEffectData);

            if (ping)
            {
                EditorGUIUtility.PingObject(scriptableObject);
            }
        }

        /// <summary>以设置中的效果显示名为占用集合，为候选名称递增数字后缀。</summary>
        private static string GetName(string name, string path)
        {

            if (!AssetDatabase.IsValidFolder(path))
            {
                return name;
            }

            int count = 0;

            if (Regex.IsMatch(name, "\\([0-9]+\\)$"))
            {
                for (int i = name.Length - 1; i >= 0; i--)
                {
                    if (name[i] == '(')
                    {
                        string suffix = name.Substring(i + 1, name.Length - i - 2);
                        count = int.Parse(suffix);

                        name = name.Substring(0, i);
                        break;
                    }
                }
            }

            name = name.TrimEnd();

            string candidate = name;

            while (IsEffectNameTaken(candidate))
            {
                count++;
                candidate = string.Format("{0} ({1})", name, count);
            }

            return candidate;
        }


        /// <summary>检查项目设置登记的效果是否已使用指定显示名。</summary>
        private static bool IsEffectNameTaken(string name)
        {
            foreach (var item in BuffSystemSettings.Instance.AllEffectDatas)
            {
                if (item.effectName == name)
                {
                    return true;
                }
            }

            return false;
        }

    }

}
