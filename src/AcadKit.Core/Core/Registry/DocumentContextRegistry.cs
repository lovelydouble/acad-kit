using System;
using System.Collections.Concurrent;
using Autodesk.AutoCAD.DatabaseServices;

namespace AcadKit.Core
{
    /// <summary>
    /// 文档上下文注册表：存储业务层注入的"场景(Scene)"、"系统(System)"等自定义键值对。
    /// 
    /// <para>核心职责：</para>
    /// <list type="bullet">
    ///   <item>按 Database 指针隔离存储业务上下文数据</item>
    ///   <item>提供线程安全的读写接口</item>
    ///   <item>在文档销毁时自动清理</item>
    /// </list>
    /// 
    /// <para>设计原则：</para>
    /// <list type="bullet">
    ///   <item>基础设施层不关心业务上下文的含义，只负责存储和查询</item>
    ///   <item>供业务层存储/查询按文档隔离的自定义上下文（如场景/系统标记等），当前匹配器不读取此注册表</item>
    /// </list>
    /// </summary>
    public static class DocumentContextRegistry
    {
        // IntPtr → 字典（key → value），外层按文档隔离
        private static readonly ConcurrentDictionary<IntPtr, ConcurrentDictionary<string, object>> _contexts
            = new ConcurrentDictionary<IntPtr, ConcurrentDictionary<string, object>>();

        /// <summary>
        /// 设置当前文档的上下文值。
        /// </summary>
        /// <param name="db">当前数据库</param>
        /// <param name="key">上下文键（建议使用预定义常量）</param>
        /// <param name="value">上下文值（任意类型）</param>
        public static void SetValue(Database db, string key, object value)
        {
            if (db == null || db.IsDisposed) return;
            var ptr = db.UnmanagedObject;

            // 获取或创建该文档的上下文字典（工厂重载：避免每次 SetValue 都分配一个临时字典）
            var dict = _contexts.GetOrAdd(ptr, _ => new ConcurrentDictionary<string, object>());
            dict[key] = value;

            FrameworkLogger.Verbose($"[DocumentContext] Set {key} = {value} for DB {ptr}");
        }

        /// <summary>
        /// 获取当前文档的上下文值。
        /// </summary>
        /// <typeparam name="T">值的类型</typeparam>
        /// <param name="db">当前数据库</param>
        /// <param name="key">上下文键</param>
        /// <param name="defaultValue">若 key 不存在或类型不匹配，返回的默认值</param>
        /// <returns>上下文值或默认值</returns>
        public static T GetValue<T>(Database db, string key, T defaultValue = default(T))
        {
            if (db == null || db.IsDisposed) return defaultValue;
            var ptr = db.UnmanagedObject;

            if (_contexts.TryGetValue(ptr, out var dict) && dict.TryGetValue(key, out var val))
            {
                // 尝试直接转换，若失败则尝试 ChangeType
                if (val is T typedVal) return typedVal;
                try { return (T)Convert.ChangeType(val, typeof(T)); } catch { return defaultValue; }
            }
            return defaultValue;
        }

        /// <summary>
        /// 清理指定文档的上下文（在 DatabaseRegistry 文档销毁时调用）。
        /// </summary>
        public static void Cleanup(IntPtr ptr)
        {
            _contexts.TryRemove(ptr, out _);
        }

        /// <summary>
        /// 全局清理（在 DatabaseRegistry.Shutdown 中调用）。
        /// </summary>
        public static void Clear()
        {
            _contexts.Clear();
        }
    }
}