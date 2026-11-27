using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;

namespace AcadKit.Core
{
    /// <summary>
    /// Database 指针映射注册表（非泛型共享类）。
    /// 
    /// <para>核心职责：</para>
    /// <list type="bullet">
    ///   <item>维护 IntPtr → Database 的全局映射（O(1) 查找）</item>
    ///   <item>维护世代号（Generation）字典，彻底解决指针复用（ABA 问题）</item>
    ///   <item>统一订阅文档生命周期事件，避免各 CacheManager 重复订阅</item>
    /// </list>
    /// 
    /// <para>世代号机制：</para>
    /// 文档关闭时世代号 +1，文档创建时世代号 +1。
    /// CacheEntry 保存创建时的世代号，GetData 时比对当前世代号。
    /// 若指针被复用，新文档的世代号一定大于旧缓存条目的世代号，验证失败。
    /// </summary>
    internal static class DatabaseRegistry
    {
        private static readonly ConcurrentDictionary<IntPtr, Database> _ptrToDbMap =
            new ConcurrentDictionary<IntPtr, Database>();
        private static readonly ConcurrentDictionary<IntPtr, int> _generations =
            new ConcurrentDictionary<IntPtr, int>();

        private static bool _isInitialized = false;
        private static readonly object _lockObj = new object();

        /// <summary>
        /// 初始化注册表：订阅文档事件并预填充已打开的文档。
        /// 由 Bootstrapper 在启动时调用一次。
        /// </summary>
        public static void Initialize()
        {
            if (_isInitialized) return;
            lock (_lockObj)
            {
                if (_isInitialized) return;

                var dm = Application.DocumentManager;

                // ---- 预填充已打开的文档 ----
                // 若 Init 在文档已打开后调用（如热重载场景），必须遍历填充现有文档。
                foreach (Document doc in dm)
                {
                    if (doc?.Database != null && !doc.Database.IsDisposed)
                    {
                        var db = doc.Database;
                        var ptr = db.UnmanagedObject;
                        _ptrToDbMap[ptr] = db;
                        // 世代号必须单调递增：若 Shutdown→Init 热重载后把世代重置为 1，
                        // 旧 CacheEntry(gen=1) 会重新通过三重校验，ABA 防护被击穿。
                        // 新建文档为 1；若指针已存在（重载场景）则在原世代上递增。
                        _generations.AddOrUpdate(ptr, 1, (_, old) => old + 1);
                    }
                }

                // ---- 订阅文档事件 ----
                dm.DocumentCreated += OnDocumentCreated;
                dm.DocumentToBeDestroyed += OnDocumentToBeDestroyed;

                _isInitialized = true;
                FrameworkLogger.Log($"[DatabaseRegistry] 初始化完成，预填充 {_ptrToDbMap.Count} 个文档");
            }
        }

        /// <summary>
        /// 根据指针获取 Database 对象（O(1) 查找）。
        /// 若指针不存在则抛出异常（调用前应使用 TryGet 版本）。
        /// </summary>
        /// <exception cref="InvalidOperationException">指针对应的 Database 不存在</exception>
        public static Database GetDatabaseByPointer(IntPtr ptr)
        {
            if (_ptrToDbMap.TryGetValue(ptr, out var db))
                return db;
            throw new InvalidOperationException($"Database not found for pointer: {ptr}");
        }

        /// <summary>
        /// 安全版本的指针查找，若不存在则返回 false。
        /// 用于 LRU 淘汰保存、清理等不能抛异常的场景。
        /// </summary>
        public static bool TryGetDatabaseByPointer(IntPtr ptr, out Database db)
        {
            return _ptrToDbMap.TryGetValue(ptr, out db);
        }

        /// <summary>
        /// 获取当前指针的世代号。
        /// 若不存在则初始化为 1（发生在极少数指针未被记录但查询的场景）。
        /// </summary>
        public static int GetCurrentGeneration(IntPtr ptr)
        {
            return _generations.GetOrAdd(ptr, 1);
        }

        /// <summary>
        /// 文档创建时触发：更新映射表，递增世代号。
        /// 递增确保新文档的世代号大于任何残留缓存条目的旧世代号。
        /// </summary>
        private static void OnDocumentCreated(object sender, DocumentCollectionEventArgs e)
        {
            var doc = e.Document;
            if (doc?.Database == null) return;
            var db = doc.Database;
            var ptr = db.UnmanagedObject;

            // 更新指针映射
            _ptrToDbMap[ptr] = db;

            // ★ 关键：无论字典中是否有旧值（指针复用场景），都执行 +1
            // 这样即使缓存未及时清理，新文档的世代号也必然大于旧缓存条目的世代号
            _generations.AddOrUpdate(ptr, 1, (key, old) => old + 1);
        }

        /// <summary>
        /// 文档销毁时触发：移除映射表，递增世代号（作为"墓碑"）。
        /// 此处不删除世代号记录，而是递增后保留，用于阻断指针复用后的数据错乱。
        /// 在 Shutdown 时会统一清理。
        /// </summary>
        private static void OnDocumentToBeDestroyed(object sender, DocumentCollectionEventArgs e)
        {
            var doc = e.Document;
            if (doc?.Database == null) return;
            var db = doc.Database;
            var ptr = db.UnmanagedObject;

            // 移除指针映射
            _ptrToDbMap.TryRemove(ptr, out _);

            // ★ 销毁时递增，作为"墓碑"
            // 若指针复用，新文档创建时继续递增，旧缓存条目世代号永远小于当前世代号
            _generations.AddOrUpdate(ptr, 1, (key, old) => old + 1);

            // 清理该文档的业务上下文（Scene/System 等）
            DocumentContextRegistry.Cleanup(ptr);
        }

        /// <summary>
        /// 关闭注册表：取消事件订阅，清理所有字典。
        /// 在 Bootstrapper.Terminate 或 AutoCAD 退出时调用。
        /// </summary>
        public static void Shutdown()
        {
            var dm = Application.DocumentManager;
            // 取消事件订阅，防止委托残留
            dm.DocumentCreated -= OnDocumentCreated;
            dm.DocumentToBeDestroyed -= OnDocumentToBeDestroyed;
            // 清理所有字典
            _ptrToDbMap.Clear();
            _generations.Clear();
            DocumentContextRegistry.Clear();
            _isInitialized = false;
            FrameworkLogger.Log("[DatabaseRegistry] 已清理");
        }
    }
}