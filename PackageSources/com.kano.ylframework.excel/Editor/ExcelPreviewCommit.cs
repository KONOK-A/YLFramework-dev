using System;
using UnityEngine;

namespace YLFramework.Integrations.Excel.Editor
{
    /// <summary>提交一次性计划。区分提交失败与提交后清理失败，通知和窗口关闭由调用方负责。</summary>
    internal static class ExcelPreviewCommit
    {
        internal static ExcelCommitResult Apply(ExcelImportPlan plan, out string applyError)
        {
            applyError = null;
            ExcelCommitResult result;
            try
            {
                result = plan.Commit(true);
            }
            catch (Exception error) when (!(error is ExitGUIException))
            {
                // 若应用后释放暂存资源抛出异常，保留结果与原始错误供核查。
                applyError = error.ToString();
                result = plan.Result;
            }

            return result;
        }
    }
}
