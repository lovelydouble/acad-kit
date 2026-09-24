using Autodesk.AutoCAD.DatabaseServices;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;

namespace TSY.XX.CADPlugs.Infrastructure.Core
{
    /// <summary>
    /// 运行时 Model 缓存管理器（支持自定义 Key，自动注册文档清理）
    /// 
    /// <para><b>核心职责</b></para>
    /// <list type="bullet">
    ///   <item>存储运行时 Model（含 Entity 强引用），按文档和业务 Key 隔离</item>
    ///   <item>世代号验证防止指针复用（ABA 问题）</item>
    ///   <item>自动注册文档级清理委托，文档关闭时自动清理该文档的所有缓存</item>
    /// </list>
    /// 
    /// <para><b>Key 设计</b></para>
    /// <list type="bullet">
    ///   <item><b>默认 Key（不传 Key）</b>：<c>RUNTIMEKEY_DEFAULT</c></item>
    ///   <item><b>自定义 Key（传入 Key）</b>：<c>RUNTIMEKEY_{用户Key}</c></item>
    /// </list>
    /// 
    /// <para><b>文档自动清理</b></para>
    /// 每个 <see cref="RuntimeCache{T}"/> 类型在首次加载时，会向 <see cref="RuntimeCacheManager"/> 
    /// 注册一个文档清理委托。当文档关闭时，框架自动调用该委托，清理该文档的所有缓存条目。
    /// 用户无需手动调用 <see cref="Cleanup"/>。
    /// </summary>
    public static class RuntimeCache<T>
    {
        /// <summary>
        /// 运行时缓存 Key 固定前缀
        /// </summary>
        private const string RUNTIME_KEY_PREFIX = "RUNTIMEKEY_";

        /// <summary>
        /// 默认 Key 名称
        /// </summary>
        private const string DEFAULT_KEY = "DEFAULT";

        /// <summary>
        /// 缓存条目：存储 T 本身 + 世代号
        /// </summary>
        private class CacheEntry
        {
            public int Generation { get; set; }
            public T Data { get; set; }
        }

        // ★★★ 缓存 Key：(Database 指针, 带前缀的内存 Key) ★★★
        private static readonly ConcurrentDictionary<(IntPtr Ptr, string Key), CacheEntry> _cache
            = new ConcurrentDictionary<(IntPtr, string), CacheEntry>();

        /// <summary>
        /// ★★★ 静态构造函数：自动注册全局清理和文档级清理委托 ★★★
        /// </summary>
        static RuntimeCache()
        {
            // 1. 注册全局清理委托（框架卸载时调用）
            RuntimeCacheManager.RegisterClearAction(() =>
            {
                foreach (var kv in _cache)
                {
                    kv.Value.Data = default(T);
                }
                _cache.Clear();
            });

            // 2. ★★★ 注册文档级清理委托（文档关闭时调用）★★★
            RuntimeCacheManager.RegisterDocumentCleanupAction(db =>
            {
                CleanupAll(db);
            });
        }

        /// <summary>
        /// ★★★ 构建带前缀的内存 Key ★★★
        /// </summary>
        private static string BuildMemoryKey(string userKey)
        {
            if (string.IsNullOrEmpty(userKey))
            {
                return $"{RUNTIME_KEY_PREFIX}{DEFAULT_KEY}";
            }

            // 如果用户 Key 已经包含前缀，不重复添加（兼容性处理）
            if (userKey.StartsWith(RUNTIME_KEY_PREFIX, StringComparison.OrdinalIgnoreCase))
                return userKey;

            return $"{RUNTIME_KEY_PREFIX}{userKey}";
        }

        /// <summary>
        /// 获取指定文档 + 默认 Key 的缓存数据
        /// </summary>
        public static T Get(Database db)
        {
            return Get(db, null);
        }

        /// <summary>
        /// ★★★ 获取指定文档 + 自定义 Key 的缓存数据 ★★★
        /// </summary>
        public static T Get(Database db, string userKey)
        {
            if (db == null || db.IsDisposed) return default(T);

            var ptr = db.UnmanagedObject;
            int currentGen = DatabaseRegistry.GetCurrentGeneration(ptr);

            string memoryKey = BuildMemoryKey(userKey);
            var cacheId = (ptr, memoryKey);
            var entry = _cache.GetOrAdd(cacheId, _ => new CacheEntry { Generation = currentGen });

            // 世代号验证，阻断指针复用（ABA）问题
            if (entry.Generation != currentGen)
            {
                entry.Generation = currentGen;
                entry.Data = default(T);
            }

            return entry.Data;
        }

        /// <summary>
        /// 设置指定文档 + 默认 Key 的缓存数据
        /// </summary>
        public static void Set(Database db, T data)
        {
            Set(db, data, null);
        }

        /// <summary>
        /// ★★★ 设置指定文档 + 自定义 Key 的缓存数据 ★★★
        /// </summary>
        public static void Set(Database db, T data, string userKey)
        {
            if (db == null || db.IsDisposed) return;

            var ptr = db.UnmanagedObject;
            int currentGen = DatabaseRegistry.GetCurrentGeneration(ptr);

            string memoryKey = BuildMemoryKey(userKey);
            var cacheId = (ptr, memoryKey);
            var entry = _cache.GetOrAdd(cacheId, _ => new CacheEntry { Generation = currentGen });
            entry.Generation = currentGen;
            entry.Data = data;
        }

        /// <summary>
        /// 清理指定文档 + 默认 Key 的缓存
        /// </summary>
        public static void Cleanup(Database db)
        {
            Cleanup(db, null);
        }

        /// <summary>
        /// ★★★ 清理指定文档 + 自定义 Key 的缓存 ★★★
        /// </summary>
        public static void Cleanup(Database db, string userKey)
        {
            if (db == null || db.IsDisposed) return;
            var ptr = db.UnmanagedObject;
            string memoryKey = BuildMemoryKey(userKey);
            _cache.TryRemove((ptr, memoryKey), out _);
        }

        /// <summary>
        /// ★★★ 清理指定文档的所有缓存条目（无需指定 Key）★★★
        /// 
        /// <para><b>执行逻辑</b></para>
        /// <list type="number">
        ///   <item>获取该文档的 Database 指针</item>
        ///   <item>找出所有 Key 与该指针匹配的缓存条目</item>
        ///   <item>逐个移除这些条目，释放内存</item>
        /// </list>
        /// 
        /// <para><b>调用时机</b></para>
        /// 由 <see cref="RuntimeCacheManager"/> 在文档关闭时自动调用，用户无需手动调用。
        /// </summary>
        /// <param name="db">要清理的数据库</param>
        public static void CleanupAll(Database db)
        {
            if (db == null || db.IsDisposed) return;
            var ptr = db.UnmanagedObject;

            // 收集该文档的所有 Key（不能遍历时修改）
            var keysToRemove = _cache.Keys.Where(k => k.Ptr == ptr).ToList();

            foreach (var key in keysToRemove)
            {
                _cache.TryRemove(key, out _);
            }
        }

        /// <summary>
        /// 获取缓存统计信息（用于调试）
        /// </summary>
        public static string GetStats()
        {
            int total = 0;
            foreach (var kv in _cache)
            {
                if (kv.Value.Data != null)
                    total++;
            }
            return $"{typeof(T).Name}Cache: {_cache.Count} entries ({total} non-null)";
        }
    }
}