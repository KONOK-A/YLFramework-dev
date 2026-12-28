using System;
using System.Collections.Generic;
using System.Linq;

namespace YLFramework.Integrations.Excel.Editor
{
    /// <summary>一次性 Excel 导入计划的处理结果，不代表所有后端具有相同回滚能力。</summary>
    public enum ExcelCommitResult
    {
        /// <summary>尚未确认或取消，仍可检查预览。</summary>
        Pending,
        /// <summary>校验及应用回调已正常返回，之后释放暂存资源仍可能抛错。</summary>
        Applied,
        /// <summary>已取消，不再允许提交。</summary>
        Cancelled,
        /// <summary>确认时预检未通过，或校验、应用回调抛错，具体恢复情况见计划错误。</summary>
        Failed
    }
    /// <summary>按行键比较前后快照得到的变更种类。</summary>
    public enum ExcelChangeKind
    {
        /// <summary>原快照中不存在该键。</summary>
        Add,
        /// <summary>同键快照内容发生变化。</summary>
        Update,
        /// <summary>导入快照中不再包含该键。</summary>
        Delete
    }

    /// <summary>一项预览差异，保留行键及变更前后的快照文本。</summary>
    public sealed class ExcelChange
    {
        /// <summary>此项差异的新增、更新或删除种类。</summary>
        public ExcelChangeKind Kind
        {
            get;
        }
        /// <summary>比较快照使用的键，由具体后端定义为 ID、行位置或输出路径。</summary>
        public string Key
        {
            get;
        }
        /// <summary>变更前的快照；新增项为 null。</summary>
        public string Before
        {
            get;
        }
        /// <summary>变更后的快照；删除项为 null。</summary>
        public string After
        {
            get;
        }
        internal ExcelChange(ExcelChangeKind kind, string key, string before, string after)
        {
            Kind = kind;
            Key = key;
            Before = before;
            After = after;
        }
    }

    /// <summary>由导入预览生成的一次性计划，持有差异、错误及暂存资源，须明确确认后才写入。</summary>
    /// <remarks>由创建方提交、取消或释放，也可交给预览窗口管理。不要在校验和应用回调中重入提交或释放，结果在回调返回后才确定。</remarks>
    public sealed class ExcelImportPlan : IDisposable
    {
        private readonly List<string> _errors = new List<string>();
        private Dictionary<int, string> _errorSummaries;
        private readonly List<ExcelChange> _changes = new List<ExcelChange>();
        private Action _apply;
        private Action _release;
        private Action _validation;
        /// <summary>预览及提交过程中已收集的错误，只读视图会反映后续记录。</summary>
        public IReadOnlyList<string> Errors => _errors.AsReadOnly();
        /// <summary>预览生成的差异；无差异不表示没有待执行的应用回调。</summary>
        public IReadOnlyList<ExcelChange> Changes => _changes.AsReadOnly();
        /// <summary>计划当前的待处理状态或不可再次提交的终态。</summary>
        public ExcelCommitResult Result
        {
            get; private set;
        }
        /// <summary>计划待处理、无已记录错误且有应用回调时为 true，不预先执行提交校验。</summary>
        public bool CanCommit => Result == ExcelCommitResult.Pending && _errors.Count == 0 && _apply != null;

        // 适配器知道哪些快照字段是业务名称。提示仅供预览，不能参与提交或校验。
        internal string PreviewNameField
        {
            get; set;
        }

        internal void Error(string error) => _errors.Add(error);

        internal void ReportWorkbookReadError(string detail)
        {
            _errorSummaries ??= new Dictionary<int, string>();
            _errorSummaries.Add(_errors.Count, "无法读取 .xlsx 工作簿。请检查文件及其访问权限。");
            Error(detail);
        }

        internal string GetErrorSummary(int index) =>
            _errorSummaries != null && _errorSummaries.TryGetValue(index, out string summary) ? summary : null;
        // 安装应用与暂存资源释放回调，由计划在处理终态时调用。
        internal void Prepare(Action commit, Action cleanup = null)
        {
            _apply = commit;
            _release = cleanup;
        }
        // 领域索引由计划在写入成功时失效，不依赖窗口通知。
        internal void InvalidateAfterApply(Action invalidate)
        {
            if (CanCommit)
            {
                _apply += invalidate;
            }
        }

        /// <summary>立即执行只读校验，成功后在确认写入前再执行一次。</summary>
        /// <param name="check">非空只读校验；添加时立即执行，成功后登记到提交前再次执行。</param>
        /// <remarks>添加时异常直接抛出，该校验不会登记，调用方应停止使用此计划。提交时校验异常由计划记录并标记失败。</remarks>
        /// <exception cref="ArgumentNullException">校验回调为 null。</exception>
        /// <exception cref="InvalidOperationException">计划已经结束。</exception>
        public void AddValidation(Action check)
        {
            if (check == null)
            {
                throw new ArgumentNullException(nameof(check));
            }

            if (Result != ExcelCommitResult.Pending)
            {
                throw new InvalidOperationException("导入计划已结束，无法添加校验。");
            }

            check();
            _validation += check;
        }
        internal void Diff(IDictionary<string, string> before, IDictionary<string, string> after)
        {
            foreach (var item in after)
            {
                if (!before.TryGetValue(item.Key, out var previous))
                {
                    _changes.Add(new ExcelChange(ExcelChangeKind.Add, item.Key, null, item.Value));
                }
                else if (previous != item.Value)
                {
                    _changes.Add(new ExcelChange(ExcelChangeKind.Update, item.Key, previous, item.Value));
                }
            }
            foreach (var item in before.Where(item => !after.ContainsKey(item.Key)))
            {
                _changes.Add(new ExcelChange(ExcelChangeKind.Delete, item.Key, item.Value, null));
            }
        }

        /// <summary>确认后校验并应用计划，或取消计划；已处理的计划只返回原结果。</summary>
        /// <param name="confirmed">明确同意应用时为 true；false 会永久取消待处理计划。</param>
        /// <returns>本次处理后或此前已确定的结果。</returns>
        /// <remarks>
        /// 校验和应用异常会记入错误；回滚由具体应用回调负责，此类型不提供通用事务。
        /// 暂存清理在结果确定后执行，其异常直接向调用方传播。
        /// </remarks>
        public ExcelCommitResult Commit(bool confirmed)
        {
            if (Result != ExcelCommitResult.Pending)
            {
                return Result;
            }

            if (!confirmed)
            {
                Result = ExcelCommitResult.Cancelled;
            }
            else if (!CanCommit)
            {
                Result = ExcelCommitResult.Failed;
            }
            else
            {
                try
                {
                    _validation?.Invoke();
                    _apply();
                    Result = ExcelCommitResult.Applied;
                }
                catch (Exception e)
                {
                    _errors.Add(e.ToString());
                    Result = ExcelCommitResult.Failed;
                }
            }
            // 先固定终态再释放暂存对象。即使清理抛错，再次确认也只能读取原结果，不能重放写入。
            _apply = null;
            _validation = null;
            _release?.Invoke();
            _release = null;
            return Result;
        }
        /// <summary>将仍待处理的计划取消并释放其暂存资源，不撤销已应用的结果。</summary>
        public void Dispose()
        {
            if (Result == ExcelCommitResult.Pending)
            {
                Commit(false);
            }
        }
    }
}
