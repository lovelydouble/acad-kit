using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using TSY.XX.CADPlugs.Infrastructure.Bootstrapper;
using TSY.XX.CADPlugs.Infrastructure.Core;
using TSY.XX.CADPlugs.Infrastructure.Pipeline;

namespace TSY.XX.CADPlugs.Infrastructure.Events
{
    /// <summary>
    /// 事件中心（全局单例，支持 Reset）。
    /// 
    /// <para><b>核心职责</b></para>
    /// <list type="bullet">
    ///   <item>唯一订阅所有 AutoCAD 原生事件（文档级、命令级、数据库级）</item>
    ///   <item>将原生事件适配为统一的 <see cref="CadEventArgs"/> 派生类</item>
    ///   <item>按订阅配置的优先级立即直投到 <see cref="Pipeline.EventPipeline.Process"/></item>
    /// </list>
    ///
    /// <para><b>一致性契约（重要）</b></para>
    /// 事件投递固定为"立即直投"（Immediate），不提供 Idle/Debounce/Throttle 等延迟策略。
    /// 原因：命令/对象事件必须即时投递，保证中间事件采集发生在命令撤销步内；任何延迟投递
    /// 都会使采集晚于 CommandEnded、落在命令撤销步之外，导致采集丢失与撤销/重做不一致。
    /// 风暴削峰由"命令边界合并（CoalescingBuffer）"承担，而非投递端限流。
    ///
    /// <para><b>设计原则</b></para>
    /// <list type="bullet">
    ///   <item><b>单一职责</b>：只做事件适配与立即直投，不包含任何业务逻辑</item>
    ///   <item><b>内存安全</b>：使用 <see cref="ConditionalWeakTable{TKey, TValue}"/> 防止文档关闭未清理导致内存泄漏</item>
    ///   <item><b>可重置</b>：支持 Reset 用于热重载场景</item>
    ///   <item><b>线程安全</b>：使用 ConcurrentDictionary 保证并发订阅安全</item>
    /// </list>
    ///
    /// <para><b>使用示例</b></para>
    /// <code>
    /// // 在启动器中配置事件订阅（由 InfrastructureBootstrapper 统一管理）
    /// EventHub.Instance.Subscribe(CadEventType.DocumentCreated,
    ///     new SubscriptionConfig { Priority = 80 });
    /// EventHub.Instance.Subscribe(CadEventType.ObjectModified,
    ///     new SubscriptionConfig { Priority = 100 });
    /// </code>
    /// </summary>
    public sealed class EventHub : IDisposable
    {
        // ============================================================
        // 单例实现
        // ============================================================

        /// <summary>单例实例</summary>
        private static EventHub _instance;

        /// <summary>单例初始化锁</summary>
        private static readonly object _instanceLock = new object();

        /// <summary>
        /// 获取事件中心单例实例。
        /// <para>使用双重检查锁保证线程安全且只创建一次。</para>
        /// </summary>
        public static EventHub Instance
        {
            get
            {
                lock (_instanceLock)
                {
                    if (_instance == null)
                        _instance = new EventHub();
                    return _instance;
                }
            }
        }

        /// <summary>
        /// 重置事件中心单例（用于热重载场景）。
        /// <para>释放当前实例的所有资源并置为 null，下次访问 <see cref="Instance"/> 时会重新创建。</para>
        /// </summary>
        public static void Reset()
        {
            lock (_instanceLock)
            {
                if (_instance != null)
                {
                    _instance.DisposeInternal();
                    _instance = null;
                }
            }
        }

        // ============================================================
        // 主线程切换辅助
        // ============================================================

        /// <summary>
        /// 将操作切换到 AutoCAD 主线程执行（同步阻塞）。
        /// <para>委托给 <see cref="MainThreadContext.Invoke"/> 实现，支持 Control.Invoke 和 SynchronizationContext 双备选方案。</para>
        /// </summary>
        /// <param name="action">要在主线程执行的操作</param>
        private static void ExecuteInMainThread(Action action) => MainThreadContext.Invoke(action);

        // ============================================================
        // 字段
        // ============================================================

        /// <summary>
        /// 事件类型 → 订阅包装器集合。
        /// <para>Key 为 <see cref="CadEventType"/> 枚举值，Value 为该事件类型的所有订阅配置。</para>
        /// <para>使用 <see cref="ConcurrentBag{T}"/> 支持多个订阅者，且线程安全。</para>
        /// </summary>
        private readonly ConcurrentDictionary<CadEventType, ConcurrentBag<SubscriptionWrapper>> _subscriptions =
            new ConcurrentDictionary<CadEventType, ConcurrentBag<SubscriptionWrapper>>();

        /// <summary>
        /// 排序缓存：事件类型 → 按 Priority 降序排列的订阅数组。
        /// <para>首次发布时构建，Subscribe 时失效；避免每次发布都执行 LINQ 排序。</para>
        /// </summary>
        private readonly ConcurrentDictionary<CadEventType, SubscriptionWrapper[]> _sortedCache =
            new ConcurrentDictionary<CadEventType, SubscriptionWrapper[]>();

        /// <summary>是否已释放资源</summary>
        private bool _disposed = false;

        /// <summary>
        /// 文档命令级事件订阅跟踪（弱引用）。
        /// <para>使用 <see cref="ConditionalWeakTable{TKey, TValue}"/> 自动处理文档销毁，无需手动移除订阅。</para>
        /// <para>Key 为 Document 对象，Value 为订阅标记（仅用于占位）。</para>
        /// </summary>
        private readonly ConditionalWeakTable<Document, object> _commandSubscribedDocs =
            new ConditionalWeakTable<Document, object>();

        /// <summary>订阅标记对象（用作 ConditionalWeakTable 的 Value）</summary>
        private static readonly object _subscriptionMarker = new object();

        /// <summary>
        /// Database → Document 映射缓存（避免每个对象事件线性扫描 <see cref="DocumentManager"/>）。
        /// <para>使用 <see cref="ConditionalWeakTable{TKey, TValue}"/> 弱引用：文档关闭、Database 被回收后条目自动清理。</para>
        /// <para>仅在文档级事件中登记（Database 在其生命周期内始终属于同一 Document，映射不可变）；
        /// 未登记 = 侧数据库 → 查询返回 null → 跳过对象事件发布（与 <see cref="DocumentManager.GetDocument(Database)"/> 行为一致）。</para>
        /// </summary>
        private readonly ConditionalWeakTable<Database, Document> _docCache =
            new ConditionalWeakTable<Database, Document>();

        /// <summary>
        /// ObjectModified 命令边界合并缓冲（P0′，按 db 指针 IntPtr 分桶）。
        /// <para>命令进行中按 Handle 去重缓冲 ObjectModified 实体；命令结束（CommandEnded 分发前）冲刷一次——
        /// 拖拽风暴从"每条事件走管道"降为"每唯一实体走一次"，且冲刷仍落在命令撤销步内。</para>
        /// <para><b>五纪律</b>：① IntPtr 分桶（不跨文档）② 缓冲时过滤 Xrecord/非实体
        /// ③ 冲刷先于该 db 的 CommandEnded 分发 ④ CommandWillStart 孤儿自愈 + DocumentToBeDestroyed/Terminate 清桶
        /// ⑤ 降级守护（存在逐事件消费者 → 全局退回逐事件，见 <see cref="Pipeline.EventPipeline.CanOptimizeObjectEvents"/>）。</para>
        /// </summary>
        private readonly ConcurrentDictionary<IntPtr, CoalescingBuffer> _coalescing =
            new ConcurrentDictionary<IntPtr, CoalescingBuffer>();

        /// <summary>
        /// 已挂载数据库级事件的 Database 集合。
        /// <para>用于防止同一个 Database 重复挂载事件，避免内存泄漏和多触发器问题。</para>
        /// </summary>
        private readonly HashSet<Database> _objectEventDatabases = new HashSet<Database>();

        /// <summary>保护 <see cref="_objectEventDatabases"/> 的锁</summary>
        private readonly object _dbEventLock = new object();

        // ============================================================
        // 构造函数
        // ============================================================

        /// <summary>
        /// 初始化事件中心。
        /// <para>订阅所有 AutoCAD 原生事件（文档级、命令级、数据库级）。</para>
        /// <para><b>注意</b>：业务订阅由 <see cref="InfrastructureBootstrapper"/> 统一配置，
        /// 本构造函数仅订阅 AutoCAD 原生事件（不注册任何业务订阅）。</para>
        /// </summary>
        private EventHub()
        {
            // 订阅所有 AutoCAD 原生事件（文档级、命令级、数据库级）
            SubscribeToAutoCadEvents();
        }

        // ============================================================
        // 公共方法
        // ============================================================

        /// <summary>
        /// 订阅事件类型，指定优先级。
        ///
        /// <para><b>执行流程</b></para>
        /// <list type="number">
        ///   <item>创建 <see cref="SubscriptionWrapper"/> 包装配置</item>
        ///   <item>将包装器添加到对应事件类型的订阅列表中</item>
        ///   <item>使排序缓存失效（下次发布时重建）</item>
        /// </list>
        ///
        /// <para><b>职责分离</b></para>
        /// <list type="bullet">
        ///   <item><b>本方法</b>：注册事件订阅（含优先级，投递固定为立即直投）</item>
        ///   <item><b><see cref="SubscribeToAutoCadEvents"/></b>：订阅原生事件（监听什么）</item>
        ///   <item>两者配合工作，互不干扰</item>
        /// </list>
        /// </summary>
        /// <param name="eventType">要订阅的事件类型</param>
        /// <param name="config">订阅配置（包含优先级、调试标识等）</param>
        /// <exception cref="ArgumentNullException">当 config 为 null 时抛出</exception>
        public void Subscribe(CadEventType eventType, SubscriptionConfig config)
        {
            if (config == null) throw new ArgumentNullException(nameof(config));

            // 创建订阅包装器
            var wrapper = new SubscriptionWrapper
            {
                Config = config,
                EventType = eventType
            };

            // 添加到订阅字典（线程安全）
            _subscriptions.AddOrUpdate(eventType,
                addValueFactory: _ => new ConcurrentBag<SubscriptionWrapper> { wrapper },
                updateValueFactory: (_, bag) => { bag.Add(wrapper); return bag; });

            // 使排序缓存失效（下次发布时重建）
            _sortedCache.TryRemove(eventType, out _);
        }

        // ============================================================
        // 订阅 AutoCAD 事件（原生事件监听）
        // ============================================================

        /// <summary>
        /// 订阅所有 AutoCAD 原生事件。
        /// <para>包括文档级事件（DocumentCreated、DocumentActivated、DocumentToBeDestroyed）、</para>
        /// <para>命令级事件（CommandWillStart、CommandEnded）和数据库级事件（ObjectModified、ObjectErased 等）。</para>
        /// <para>同时为当前已打开的所有文档预挂载事件。</para>
        /// 
        /// <para><b>职责分离</b></para>
        /// <list type="bullet">
        ///   <item><b>本方法</b>：订阅 AutoCAD 原生事件（监听什么）</item>
        ///   <item><b><see cref="Subscribe"/></b>：注册业务订阅（含优先级，投递固定为立即直投）</item>
        ///   <item>两者配合工作，互不干扰</item>
        /// </list>
        /// </summary>
        private void SubscribeToAutoCadEvents()
        {
            var dm = Application.DocumentManager;

            // ---- 文档级事件 ----
            dm.DocumentCreated += OnDocumentCreated;
            dm.DocumentActivated += OnDocumentActivated;
            dm.DocumentToBeDestroyed += OnDocumentToBeDestroyed;

            // 预填充已有文档：为已打开的文档挂载事件并登记 Database→Document 映射
            foreach (Document doc in dm)
            {
                if (doc == null || doc.Database == null) continue;
                var db = doc.Database;
                if (!db.IsDisposed)
                {
                    AttachDatabaseEvents(db);
                    AttachCommandEvent(doc);
                    _docCache.GetValue(db, _ => doc);
                }
            }
        }

        /// <summary>
        /// 为 Database 挂载数据库级事件。
        /// <para>挂载的事件包括：ObjectModified、ObjectErased、ObjectAppended、ObjectOpenedForModify、BeginSave。</para>
        /// <para>使用 <see cref="HashSet{Database}"/> 防止同一个 Database 重复挂载。</para>
        /// </summary>
        /// <param name="db">目标数据库</param>
        private void AttachDatabaseEvents(Database db)
        {
            lock (_dbEventLock)
            {
                if (_objectEventDatabases.Contains(db)) return;

                db.ObjectModified += OnObjectModified;
                db.ObjectErased += OnObjectErased;
                db.ObjectAppended += OnObjectAppended;
                db.ObjectOpenedForModify += OnObjectOpenedForModify;
                db.BeginSave += OnBeginSave;

                _objectEventDatabases.Add(db);
            }
        }

        /// <summary>
        /// 从 Database 移除数据库级事件订阅（文档关闭时调用）。
        /// <para>避免内存泄漏和事件残留。</para>
        /// </summary>
        /// <param name="db">目标数据库</param>
        private void DetachDatabaseEvents(Database db)
        {
            lock (_dbEventLock)
            {
                if (!_objectEventDatabases.Contains(db)) return;

                db.ObjectModified -= OnObjectModified;
                db.ObjectErased -= OnObjectErased;
                db.ObjectAppended -= OnObjectAppended;
                db.ObjectOpenedForModify -= OnObjectOpenedForModify;
                db.BeginSave -= OnBeginSave;

                _objectEventDatabases.Remove(db);
            }
        }

        /// <summary>
        /// 为 Document 挂载命令级事件。
        /// <para>挂载的事件包括：CommandEnded、CommandWillStart。</para>
        /// <para>使用 <see cref="ConditionalWeakTable{TKey, TValue}"/> 自动跟踪文档生命周期，防止内存泄漏。</para>
        /// </summary>
        /// <param name="doc">目标文档</param>
        private void AttachCommandEvent(Document doc)
        {
            if (doc == null) return;
            if (_commandSubscribedDocs.TryGetValue(doc, out _)) return;

            doc.CommandEnded += OnCommandEnded;
            doc.CommandWillStart += OnCommandWillStart;
            _commandSubscribedDocs.Add(doc, _subscriptionMarker);
        }

        /// <summary>
        /// 从 Document 移除命令级事件订阅。
        /// </summary>
        /// <param name="doc">目标文档</param>
        private void DetachCommandEvent(Document doc)
        {
            if (doc == null) return;
            if (!_commandSubscribedDocs.TryGetValue(doc, out _)) return;

            doc.CommandEnded -= OnCommandEnded;
            doc.CommandWillStart -= OnCommandWillStart;
            _commandSubscribedDocs.Remove(doc);
        }

        // ============================================================
        // 事件适配器（AutoCAD 原生事件 → CadEventArgs 派生类）
        // 按 文档级 → 命令级 → 数据库级 顺序排列
        // ============================================================

        // ----- 文档级适配器 -----

        /// <summary>
        /// DocumentCreated 事件适配器。
        /// <para>将 AutoCAD 原生事件适配为 <see cref="DocumentCreatedArgs"/> 并发布到管道。</para>
        /// <para>同时为新建文档挂载数据库级和命令级事件。</para>
        /// </summary>
        private void OnDocumentCreated(object sender, DocumentCollectionEventArgs e)
        {
            var doc = e.Document;
            if (doc == null) return;
            var db = doc.Database;

            AttachDatabaseEvents(db);
            AttachCommandEvent(doc);

            // 登记 Database→Document 映射（供对象事件 O(1) 查询，避免线性扫描 DocumentManager）
            _docCache.GetValue(db, _ => doc);

            Publish(CadEventType.DocumentCreated, new DocumentCreatedArgs { Document = doc, Database = db });
        }

        /// <summary>
        /// DocumentActivated 事件适配器。
        /// <para>将 AutoCAD 原生事件适配为 <see cref="DocumentActivatedArgs"/> 并发布到管道。</para>
        /// <para>用于通知业务模块当前激活的图纸已切换。</para>
        /// </summary>
        private void OnDocumentActivated(object sender, DocumentCollectionEventArgs e)
        {
            var doc = e.Document;
            if (doc == null) return;

            Publish(CadEventType.DocumentActivated, new DocumentActivatedArgs
            {
                Document = doc,
                Database = doc.Database
            });
        }

        /// <summary>
        /// DocumentToBeDestroyed 事件适配器。
        /// <para>将 AutoCAD 原生事件适配为 <see cref="DocumentToBeDestroyedArgs"/> 并发布到管道。</para>
        /// <para>同时自动清理框架资源：移除事件订阅、清理 RuntimeCache 和操作会话。</para>
        /// </summary>
        private void OnDocumentToBeDestroyed(object sender, DocumentCollectionEventArgs e)
        {
            var doc = e.Document;
            if (doc == null) return;
            var db = doc.Database;

            // 移除事件订阅，防止内存泄漏
            DetachDatabaseEvents(db);
            DetachCommandEvent(doc);

            // 移除 Database→Document 映射缓存（弱引用兜底，显式移除更及时）
            _docCache.Remove(db);

            // ★ P0′：清理该文档的合并缓冲桶（纪律④：文档销毁清桶）
            _coalescing.TryRemove(db.UnmanagedObject, out _);

            // 发布文档销毁事件（通知业务模块）
            Publish(CadEventType.DocumentToBeDestroyed, new DocumentToBeDestroyedArgs { Document = doc, Database = db });

            // ---- 自动清理框架资源 ----
            try { RuntimeCacheManager.CleanupDocument(db); }
            catch (Exception ex) { FrameworkLogger.Log($"[EventHub] RuntimeCache清理失败: {ex.Message}"); }

            try { OperationSessionManager.EndSession(db); }
            catch (Exception ex) { FrameworkLogger.Log($"[EventHub] 会话清理失败: {ex.Message}"); }
        }

        // ----- 命令级适配器 -----

        /// <summary>
        /// CommandWillStart 事件适配器。
        /// <para>将 AutoCAD 原生事件适配为 <see cref="CommandWillStartArgs"/> 并发布到管道。</para>
        /// <para>用于在命令开始时创建操作会话。</para>
        /// </summary>
        private void OnCommandWillStart(object sender, CommandEventArgs e)
        {
            var doc = sender as Document;
            if (doc == null) return;

            // ★ P0′：激活合并缓冲（含孤儿自愈：命令被取消残留的缓冲/深度先清空）
            var db = doc.Database;
            if (db != null && !db.IsDisposed && InfrastructureConfiguration.EnableObjectEventOptimizations)
                HandleCommandWillStartForCoalescing(db);

            Publish(CadEventType.CommandWillStart, new CommandWillStartArgs
            {
                Document = doc,
                Database = db,
                GlobalCommandName = e.GlobalCommandName
            });
        }

        /// <summary>
        /// CommandEnded 事件适配器。
        /// <para>将 AutoCAD 原生事件适配为 <see cref="CommandEndedArgs"/> 并发布到管道。</para>
        /// <para>用于在命令结束时执行业务逻辑（仅根命令）。</para>
        /// </summary>
        private void OnCommandEnded(object sender, CommandEventArgs e)
        {
            var doc = sender as Document;
            if (doc == null) return;

            // ★ P0′：冲刷合并缓冲（严格先于 CommandEnded 分发，保证采集落在命令撤销步内）
            var db = doc.Database;
            if (db != null && !db.IsDisposed && InfrastructureConfiguration.EnableObjectEventOptimizations)
                HandleCommandEndedForCoalescing(db);

            Publish(CadEventType.CommandEnded, new CommandEndedArgs
            {
                Document = doc,
                Database = db,
                GlobalCommandName = e.GlobalCommandName
            });
        }

        // ----- 数据库级适配器（独立发布到三个枚举值） -----

        /// <summary>
        /// 获取 Database 所属的 Document（O(1) 缓存查询，未命中回退线性扫描）。
        /// <para>未在文档管理器中的<b>侧数据库</b>返回 null（与既有语义一致：对象事件跳过发布）。</para>
        /// </summary>
        /// <param name="db">目标数据库</param>
        private Document GetDocumentOf(Database db)
        {
            if (db == null) return null;
            if (_docCache.TryGetValue(db, out var doc)) return doc;

            // 未命中回退（兜底正确性）：侧数据库返回 null；命中则登记以便下次 O(1)
            var found = Application.DocumentManager.GetDocument(db);
            if (found != null)
                _docCache.GetValue(db, _ => found);
            return found;
        }

        /// <summary>
        /// ObjectOpenedForModify 事件适配器。
        /// <para>将 AutoCAD 原生事件适配为 <see cref="ObjectOpenedForModifyArgs"/> 并发布到管道。</para>
        /// <para>用于采集修改前的原始数据（如移动前的位置）。</para>
        /// </summary>
        private void OnObjectOpenedForModify(object sender, ObjectEventArgs e)
        {
            var db = sender as Database;
            if (db == null) return;
            var doc = GetDocumentOf(db);
            if (doc == null) return;

            Publish(CadEventType.ObjectOpenedForModify, new ObjectOpenedForModifyArgs
            {
                Database = db,
                Document = doc,
                DBObject = e.DBObject
            });
        }

        /// <summary>
        /// ObjectErased 事件适配器。
        /// <para>将 AutoCAD 原生事件适配为 <see cref="ObjectErasedArgs"/> 并独立发布到 <see cref="CadEventType.ObjectErased"/>。</para>
        /// <para>业务层通过重写 <see cref="Pipeline.ModuleEventBase.OnObjectErased"/> 独立处理删除逻辑。</para>
        /// <para><b>P0′</b>：非实体（Xrecord/DBDictionary 等）在事件源头过滤——它们是框架自身
        /// Flush 删旧 Xrecord / RemoveNodKey 产生的自写噪音，下游（CacheInvalidation / 模块采集）均 no-op。</para>
        /// </summary>
        private void OnObjectErased(object sender, ObjectErasedEventArgs e)
        {
            var db = sender as Database;
            if (db == null) return;

            // ★ P0′ 纪律②延伸：无逐事件消费者时，非实体 ObjectErased 源头过滤
            if (ShouldFilterNonEntityObject(e.DBObject))
                return;

            var doc = GetDocumentOf(db);
            if (doc == null) return;

            Publish(CadEventType.ObjectErased, new ObjectErasedArgs
            {
                Database = db,
                Document = doc,
                ErasedObject = e.DBObject
            });
        }

        /// <summary>
        /// ObjectAppended 事件适配器。
        /// <para>将 AutoCAD 原生事件适配为 <see cref="ObjectAppendedArgs"/> 并独立发布到 <see cref="CadEventType.ObjectAppended"/>。</para>
        /// <para>业务层通过重写 <see cref="Pipeline.ModuleEventBase.OnObjectAppended"/> 独立处理追加逻辑。</para>
        /// <para><b>P0′</b>：非实体（Xrecord/DBDictionary 等）在事件源头过滤——它们是框架自身
        /// Flush 增新 Xrecord / NOD 字典创建产生的自写噪音，下游（CacheInvalidation / 模块采集）均 no-op。</para>
        /// </summary>
        private void OnObjectAppended(object sender, ObjectEventArgs e)
        {
            var db = sender as Database;
            if (db == null) return;

            // ★ P0′ 纪律②延伸：无逐事件消费者时，非实体 ObjectAppended 源头过滤
            if (ShouldFilterNonEntityObject(e.DBObject))
                return;

            var doc = GetDocumentOf(db);
            if (doc == null) return;

            Publish(CadEventType.ObjectAppended, new ObjectAppendedArgs
            {
                Database = db,
                Document = doc,
                AppendedObject = e.DBObject
            });
        }

        /// <summary>
        /// ObjectModified 事件适配器。
        /// <para>将 AutoCAD 原生事件适配为 <see cref="ObjectModifiedArgs"/> 并发布到管道。</para>
        /// <para>业务层通过重写 <see cref="Pipeline.ModuleEventBase.OnObjectModified"/> 独立处理修改逻辑。</para>
        /// <para><b>P0′</b>：命令进行中，若满足"配置开关 + 无逐事件消费者（降级守护）+ 实体"则先缓冲
        /// （按 Handle 去重），命令结束时统一冲刷一次，而非每条事件立即发布。</para>
        /// </summary>
        private void OnObjectModified(object sender, ObjectEventArgs e)
        {
            var db = sender as Database;
            if (db == null) return;

            var cfgOn = InfrastructureConfiguration.EnableObjectEventOptimizations;
            var canOptimize = Pipeline.EventPipeline.Instance.CanOptimizeObjectEvents;

            // ★ P0′ 纪律②延伸：无逐事件消费者时，非实体 ObjectModified 源头过滤
            if (ShouldFilterNonEntityObject(e.DBObject))
                return;

            // ★ P0′：满足条件则缓冲并短路（不立即发布）
            bool buffered = false;
            if (cfgOn && canOptimize)
                buffered = TryBufferObjectModified(db, e.DBObject);
            if (buffered)
                return;

            var doc = GetDocumentOf(db);
            if (doc == null) return;

            Publish(CadEventType.ObjectModified, new ObjectModifiedArgs
            {
                Database = db,
                Document = doc,
                ModifiedObject = e.DBObject
            });
        }

        /// <summary>
        /// 非实体对象事件源头过滤（P0′ 纪律②延伸）。
        /// <para>无逐事件消费者（<see cref="Pipeline.EventPipeline.CanOptimizeObjectEvents"/>）时，
        /// 非实体 ObjectModified/Erased/Appended（Xrecord/DBDictionary/Layer 等）在所有下游消费端均为 no-op
        /// （CacheInvalidation 与模块采集都以 <c>is Entity</c> 门控），在事件源头直接跳过，避免白跑整个管道。</para>
        /// <para>受配置开关与降级守护双重门控：开关关闭或有逐事件消费者 → 返回 false（保持旧行为）。</para>
        /// </summary>
        /// <param name="obj">事件携带的 DBObject</param>
        private bool ShouldFilterNonEntityObject(DBObject obj)
        {
            if (obj is Entity) return false; // 实体必须放行（采集/失效可能用到）
            return InfrastructureConfiguration.EnableObjectEventOptimizations &&
                   Pipeline.EventPipeline.Instance.CanOptimizeObjectEvents;
        }

        /// <summary>
        /// BeginSave 事件适配器。
        /// <para>将 AutoCAD 原生事件适配为 <see cref="BeginSaveArgs"/> 并发布到管道。</para>
        /// <para>框架利用此事件在保存前将脏数据刷入 NOD。</para>
        /// </summary>
        private void OnBeginSave(object sender, DatabaseIOEventArgs e)
        {
            var db = sender as Database;
            if (db == null) return;
            // BeginSave 保持既有语义：侧数据库（doc 为 null）仍发布（用于保存前兜底刷写）
            var doc = GetDocumentOf(db);

            Publish(CadEventType.BeginSave, new BeginSaveArgs
            {
                Database = db,
                Document = doc
            });
        }

        // ============================================================
        // 发布与调度
        // ============================================================

        /// <summary>
        /// 发布事件到管道（立即直投）。
        /// <para><b>执行流程</b></para>
        /// <list type="number">
        ///   <item>查找该事件类型的所有订阅配置</item>
        ///   <item>按 Priority 降序（排序数组在首次发布时构建并缓存，避免每次 LINQ 排序）</item>
        ///   <item>每个订阅立即在主线程执行 <see cref="Pipeline.EventPipeline.Process"/></item>
        /// </list>
        /// </summary>
        /// <remarks>
        /// 一致性契约：投递固定为立即直投，不提供延迟策略（详见 <see cref="SubscriptionConfig"/>）。
        /// </remarks>
        /// <param name="eventType">事件类型</param>
        /// <param name="args">事件参数</param>
        private void Publish(CadEventType eventType, CadEventArgs args)
        {
            if (!_subscriptions.TryGetValue(eventType, out var bag)) return;

            // ★ 管道级兴趣预检（P3 延伸）：无任何已启用中间件或订阅模块关注该事件类型 → 不发布。
            // 避免 ObjectOpenedForModify 等无关注事件进入 Process 入口（此前在 Process 内部短路，但仍有调用开销）。
            if (!Pipeline.EventPipeline.Instance.HasInterest(eventType)) return;

            // ★ 同一事件类型的多个订阅按 Priority 降序执行（高优先级先处理）。
            // 排序结果缓存于 _sortedCache，仅在 Subscribe 后失效重建，避免每次发布执行 LINQ 排序。
            var sorted = _sortedCache.GetOrAdd(eventType,
                _ => bag.OrderByDescending(w => w.Config.Priority).ToArray());

            foreach (var wrapper in sorted)
                ExecuteInMainThread(() => EventPipeline.Instance.Process(args));
        }

        // ============================================================
        // P0′：ObjectModified 命令边界合并
        // ============================================================

        /// <summary>
        /// 尝试把 ObjectModified 实体缓冲进当前命令的合并桶（按 Handle 去重，保留最新包装器）。
        /// <para>仅在"命令进行中 + 实体（天然排除 Xrecord/非实体）"时缓冲；否则返回 false 走原立即投递路径。</para>
        /// <para>纪律①②：IntPtr 分桶 + 实体过滤（Xrecord 天然排除）。</para>
        /// </summary>
        private bool TryBufferObjectModified(Database db, DBObject dbObject)
        {
            if (db == null || db.IsDisposed || dbObject == null) return false;
            if (!(dbObject is Entity)) return false;

            if (!_coalescing.TryGetValue(db.UnmanagedObject, out var buf) || buf.Depth <= 0)
                return false;

            buf.Modified[dbObject.Handle] = dbObject; // 按 Handle 去重，保留最新包装器
            return true;
        }

        /// <summary>
        /// 命令开始：激活合并缓冲（含孤儿自愈——命令被取消残留的缓冲/深度先清空）。
        /// <para>纪律④：CommandWillStart 清残留（孤儿自愈）。</para>
        /// </summary>
        private void HandleCommandWillStartForCoalescing(Database db)
        {
            var ptr = db.UnmanagedObject;
            var buf = _coalescing.GetOrAdd(ptr, _ => new CoalescingBuffer());

            if (buf.Depth > 0) // 上次命令被取消（无 CommandEnded）残留的孤儿缓冲/深度
            {
                buf.Modified.Clear();
                buf.Depth = 0;
            }
            buf.Depth++;
        }

        /// <summary>
        /// 命令结束：深度递减，根命令（深度归零）时冲刷缓冲。
        /// <para>纪律③：冲刷必须先于该 db 的 CommandEnded 分发（由调用方保证）；冲刷后停用合并。</para>
        /// </summary>
        private void HandleCommandEndedForCoalescing(Database db)
        {
            var ptr = db.UnmanagedObject;
            if (!_coalescing.TryGetValue(ptr, out var buf)) return;
            if (buf.Depth <= 0) return;

            buf.Depth--;
            if (buf.Depth == 0)
            {
                FlushCoalescingBuffer(db, buf);
                buf.Modified.Clear();
            }
        }

        /// <summary>
        /// 冲刷合并缓冲：对每个唯一实体合成一条 <see cref="ObjectModifiedArgs"/> 发布到管道。
        /// <para>冲刷仍发生在命令生命周期内、CommandEnded 分发之前，故采集落入命令撤销步内，
        /// 撤销/重做一致性不受影响；仅防御性跳过 ObjectId 为空/访问异常的对象
        /// （不跳过已擦除实体——其 Handle/GetType 仍可安全访问，见 <see cref="IsCoalescedObjectInvalid"/>）。</para>
        /// </summary>
        private void FlushCoalescingBuffer(Database db, CoalescingBuffer buf)
        {
            if (buf.Modified.Count == 0) return;

            var doc = GetDocumentOf(db); // 命令事件仅来自 DocumentManager 内文档，doc 应为非空

            foreach (var kv in buf.Modified)
            {
                var obj = kv.Value;
                if (obj == null || IsCoalescedObjectInvalid(obj)) continue;

                Publish(CadEventType.ObjectModified, new ObjectModifiedArgs
                {
                    Database = db,
                    Document = doc,
                    ModifiedObject = obj
                });
            }
        }

        /// <summary>
        /// 防御性校验缓冲的实体在冲刷时是否仍可安全访问。
        /// <para><b>不校验 IsErased</b>：命令内"修改后擦除"的实体在冲刷时已标记 Erased，
        /// 但其 <see cref="DBObject.Handle"/> / <see cref="object.GetType"/> 仍可安全访问
        /// （框架 Erased 处理依赖此特性），跳过会丢失"仅订阅 ObjectModified"模块的采集，
        /// 与改造前"事件发生时对象尚存活"的采集结果产生差异。仅防御空 ObjectId 与访问异常。</para>
        /// </summary>
        private static bool IsCoalescedObjectInvalid(DBObject obj)
        {
            try
            {
                return obj.ObjectId == ObjectId.Null;
            }
            catch
            {
                return true; // AccessViolation 等 → 视为失效
            }
        }

        /// <summary>
        /// 合并缓冲桶（按 db 指针 IntPtr 分桶）。
        /// <para>Depth 为命令嵌套深度（0 = 命令外）；Modified 为 Handle → 最新 DBObject 包装器。</para>
        /// </summary>
        private sealed class CoalescingBuffer
        {
            /// <summary>命令嵌套深度（0 表示命令外）</summary>
            public int Depth;

            /// <summary>Handle → 最新 DBObject 包装器（命令生命周期内有效，冲刷后清空）</summary>
            public Dictionary<Handle, DBObject> Modified = new Dictionary<Handle, DBObject>();
        }

        // ============================================================
        // 包装类
        // ============================================================

        /// <summary>
        /// 订阅包装器：封装单个事件类型的完整订阅配置。
        /// <para>投递固定为立即直投（Immediate），不包含任何延迟/限流状态。</para>
        /// </summary>
        private class SubscriptionWrapper
        {
            /// <summary>订阅配置（优先级、调试标识等）</summary>
            public SubscriptionConfig Config { get; set; }

            /// <summary>事件类型</summary>
            public CadEventType EventType { get; set; }
        }

        // ============================================================
        // 资源释放
        // ============================================================

        /// <summary>
        /// 释放事件中心资源（实现 IDisposable）。
        /// <para>调用 <see cref="DisposeInternal"/> 执行实际清理逻辑。</para>
        /// </summary>
        public void Dispose() => DisposeInternal();

        /// <summary>
        /// 释放所有资源，取消所有事件订阅。
        /// 
        /// <para><b>清理顺序</b></para>
        /// <list type="number">
        ///   <item>取消文档管理器级事件（DocumentCreated、DocumentActivated、DocumentToBeDestroyed）</item>
        ///   <item>取消所有 Database 的数据库级事件</item>
        ///   <item>取消所有 Document 的命令级事件</item>
        ///   <item>清空订阅字典与排序缓存</item>
        ///   <item>清理 ObjectModified 合并缓冲（_coalescing）</item>
        /// </list>
        /// </summary>
        private void DisposeInternal()
        {
            if (_disposed) return;
            _disposed = true;

            var dm = Application.DocumentManager;

            // 取消文档管理器级事件（文档级）
            try { dm.DocumentCreated -= OnDocumentCreated; } catch { }
            try { dm.DocumentActivated -= OnDocumentActivated; } catch { }
            try { dm.DocumentToBeDestroyed -= OnDocumentToBeDestroyed; } catch { }

            // 移除所有 Database 的对象事件（数据库级）
            lock (_dbEventLock)
            {
                foreach (var db in _objectEventDatabases)
                {
                    if (db != null && !db.IsDisposed)
                    {
                        try { db.ObjectModified -= OnObjectModified; } catch { }
                        try { db.ObjectErased -= OnObjectErased; } catch { }
                        try { db.ObjectAppended -= OnObjectAppended; } catch { }
                        try { db.ObjectOpenedForModify -= OnObjectOpenedForModify; } catch { }
                        try { db.BeginSave -= OnBeginSave; } catch { }
                    }
                }
                _objectEventDatabases.Clear();
            }

            // 移除所有 Document 的命令级事件（命令级）
            foreach (Document doc in dm)
            {
                if (doc != null)
                {
                    try { doc.CommandEnded -= OnCommandEnded; } catch { }
                    try { doc.CommandWillStart -= OnCommandWillStart; } catch { }
                    _commandSubscribedDocs.Remove(doc);
                }
            }

            // 清空订阅字典与排序缓存
            _subscriptions.Clear();
            _sortedCache.Clear();

            // ★ P0′：清理全部合并缓冲（Terminate/热重载）
            _coalescing.Clear();
        }
    }
}