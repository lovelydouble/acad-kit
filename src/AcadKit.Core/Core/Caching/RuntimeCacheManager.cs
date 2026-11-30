using System;
using System.Collections.Generic;

namespace AcadKit.Core
{
    /// <summary>
    /// 运行时缓存管理器（非泛型门面，供框架内部统一清理）。
    /// 
    /// <para><b>核心职责</b></para>
    /// <list type="bullet">
    ///   <item>收集所有 <see cref="RuntimeCache{T}"/> 的全局清理委托（框架卸载时调用）</item>
    ///   <item>收集所有 <see cref="RuntimeCache{T}"/> 的文档级清理委托（文档关闭时调用）</item>
    ///   <item>提供统一的 <see cref="ClearAll"/> 和 <see cref="CleanupDocument"/> 方法</item>
    /// </list>
    /// 
    /// <para><b>设计原则</b></para>
    /// <list type="bullet">
    ///   <item><b>自动注册</b>：每个 <see cref="RuntimeCache{T}"/> 在静态构造函数中自动注册清理委托</item>
    ///   <item><b>零用户代码</b>：文档关闭时框架自动清理，无需用户手动调用</item>
    ///   <item><b>异常隔离</b>：单个类型的清理失败不影响其他类型</item>
    /// </list>
    /// </summary>
    internal static class RuntimeCacheManager
    {
        // 存储所有泛型缓存的全局清理委托（框架卸载时调用）
        private static readonly List<Action> _clearActions = new List<Action>();

        // ★★★ 存储文档级清理委托（文档关闭时调用）★★★
        private static readonly List<Action<Autodesk.AutoCAD.DatabaseServices.Database>> _documentCleanupActions
            = new List<Action<Autodesk.AutoCAD.DatabaseServices.Database>>();

        private static readonly object _lock = new object();

        /// <summary>
        /// 注册全局清理委托（由 <see cref="RuntimeCache{T}"/> 的静态构造函数自动调用）。
        /// </summary>
        public static void RegisterClearAction(Action action)
        {
            if (action == null) return;
            lock (_lock)
            {
                _clearActions.Add(action);
            }
        }

        /// <summary>
        /// ★★★ 注册文档级清理委托（由 <see cref="RuntimeCache{T}"/> 的静态构造函数自动调用）★★★
        /// </summary>
        public static void RegisterDocumentCleanupAction(Action<Autodesk.AutoCAD.DatabaseServices.Database> action)
        {
            if (action == null) return;
            lock (_lock)
            {
                _documentCleanupActions.Add(action);
            }
        }

        /// <summary>
        /// 清空所有已注册的运行时缓存（框架卸载时调用）。
        /// <para>同时清空全局与文档级清理委托，避免热重载后仍持有旧委托：</para>
        /// <para>与 <see cref="CacheInvalidatorFacade.Clear"/> 的注册清理语义保持一致。</para>
        /// </summary>
        public static void ClearAll()
        {
            lock (_lock)
            {
                foreach (var action in _clearActions)
                {
                    try { action(); }
                    catch (Exception ex)
                    {
                        FrameworkLogger.Log($"[RuntimeCacheManager] 全局清理异常: {ex.Message}");
                    }
                }
                _clearActions.Clear();
                _documentCleanupActions.Clear();
            }
        }

        /// <summary>
        /// ★★★ 清理指定文档的所有运行时缓存（文档关闭时调用）★★★
        /// 
        /// <para><b>执行逻辑</b></para>
        /// <list type="number">
        ///   <item>遍历所有已注册的文档级清理委托</item>
        ///   <item>每个委托对应一个 <see cref="RuntimeCache{T}"/> 类型的清理方法</item>
        ///   <item>异常被捕获并记录，不影响其他类型的清理</item>
        /// </list>
        /// 
        /// <para><b>调用时机</b></para>
        /// 由 <see cref="Events.EventHub.OnDocumentToBeDestroyed"/> 在文档关闭时自动调用，
        /// 用户无需手动调用。
        /// </summary>
        /// <param name="db">要清理的数据库</param>
        public static void CleanupDocument(Autodesk.AutoCAD.DatabaseServices.Database db)
        {
            if (db == null || db.IsDisposed) return;

            lock (_lock)
            {
                foreach (var action in _documentCleanupActions)
                {
                    try
                    {
                        action(db);
                    }
                    catch (Exception ex)
                    {
                        FrameworkLogger.Log($"[RuntimeCacheManager] 文档清理异常: {ex.Message}");
                    }
                }
            }
        }

        /// <summary>
        /// 获取已注册的缓存类型数量（用于调试）。
        /// </summary>
        public static int RegisteredCount
        {
            get
            {
                lock (_lock)
                {
                    return _clearActions.Count;
                }
            }
        }

        /// <summary>
        /// 获取已注册的文档清理委托数量（用于调试）。
        /// </summary>
        public static int DocumentCleanupCount
        {
            get
            {
                lock (_lock)
                {
                    return _documentCleanupActions.Count;
                }
            }
        }
    }
}