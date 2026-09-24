using Autodesk.AutoCAD.DatabaseServices;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using TSY.XX.CADPlugs.Infrastructure.Attributes;
using TSY.XX.CADPlugs.Infrastructure.Core;
using TSY.XX.CADPlugs.Infrastructure.Events;
using TSY.XX.CADPlugs.Infrastructure.Pipeline.Matchers;

namespace TSY.XX.CADPlugs.Infrastructure.Pipeline
{
    /// <summary>
    /// 业务模块基类，所有业务子系统继承此类。
    /// 
    /// <para><b>核心职责</b></para>
    /// 定义模块的三要素：
    /// <list type="bullet">
    ///   <item><see cref="Name"/>：模块名称，用于日志和调试</item>
    ///   <item><see cref="Matcher"/>：匹配器，决定哪些事件属于该模块</item>
    ///   <item><see cref="Handle"/>：业务处理逻辑，只有匹配成功时才会调用</item>
    /// </list>
    /// 
    /// <para><b>设计原则</b></para>
    /// <list type="bullet">
    ///   <item><b>零依赖</b>：模块之间零依赖，仅依赖共享服务</item>
    ///   <item><b>声明式路由</b>：通过 <see cref="Matcher"/> 声明模块关心的事件范围</item>
    ///   <item><b>中间事件只采集，命令结束才执行</b>：防止高频事件导致性能问题</item>
    ///   <item><b>异常隔离</b>：模块内部异常被捕获并记录，不影响管道其他模块</item>
    /// </list>
    /// 
    /// <para><b>事件处理方法分组（按生命周期顺序）</b></para>
    /// <list type="number">
    ///   <item><b>文档级</b>：OnDocumentCreated、OnDocumentActivated、OnDocumentToBeDestroyed</item>
    ///   <item><b>命令级</b>：OnCommandWillStart、OnCommandEnded</item>
    ///   <item><b>数据库级</b>：OnObjectOpenedForModify、OnObjectErased、OnObjectAppended、OnObjectModified、OnBeginSave</item>
    /// </list>
    ///
    /// <para><b>命令 ↔ 事件 对照（业务层据此决定要重写哪些事件）</b></para>
    /// <list type="bullet">
    ///   <item><b>删除（ERASE / Del）</b>：CommandWillStart → <see cref="OnObjectErased"/> → CommandEnded；
    ///     采集用 <c>OnObjectErased</c>，业务处理在 <c>OnCommandEnded</c>；
    ///     ⚠️ 删除事件中对象已 Erased，只能读 <see cref="Handle"/>，不能读 Layer 等属性</item>
    ///   <item><b>移动 / 夹点拉伸（MOVE / GRIP_STRETCH）</b>：CommandWillStart →
    ///     <see cref="OnObjectOpenedForModify"/> → <see cref="OnObjectModified"/> → CommandEnded；
    ///     同一实体可能触发多次修改，采集需去重</item>
    ///   <item><b>粘贴 / 拖放（PASTECLIP / DROPGEOM）</b>：CommandWillStart →
    ///     <see cref="OnObjectAppended"/> → CommandEnded</item>
    ///   <item><b>复制（COPY）</b>：CommandWillStart → <see cref="OnObjectAppended"/> → CommandEnded</item>
    ///   <item><b>剪切（CUTCLIP）</b>：CommandWillStart → <see cref="OnObjectErased"/> → CommandEnded</item>
    ///   <item><b>属性编辑（EATTEDIT / ATTEDIT / DDATTE）</b>：CommandWillStart →
    ///     <see cref="OnObjectOpenedForModify"/> → <see cref="OnObjectModified"/> → CommandEnded</item>
    ///   <item><b>撤销 / 重做（U / UNDO / REDO / OOPS）</b>：由 <c>OperationContext.IsUndoRedo</c> 自动过滤，
    ///     业务层无需处理；缓存由框架 <c>CacheInvalidationMiddleware</c> 自动失效</item>
    ///   <item><b>保存（QSAVE / SAVE / 自动保存）</b>：触发 <see cref="OnBeginSave"/>，框架已统一刷写 NOD</item>
    /// </list>
    ///
    /// <para><b>一般开发流程</b></para>
    /// <list type="number">
    ///   <item>在 <c>OnCommandWillStart</c> 中命中目标命令后 <c>StartSession</c></item>
    ///   <item>在对应的中间事件（如 <c>OnObjectErased</c>）中只做 O(1) 采集（<c>ctx.AddEntity</c>）</item>
    ///   <item>在 <c>OnCommandEnded</c> 中 <c>PopSession</c> 后统一执行业务（落盘用 <c>CacheInvalidatorFacade.Flush</c> 同步完成）</item>
    /// </list>
    ///
    /// <para><b>⚠️ 硬性约束</b></para>
    /// <list type="bullet">
    ///   <item><b>事件处理器内禁止 <c>SendStringToExecute</c></b>：新命令异步排队，会在事件抑制作用域
    ///     <b>结束后</b>才执行 → 不被抑制、独立撤销步，且可能形成"发命令→改实体→触发事件→再发命令"的无限递归</item>
    ///   <item><b>中间事件只采集、禁止写库/写 NOD</b>；业务统一放在 <c>OnCommandEnded</c></item>
    /// </list>
    /// 
    /// <para><b>使用示例</b></para>
    /// <code>
    /// [AutoRegisterModule(Order = 0)]
    /// public class LayoutModule : ModuleEventBase
    /// {
    ///     private const string SESSION_ID = "LayoutModule";
    ///
    ///     public override string Name =&gt; "平面布置";
    ///     // Matcher 默认即 AlwaysMatchMatcher，无需覆写；图层过滤在业务处理中完成
    ///
    ///     // ★ 命令开始：命中关注命令才开启会话（记录命令名，用于 IsUndoRedo 判定）
    ///     protected override void OnCommandWillStart(Database db, CommandWillStartArgs args)
    ///     {
    ///         if (args.GlobalCommandName == "ERASE" || args.GlobalCommandName == "PASTECLIP")
    ///             OperationSessionManager.StartSession(db, SESSION_ID,
    ///                 new OperationContext { CommandName = args.GlobalCommandName });
    ///     }
    ///
    ///     // ★ 删除事件：只做 O(1) 采集（对象已 Erased，只能读 Handle）
    ///     protected override void OnObjectErased(Database db, ObjectErasedArgs args)
    ///     {
    ///         var ctx = OperationSessionManager.GetSession&lt;OperationContext&gt;(db, SESSION_ID);
    ///         if (ctx != null &amp;&amp; !ctx.IsUndoRedo &amp;&amp; args.ErasedObject is Entity e)
    ///             ctx.AddEntity(e.Handle, e.GetType().Name);
    ///     }
    ///
    ///     // ★ 追加事件：同样只采集
    ///     protected override void OnObjectAppended(Database db, ObjectAppendedArgs args)
    ///     {
    ///         var ctx = OperationSessionManager.GetSession&lt;OperationContext&gt;(db, SESSION_ID);
    ///         if (ctx != null &amp;&amp; !ctx.IsUndoRedo &amp;&amp; args.AppendedObject is Entity e)
    ///             ctx.AddEntity(e.Handle, e.GetType().Name);
    ///     }
    ///
    ///     // ★ 修改事件：同一实体可能多次触发，HashSet 自动去重
    ///     protected override void OnObjectModified(Database db, ObjectModifiedArgs args)
    ///     {
    ///         var ctx = OperationSessionManager.GetSession&lt;OperationContext&gt;(db, SESSION_ID);
    ///         if (ctx != null &amp;&amp; !ctx.IsUndoRedo &amp;&amp; args.ModifiedObject is Entity e)
    ///             ctx.AddEntity(e.Handle, e.GetType().Name);
    ///     }
    ///
    ///     // ★ 命令结束：弹出会话、判根、过滤撤销/重做，统一执行业务（唯一写库点）
    ///     protected override void OnCommandEnded(Database db, CommandEndedArgs args)
    ///     {
    ///         using (var ctx = OperationSessionManager.PopSession(db, SESSION_ID) as OperationContext)
    ///         {
    ///             if (ctx == null || ctx.IsUndoRedo) return;
    ///             if (OperationSessionManager.HasSession(db, SESSION_ID)) return; // 嵌套命令
    ///
    ///             LayoutService.Process(ctx.Entities, db);
    ///             NodCache.UpdateData(db, list, "YourKey"); // 更新缓存（置脏）；命令结束时由 CacheInvalidatorFacade.Flush 统一落盘
    ///         }
    ///     }
    /// }
    /// </code>
    /// </summary>
    public abstract class ModuleEventBase
    {
        // ============================================================
        // 抽象属性
        // ============================================================

        /// <summary>模块名称，用于日志和调试</summary>
        public abstract string Name { get; }

        /// <summary>
        /// 模块匹配器，决定哪些事件属于该模块。
        /// <para><b>默认内置</b>：<see cref="AlwaysMatchMatcher"/>（恒匹配）。
        /// 业务模块<b>不覆写此属性</b>即默认走内置匹配器；需要按条件过滤时覆写，
        /// 如 <see cref="AndMatcher"/> / <see cref="OrMatcher"/>（组合）等。</para>
        /// <para>⚠️ 图层过滤<b>不要放在 Matcher 里</b>——模块级 Matcher 对所有事件都会调用
        /// （命令/删除/追加/修改/文档），按实体图层过滤只对"修改事件"有意义且删除事件读不到图层；
        /// 图层过滤应在业务处理中完成。</para>
        /// </summary>
        public virtual IModuleMatcher Matcher => AlwaysMatchMatcher.Instance;

        // ============================================================
        // 订阅的事件类型（Phase 5：按模块声明 + 管道快速路径）
        // ============================================================

        private IReadOnlyCollection<CadEventType> _subscribedEvents;

        /// <summary>
        /// 该模块关注的事件类型集合。
        /// <para>用于路由过滤（只把相关事件路由给模块）与管道快速路径
        /// （无任何模块订阅的事件类型可整段跳过）。</para>
        /// <para><b>默认实现</b>：通过反射自动检测——凡在继承链中被覆写的事件处理器
        /// 即视为订阅；子类可覆写此属性以精确控制。</para>
        /// </summary>
        public virtual IReadOnlyCollection<CadEventType> SubscribedEvents
        {
            get
            {
                if (_subscribedEvents == null)
                    _subscribedEvents = DetectSubscribedEvents();
                return _subscribedEvents;
            }
        }

        /// <summary>
        /// 反射检测：事件处理器 → 事件类型 的映射表。
        /// </summary>
        private static readonly Dictionary<string, CadEventType> EventHandlerMap =
            new Dictionary<string, CadEventType>
            {
                ["OnDocumentCreated"] = CadEventType.DocumentCreated,
                ["OnDocumentActivated"] = CadEventType.DocumentActivated,
                ["OnDocumentToBeDestroyed"] = CadEventType.DocumentToBeDestroyed,
                ["OnCommandWillStart"] = CadEventType.CommandWillStart,
                ["OnCommandEnded"] = CadEventType.CommandEnded,
                ["OnObjectOpenedForModify"] = CadEventType.ObjectOpenedForModify,
                ["OnObjectErased"] = CadEventType.ObjectErased,
                ["OnObjectAppended"] = CadEventType.ObjectAppended,
                ["OnObjectModified"] = CadEventType.ObjectModified,
                ["OnBeginSave"] = CadEventType.BeginSave,
            };

        /// <summary>
        /// 检测该模块实际订阅了哪些事件类型。
        /// <para>规则：事件处理器在继承链任意层被覆写（DeclaringType != ModuleEventBase）即视为订阅。</para>
        /// </summary>
        private IReadOnlyCollection<CadEventType> DetectSubscribedEvents()
        {
            var events = new HashSet<CadEventType>();
            foreach (var kv in EventHandlerMap)
            {
                var method = GetType().GetMethod(
                    kv.Key, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
                if (method != null && method.DeclaringType != typeof(ModuleEventBase))
                    events.Add(kv.Value);
            }
            return events.ToList();
        }

        // ============================================================
        // Order 优先级（自动从特性读取）
        // ============================================================

        private int? _cachedOrder;

        /// <summary>
        /// 模块执行优先级，数值越小越先执行。
        /// 
        /// <para><b>自动读取规则</b></para>
        /// <list type="bullet">
        ///   <item>优先从 <see cref="AutoRegisterModuleAttribute.Order"/> 读取</item>
        ///   <item>若未标注特性或特性未设置，返回默认值 0</item>
        ///   <item>子类可重写此属性以覆盖特性值</item>
        /// </list>
        /// 
        /// <para><b>推荐值</b></para>
        /// <list type="bullet">
        ///   <item>公共模块（权限、审计）：-200 ~ -100</item>
        ///   <item>业务模块：0 ~ 100（顺序不敏感）</item>
        ///   <item>收尾模块：101 ~ 200</item>
        /// </list>
        /// </summary>
        public virtual int Order
        {
            get
            {
                if (_cachedOrder == null)
                {
                    var attr = GetType().GetCustomAttribute<AutoRegisterModuleAttribute>();
                    _cachedOrder = attr?.Order ?? 0;
                }
                return _cachedOrder.Value;
            }
        }

        // ============================================================
        // 文档级事件（即时执行，与命令无关）
        // ============================================================

        /// <summary>
        /// 文档创建：图纸<b>新建或打开</b>时触发（无命令对应）。
        /// <para>用途：初始化本模块运行时数据、预热缓存。</para>
        /// </summary>
        protected virtual void OnDocumentCreated(DocumentCreatedArgs args) { }

        /// <summary>
        /// 文档激活：用户<b>切换到其他图纸</b>时触发（无命令对应）。
        /// <para>用途：刷新界面状态、切换当前图纸上下文（注意多文档隔离）。</para>
        /// </summary>
        protected virtual void OnDocumentActivated(DocumentActivatedArgs args) { }

        /// <summary>
        /// 文档销毁前：图纸<b>关闭</b>时触发（无命令对应）。
        /// <para>用途：释放本模块缓存、清理会话（建议调用 <c>OperationSessionManager.EndSession</c>）。</para>
        /// </summary>
        protected virtual void OnDocumentToBeDestroyed(DocumentToBeDestroyedArgs args) { }

        // ============================================================
        // 命令级事件（所有命令都会触发，需按 CommandName 过滤）
        // ============================================================

        /// <summary>
        /// 命令开始：<b>任意命令</b>开始时触发（如 ERASE/MOVE/PASTECLIP/ZOOM 等）。
        /// <para>业务层在此按 <c>args.GlobalCommandName</c> 命中关注命令后开启会话。</para>
        /// </summary>
        protected virtual void OnCommandWillStart(Database db, CommandWillStartArgs args) { }

        /// <summary>
        /// 命令结束：<b>任意命令</b>结束时触发。
        /// <para>业务层在此弹出会话、判根命令（<c>HasSession</c>）、按 <c>ctx.CommandName</c> 分发业务并落盘。</para>
        /// </summary>
        protected virtual void OnCommandEnded(Database db, CommandEndedArgs args) { }

        // ============================================================
        // 数据库级事件（对应具体命令，业务层按需重写）
        // ============================================================

        /// <summary>
        /// 对象打开待修改：对应 <b>修改类命令</b>（MOVE / GRIP_STRETCH / EATTEDIT / ATTEDIT / DDATTE）。
        /// <para>修改前最先触发；⚠️ 只能访问 Handle，读取属性可能抛异常。</para>
        /// </summary>
        protected virtual void OnObjectOpenedForModify(Database db, ObjectOpenedForModifyArgs args) { }

        /// <summary>
        /// 对象被删除：对应 <b>删除类命令</b>（ERASE / CUTCLIP）。
        /// <para>⚠️ 对象已被标记 Erased，只能读 Handle / GetType()，不能读 Layer 等属性。</para>
        /// </summary>
        protected virtual void OnObjectErased(Database db, ObjectErasedArgs args) { }

        /// <summary>
        /// 对象被追加：对应 <b>新增类命令</b>（PASTECLIP / DROPGEOM / COPY）。
        /// <para>⚠️ 对象属性可能未完全初始化，只能访问 Handle。</para>
        /// </summary>
        protected virtual void OnObjectAppended(Database db, ObjectAppendedArgs args) { }

        /// <summary>
        /// 对象被修改：对应 <b>修改类命令</b>（MOVE / GRIP_STRETCH / EATTEDIT / ATTEDIT / DDATTE）。
        /// <para>同一实体可能触发多次，采集需去重（<c>HashSet</c> 自动处理）。</para>
        /// </summary>
        protected virtual void OnObjectModified(Database db, ObjectModifiedArgs args) { }

        /// <summary>
        /// 保存前：对应 <b>保存操作</b>（QSAVE / SAVE / SAVEAS / 自动保存）。
        /// <para>框架已在此统一刷写脏数据到 NOD，业务层通常无需额外处理，可做保存前自检。</para>
        /// </summary>
        protected virtual void OnBeginSave(Database db, BeginSaveArgs args) { }

        // ============================================================
        // 内部调用入口
        // ============================================================

        /// <summary>
        /// 统一事件入口：框架调用此方法，内部按事件类型分发到对应的虚方法。
        /// <para><b>异常隔离</b>：任何异常被捕获并记录，不会影响管道中其他模块。</para>
        /// </summary>
        public void Handle(EventContext context)
        {
            try
            {
                switch (context.OriginalArgs)
                {
                    // 文档级
                    case DocumentCreatedArgs docArgs: OnDocumentCreated(docArgs); break;
                    case DocumentActivatedArgs docActArgs: OnDocumentActivated(docActArgs); break;
                    case DocumentToBeDestroyedArgs destroyArgs: OnDocumentToBeDestroyed(destroyArgs); break;

                    // 命令级
                    case CommandWillStartArgs cmdStartArgs: OnCommandWillStart(context.Database, cmdStartArgs); break;
                    // ★ 命令结束的业务处理可能写实体/写库，默认包裹事件抑制（按当前文档），防止触发再入事件/递归
                    case CommandEndedArgs cmdArgs:
                        using (EventSuppressor.Suppress(context.Database))
                            OnCommandEnded(context.Database, cmdArgs);
                        break;

                    // 数据库级
                    case ObjectOpenedForModifyArgs openArgs: OnObjectOpenedForModify(context.Database, openArgs); break;
                    case ObjectErasedArgs erasedArgs: OnObjectErased(context.Database, erasedArgs); break;
                    case ObjectAppendedArgs appendedArgs: OnObjectAppended(context.Database, appendedArgs); break;
                    case ObjectModifiedArgs modifiedArgs: OnObjectModified(context.Database, modifiedArgs); break;
                    case BeginSaveArgs saveArgs: OnBeginSave(context.Database, saveArgs); break;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[{Name}] 业务处理异常: {ex.Message}");
                System.Diagnostics.Debug.WriteLine($"[{Name}] StackTrace: {ex.StackTrace}");
            }
        }

        /// <summary>声明该模块是否关心图形实体（预留，当前无消费方；缓存失效中间件已改为 O(1) <c>is Entity</c> 判断）</summary>
        public virtual bool HasEntityAffinity => true;

        /// <summary>
        /// 事件抑制辅助：业务处理（尤其写实体/写库）时包裹本方法，防止触发再入事件/递归。
        /// <para>命令结束业务（<see cref="OnCommandEnded"/>）已被基类默认抑制，无需再包；
        /// 若在其他方法（如中间事件、文档事件、非命令路径）中写了实体/库，请用
        /// <c>using (SuppressEvents(db)) { ... }</c> 包裹（<paramref name="db"/> 为业务作用的目标图纸）。</para>
        /// </summary>
        /// <param name="db">业务作用的目标图纸（按文档隔离抑制，不影响其他图纸）</param>
        protected static IDisposable SuppressEvents(Database db) => EventSuppressor.Suppress(db);
    }
}