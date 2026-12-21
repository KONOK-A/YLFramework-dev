using System;
using YLFramework.Utilities.ZipTool.Zip;

namespace YLFramework.Compression
{
    /// <summary>临时切换 ZIP 文件名编码，退出作用域时恢复先前的编码。</summary>
    /// <remarks>修改的是进程共享的 ZipConstants.DefaultCodePage，不能并发切换。嵌套时按创建的逆序释放，同一份结构体可重复释放。</remarks>
    internal struct CodePageScope : IDisposable
    {
        private readonly bool _isChanged;
        private readonly int _originalCodePage;
        private bool _isDisposed;

        /// <summary>在指定编码时保存并切换进程级条目名编码；传入 null 时不改动编码。</summary>
        public CodePageScope(int? nameCodePage)
        {
            _isChanged = nameCodePage.HasValue;
            _originalCodePage = _isChanged ? ZipConstants.DefaultCodePage : 0;
            _isDisposed = false;
            if (_isChanged)
            {
                ZipConstants.DefaultCodePage = nameCodePage.Value;
            }
        }

        /// <summary>为当前作用域实例恢复一次原编码，不关闭归档或流，也不提供并发互斥。</summary>
        public void Dispose()
        {
            if (_isChanged && !_isDisposed)
            {
                _isDisposed = true;
                ZipConstants.DefaultCodePage = _originalCodePage;
            }
        }
    }
}
