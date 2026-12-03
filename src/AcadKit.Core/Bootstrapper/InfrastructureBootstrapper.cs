using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using AcadKit.Attributes;
using AcadKit.Core;
using AcadKit.Primitives;
using AcadKit.Events;
using AcadKit.Middlewares;
using AcadKit.Pipeline;

namespace AcadKit.Bootstrapper
{
    /// <summary>
    /// 基础设施一键启动器。
    /// 
    /// <para><b>核心职责</b></para>
    /// <list type="bullet">
    ///   <item>装配所有组件（事件中心、管道、中间件、注册表）</item>
    ///   <item>支持扫描多个业务程序集，自动注册数据模型和业务模块</item>
    ///   <item>挂载 AutoCAD 文档生命周期事件，实现"保存即持久化"</item>
    ///   <item>进程级装配幂等 + 程序集增量注册（多插件共存友好）</item>
    /// </list>
    /// 
    /// <para><b>设计原则</b></para>
    /// <list type="bullet">
    ///   <item><b>零配置启动</b>：调用一次 Init()，所有组件自动装配</item>
    ///   <item><b>进程级幂等</b>：事件中心、管道、中间件、文档生命周期等进程级组件只装配一次</item>
    ///   <item><b>增量注册</b>：每次 Init 都会扫描并注册"尚未注册过"的程序集，
    ///         同进程多个插件各自 Init 时后调用方的模块不会被静默丢弃</item>
    ///   <item><b>尊重用户意图</b>：退出时不强制写入数据</item>
    ///   <item><b>异常隔离</b>：任何组件初始化失败都不影响整体启动</item>
    /// </list>
    /// 
    /// <para><b>职责分离说明</b></para>
    /// <list type="bullet">
    ///   <item><b>本类</b>：注册事件订阅与优先级（通过 <see cref="EventHub.Subscribe(CadEventType)"/>，投递固定为立即直投）</item>
    ///   <item><b><see cref="EventHub"/></b>：订阅 AutoCAD 原生事件（通过 <see cref="EventHub.SubscribeToAutoCadEvents"/>）</item>
    ///   <item>两者配合工作，共同完成事件从"监听到投递"的完整链路</item>
    /// </list>
    /// 
    /// <para><b>使用示例</b></para>
    /// <code>
    /// // 在插件启动入口调用
    /// InfrastructureBootstrapper.Init();
    /// 
    /// // 指定多个程序集
    /// var assemblies = new[] { typeof(BeamDto).Assembly, typeof(BeamModule).Assembly };
    /// InfrastructureBootstrapper.Init(assemblies);
    /// 
    /// // 插件卸载时清理
    /// InfrastructureBootstrapper.Terminate();
    /// </code>
    /// </summary>
    public static class InfrastructureBootstrapper
    {
        /// <summary>是否已完成进程级初始化</summary>
        private static bool _isInitialized = false;

        /// <summary>初始化锁</summary>
        private static readonly object _lockObj = new object();

        /// <summary>已扫描注册过的程序集（防止重复 Init 时模块被重复注册）</summary>
        private static readonly HashSet<Assembly> _scannedAssemblies = new HashSet<Assembly>();

        /// <summary>
        /// 活跃客户端计数：按"引入新程序集的 Init 调用"累计。
        /// 多插件共存时，只有最后一个插件 Terminate 才真正执行全局清理，
        /// 避免任一插件退出就把其它插件的事件订阅/中间件全部清空。
        /// 注意：API 不含插件身份，计数按 Init 次数配对；同一插件重复 Init 同一程序集不会重复计数。
        /// </summary>
        private static int _activeClients = 0;

        /// <summary>单步初始化容错：任一步失败只记日志，不影响其余步骤装配。</summary>
        private static void SafeInitStep(string name, Action step)
        {
            try { step(); }
            catch (Exception ex)
            {
                FrameworkLogger.Log($"[Infrastructure] 初始化步骤「{name}」失败: {ex.Message}");
            }
        }

        /// <summary>单步清理容错：任一步失败只记日志，不阻断后续清理。</summary>
        private static void SafeTermStep(string name, Action step)
        {
            try { step(); }
            catch (Exception ex)
            {
                FrameworkLogger.Log($"[Infrastructure] 清理步骤「{name}」失败: {ex.Message}");
            }
        }

        /// <summary>使用调用程序集初始化（简化用法）</summary>
        [MethodImpl(MethodImplOptions.NoInlining)] // 保证 GetCallingAssembly 拿到的是插件，不是被内联后的框架
        public static void Init()
        {
            Assembly caller = Assembly.GetCallingAssembly();
            InitCore(new[] { caller }, caller);
        }

        /// <summary>使用指定的单个程序集初始化</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void Init(Assembly assembly)
        {
            // 显式传入 assembly 时它可能是数据模型程序集，真正的"客户端"仍是调用方。
            // 用 GetCallingAssembly 抓调用方作为 owner，但避免把框架程序集登记成插件。
            Assembly caller = Assembly.GetCallingAssembly();
            Assembly owner = assembly ?? caller;
            // 显式传入的是数据模型程序集时，扫描清单要包含它；owner 始终是插件调用方。
            InitCore(assembly == null ? new[] { owner } : new[] { assembly, owner }, owner);
        }

        /// <summary>
        /// ★★★ 核心方法：使用多个程序集初始化（支持分层架构、多模块） ★★★
        ///
        /// <para><b>多插件共存语义</b></para>
        /// <list type="bullet">
        ///   <item><b>进程级组件</b>（事件中心订阅、默认中间件链、文档生命周期挂载、
        ///         缓存同步）只在首次调用时装配一次；</item>
        ///   <item><b>程序集扫描注册</b>为增量式：每次调用都会把"尚未扫描过"的程序集
        ///         并入注册。因此同进程内多个插件各自调用 Init 时，后调用方的
        ///         数据模型与业务模块<b>不会</b>被静默丢弃。</item>
        /// </list>
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void Init(IEnumerable<Assembly> assemblies)
        {
            Assembly caller = Assembly.GetCallingAssembly();
            InitCore(assemblies, caller);
        }

        /// <summary>
        /// 真正的 Init 实现。owner 是调用 Init 的插件程序集（由各 public 重载以 NoInlining 捕获），
        /// 用于把 Init 时刻的前缀配置快照与该插件绑定。
        /// </summary>
        private static void InitCore(IEnumerable<Assembly> assemblies, Assembly owner)
        {
            // 程序集清单在锁外归一化（含调用程序集回退）
            var assemblyList = assemblies?.Distinct().Where(a => a != null).ToList() ?? new List<Assembly>();
            if (assemblyList.Count == 0)
            {
                assemblyList.Add(owner);
                FrameworkLogger.Log($"[Infrastructure] 未指定程序集，使用调用程序集: {owner.FullName}");
            }

            // ★ 前缀快照必须在 lock 外、进程级装配之前抓取：每个插件调用 Init 时
            //   CustomCacheKeyPrefix 刚被自己设好，此时快照才准确；若延后读取会被后加载插件覆盖。
            var prefixSnapshot = InfrastructureConfiguration.CustomCacheKeyPrefix;
            var legacySnapshot = InfrastructureConfiguration.LegacyCacheKeyPrefix;

            lock (_lockObj)
            {
                // 把本次客户端的所有程序集绑定到同一份前缀快照（含 owner，防止数据模型在共享程序集时身份未命中）
                var registrations = new List<Assembly>(assemblyList) { owner };
                CacheKeyContext.Register(registrations, owner, prefixSnapshot, legacySnapshot);
                // ============================================================
                // 第一部分：进程级一次性装配（仅首次 Init 执行）
                // ============================================================
                if (!_isInitialized)
                {
                    // ★ 进程级装配的每一步独立容错：任一步失败不影响其余步骤。
                    // 原实现仅第7步有 try/catch，任一步抛错即中断整个 Init，
                    // 与"任一组件失败不影响整体启动"的注释矛盾。

                    // ---- 第1步：初始化 DatabaseRegistry ----
                    // 必须在任何 CacheManager 使用前初始化，建立指针→世代号映射
                    SafeInitStep("DatabaseRegistry.Initialize", () => DatabaseRegistry.Initialize());

                    // ---- 第2步：捕获主线程上下文 ----
                    // 使用 Control.Invoke 方式，不依赖 SynchronizationContext
                    SafeInitStep("MainThreadContext.Capture", () => MainThreadContext.Capture());

                    // ---- 第3步：配置 EventHub 事件订阅（按 文档→命令→数据库 顺序） ----
                    // ★ 所有事件均固定为"立即直投"（一致性契约，见 SubscriptionConfig）：
                    //   业务采集要求中间事件在命令撤销步内即时投递，这是撤销一致性的前提。
                    //   框架缓存失效只需打 IsStale 标记（廉价），真正的合并失效在 CommandEnded 完成。
                    //   风暴削峰由"命令边界合并（CoalescingBuffer）"承担，而非投递端限流。
                    //   此处只登记事件类型（幂等）；执行顺序由 EventPipeline 与 ModuleEventBase.Order 决定。

                    SafeInitStep("EventHub.Subscribe", () =>
                    {
                        // ----- 文档级事件 -----
                        EventHub.Instance.Subscribe(CadEventType.DocumentCreated);
                        EventHub.Instance.Subscribe(CadEventType.DocumentActivated);
                        EventHub.Instance.Subscribe(CadEventType.DocumentToBeDestroyed);

                        // ----- 命令级事件 -----
                        // Cancelled/Failed 必须登记：Esc 取消不触发 Ended，依赖它们对称递减命令深度
                        EventHub.Instance.Subscribe(CadEventType.CommandWillStart);
                        EventHub.Instance.Subscribe(CadEventType.CommandEnded);
                        EventHub.Instance.Subscribe(CadEventType.CommandCancelled);
                        EventHub.Instance.Subscribe(CadEventType.CommandFailed);

                        // ----- 数据库级事件 -----
                        EventHub.Instance.Subscribe(CadEventType.ObjectOpenedForModify);
                        EventHub.Instance.Subscribe(CadEventType.ObjectErased);
                        EventHub.Instance.Subscribe(CadEventType.ObjectAppended);
                        EventHub.Instance.Subscribe(CadEventType.ObjectModified);

                        // BeginSave：保存前需要立即刷写脏数据
                        EventHub.Instance.Subscribe(CadEventType.BeginSave);
                    });

                    // ---- 第4步：注册默认中间件链 ----
                    // 执行顺序：操作作用域 → 性能监控 → 缓存失效（含 Undo/Redo） → 审计日志
                    // OperationScopeMiddleware 必须最外层，确保作用域覆盖所有模块处理
                    SafeInitStep("EventPipeline 中间件注册", () =>
                    {
                        var pipeline = EventPipeline.Instance;
                        pipeline
                            .UseMiddleware(new OperationScopeMiddleware())
                            .UseMiddleware(new PerformanceMonitorMiddleware())
                            .UseMiddleware(new CacheInvalidationMiddleware())
                            .UseMiddleware(new AuditLogMiddleware());
                    });

                    // ---- 第5步：订阅应用退出事件 ----
                    SafeInitStep("Application.BeginQuit", () => Application.BeginQuit += OnBeginQuit);

                    // ---- 第6步：挂载文档生命周期事件 ----
                    SafeInitStep("文档生命周期事件", () =>
                    {
                        var dm = Application.DocumentManager;
                        dm.DocumentCreated += OnDocumentCreated;
                        dm.DocumentToBeDestroyed += OnDocumentToBeDestroyed;

                        // 为当前已打开的文档挂载 BeginSave 事件
                        foreach (Document doc in dm)
                        {
                            if (doc?.Database != null && !doc.Database.IsDisposed)
                                doc.Database.BeginSave += OnDatabaseBeginSave;
                        }
                    });

                    // ---- 第7步：启动后同步缓存状态 ----
                    try
                    {
                        CacheInvalidatorFacade.RefreshAll();
                        CacheInvalidatorFacade.FlushAll();
                        FrameworkLogger.Log("[Infrastructure] 启动后缓存同步完成");
                    }
                    catch (Exception ex)
                    {
                        FrameworkLogger.Log($"[Infrastructure] 启动后缓存同步失败: {ex.Message}");
                    }

                    _isInitialized = true;
                    FrameworkLogger.Log("[Infrastructure] Bootstrapper initialized (process-level).");
                }

                // ============================================================
                // 第二部分：程序集增量注册（每次 Init 都执行）
                // ============================================================
                // 多插件共存的关键：首调插件完成进程级装配后，后续插件的 Init
                // 仍会走到这里，把本程序集的模块/数据模型增量并入。
                // _scannedAssemblies 保证同一程序集不会被重复扫描（防模块重复注册）。
                var newAssemblies = new List<Assembly>();
                foreach (var asm in assemblyList)
                {
                    if (_scannedAssemblies.Add(asm))
                        newAssemblies.Add(asm);
                }

                if (newAssemblies.Count > 0)
                {
                    AutoRegisterComponents(newAssemblies);
                    // 首次引入新程序集时计为一个活跃客户端（多插件共存时每个插件各计一个）
                    _activeClients++;
                    FrameworkLogger.Log($"[Infrastructure] 增量注册 {newAssemblies.Count} 个程序集，累计已注册 {_scannedAssemblies.Count} 个。");
                }
                else
                {
                    FrameworkLogger.Log("[Infrastructure] Init: 所有程序集均已注册过，跳过增量扫描。");
                }
            }
        }

        /// <summary>
        /// 卸载基础设施层，释放所有资源。
        /// 
        /// <para><b>清理顺序</b></para>
        /// <list type="number">
        ///   <item>取消应用级事件（BeginQuit）</item>
        ///   <item>取消文档管理器级事件</item>
        ///   <item>移除所有文档的 BeginSave 订阅</item>
        ///   <item>关闭 DatabaseRegistry</item>
        ///   <item>重置 EventHub</item>
        ///   <item>清除 CacheInvalidatorFacade</item>
        ///   <item>清除 EventPipeline</item>
        ///   <item>清理 RuntimeCache</item>
        ///   <item>清理操作会话（OperationSessionManager.ClearAll）</item>
        ///   <item>清空缓存键前缀注册表（CacheKeyContext.Clear）</item>
        /// </list>
        /// </summary>
        public static void Terminate()
        {
            if (!_isInitialized) return;
            lock (_lockObj)
            {
                if (!_isInitialized) return;

                // 引用计数：多插件共存时，只有最后一个退出的客户端才执行全局清理。
                // 任一插件退出就全局清空，会让仍在运行的其它插件失去事件订阅/中间件/缓存。
                if (_activeClients > 1)
                {
                    _activeClients--;
                    FrameworkLogger.Log($"[Infrastructure] 客户端退出（剩余 {_activeClients} 个），保留进程级组件。");
                    return;
                }

                // ★ 10 步各自独立容错：原实现包在一个 try 中，任一步抛错将跳过后续
                // 全部清理，但 finally 仍复位状态位 → 下次 Init 重复挂载。
                // 现改为每步单独 try/catch，保证清理动作全部得到执行。

                // 1. 取消应用级事件
                SafeTermStep("取消 BeginQuit", () => Application.BeginQuit -= OnBeginQuit);

                // 2. 取消文档管理器级事件
                SafeTermStep("取消文档生命周期事件", () =>
                {
                    var dm = Application.DocumentManager;
                    dm.DocumentCreated -= OnDocumentCreated;
                    dm.DocumentToBeDestroyed -= OnDocumentToBeDestroyed;
                });

                // 3. 移除所有文档的 BeginSave 订阅
                SafeTermStep("移除 BeginSave", () =>
                {
                    foreach (Document doc in Application.DocumentManager)
                    {
                        if (doc?.Database != null && !doc.Database.IsDisposed)
                            doc.Database.BeginSave -= OnDatabaseBeginSave;
                    }
                });

                // 4. 关闭 DatabaseRegistry
                SafeTermStep("DatabaseRegistry.Shutdown", () => DatabaseRegistry.Shutdown());

                // 5. 重置 EventHub
                SafeTermStep("EventHub.Reset", () => EventHub.Reset());

                // 6. 清除缓存门面
                SafeTermStep("CacheInvalidatorFacade.Clear", () => CacheInvalidatorFacade.Clear());

                // 7. 清除管道（先退订中间件挂的 Application.Idle，再清管道）
                SafeTermStep("CacheInvalidationMiddleware.Shutdown", () => CacheInvalidationMiddleware.Shutdown());
                SafeTermStep("EventPipeline.Clear", () => EventPipeline.Instance.Clear());

                // 8. 清理运行时缓存
                SafeTermStep("RuntimeCacheManager.ClearAll", () => RuntimeCacheManager.ClearAll());

                // 9. ★★★ 清理所有操作会话 ★★★
                SafeTermStep("OperationSessionManager.ClearAll", () => OperationSessionManager.ClearAll());

                // 10. ★★★ 清空缓存键前缀注册表 ★★★
                // CacheInvalidatorFacade.Clear() 已重置所有 CacheManager 单例（各容器的键含完整前缀，
                // 不受当前前缀影响），但仍需清空"程序集 → 前缀快照"映射，避免热重载后
                // 新插件 Init 沿用上次进程的前缀，或旧插件残留映射干扰调用栈探测。
                var retiredPrefixes = CacheKeyContext.GetAllPrefixes();
                SafeTermStep("CacheKeyContext.Clear", () => CacheKeyContext.Clear());
                FrameworkLogger.Log($"[Infrastructure] 已释放缓存键前缀映射（{retiredPrefixes.Count} 个前缀: {string.Join(", ", retiredPrefixes)}）。");

                FrameworkLogger.Log("[Infrastructure] Bootstrapper terminated.");

                // 清空已扫描记录：Terminate 后再 Init 需要重新扫描注册（热重载语义）
                _scannedAssemblies.Clear();
                _activeClients = 0;
                _isInitialized = false;
            }
        }

        /// <summary>是否已初始化</summary>
        public static bool IsInitialized => _isInitialized;

        // ============================================================
        // 文档生命周期事件处理
        // ============================================================

        /// <summary>文档创建时：为新建文档挂载 BeginSave 事件</summary>
        private static void OnDocumentCreated(object sender, DocumentCollectionEventArgs e)
        {
            var doc = e.Document;
            if (doc?.Database == null) return;
            doc.Database.BeginSave += OnDatabaseBeginSave;
        }

        /// <summary>文档销毁时：移除 BeginSave 订阅，清理会话</summary>
        private static void OnDocumentToBeDestroyed(object sender, DocumentCollectionEventArgs e)
        {
            var doc = e.Document;
            if (doc?.Database == null) return;
            doc.Database.BeginSave -= OnDatabaseBeginSave;

            // 双重保障：文档销毁时清理操作会话
            try { OperationSessionManager.EndSession(doc.Database); } catch { }

            // 清理缓存失效中间件中按 Database 持有的静态集合，防止命令被取消时残留的
            // CommandContext / pendingInvalidation 让已销毁文档无法被 GC。
            try { CacheInvalidationMiddleware.CleanupDocument(doc.Database); } catch { }
        }

        /// <summary>应用退出时触发：不强制刷写数据，由用户保存操作驱动持久化</summary>
        private static void OnBeginQuit(object sender, EventArgs e)
        {
            FrameworkLogger.Log("[Infrastructure] AutoCAD quitting. Data flush skipped - rely on user save.");
            DatabaseRegistry.Shutdown();
        }

        /// <summary>保存前触发：持久化所有脏数据到 NOD</summary>
        private static void OnDatabaseBeginSave(object sender, DatabaseIOEventArgs e)
        {
            try
            {
                var db = sender as Database;
                if (db != null)
                {
                    // BeginSave 是受控的框架持久化路径（非用户命令），进入作用域以通过撤销作用域校验
                    using (OperationScope.Enter(db))
                        CacheInvalidatorFacade.Flush(db);
                }
                else
                {
                    CacheInvalidatorFacade.FlushAll();
                }
            }
            catch (Exception ex)
            {
                FrameworkLogger.Log($"[Infrastructure] BeginSave flush error: {ex.Message}");
            }
        }

        // ============================================================
        // 自动注册核心逻辑
        // ============================================================

        /// <summary>
        /// 扫描多个程序集，自动注册带 [AutoRegisterDataModel] 的类和带 [AutoRegisterModule] 的模块。
        /// </summary>
        private static void AutoRegisterComponents(IEnumerable<Assembly> assemblies)
        {
            int totalDataModels = 0, totalModules = 0;
            foreach (var asm in assemblies)
            {
                if (asm == null) continue;
                try
                {
                    var types = asm.GetTypes();

                    // 注册数据模型
                    foreach (var type in types.Where(t => t.IsClass && !t.IsAbstract &&
                        t.IsDefined(typeof(AutoRegisterDataModelAttribute), false)))
                    {
                        try
                        {
                            var method = typeof(CacheInvalidatorFacade).GetMethod("Register");
                            var generic = method?.MakeGenericMethod(type);
                            generic?.Invoke(null, null);

                            // ★ 读取特性实例：Prewarm=true 时按类型预热，避免该选项成为死配置。
                            var attr = type.GetCustomAttribute<AutoRegisterDataModelAttribute>(false);
                            if (attr != null && attr.Prewarm)
                            {
                                var refresh = typeof(CacheInvalidatorFacade).GetMethod("RefreshFor");
                                refresh?.MakeGenericMethod(type)?.Invoke(null, null);
                                FrameworkLogger.Log($"[AutoRegister] DataModel 预热: {type.FullName}");
                            }

                            FrameworkLogger.Log($"[AutoRegister] DataModel: {type.FullName}");
                            totalDataModels++;
                        }
                        catch (Exception ex)
                        {
                            FrameworkLogger.Log($"[AutoRegister] 注册数据模型 {type.Name} 失败: {ex.Message}");
                        }
                    }

                    // 注册业务模块
                    foreach (var type in types.Where(t => t.IsClass && !t.IsAbstract &&
                        t.IsSubclassOf(typeof(ModuleEventBase)) &&
                        t.IsDefined(typeof(AutoRegisterModuleAttribute), false)))
                    {
                        try
                        {
                            var instance = Activator.CreateInstance(type) as ModuleEventBase;
                            if (instance != null)
                            {
                                EventPipeline.Instance.RegisterModule(instance);
                                FrameworkLogger.Log($"[AutoRegister] Module: {type.FullName} (Order={instance.Order})");
                                totalModules++;
                            }
                        }
                        catch (Exception ex)
                        {
                            FrameworkLogger.Log($"[AutoRegister] 注册模块 {type.Name} 失败: {ex.Message}");
                        }
                    }
                }
                catch (Exception ex)
                {
                    FrameworkLogger.Log($"[AutoRegister] 扫描程序集 {asm.FullName} 失败: {ex.Message}");
                }
            }
            FrameworkLogger.Log($"[AutoRegister] 总计: {totalDataModels} 个数据模型, {totalModules} 个模块");
        }
    }
}