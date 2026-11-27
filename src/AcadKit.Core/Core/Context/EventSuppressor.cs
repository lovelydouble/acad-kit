using Autodesk.AutoCAD.DatabaseServices;
using System;
using System.Collections.Generic;
using System.Threading;

namespace AcadKit.Core
{
    /// <summary>
    /// 按文档（Database）隔离的事件抑制器。
    ///
    /// <para><b>职责</b></para>
    /// 在业务（尤其写实体/写库）处理期间抑制对应文档的事件采集，防止程序化写入
    /// 被当成用户操作回灌（触发再入事件/递归）。
    ///
    /// <para><b>按文档隔离</b></para>
    /// 抑制只对 <see cref="Suppress(Database)"/> 指定的图纸生效，
    /// 其他图纸的事件照常处理——避免"图纸 A 业务期间误抑制图纸 B 事件"的跨文档隐患。
    ///
    /// <para><b>上下文语义</b></para>
    /// 使用 <see cref="AsyncLocal{T}"/> 承载抑制集合：随异步/编组流程传递（与业务逻辑一致），
    /// 后台线程（未捕获上下文）看不到主线程的抑制，天然隔离。
    ///
    /// <para><b>嵌套</b></para>
    /// 支持嵌套（深度计数），内层 <c>using</c> 结束不会提前解除外层抑制。
    /// </summary>
    public static class EventSuppressor
    {
        /// <summary>按 db 指针记录抑制深度（AsyncLocal：随执行上下文流动）</summary>
        private static readonly AsyncLocal<Dictionary<IntPtr, int>> _suppressed =
            new AsyncLocal<Dictionary<IntPtr, int>>();

        /// <summary>
        /// 指定文档当前是否处于事件抑制状态。
        /// </summary>
        public static bool IsSuppressed(Database db)
        {
            var dict = _suppressed.Value;
            if (dict == null || dict.Count == 0) return false;
            if (db == null || db.IsDisposed) return false;
            return dict.TryGetValue(db.UnmanagedObject, out var depth) && depth > 0;
        }

        /// <summary>
        /// 抑制<b>指定文档</b>的事件（返回 IDisposable，using 结束自动恢复）。
        /// <para>只影响 <paramref name="db"/> 的事件采集，不影响其他图纸。</para>
        /// </summary>
        public static IDisposable Suppress(Database db)
        {
            if (db == null || db.IsDisposed) return DisposableAction.Empty;

            // ★ 写时复制：AsyncLocal 只传递引用，子 Task 会共享同一 Dictionary 实例。
            // 每次 Suppress/Dispose 都克隆后再写回，使上下文间互不串改，同时保留
            // "随 ExecutionContext 流动"的语义（AsyncLocal 赋值仅作用于当前上下文）。
            var current = _suppressed.Value;
            var dict = current == null
                ? new Dictionary<IntPtr, int>()
                : new Dictionary<IntPtr, int>(current);

            var ptr = db.UnmanagedObject;
            dict.TryGetValue(ptr, out var depth);
            dict[ptr] = depth + 1;
            _suppressed.Value = dict;

            return new DisposableAction(() =>
            {
                var d = _suppressed.Value;
                if (d == null || !d.TryGetValue(ptr, out var cur)) return;
                var copy = new Dictionary<IntPtr, int>(d);
                if (cur <= 1) copy.Remove(ptr);
                else copy[ptr] = cur - 1;
                _suppressed.Value = copy;
            });
        }

        private class DisposableAction : IDisposable
        {
            public static readonly IDisposable Empty = new DisposableAction(null);
            private readonly Action _action;
            private bool _disposed;
            public DisposableAction(Action action) => _action = action;

            public void Dispose()
            {
                // ★ 幂等：重复 Dispose 不得多减一次深度，避免提前解除外层抑制。
                if (_disposed) return;
                _disposed = true;
                _action?.Invoke();
            }
        }
    }
}
