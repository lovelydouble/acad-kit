using Autodesk.AutoCAD.DatabaseServices;
using System;
using System.Collections.Concurrent;

namespace AcadKit.Core
{
    /// <summary>
    /// 缓存失效门面（非泛型）。
    /// 
    /// <para><b>核心职责</b></para>
    /// <list type="bullet">
    ///   <item>统一管理所有已注册数据模型的失效、刷写和重置操作</item>
    ///   <item>为中间件提供无需泛型参数的统一入口</item>
    ///   <item>支持丢弃待写入脏数据（用于撤销/重做）</item>
    /// </list>
    /// 
    /// <para><b>设计原则</b></para>
    /// <list type="bullet">
    ///   <item>委托字典存储操作，避免反射开销</item>
    ///   <item>异常隔离：单类型失败不影响其他类型，但会写入 <see cref="FrameworkLogger"/>，不再静默吞掉</item>
    ///   <item>线程安全的自动注册（双重检查锁）</item>
    /// </list>
    /// 
    /// <para><b>使用示例</b></para>
    /// <code>
    /// // 中间件中使所有已注册类型的缓存失效
    /// CacheInvalidatorFacade.Invalidate(db);
    /// 
    /// // 撤销时丢弃所有已注册类型的待写入脏数据
    /// CacheInvalidatorFacade.DiscardPendingChanges(db);
    /// 
    /// // 保存前刷写所有已注册类型的脏数据
    /// CacheInvalidatorFacade.Flush(db);
    /// </code>
    /// 
    /// <para><b>自动注册机制</b></para>
    /// <see cref="CacheManager{T}"/> 在首次创建单例实例（实例构造函数）时会调用 <see cref="EnsureRegistered{T}"/>，
    /// 用户无需手动注册。对于无法添加特性的类型（如 List&lt;T&gt;），同样会在首次访问时自动注册。
    /// </summary>
    public static class CacheInvalidatorFacade
    {
        // 各操作的委托字典：Type → Action
        private static readonly ConcurrentDictionary<Type, Action<Database>> _invalidators =
            new ConcurrentDictionary<Type, Action<Database>>();
        private static readonly ConcurrentDictionary<Type, Action> _refreshActions =
            new ConcurrentDictionary<Type, Action>();
        private static readonly ConcurrentDictionary<Type, Action> _flushActions =
            new ConcurrentDictionary<Type, Action>();
        private static readonly ConcurrentDictionary<Type, Action<Database>> _flushDbActions =
            new ConcurrentDictionary<Type, Action<Database>>();
        private static readonly ConcurrentDictionary<Type, Action<Database>> _discardActions =
            new ConcurrentDictionary<Type, Action<Database>>();
        private static readonly ConcurrentDictionary<Type, Func<Database, bool>> _hasDirtyActions =
            new ConcurrentDictionary<Type, Func<Database, bool>>();
        private static readonly ConcurrentDictionary<Type, Action> _resetActions =
            new ConcurrentDictionary<Type, Action>();

        // 注册锁集合（每个类型一个锁对象，避免全局锁竞争）
        private static readonly ConcurrentDictionary<Type, object> _registrationLocks =
            new ConcurrentDictionary<Type, object>();

        /// <summary>
        /// ★★★ 核心方法：确保类型 T 已被注册（幂等操作，线程安全） ★★★
        /// 
        /// <para><b>执行逻辑</b></para>
        /// <list type="number">
        ///   <item>快速路径：若已注册则直接返回，无锁开销</item>
        ///   <item>慢速路径：获取类型锁，双重检查后执行注册</item>
        ///   <item>注册完成后，该类型可被中间件管理（撤销、失效、保存等）</item>
        /// </list>
        /// 
        /// <para><b>调用时机</b></para>
        /// 由 <see cref="CacheManager{T}"/> 的静态构造函数在首次访问时自动调用，
        /// 用户无需手动调用此方法。
        /// </summary>
        internal static void EnsureRegistered<T>() where T : class, new()
        {
            var type = typeof(T);
            // 快速路径：已注册则直接返回
            if (_invalidators.ContainsKey(type)) return;

            // 慢速路径：加锁注册（工厂重载，避免已存在时仍分配临时锁对象）
            var lockObj = _registrationLocks.GetOrAdd(type, _ => new object());
            lock (lockObj)
            {
                // 双重检查：可能其他线程已注册
                if (_invalidators.ContainsKey(type)) return;
                Register<T>();
                FrameworkLogger.Verbose($"[CacheInvalidatorFacade] 自动注册类型: {type.Name}");
            }
        }

        /// <summary>
        /// 手动注册类型（通常由自动注册调用，也可供高级用户手动调用）。
        /// </summary>
        public static void Register<T>() where T : class, new()
        {
            var type = typeof(T);
            _invalidators[type] = db => CacheManager<T>.Instance.InvalidateAll(db);
            _refreshActions[type] = () => CacheManager<T>.Instance.RefreshAll();
            _flushActions[type] = () => CacheManager<T>.Instance.FlushAll();
            _flushDbActions[type] = db => CacheManager<T>.Instance.Flush(db);
            _discardActions[type] = db => CacheManager<T>.Instance.DiscardPendingChanges(db);
            _hasDirtyActions[type] = db => CacheManager<T>.Instance.HasDirtyData(db);
            _resetActions[type] = () => CacheManager<T>.Reset();
        }

        // ----- 全局操作（遍历所有已注册类型） -----

        /// <summary>
        /// 使所有已注册类型的当前图纸缓存失效（注册时映射到 <c>CacheManager&lt;T&gt;.InvalidateAll</c>）。
        /// 对干净条目仅标记 IsStale = true；若条目 IsDirty，会先 Flush 落盘再置 Stale，因此该操作可能触发 I/O。
        /// 单个类型失败只记录日志，不影响其他类型。
        /// </summary>
        public static void Invalidate(Database db)
        {
            foreach (var kv in _invalidators)
            {
                try { kv.Value(db); }
                catch (Exception ex)
                {
                    FrameworkLogger.Log($"[CacheInvalidatorFacade] Invalidate({kv.Key.Name}) 失败: {ex.Message}");
                }
            }
        }

        /// <summary>
        /// 刷新所有已注册类型的缓存（标记所有条目的 IsStale = true）。
        /// </summary>
        public static void RefreshAll()
        {
            foreach (var kv in _refreshActions)
            {
                try { kv.Value(); }
                catch (Exception ex)
                {
                    FrameworkLogger.Log($"[CacheInvalidatorFacade] RefreshAll({kv.Key.Name}) 失败: {ex.Message}");
                }
            }
        }

        /// <summary>
        /// 按类型刷新单个已注册类型的缓存（供 [AutoRegisterDataModel(Prewarm=true)] 预热使用）。
        /// <para>类型未注册时静默返回，不抛异常。</para>
        /// </summary>
        public static void RefreshFor<T>() where T : class, new()
        {
            if (_refreshActions.TryGetValue(typeof(T), out var action))
            {
                try { action(); }
                catch (Exception ex)
                {
                    FrameworkLogger.Log($"[CacheInvalidatorFacade] RefreshFor({typeof(T).Name}) 失败: {ex.Message}");
                }
            }
        }

        /// <summary>
        /// 统一刷写所有已注册类型的脏数据到 NOD。
        /// </summary>
        public static void FlushAll()
        {
            foreach (var kv in _flushActions)
            {
                try { kv.Value(); }
                catch (Exception ex)
                {
                    FrameworkLogger.Log($"[CacheInvalidatorFacade] FlushAll({kv.Key.Name}) 失败: {ex.Message}");
                }
            }
        }

        /// <summary>
        /// 仅刷写指定 Database 的脏数据到 NOD。
        /// </summary>
        public static void Flush(Database db)
        {
            foreach (var kv in _flushDbActions)
            {
                try { kv.Value(db); }
                catch (Exception ex)
                {
                    FrameworkLogger.Log($"[CacheInvalidatorFacade] Flush({kv.Key.Name}) 失败: {ex.Message}");
                }
            }
        }

        /// <summary>
        /// 丢弃指定 Database 的所有待写入脏数据（撤销/重做时调用，防止旧脏数据被写入 NOD）。
        /// </summary>
        public static void DiscardPendingChanges(Database db)
        {
            foreach (var kv in _discardActions)
            {
                try { kv.Value(db); }
                catch (Exception ex)
                {
                    FrameworkLogger.Log($"[CacheInvalidatorFacade] DiscardPendingChanges({kv.Key.Name}) 失败: {ex.Message}");
                }
            }
        }

        /// <summary>
        /// 指定图纸是否存在任何已注册类型的脏 NOD 数据。
        /// <para>用于 <see cref="NonCommandScope"/> 的条件化 Flush：仅当业务产生了脏数据才刷写，
        /// 避免无修改业务提前落盘其他模块的脏数据。</para>
        /// </summary>
        public static bool HasDirtyData(Database db)
        {
            foreach (var kv in _hasDirtyActions)
            {
                try { if (kv.Value(db)) return true; }
                catch (Exception ex)
                {
                    FrameworkLogger.Log($"[CacheInvalidatorFacade] HasDirtyData({kv.Key.Name}) 失败: {ex.Message}");
                }
            }
            return false;
        }

        /// <summary>
        /// 清理所有注册信息，重置各 CacheManager 单例。
        /// 用于框架卸载或热重载时释放资源。
        /// </summary>
        public static void Clear()
        {
            // 重置所有已注册类型的 CacheManager 单例（委托调用，不依赖反射）
            foreach (var kv in _resetActions)
            {
                try { kv.Value(); }
                catch (Exception ex)
                {
                    FrameworkLogger.Log($"[CacheInvalidatorFacade] Clear({kv.Key.Name}) 失败: {ex.Message}");
                }
            }

            // 清空所有字典
            _invalidators.Clear();
            _refreshActions.Clear();
            _flushActions.Clear();
            _flushDbActions.Clear();
            _discardActions.Clear();
            _hasDirtyActions.Clear();
            _resetActions.Clear();
            _registrationLocks.Clear();
        }
    }
}
