using Autodesk.AutoCAD.DatabaseServices;
using System;
using System.Collections.Concurrent;

namespace AcadKit.Core
{
    /// <summary>
    /// 操作作用域：按 Database 跟踪"当前是否处于可写 NOD 的撤销作用域内"。
    ///
    /// <para><b>职责</b></para>
    /// <list type="bullet">
    ///   <item>由命令生命周期（<see cref="Middlewares.OperationScopeMiddleware"/>）和 <c>BusinessScope</c> 进入/退出</item>
    ///   <item><see cref="Caching.CacheManager{T}.UpdateData"/> / <see cref="Caching.CacheManager{T}.Flush(Database,string)"/>
    ///     调用时校验作用域，发现"裸写 NOD"（无撤销作用域）时记录日志，防止破坏撤销/重做一致性</item>
    ///   <item>按 Database 指针隔离，保证多文档数据互不干扰</item>
    /// </list>
    /// </summary>
    public static class OperationScope
    {
        /// <summary>按 Database 指针记录作用域深度（Enter/Exit 支持嵌套；但命令开始时中间件会 Reset 清零，不保证跨嵌套命令保留外层深度）</summary>
        private static readonly ConcurrentDictionary<IntPtr, int> _depth =
            new ConcurrentDictionary<IntPtr, int>();

        /// <summary>
        /// 进入作用域（Enter/Exit 本身支持嵌套，但注意命令边界中间件会 Reset 深度），返回 IDisposable，using 结束时自动退出。
        /// </summary>
        public static IDisposable Enter(Database db)
        {
            if (db == null || db.IsDisposed) return EmptyScope.Instance;
            var ptr = db.UnmanagedObject;
            _depth.AddOrUpdate(ptr, 1, (_, d) => d + 1);
            return new ScopeLease(db, ptr);
        }

        /// <summary>
        /// 退出一层作用域（供中间件在 CommandEnded 后调用）。
        /// </summary>
        public static void Exit(Database db)
        {
            if (db == null || db.IsDisposed) return;
            var ptr = db.UnmanagedObject;
            if (_depth.TryGetValue(ptr, out var d))
            {
                if (d <= 1) _depth.TryRemove(ptr, out _);
                else _depth[ptr] = d - 1;
            }
        }

        /// <summary>
        /// 强制重置指定文档的作用域（命令开始的孤儿清理、文档销毁清理）。
        /// </summary>
        public static void Reset(Database db)
        {
            if (db == null || db.IsDisposed) return;
            _depth.TryRemove(db.UnmanagedObject, out _);
        }

        /// <summary>
        /// 指定文档当前是否处于活动作用域内。
        /// </summary>
        public static bool IsActive(Database db)
        {
            if (db == null || db.IsDisposed) return false;
            try
            {
                return _depth.TryGetValue(db.UnmanagedObject, out var d) && d > 0;
            }
            catch
            {
                return false;
            }
        }

        private sealed class ScopeLease : IDisposable
        {
            private readonly Database _db;
            private readonly IntPtr _ptr;
            private bool _disposed;

            public ScopeLease(Database db, IntPtr ptr)
            {
                _db = db;
                _ptr = ptr;
            }

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                if (_depth.TryGetValue(_ptr, out var d))
                {
                    if (d <= 1) _depth.TryRemove(_ptr, out _);
                    else _depth[_ptr] = d - 1;
                }
            }
        }

        private sealed class EmptyScope : IDisposable
        {
            public static readonly EmptyScope Instance = new EmptyScope();
            public void Dispose() { }
        }
    }
}
