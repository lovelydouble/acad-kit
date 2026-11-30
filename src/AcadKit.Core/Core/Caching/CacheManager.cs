using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using AcadKit.Bootstrapper;

namespace AcadKit.Core
{
    /// <summary>
    /// 泛型缓存管理器（全局单例，内部支持多 NOD Key）。
    /// 
    /// <para><b>核心职责</b></para>
    /// <list type="bullet">
    ///   <item>以 Database 指针为 Key 隔离不同图纸的数据（多文档隔离）</item>
    ///   <item>支持同一类型在不同 NOD Key 下存储独立的业务数据（多 Key 支持）</item>
    ///   <item>LRU 淘汰策略控制内存占用，防止 OOM</item>
    ///   <item><b>同步刷写</b>：UpdateData 仅更新缓存并标记 IsDirty，由调用方在命令/撤销作用域内
    ///     显式 Flush 落盘（不存在后台/延迟写入）</item>
    ///   <item>世代号验证防止指针复用导致的数据错乱（ABA 问题）</item>
    /// </list>
    /// 
    /// <para><b>NOD Key 格式</b></para>
    /// <code>{缓存前缀}_NOD_DATA_{用户标识}</code>
    /// <list type="bullet">
    ///   <item><b>缓存前缀</b>：由 <see cref="CacheKeyHelper.GetCacheKeyPrefix()"/> 获取（用户配置或后备）</item>
    ///   <item><b>用户标识</b>：用户传入的 Key，若不传则为 "DEFAULT"</item>
    /// </list>
    /// 
    /// <para><b>同一类型多 Key 支持</b></para>
    /// 单例内部通过 <see cref="ConcurrentDictionary{TKey,TValue}"/> 管理多个 Key 的独立数据容器，
    /// 每个 Key 拥有独立的缓存、LRU 链表、加载锁等。
    /// 
    /// <para><b>Flush 刷写机制</b></para>
    /// <list type="bullet">
    ///   <item><see cref="Flush(Database)"/>：遍历所有 Key 容器，刷写当前图纸中所有脏数据</item>
    ///   <item><see cref="Flush(Database, string)"/>：仅刷写指定 Key 的脏数据</item>
    /// </list>
    /// 
    /// <para><b>修改说明</b></para>
    /// <list type="bullet">
    ///   <item>使用 <see cref="CacheKeyHelper.BuildNodKey(string)"/> 统一生成 Key，移除 <see cref="_assemblyPrefix"/> 字段</item>
    ///   <item>无参 Flush 遍历所有 Key 容器，确保所有脏数据被刷写</item>
    ///   <item>无参 DiscardPendingChanges 遍历所有容器，确保撤销时所有 Key 的脏标记被清除</item>
    ///   <item>无参 Invalidate 通过 InvalidateAll 遍历所有容器，确保所有 Key 的缓存被正确失效</item>
    /// </list>
    /// </summary>
    /// <typeparam name="T">业务数据类型，必须为 class 且具有无参构造函数</typeparam>
    public class CacheManager<T> : IDisposable where T : class, new()
    {
        // ============================================================
        // 全局单例
        // ============================================================

        private static CacheManager<T> _instance;
        private static readonly object _instanceLock = new object();

        /// <summary>是否正在重置单例（由 _instanceLock 保护）。</summary>
        private static bool _isResetting;

        /// <summary>
        /// 获取全局单例实例。
        /// 在实例锁内访问：若正在 Reset 则等待，避免返回即将被 Dispose 的旧实例。
        /// </summary>
        public static CacheManager<T> Instance
        {
            get
            {
                lock (_instanceLock)
                {
                    while (_isResetting)
                        Monitor.Wait(_instanceLock);

                    if (_instance == null)
                        _instance = new CacheManager<T>();
                    return _instance;
                }
            }
        }

        /// <summary>
        /// 销毁单例：释放所有容器并置空实例，下次访问 Instance 时按当前配置重建。
        /// <para>与 <see cref="Shutdown"/>（清数据但保留实例）、<see cref="RemoveDataContainer"/>（删单个 Key）
        /// 不同，Reset 是静态生命周期操作，专供框架卸载/热重载使用。</para>
        /// <para>建议在 AutoCAD 主线程、卸载时机调用。</para>
        /// </summary>
        public static void Reset()
        {
            lock (_instanceLock)
            {
                _isResetting = true;
                try
                {
                    _instance?.Dispose();
                    _instance = null;
                }
                finally
                {
                    _isResetting = false;
                    Monitor.PulseAll(_instanceLock);
                }
            }
        }

        // ============================================================
        // 共享配置（所有 Key 容器共享）
        // ============================================================

        /// <summary>每个 Key 容器允许缓存的最大图纸数量</summary>
        private readonly int _maxCacheSize;

        /// <summary>序列化器（所有 Key 共用）</summary>
        private volatile IDataSerializer<T> _serializer;

        // ============================================================
        // 多 Key 容器管理
        // ============================================================

        /// <summary>
        /// ★★★ 每个 Key 独立的数据容器 ★★★
        /// Key 为完整的 NOD Key（含前缀和后缀），值为独立的 DataContainer。
        /// </summary>
        private readonly ConcurrentDictionary<string, DataContainer> _containers
            = new ConcurrentDictionary<string, DataContainer>(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// 数据容器：每个 Key 拥有独立的缓存、LRU、加载锁等。
        /// </summary>
        private class DataContainer : IDisposable
        {
            /// <summary>完整的 NOD Key（含前缀和后缀）</summary>
            public string NodKey { get; }

            /// <summary>用户传入的原始 Key（不含前缀）</summary>
            public string UserKey { get; }

            /// <summary>缓存容器：Database 指针 → CacheEntry</summary>
            public ConcurrentDictionary<IntPtr, CacheEntry<T>> Cache { get; }

            /// <summary>LRU 链表（头部最旧，尾部最新）</summary>
            public LinkedList<IntPtr> LruList { get; }

            /// <summary>LRU 读写锁</summary>
            public ReaderWriterLockSlim LruLock { get; }

            /// <summary>加载锁：防止同一 Database 并发加载</summary>
            public ConcurrentDictionary<IntPtr, SemaphoreSlim> LoadLocks { get; }

            /// <summary>刷写重试计数</summary>
            public ConcurrentDictionary<IntPtr, int> FlushRetryCount { get; }

            public DataContainer(string nodKey, string userKey = null)
            {
                NodKey = nodKey;
                UserKey = userKey;
                Cache = new ConcurrentDictionary<IntPtr, CacheEntry<T>>();
                LruList = new LinkedList<IntPtr>();
                LruLock = new ReaderWriterLockSlim();
                LoadLocks = new ConcurrentDictionary<IntPtr, SemaphoreSlim>();
                FlushRetryCount = new ConcurrentDictionary<IntPtr, int>();
            }

            public void Dispose()
            {
                LruLock?.Dispose();
                foreach (var sem in LoadLocks.Values)
                    sem?.Dispose();
                LoadLocks.Clear();
                FlushRetryCount.Clear();
                Cache.Clear();
                LruList.Clear();
            }
        }

        // ============================================================
        // 构造函数
        // ============================================================

        private CacheManager()
        {
            // 从全局配置读取参数
            _maxCacheSize = InfrastructureConfiguration.GlobalCacheSize;
            _serializer = new JsonSerializer<T>();

            // 自动注册到门面，使中间件能感知该类型
            // 这样 Undo/Redo 和保存刷写才能正确处理该类型的数据
            CacheInvalidatorFacade.EnsureRegistered<T>();
        }

        // ============================================================
        // 获取或创建 DataContainer（核心方法）
        // ============================================================

        /// <summary>
        /// 获取或创建指定 Key 的 DataContainer（线程安全）。
        /// 使用 <see cref="CacheKeyHelper.BuildNodKey(string)"/> 生成完整的 NOD Key。
        /// </summary>
        /// <param name="userKey">用户传入的 Key（可为 null）</param>
        /// <returns>对应 Key 的 DataContainer</returns>
        private DataContainer GetOrCreateContainer(string userKey)
        {
            // 构建完整的 NOD Key（含前缀和后缀）
            // ★ 用数据模型类型所在程序集作为插件身份：泛型路径零栈扫描，
            //   且不受异步/线程切换影响（身份来自 typeof(T) 而非调用栈）。
            string nodKey = CacheKeyHelper.BuildNodKey(userKey, typeof(T).Assembly);

            // 如果该 Key 的容器已存在，直接返回；否则创建新的容器
            return _containers.GetOrAdd(nodKey, key =>
            {
                var container = new DataContainer(nodKey, userKey);
                return container;
            });
        }

        /// <summary>
        /// 设置自定义序列化器（影响所有 Key）。
        /// </summary>
        public void SetSerializer(IDataSerializer<T> serializer) => _serializer = serializer;

        // ============================================================
        // 数据访问 API（GetData / UpdateData）
        // ============================================================

        /// <summary>
        /// 使用默认 Key 获取当前图纸的业务数据。
        /// </summary>
        public T GetData(Database db) => GetData(db, null);

        /// <summary>
        /// ★★★ 使用指定 Key 获取当前图纸的业务数据 ★★★
        /// 
        /// <para><b>执行流程</b></para>
        /// <list type="number">
        ///   <item>获取对应 Key 的 DataContainer</item>
        ///   <item>尝试从内存缓存获取数据</item>
        ///   <item>若命中且未失效，返回数据并更新 LRU</item>
        ///   <item>若未命中或已失效，从 NOD 加载数据</item>
        /// </list>
        /// </summary>
        public T GetData(Database db, string userKey)
        {
            // 获取对应 Key 的容器
            var container = GetOrCreateContainer(userKey);

            // 安全获取 Database 指针，若失败则返回默认实例
            if (!TryGetSafePointer(db, out IntPtr ptr))
            {
                FrameworkLogger.Verbose($"[CacheManager<{typeof(T).Name}>] GetData: 无法获取指针，返回默认实例");
                return Activator.CreateInstance<T>();
            }

            // 尝试从缓存获取
            if (container.Cache.TryGetValue(ptr, out CacheEntry<T> entry))
            {
                // ★ 三重验证：指针相同 + 世代号匹配 + 未失效
                if (entry.DatabasePointer == ptr &&
                    entry.Generation == DatabaseRegistry.GetCurrentGeneration(ptr) &&
                    !entry.IsStale)
                {
                    // 命中：移到 LRU 尾部（标记为最近使用）
                    UpdateLru(container, ptr);
                    return entry.Data;
                }

                // 验证失败：移除旧条目（数据已过期或指针被复用）
                container.Cache.TryRemove(ptr, out var removed);
                if (removed != null) RemoveLruNode(container, removed);
            }

            // 缓存未命中或已失效：从 NOD 加载
            return LoadDataInternal(container, db, ptr);
        }

        /// <summary>
        /// 使用默认 Key 更新当前图纸的业务数据。
        /// </summary>
        public void UpdateData(Database db, T newData) => UpdateData(db, newData, null);

        /// <summary>
        /// ★★★ 使用指定 Key 更新当前图纸的业务数据 ★★★
        /// 
        /// <para><b>执行流程</b></para>
        /// <list type="number">
        ///   <item>获取对应 Key 的容器</item>
        ///   <item>更新内存缓存（新增或更新）</item>
        ///   <item>标记 IsDirty = true</item>
        ///   <item>由调用方在命令/撤销作用域内<b>同步 Flush</b> 落盘（如 BusinessScope.Flush / CacheInvalidatorFacade.Flush）</item>
        /// </list>
        /// </summary>
        public void UpdateData(Database db, T newData, string userKey)
        {
            // 获取对应 Key 的容器
            var container = GetOrCreateContainer(userKey);

            if (!TryGetSafePointer(db, out IntPtr ptr))
            {
                FrameworkLogger.Verbose($"[CacheManager<{typeof(T).Name}>] UpdateData: 无法获取指针，丢弃更新");
                return;
            }

            // 新增或更新条目。
            // 不使用 AddOrUpdate 工厂：ConcurrentDictionary 在 CAS 竞争下可能多次调用
            // addValueFactory，而工厂内含 AddLruNode 副作用 → 产生游离 LRU 节点，
            // 造成链表与字典不一致。拆成 TryGetValue/TryAdd，副作用只在成功写入后执行一次。
            if (!container.Cache.TryGetValue(ptr, out var existing))
            {
                int gen = DatabaseRegistry.GetCurrentGeneration(ptr);
                var fresh = new CacheEntry<T>(newData, ptr, gen) { IsDirty = true };
                if (container.Cache.TryAdd(ptr, fresh))
                {
                    AddLruNode(container, ptr, fresh);
                }
                else if (container.Cache.TryGetValue(ptr, out existing))
                {
                    // 竞争失败：另一线程已新增，转为更新路径
                    existing.Data = newData;
                    existing.IsDirty = true;
                    existing.IsStale = false;
                    UpdateLru(container, ptr);
                }
            }
            else
            {
                // 更新条目：替换数据，保持脏标记，清除失效标记
                existing.Data = newData;
                existing.IsDirty = true;
                existing.IsStale = false;
                UpdateLru(container, ptr);
            }

            // ★ 撤销作用域校验：发现"裸写 NOD"（无命令/作用域上下文）时记录日志
            if (!OperationScope.IsActive(db))
                FrameworkLogger.Log($"[CacheManager<{typeof(T).Name}>] ⚠ UpdateData 在无撤销作用域下被调用 (Key: {container.NodKey}, 建议放入命令/作用域内并同步 Flush)");
        }

        // ============================================================
        // 失效 API（Invalidate / InvalidateAll）
        // ============================================================

        /// <summary>
        /// 使用默认 Key 使当前图纸的缓存失效。
        /// </summary>
        public void Invalidate(Database db) => Invalidate(db, null);

        /// <summary>
        /// ★★★ 使用指定 Key 使当前图纸的缓存失效 ★★★
        /// </summary>
        public void Invalidate(Database db, string userKey)
        {
            var container = GetOrCreateContainer(userKey);
            if (!TryGetSafePointer(db, out IntPtr ptr)) return;
            if (container.Cache.TryGetValue(ptr, out var entry))
            {
                // 先保住未落盘数据：若直接置 IsStale，下次 GetData 验证失败会
                // TryRemove 该条目并从 NOD 重载，内存中的脏数据被静默丢弃。
                // Undo/Redo 路径会先调用 DiscardPendingChanges 清掉 IsDirty，
                // 因此这里落盘不会把撤销中丢弃的数据写回 NOD。
                if (entry.IsDirty)
                    FlushContainer(container, db, ptr);
                entry.IsStale = true;   // 标记失效，下次读取时重新加载
            }
        }

        /// <summary>
        /// ★ 无参 Invalidate 的增强版：遍历所有 Key 容器，使当前图纸的所有缓存失效。
        /// 这确保了在 Undo/Redo 时，所有 Key 的数据都被正确失效。
        /// </summary>
        public void InvalidateAll(Database db)
        {
            if (!TryGetSafePointer(db, out IntPtr ptr)) return;
            foreach (var kv in _containers)
            {
                if (kv.Value.Cache.TryGetValue(ptr, out var entry))
                {
                    // 与 Invalidate 一致：先保住脏数据再失效，避免 GetData 静默丢弃。
                    // Undo/Redo 调用链会先 DiscardPendingChanges，故不会误写回。
                    if (entry.IsDirty)
                        FlushContainer(kv.Value, db, ptr);
                    entry.IsStale = true;
                }
            }
        }

        // ============================================================
        // Flush 刷写机制（核心）
        // ============================================================

        /// <summary>
        /// ★★★ 刷新当前图纸的所有脏数据（遍历所有 Key）★★★
        /// 
        /// <para><b>为什么需要遍历所有 Key？</b></para>
        /// 同一类型可能在不同 Key 下存储多套独立数据（如标准方案、备用方案），
        /// 保存时必须全部持久化，不能遗漏。
        /// 
        /// <para><b>执行流程</b></para>
        /// <list type="number">
        ///   <item>遍历所有已创建的 Key 容器</item>
        ///   <item>检查每个容器中当前图纸的条目是否脏</item>
        ///   <item>若脏则调用 <see cref="FlushContainer"/> 写入 NOD</item>
        /// </list>
        /// </summary>
        public void Flush(Database db)
        {
            if (!TryGetSafePointer(db, out IntPtr ptr)) return;

            // ★ 撤销作用域校验：仅当存在脏数据且有实际写入时才告警
            bool hasDirty = _containers.Values.Any(c => c.Cache.TryGetValue(ptr, out var e) && e.IsDirty);
            if (hasDirty && !OperationScope.IsActive(db))
                FrameworkLogger.Log($"[CacheManager<{typeof(T).Name}>] ⚠ Flush 在无撤销作用域下被调用（存在脏数据）");

            // 遍历所有已创建的 Key 容器
            foreach (var kv in _containers)
            {
                var container = kv.Value;
                // 检查该容器中当前图纸是否有脏数据
                if (container.Cache.TryGetValue(ptr, out var entry) && entry.IsDirty)
                {
                    FlushContainer(container, db, ptr);
                }
            }
        }

        /// <summary>
        /// ★★★ 刷新指定 Key 的脏数据 ★★★
        /// </summary>
        public void Flush(Database db, string userKey)
        {
            var container = GetOrCreateContainer(userKey);
            if (!TryGetSafePointer(db, out IntPtr ptr)) return;

            // ★ 撤销作用域校验：仅当存在脏数据且有实际写入时才告警
            if (container.Cache.TryGetValue(ptr, out var entry) && entry.IsDirty && !OperationScope.IsActive(db))
                FrameworkLogger.Log($"[CacheManager<{typeof(T).Name}>] ⚠ Flush 在无撤销作用域下被调用 (Key: {container.NodKey})");

            if (container.Cache.TryGetValue(ptr, out entry) && entry.IsDirty)
            {
                FlushContainer(container, db, ptr);
            }
        }

        /// <summary>
        /// 指定图纸在该缓存中是否存在脏 NOD 数据。
        /// <para>用于 <see cref="Core.NonCommandScope"/> 的条件化 Flush：仅当业务产生了脏数据才刷写，
        /// 避免无修改业务提前落盘其他模块的脏数据。</para>
        /// </summary>
        public bool HasDirtyData(Database db)
        {
            if (!TryGetSafePointer(db, out IntPtr ptr)) return false;
            foreach (var container in _containers.Values)
            {
                if (container.Cache.TryGetValue(ptr, out var entry) && entry.IsDirty)
                    return true;
            }
            return false;
        }

        /// <summary>
        /// 核心刷写方法（提取公共逻辑，避免代码重复）。
        /// 
        /// <para><b>执行流程</b></para>
        /// <list type="number">
        ///   <item>再次确认数据存在且脏</item>
        ///   <item>切换到 AutoCAD 主线程（事务操作必须在主线程）</item>
        ///   <item>调用 <see cref="SaveToNod"/> 持久化到 NOD</item>
        ///   <item>清除脏标记和重试计数</item>
        /// </list>
        /// </summary>
        private void FlushContainer(DataContainer container, Database db, IntPtr ptr)
        {
            // 再次确认数据存在且脏
            if (!container.Cache.TryGetValue(ptr, out var entry) || !entry.IsDirty) return;

            // ★ SaveToNod 涉及 AutoCAD 事务，必须在主线程执行
            if (!MainThreadContext.IsMainThread)
            {
                MainThreadContext.Invoke(() => FlushContainer(container, db, ptr));
                return;
            }

            try
            {
                // 持久化到 NOD
                SaveToNod(container, db, entry.Data);
                // 清除脏标记和重试计数
                entry.IsDirty = false;
                container.FlushRetryCount.TryRemove(ptr, out _);
            }
            catch (Exception ex)
            {
                // 异常隔离：不影响 AutoCAD 保存流程，仅记录日志
                FrameworkLogger.Log($"[CacheManager<{typeof(T).Name}>] Flush 失败 (Key: {container.NodKey}): {ex.Message}");
            }
        }

        // ============================================================
        // 批量操作（FlushAll / RefreshAll）
        // ============================================================

        /// <summary>
        /// 刷新所有图纸的脏数据到 NOD（所有 Key）。
        /// 遍历所有打开的文档和所有 Key 容器。
        /// </summary>
        public void FlushAll()
        {
            if (!MainThreadContext.IsMainThread) { MainThreadContext.Invoke(FlushAll); return; }
            foreach (Document doc in Application.DocumentManager)
            {
                var db = doc.Database;
                if (!TryGetSafePointer(db, out IntPtr ptr)) continue;

                // 启动时的框架级刷写进入作用域，通过撤销作用域校验
                using (OperationScope.Enter(db))
                {
                    foreach (var kv in _containers)
                    {
                        // kv.Key 是完整 NOD Key（含前缀），不能传给 Flush(db, userKey)——
                        // 那会再次拼接前缀，生成一个空容器，导致脏数据永远刷不出去。
                        // 这里直接把已有容器交给 FlushContainer，按当前文档指针刷写。
                        try { FlushContainer(kv.Value, db, ptr); }
                        catch (Exception ex) { FrameworkLogger.Log($"[CacheManager<{typeof(T).Name}>] FlushAll 错误: {ex.Message}"); }
                    }
                }
            }
        }

        /// <summary>
        /// 刷新所有缓存：标记所有条目的 IsStale = true（所有 Key、所有图纸）。
        /// </summary>
        public void RefreshAll()
        {
            foreach (var kv in _containers)
            {
                foreach (var entry in kv.Value.Cache.Values)
                    entry.IsStale = true;
            }
        }

        // ============================================================
        // 丢弃待写入数据（用于撤销/重做）
        // ============================================================

        /// <summary>
        /// ★ 丢弃当前图纸的所有待写入脏数据（遍历所有 Key）。
        /// 在 Undo/Redo 时调用，防止旧脏数据被写入 NOD。
        /// </summary>
        public void DiscardPendingChanges(Database db)
        {
            if (!TryGetSafePointer(db, out IntPtr ptr)) return;

            // 遍历所有容器，清除脏标记
            foreach (var kv in _containers)
            {
                var container = kv.Value;
                if (container.Cache.TryGetValue(ptr, out var entry))
                {
                    entry.IsDirty = false;
                    container.FlushRetryCount.TryRemove(ptr, out _);
                }
            }
        }

        /// <summary>
        /// ★ 丢弃指定 Key 的待写入脏数据。
        /// </summary>
        public void DiscardPendingChanges(Database db, string userKey)
        {
            var container = GetOrCreateContainer(userKey);
            if (!TryGetSafePointer(db, out IntPtr ptr)) return;
            if (container.Cache.TryGetValue(ptr, out var entry))
            {
                entry.IsDirty = false;
                container.FlushRetryCount.TryRemove(ptr, out _);
                FrameworkLogger.Verbose($"[CacheManager<{typeof(T).Name}>] 丢弃待写入数据，指针 {ptr}, Key: {container.NodKey}");
            }
        }

        // ============================================================
        // 资源释放
        // ============================================================

        /// <summary>
        /// 释放所有资源：释放所有容器的内存。
        /// </summary>
        public void Shutdown()
        {
            foreach (var kv in _containers)
            {
                var container = kv.Value;
                container.Dispose();
            }
            _containers.Clear();
        }

        /// <summary>
        /// 移除指定 NOD Key 对应的内存数据容器（释放 LRU 等资源）
        /// </summary>
        /// <param name="fullNodKey">完整的 NOD Key（含前缀和后缀）</param>
        public void RemoveDataContainer(string fullNodKey)
        {
            if (string.IsNullOrEmpty(fullNodKey)) return;

            if (_containers.TryRemove(fullNodKey, out var container))
            {
                // 释放容器资源
                container.Dispose();
                FrameworkLogger.Verbose($"[CacheManager<{typeof(T).Name}>] 已移除内存容器: {fullNodKey}");
            }
        }

        public void Dispose() => Shutdown();

        // ============================================================
        // 内部辅助方法
        // ============================================================

        /// <summary>
        /// 从 NOD 加载数据（核心逻辑，带死锁防护）。
        /// 先切换到主线程再获取信号量，避免死锁。
        /// </summary>
        private T LoadDataInternal(DataContainer container, Database db, IntPtr ptr)
        {
            // ★ 首先切换到主线程，再获取信号量，消除死锁风险
            if (!MainThreadContext.IsMainThread)
                return MainThreadContext.InvokeSync(() => LoadDataInternal(container, db, ptr));

            // 获取该指针的加载锁（防止同一图纸并发加载）
            var semaphore = container.LoadLocks.GetOrAdd(ptr, new SemaphoreSlim(1, 1));
            semaphore.Wait();
            try
            {
                // 双重检查：等待期间可能已被其他线程加载
                if (container.Cache.TryGetValue(ptr, out var existing) && !existing.IsStale)
                {
                    UpdateLru(container, ptr);
                    return existing.Data;
                }

                // 从 NOD 读取数据
                T data = LoadFromNod(container, db);
                int gen = DatabaseRegistry.GetCurrentGeneration(ptr);
                var entry = new CacheEntry<T>(data, ptr, gen) { IsDirty = false, IsStale = false };

                // 在 LRU 写锁保护下添加到缓存。
                // ★ 淘汰只在锁内摘除链表/字典节点，脏数据的 SaveToNod（AutoCAD 事务 I/O）
                // 收集到列表后移到锁外执行，避免在写锁内做 I/O 阻塞整个容器、
                // 以及事务回调重入同一 ReaderWriterLockSlim 造成死锁。
                List<(IntPtr Ptr, Database Db, T Data)> pendingSaves = null;
                container.LruLock.EnterWriteLock();
                try
                {
                    // 若缓存已满，淘汰最旧条目
                    pendingSaves = EvictIfNeeded(container);
                    container.Cache[ptr] = entry;
                    var node = container.LruList.AddLast(ptr);
                    entry.LruNode = node;
                }
                finally { container.LruLock.ExitWriteLock(); }

                // 写锁外落盘被淘汰的脏数据
                if (pendingSaves != null)
                {
                    foreach (var item in pendingSaves)
                    {
                        try { SaveToNod(container, item.Db, item.Data); }
                        catch (Exception ex)
                        {
                            FrameworkLogger.Log($"[CacheManager<{typeof(T).Name}>] 淘汰保存失败，强制丢弃脏数据: {ex.Message}");
                        }
                    }
                }

                return data;
            }
            finally { semaphore.Release(); }
        }

        /// <summary>
        /// 淘汰最久未使用的条目（保进程舍数据策略）：在 LRU 写锁内只摘除节点，
        /// 返回需要落盘的脏数据，由调用方在锁外执行 SaveToNod。
        /// 即使脏数据保存失败也强制移除，防止 OOM。
        /// </summary>
        private List<(IntPtr Ptr, Database Db, T Data)> EvictIfNeeded(DataContainer container)
        {
            List<(IntPtr, Database, T)> pendingSaves = null;
            while (container.Cache.Count >= _maxCacheSize && container.LruList.First != null)
            {
                var oldestPtr = container.LruList.First.Value;

                // 若条目不存在，直接移除悬空节点
                if (!container.Cache.TryGetValue(oldestPtr, out var oldEntry))
                {
                    container.LruList.RemoveFirst();
                    continue;
                }

                // 收集脏数据待锁外落盘（不在写锁内做 AutoCAD 事务 I/O）
                if (oldEntry.IsDirty &&
                    DatabaseRegistry.TryGetDatabaseByPointer(oldestPtr, out var oldDb))
                {
                    if (pendingSaves == null) pendingSaves = new List<(IntPtr, Database, T)>();
                    pendingSaves.Add((oldestPtr, oldDb, oldEntry.Data));
                    oldEntry.IsDirty = false;
                }

                // ★ 强制移除（无论保存是否成功）
                container.Cache.TryRemove(oldestPtr, out _);
                container.LruList.RemoveFirst();
                container.FlushRetryCount.TryRemove(oldestPtr, out _);
                // 只摘除、不 Dispose：本方法在 LRU 写锁内执行，而 LoadDataInternal 的
                // 其它线程可能已拿到同一 semaphore 正在 Wait（:604）。此时 Dispose
                // 会让其 Release()/Wait() 抛 ObjectDisposedException。SemaphoreSlim
                // 无非托管资源，交给 GC 回收即可，正确性优先于即时释放。
                container.LoadLocks.TryRemove(oldestPtr, out _);
            }
            return pendingSaves;
        }

        /// <summary>
        /// 从 NOD 读取数据（只读，使用 OpenCloseTransaction 提高性能）。
        /// </summary>
        private T LoadFromNod(DataContainer container, Database db)
        {
            // OpenCloseTransaction 专供只读，无撤消日志，性能最优
            using (var tr = db.TransactionManager.StartOpenCloseTransaction())
            {
                var nod = (DBDictionary)tr.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForRead);
                if (!nod.Contains(container.NodKey))
                    return Activator.CreateInstance<T>();   // 无数据

                var myDict = (DBDictionary)tr.GetObject(nod.GetAt(container.NodKey), OpenMode.ForRead);
                const string key = "Data";
                if (!myDict.Contains(key))
                    return Activator.CreateInstance<T>();

                var xrec = (Xrecord)tr.GetObject(myDict.GetAt(key), OpenMode.ForRead);
                if (xrec.Data == null)
                    return Activator.CreateInstance<T>();

                return _serializer.Deserialize(xrec.Data);
            }
            // 事务自动回滚（未调用 Commit），资源自动释放
        }

        /// <summary>
        /// 将数据写入 NOD（使用标准 Transaction，支持撤消）。
        /// </summary>
        private void SaveToNod(DataContainer container, Database db, T data)
        {
            using (var tr = db.TransactionManager.StartTransaction())
            {
                var nod = (DBDictionary)tr.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForRead);
                DBDictionary myDict;
                // 如果字典不存在则创建
                if (!nod.Contains(container.NodKey))
                {
                    nod.UpgradeOpen();
                    myDict = new DBDictionary();
                    nod.SetAt(container.NodKey, myDict);
                    tr.AddNewlyCreatedDBObject(myDict, true);
                }
                else
                {
                    myDict = (DBDictionary)tr.GetObject(nod.GetAt(container.NodKey), OpenMode.ForRead);
                }

                myDict.UpgradeOpen();
                const string key = "Data";
                // 删除旧数据（若有）
                if (myDict.Contains(key)) myDict.Remove(key);
                // 序列化并写入新 XRecord
                var xrec = new Xrecord { Data = _serializer.Serialize(data) };
                myDict.SetAt(key, xrec);
                tr.AddNewlyCreatedDBObject(xrec, true);
                tr.Commit();    // 提交事务
            }
        }

        // ============================================================
        // LRU 辅助方法
        // ============================================================

        /// <summary>
        /// 将指定指针移到 LRU 链表尾部（标记为最近使用）。
        /// 必须在写锁内执行，保证原子性。
        /// </summary>
        private void UpdateLru(DataContainer container, IntPtr ptr)
        {
            container.LruLock.EnterWriteLock();
            try
            {
                if (!container.Cache.TryGetValue(ptr, out var entry) || entry.LruNode == null)
                    return;
                // 检查节点是否仍属于当前链表（防止已被其他线程移除）
                if (entry.LruNode.List == container.LruList)
                {
                    container.LruList.Remove(entry.LruNode);
                    container.LruList.AddLast(entry.LruNode);
                }
            }
            finally { container.LruLock.ExitWriteLock(); }
        }

        /// <summary>
        /// 添加 LRU 节点。
        /// </summary>
        private void AddLruNode(DataContainer container, IntPtr ptr, CacheEntry<T> entry)
        {
            container.LruLock.EnterWriteLock();
            try { entry.LruNode = container.LruList.AddLast(ptr); }
            finally { container.LruLock.ExitWriteLock(); }
        }

        /// <summary>
        /// 移除 LRU 节点。
        /// </summary>
        private void RemoveLruNode(DataContainer container, CacheEntry<T> entry)
        {
            if (entry == null) return;
            container.LruLock.EnterWriteLock();
            try
            {
                if (entry.LruNode != null && entry.LruNode.List == container.LruList)
                    container.LruList.Remove(entry.LruNode);
            }
            finally { container.LruLock.ExitWriteLock(); }
        }

        /// <summary>
        /// 移除指定指针的条目及关联资源。
        /// </summary>
        private void RemoveEntry(DataContainer container, IntPtr ptr)
        {
            if (container.Cache.TryRemove(ptr, out var entry))
                RemoveLruNode(container, entry);
            if (container.LoadLocks.TryRemove(ptr, out var sem))
                sem?.Dispose();
            container.FlushRetryCount.TryRemove(ptr, out _);
        }

        // ============================================================
        // 工具方法
        // ============================================================

        /// <summary>
        /// 安全获取 Database 指针。
        /// </summary>
        private bool TryGetSafePointer(Database db, out IntPtr ptr)
        {
            ptr = IntPtr.Zero;
            if (db == null || db.IsDisposed) return false;
            try { ptr = db.UnmanagedObject; return true; }
            catch { return false; }
        }
    }
}