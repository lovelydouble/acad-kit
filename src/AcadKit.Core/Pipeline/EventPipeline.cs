using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using AcadKit.Core;
using AcadKit.Events;

namespace AcadKit.Pipeline
{
    /// <summary>
    /// 事件管道主机（全局单例）。
    /// 
    /// <para><b>核心职责</b></para>
    /// <list type="bullet">
    ///   <item>管理所有已注册的中间件和业务模块</item>
    ///   <item>构建中间件执行链（类似 ASP.NET Core 管道）</item>
    ///   <item>在管道末尾执行模块路由，将事件分发给匹配的模块</item>
    ///   <item><b>多模块支持</b>：所有匹配的模块均可处理事件（通过 <see cref="EventContext.Handled"/> 短路）</item>
    /// </list>
    /// 
    /// <para><b>执行流程</b></para>
    /// <code>
    /// EventHub 发布（立即直投）→ EventPipeline.Process → 
    ///   中间件1.Invoke → 中间件2.Invoke → ... → 
    ///   路由（RouteToModule）→ 所有匹配的 Module.Handle（按 Order 排序）
    /// </code>
    /// 
    /// <para><b>管道构建原理（从尾到头构建）</b></para>
    /// <list type="number">
    ///   <item>先定义尾部节点为路由方法（<see cref="RouteToModule"/>）</item>
    ///   <item>从最后一个中间件开始，将当前中间件包装到下一个的前面</item>
    ///   <item>最终形成：M1 → M2 → M3 → ... → 路由</item>
    /// </list>
    /// 
    /// <para><b>路由规则</b></para>
    /// <list type="bullet">
    ///   <item>按 <see cref="ModuleEventBase.Order"/> 升序执行（数值越小越先执行）</item>
    ///   <item>所有匹配的模块都会执行（多播模式）</item>
    ///   <item>若某模块设置 <see cref="EventContext.Handled"/> = true，后续模块跳过执行</item>
    ///   <item>每个模块的 Matcher 和 Handle 均有独立 try-catch，单模块故障不影响其他模块</item>
    /// </list>
    /// 
    /// <para><b>设计原则</b></para>
    /// <list type="bullet">
    ///   <item><b>异常隔离</b>：管道级异常被捕获，不影响 AutoCAD 主循环</item>
    ///   <item><b>模块级异常隔离</b>：单个模块崩溃不影响其他模块</item>
    ///   <item><b>多播支持</b>：所有匹配的模块均可处理事件，满足公共模块 + 业务模块协同场景</item>
    ///   <item><b>短路机制</b>：通过 <see cref="EventContext.Handled"/> 支持权限校验等前置拦截</item>
    ///   <item><b>顺序可控</b>：通过 <see cref="ModuleEventBase.Order"/> 控制执行顺序</item>
    ///   <item><b>纯基类依赖</b>：只依赖 <see cref="ModuleEventBase"/>，无其他派生类耦合</item>
    /// </list>
    /// 
    /// <para><b>使用示例</b></para>
    /// <code>
    /// var pipeline = EventPipeline.Instance;
    /// pipeline.UseMiddleware(new PerformanceMonitorMiddleware())
    ///         .UseMiddleware(new CacheInvalidationMiddleware())
    ///         .RegisterModule(new AuditModule())   // Order = -100，先执行
    ///         .RegisterModule(new LayoutModule()); // Order = 0，后执行
    /// </code>
    /// </summary>
    public sealed class EventPipeline
    {
        private static readonly Lazy<EventPipeline> _instance = new Lazy<EventPipeline>(() => new EventPipeline());
        public static EventPipeline Instance => _instance.Value;

        /// <summary>
        /// 中间件列表（按注册顺序执行）
        /// </summary>
        private readonly List<IEventMiddleware> _middlewares = new List<IEventMiddleware>();

        /// <summary>
        /// 业务模块列表（只依赖基类 ModuleEventBase）
        /// </summary>
        private readonly List<ModuleEventBase> _modules = new List<ModuleEventBase>();

        /// <summary>
        /// 预计算分发表：事件类型 → 该事件类型的（中间件 + 订阅模块）。
        /// <para>避免每条事件重复全量扫描中间件与模块（HasAnyInterest / 路由均为 O(1) 查表）。</para>
        /// <para>在 RegisterModule / RegisterModules / UseMiddleware / Clear 时重建（启动期单线程，开销可忽略）。</para>
        /// </summary>
        private Dictionary<CadEventType, DispatchEntry> _dispatchTable =
            new Dictionary<CadEventType, DispatchEntry>();

        /// <summary>保护 <see cref="_dispatchTable"/> 重建的锁（引用交换保证原子可见）</summary>
        private readonly object _dispatchLock = new object();

        /// <summary>
        /// 是否存在"逐事件"对象事件消费者（覆写了 ObjectModified/Erased/Appended 或其扩展点）。
        /// <para><b>P0′ 降级守护</b>：若为 true，则命令边界合并与非实体源头过滤必须全局禁用（退回逐事件投递），
        /// 否则依赖逐事件 live Entity 的扩展点语义会被合并/过滤改变。</para>
        /// <para>在 <see cref="RebuildDispatchTable"/> 时随模块注册/热重载重算。</para>
        /// </summary>
        private bool _hasPerEventObjectConsumer = false;

        /// <summary>
        /// 是否可以安全应用 P0′ 对象事件优化（ObjectModified 命令边界合并 + 三事件非实体源头过滤）。
        /// <para>false = 存在逐事件消费者（降级守护），EventHub 必须退回逐事件立即投递。</para>
        /// </summary>
        public bool CanOptimizeObjectEvents => !_hasPerEventObjectConsumer;

        private EventPipeline() { }

        // ----- 中间件管理 -----

        /// <summary>
        /// 清除所有已注册的中间件和模块。
        /// </summary>
        public void Clear()
        {
            _middlewares.Clear();
            _modules.Clear();
            RebuildDispatchTable();
        }

        /// <summary>
        /// 注册中间件（链式调用）。
        /// </summary>
        public EventPipeline UseMiddleware<T>(T middleware) where T : IEventMiddleware
        {
            if (middleware == null) throw new ArgumentNullException(nameof(middleware));
            _middlewares.Add(middleware);
            RebuildDispatchTable();
            return this;
        }

        // ----- 模块管理 -----

        /// <summary>
        /// 注册业务模块（接受任何继承自 ModuleEventBase 的类型）。
        /// <para>注册后自动重建分发表（含按 Order 排序的订阅模块数组）。</para>
        /// </summary>
        public EventPipeline RegisterModule(ModuleEventBase module)
        {
            if (module == null) throw new ArgumentNullException(nameof(module));
            _modules.Add(module);
            RebuildDispatchTable();
            return this;
        }

        /// <summary>
        /// 批量注册业务模块。
        /// <para>注册后自动重建分发表（含按 Order 排序的订阅模块数组）。</para>
        /// </summary>
        public EventPipeline RegisterModules(IEnumerable<ModuleEventBase> modules)
        {
            if (modules == null) throw new ArgumentNullException(nameof(modules));
            _modules.AddRange(modules);
            RebuildDispatchTable();
            return this;
        }

        /// <summary>
        /// 获取当前已注册的模块列表（只读，未排序）。
        /// </summary>
        public IReadOnlyList<ModuleEventBase> GetModules() => _modules.AsReadOnly();

        // ----- 事件处理 -----

        /// <summary>
        /// 处理事件，构建中间件调用链并执行，最后路由到匹配的模块。
        /// </summary>
        public void Process(CadEventArgs args)
        {
            if (args == null) throw new ArgumentNullException(nameof(args));

            var eventType = args.EventType;

            // ★ 管道级快速路径（Phase 5）：无任何已启用中间件或模块关注该事件类型时，整条管道直接跳过
            if (!TryGetInterestEntry(eventType, out var entry))
                return;

            var context = new EventContext
            {
                OriginalArgs = args,
                Database = args.Database,
                Document = args.Document
            };

            // 构建管道执行链：尾部节点为路由到模块。
            // ★ 每个节点都检查 Handled，兑现 EventContext 文档契约：
            //   任一中间件设置 Handled=true 时，后续中间件与模块一并跳过。
            Action<EventContext> pipeline = ctx => { if (!ctx.Handled) RouteToModule(ctx); };

            // 只遍历"处理该事件类型"的中间件（预计算分发表），运行时仍检查 Enabled（配置可热变）
            for (int i = entry.Middlewares.Length - 1; i >= 0; i--)
            {
                var middleware = entry.Middlewares[i];
                if (!middleware.Enabled) continue;
                var next = pipeline;
                pipeline = ctx => { if (!ctx.Handled) middleware.Invoke(ctx, next); };
            }

            try
            {
                pipeline(context);
            }
            catch (Exception ex)
            {
                FrameworkLogger.Log($"[EventPipeline] Fatal error: {ex.Message}");
                FrameworkLogger.Log($"[EventPipeline] StackTrace: {ex.StackTrace}");
            }
        }

        /// <summary>
        /// 该事件类型是否存在任何"已启用中间件"或"订阅模块"关注（O(1) 查表）。
        /// <para>供 <see cref="EventHub"/> 在发布前预检，把无关注事件类型挡在管道调用之前
        /// （如 ObjectOpenedForModify 当前无人订阅，避免其仍进入 <see cref="Process"/> 入口）。</para>
        /// </summary>
        /// <param name="eventType">事件类型</param>
        public bool HasInterest(CadEventType eventType) => TryGetInterestEntry(eventType, out _);

        /// <summary>
        /// 获取事件类型的分发条目，并判断是否存在任何"已启用中间件"或"订阅模块"关注该事件类型（O(1) 查表）。
        /// <para>中间件：运行时检查 <see cref="IEventMiddleware.Enabled"/>（配置可热变，不能烘焙进分发表）；</para>
        /// <para>模块：订阅数组非空即存在关注者。</para>
        /// </summary>
        /// <param name="eventType">事件类型</param>
        /// <param name="entry">命中的分发条目</param>
        /// <returns>是否存在任何已启用中间件或订阅模块关注该事件类型</returns>
        private bool TryGetInterestEntry(CadEventType eventType, out DispatchEntry entry)
        {
            if (!_dispatchTable.TryGetValue(eventType, out entry)) return false;

            foreach (var mw in entry.Middlewares)
                if (mw.Enabled) return true;

            return entry.Modules.Length > 0;
        }

        // ----- 路由引擎（多播模式） -----

        /// <summary>
        /// ★★★ 路由逻辑：按 Order 升序检查所有模块，将所有匹配的模块分发给事件 ★★★
        /// 
        /// <para><b>路由规则</b></para>
        /// <list type="bullet">
        ///   <item>按 <see cref="ModuleEventBase.Order"/> 升序执行（数值越小越先执行）</item>
        ///   <item>调用 <see cref="IModuleMatcher.IsMatch(EventContext)"/> 判断是否匹配</item>
        ///   <item>每个匹配的模块依次执行 <see cref="ModuleEventBase.Handle"/></item>
        ///   <item>若某模块设置 <see cref="EventContext.Handled"/> = true，后续模块跳过执行</item>
        ///   <item>所有模块执行完毕后，路由结束</item>
        /// </list>
        /// 
        /// <para><b>多模块协同场景</b></para>
        /// <list type="bullet">
        ///   <item><b>公共模块 + 业务模块</b>：审计日志模块（Order=-100）先执行，业务模块（Order=0）后执行</item>
        ///   <item><b>权限拦截</b>：权限模块设置 <see cref="EventContext.Handled"/> = true，后续业务模块跳过</item>
        ///   <item><b>并行处理</b>：多个业务模块同时处理同一事件（如布局 + 线缆），互不干扰</item>
        /// </list>
        /// 
        /// <para><b>异常隔离</b></para>
        /// 每个模块的 Matcher 和 Handle 均有独立 try-catch，
        /// 单个模块故障不影响其他模块和管道稳定性。
        /// </summary>
        private void RouteToModule(EventContext context)
        {
            // 如果已被前置模块标记为已处理，跳过路由
            if (context.Handled) return;

            var eventType = context.OriginalArgs.EventType;

            // ★ 路由级快速路径：查表 O(1)，无订阅该事件类型的模块 → 跳过整个路由
            if (!_dispatchTable.TryGetValue(eventType, out var entry)) return;
            var modules = entry.Modules;
            if (modules.Length == 0) return;

            foreach (var module in modules)
            {
                // 如果已被前置模块标记为已处理，终止后续模块执行
                if (context.Handled) break;

                try
                {
                    // 检查匹配器是否匹配
                    if (module.Matcher.IsMatch(context))
                    {
                        context.CurrentModule = module.Name;

                        try
                        {
                            module.Handle(context);
                            // 审计启用时收集已执行的模块名；禁用时 RoutedModules 为 null，仅一次判空、零分配
                            context.RoutedModules?.Add(module.Name);
                            // ★ 替换为 FrameworkLogger，受配置控制（前置开关避免日志关闭时仍插值分配）
                            if (FrameworkLogger.VerboseEnabled)
                                FrameworkLogger.Verbose($"[EventPipeline] 模块 [{module.Name}] (Order={module.Order}) 已处理事件");
                        }
                        catch (Exception ex)
                        {
                            FrameworkLogger.Log($"[Module:{module.Name}] Handle error: {ex.Message}");
                            FrameworkLogger.Log($"[Module:{module.Name}] StackTrace: {ex.StackTrace}");
                        }
                    }
                }
                catch (Exception ex)
                {
                    // 匹配器本身异常也应隔离
                    FrameworkLogger.Log($"[Module:{module.Name}] Matcher error: {ex.Message}");
                }
            }
        }

        // ----- 预计算分发表 -----

        /// <summary>
        /// 预计算分发条目：某事件类型的中间件（注册顺序）与订阅模块（按 Order 升序）。
        /// <para>中间件的 <see cref="IEventMiddleware.Enabled"/> 为运行时配置，不可烘焙进分发表，
        /// 分发时仍逐项检查（读 bool 开销可忽略）。</para>
        /// </summary>
        private sealed class DispatchEntry
        {
            /// <summary>处理该事件类型的中间件（注册顺序）</summary>
            public IEventMiddleware[] Middlewares;

            /// <summary>订阅该事件类型的模块（按 <see cref="ModuleEventBase.Order"/> 升序）</summary>
            public ModuleEventBase[] Modules;
        }

        /// <summary>
        /// 重建预计算分发表（注册中间件/模块后调用）。
        /// <para>对每个事件类型，收集"处理该类型的中间件"与"订阅该类型的模块（按 Order 排序）"。</para>
        /// <para>触发一次即触发各模块 <see cref="ModuleEventBase.SubscribedEvents"/> 的惰性计算（反射，仅一次）。</para>
        /// </summary>
        private void RebuildDispatchTable()
        {
            var table = new Dictionary<CadEventType, DispatchEntry>();

            // ★ P0′ 降级守护重算：任一模块存在逐事件对象消费者 → 合并 + 非实体过滤全局禁用
            bool hasPerEventConsumer = false;
            foreach (var module in _modules)
            {
                if (HasPerEventObjectConsumer(module)) { hasPerEventConsumer = true; break; }
            }
            _hasPerEventObjectConsumer = hasPerEventConsumer;

            foreach (CadEventType eventType in Enum.GetValues(typeof(CadEventType)))
            {
                var middlewares = _middlewares
                    .Where(mw =>
                    {
                        var handled = mw.HandledEventTypes;
                        return handled == null || handled.Contains(eventType);
                    })
                    .ToArray();

                var modules = _modules
                    .Where(m => m.SubscribedEvents.Contains(eventType))
                    .OrderBy(m => m.Order)
                    .ToArray();

                table[eventType] = new DispatchEntry { Middlewares = middlewares, Modules = modules };
            }

            lock (_dispatchLock)
            {
                _dispatchTable = table;
            }
        }

        /// <summary>
        /// 检测模块是否存在"逐事件"对象事件消费者（P0′ 降级守护）。
        /// <para>覆写以下任一方法即视为逐事件消费者——命令边界合并不改变其"按唯一实体收集"的结果，
        /// 但会改变"每次事件都回调"的语义，故必须禁用合并与非实体源头过滤：</para>
        /// <list type="bullet">
        ///   <item><c>OnObjectModified</c> / <c>OnObjectModifiedEvent</c>（修改）</item>
        ///   <item><c>OnObjectErased</c> / <c>OnObjectErasedEvent</c>（删除）</item>
        ///   <item><c>OnObjectAppended</c> / <c>OnObjectAppendedEvent</c>（追加）</item>
        /// </list>
        /// </summary>
        /// <param name="module">目标模块</param>
        private static bool HasPerEventObjectConsumer(ModuleEventBase module)
        {
            // 原始基类用法：子类覆写（DeclaringType 既不是 ModuleEventBase 也不是 SimpleModuleEventBase）
            if (IsOverridden(module, "OnObjectModified", typeof(ModuleEventBase), typeof(SimpleModuleEventBase))) return true;
            if (IsOverridden(module, "OnObjectErased", typeof(ModuleEventBase), typeof(SimpleModuleEventBase))) return true;
            if (IsOverridden(module, "OnObjectAppended", typeof(ModuleEventBase), typeof(SimpleModuleEventBase))) return true;

            // SimpleModuleEventBase 扩展点：子类覆写（DeclaringType != SimpleModuleEventBase）
            if (IsOverridden(module, "OnObjectModifiedEvent", typeof(SimpleModuleEventBase))) return true;
            if (IsOverridden(module, "OnObjectErasedEvent", typeof(SimpleModuleEventBase))) return true;
            if (IsOverridden(module, "OnObjectAppendedEvent", typeof(SimpleModuleEventBase))) return true;

            return false;
        }

        /// <summary>
        /// 判断模块是否覆写了指定方法（用于降级守护的反射检测）。
        /// </summary>
        private static bool IsOverridden(ModuleEventBase module, string methodName, params Type[] baseDeclaringTypes)
        {
            var method = module.GetType().GetMethod(
                methodName, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (method == null) return false;
            foreach (var baseType in baseDeclaringTypes)
                if (method.DeclaringType == baseType) return false; // 声明在基类 = 非子类覆写
            return true;
        }

        // ----- 辅助属性（用于调试） -----

        /// <summary>
        /// 当前已注册的中间件数量
        /// </summary>
        public int MiddlewareCount => _middlewares.Count;

        /// <summary>
        /// 当前已注册的模块数量
        /// </summary>
        public int ModuleCount => _modules.Count;

        /// <summary>
        /// 手动刷新所有模块缓存（通过门面统一刷新）
        /// </summary>
        public void RefreshAllModules()
        {
            CacheInvalidatorFacade.RefreshAll();
        }
    }
}