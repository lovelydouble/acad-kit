using Autodesk.AutoCAD.DatabaseServices;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using AcadKit.Core;
using AcadKit.Events;

namespace AcadKit.Pipeline
{
    /// <summary>
    /// 强制约束版命令模块基类：把"采集 + 命令结束统一处理"从约定变为结构强制。
    ///
    /// <para><b>为什么需要</b></para>
    /// 普通 <see cref="ModuleEventBase"/> 的生命周期方法可自由重写，仅靠约定保证
    /// "中间事件只采集、命令结束才处理、NOD 在命令撤销步内同步刷写"。
    /// 本基类通过 <c>sealed override</c> 接管生命周期，子类无法绕过：
    /// <list type="number">
    ///   <item>命令开始：命中 <see cref="TargetCommands"/> 才开启会话（SESSION_ID 自动按类型唯一）</item>
    ///   <item>中间事件：只允许 O(1) 采集，统一处理 IsSuppressed/IsUndoRedo/根命令判定</item>
    ///   <item>命令结束：判根后调用 <see cref="OnCommandEndedEvent"/>，随后 <b>强制同步 Flush</b>
    ///     —— NOD 写入落在命令撤销步内，结构上保证撤销/重做一致性</item>
    /// </list>
    ///
    /// <para><b>子类只需实现</b></para>
    /// <list type="bullet">
    ///   <item><see cref="TargetCommands"/>：关注的命令集合</item>
    ///   <item><see cref="OnCommandEndedEvent"/>：命令结束的统一业务处理（唯一允许写库/写 NOD 的点）</item>
    ///   <item>可选 <see cref="TargetEntities"/>（共享默认）及按事件细分的
    ///     <see cref="TargetEntitiesOnObjectOpenedForModify"/> / <see cref="TargetEntitiesOnObjectErased"/> /
    ///     <see cref="TargetEntitiesOnObjectAppended"/> / <see cref="TargetEntitiesOnObjectModified"/>
    ///     （<b>建议按事件限定实体类型</b>，否则采集该事件下所有实体）、
    ///     <see cref="OnCommandWillStartEvent"/> / <see cref="OnObjectOpenedForModifyEvent"/> /
    ///     <see cref="OnObjectErasedEvent"/> / <see cref="OnObjectAppendedEvent"/> /
    ///     <see cref="OnObjectModifiedEvent"/>：按需扩展</item>
    /// </list>
    ///
    /// <para><b>命令 ↔ 事件 对照（业务层据此决定要声明哪些 TargetEntities / 覆写哪些扩展点）</b></para>
    /// <list type="bullet">
    ///   <item><b>删除（ERASE / Del）</b>：CommandWillStart → <see cref="OnObjectErased"/> → CommandEnded；
    ///     设置 <see cref="TargetEntitiesOnObjectErased"/>，业务在 <see cref="OnCommandEndedEvent"/> 处理；
    ///     ⚠️ 删除事件中对象已 Erased，只能读 Handle，不能读 Layer 等属性</item>
    ///   <item><b>移动 / 夹点拉伸（MOVE / GRIP_STRETCH）</b>：CommandWillStart →
    ///     <see cref="OnObjectOpenedForModify"/> → <see cref="OnObjectModified"/> → CommandEnded；
    ///     设置 <see cref="TargetEntitiesOnObjectModified"/>（基类 HashSet 自动去重多次修改）</item>
    ///   <item><b>粘贴 / 拖放（PASTECLIP / DROPGEOM）</b>：CommandWillStart →
    ///     <see cref="OnObjectAppended"/> → CommandEnded；设置 <see cref="TargetEntitiesOnObjectAppended"/></item>
    ///   <item><b>复制（COPY）</b>：→ <see cref="OnObjectAppended"/> → CommandEnded</item>
    ///   <item><b>剪切（CUTCLIP）</b>：→ <see cref="OnObjectErased"/> → CommandEnded</item>
    ///   <item><b>属性编辑（EATTEDIT / ATTEDIT / DDATTE）</b>：→
    ///     <see cref="OnObjectOpenedForModify"/> → <see cref="OnObjectModified"/> → CommandEnded</item>
    ///   <item><b>撤销 / 重做（U / UNDO / REDO / OOPS）</b>：由基类 <c>IsUndoRedo</c> 统一过滤，业务层无需处理</item>
    ///   <item><b>保存（QSAVE / SAVE / 自动保存）</b>：触发 <see cref="ModuleEventBase.OnBeginSave(Database, BeginSaveArgs)"/>，框架已统一刷写 NOD</item>
    /// </list>
    ///
    /// <para><b>一般开发流程</b></para>
    /// <list type="number">
    ///   <item>声明 <see cref="TargetCommands"/>（关注的命令）</item>
    ///   <item>按命令对应的事件，设置对应的 <c>TargetEntitiesOnObjectXxx</c>（空 = 该事件不采集）</item>
    ///   <item>在 <see cref="OnCommandEndedEvent"/> 按 <c>ctx.CommandName</c> 分发业务
    ///     （落盘由基类 finally 中的 <c>CacheInvalidatorFacade.Flush</c> 强制同步完成）</item>
    /// </list>
    ///
    /// <para><b>健壮性保证</b></para>
    /// <list type="bullet">
    ///   <item><b>实体类型过滤</b>：每个中间事件按各自 <c>TargetEntitiesOnObjectXxx</c> 过滤实体，
    ///     支持各事件关注不同实体类型（如 Appended 只采 BlockReference、Erased 采 BlockReference+Polyline）</item>
    ///   <item><b>撤销/重做过滤</b>：<c>IsUndoRedo</c> 的命令（UNDO/U/REDO 等）不进入处理，
    ///     与采集端过滤一致，防止在撤销时用脏数据覆写 NOD</item>
    ///   <item><b>残留会话清理</b>：本基类只订阅 WillStart/Ended，命令取消时不会收到 Ended，会话栈可能残留；
    ///     下次命中命令开始时先弹净残留再开新会话。框架层深度已由 Cancelled/Failed 对称递减，二者互不依赖</item>
    ///   <item><b>预加载扩展点</b>：<see cref="OnCommandWillStartEvent"/> 在会话启动后调用，
    ///     允许模块预热缓存/准备数据（如 LDEvent 在命令开始时 GetList）</item>
    /// </list>
    ///
    /// <para><b>注意</b></para>
    /// <list type="bullet">
    ///   <item>中间事件的扩展点中<b>禁止写库/写 NOD</b>，只允许轻量采集；真正的业务处理放在 <see cref="OnCommandEndedEvent"/>。</item>
    ///   <item><b>事件处理器内禁止 <c>SendStringToExecute</c></b>：新命令异步排队，会在事件抑制作用域<b>结束后</b>
    ///     才执行 → 不被抑制、独立撤销步，且可能形成"发命令→改实体→触发事件→再发命令"的无限递归。</item>
    /// </list>
    /// </summary>
    public abstract class SimpleModuleEventBase : ModuleEventBase
    {
        /// <summary>
        /// 会话 ID：自动按模块类型生成，消除跨模块 SESSION_ID 冲突。
        /// </summary>
        private readonly string _sessionId;

        /// <summary>
        /// 构造函数：会话 ID 按模块类型自动生成。
        /// </summary>
        protected SimpleModuleEventBase()
        {
            _sessionId = GetType().FullName;
        }

        // ============================================================
        // 匹配器：命令感知（Phase 5 路由层过滤）
        // ============================================================

        private IModuleMatcher _matcher;

        /// <summary>
        /// 命令感知匹配器：在路由层对<b>命令事件</b>按 <see cref="TargetCommands"/> 门控，
        /// 非目标命令（如 ZOOM/LINE）不进入 <see cref="ModuleEventBase.Handle"/>，避免无谓的内部过滤。
        /// <para><b>对象事件/文档事件恒匹配</b>（true）——实体类型过滤仍由基类内部
        /// <see cref="TryMatchTargetEntity"/> / 会话判定完成，本匹配器不改变对象事件语义。</para>
        /// </summary>
        public override IModuleMatcher Matcher
        {
            get
            {
                if (_matcher == null)
                    _matcher = new TargetCommandMatcher(TargetCommands);
                return _matcher;
            }
        }

        /// <summary>
        /// 命令感知匹配器实现：仅对命令事件按 <see cref="TargetCommands"/> 过滤，其余事件恒匹配。
        /// <para>惰性构建并缓存目标命令集合（避免构造期访问抽象属性）。</para>
        /// </summary>
        private sealed class TargetCommandMatcher : ModuleMatcherBase
        {
            private readonly IReadOnlyCollection<string> _targetCommands;

            public TargetCommandMatcher(IReadOnlyCollection<string> targetCommands)
                => _targetCommands = targetCommands;

            public override bool IsMatch(EventContext context)
            {
                if (context.OriginalArgs is CommandWillStartArgs ws)
                    return _targetCommands.Contains(ws.GlobalCommandName);
                if (context.OriginalArgs is CommandEndedArgs ce)
                    return _targetCommands.Contains(ce.GlobalCommandName);
                return true;
            }
        }

        // ============================================================
        // 配置声明（子类必须/可选实现）
        // ============================================================

        /// <summary>
        /// 关注的命令集合（命中才开启会话/处理）。
        /// </summary>
        public abstract IReadOnlyCollection<string> TargetCommands { get; }

        /// <summary>
        /// 共享的采集实体类型集合（四个中间事件共同的默认值；默认空 = 不采集）。
        /// <para><b>声明式配置</b>：返回要采集的实体类型集合，无需逐个写条件判断。</para>
        /// <para><b>匹配规则</b>：优先精确类型匹配，其次按 <see cref="Type.IsInstanceOfType(object)"/> 匹配基类；
        /// 命中时记录的 TypeName 为<b>声明类型的名称</b>（子类命中也记录基类名，保证业务侧判断稳定）。</para>
        /// <para><b>性能建议</b>：用静态字段缓存集合，避免每次事件访问时分配。</para>
        /// <para>简单场景可只覆写此属性；需<b>按事件区分</b>时覆写
        /// <see cref="TargetEntitiesOnObjectOpenedForModify"/> / <see cref="TargetEntitiesOnObjectErased"/> /
        /// <see cref="TargetEntitiesOnObjectAppended"/> / <see cref="TargetEntitiesOnObjectModified"/>。</para>
        /// </summary>
        protected virtual IReadOnlyCollection<Type> TargetEntities => Array.Empty<Type>();

        /// <summary>
        /// 打开修改前事件采集的实体类型集合（默认取 <see cref="TargetEntities"/>）。
        /// <para>对应<b>修改类命令</b>（MOVE / GRIP_STRETCH / EATTEDIT / ATTEDIT / DDATTE）；
        /// 非空才订阅该事件。</para>
        /// </summary>
        protected virtual IReadOnlyCollection<Type> TargetEntitiesOnObjectOpenedForModify => TargetEntities;

        /// <summary>
        /// 删除事件采集的实体类型集合（默认取 <see cref="TargetEntities"/>）。
        /// <para>对应<b>删除类命令</b>（ERASE / CUTCLIP）；非空才订阅该事件。
        /// ⚠️ 删除时对象已 Erased，只能读 Handle，不能读 Layer。</para>
        /// </summary>
        protected virtual IReadOnlyCollection<Type> TargetEntitiesOnObjectErased => TargetEntities;

        /// <summary>
        /// 追加事件采集的实体类型集合（默认取 <see cref="TargetEntities"/>）。
        /// <para>对应<b>新增类命令</b>（PASTECLIP / DROPGEOM / COPY）；非空才订阅该事件。</para>
        /// </summary>
        protected virtual IReadOnlyCollection<Type> TargetEntitiesOnObjectAppended => TargetEntities;

        /// <summary>
        /// 修改事件采集的实体类型集合（默认取 <see cref="TargetEntities"/>）。
        /// <para>对应<b>修改类命令</b>（MOVE / GRIP_STRETCH / EATTEDIT / ATTEDIT / DDATTE）；
        /// 非空才订阅该事件。同一实体可能多次触发，基类 HashSet 自动去重。</para>
        /// </summary>
        protected virtual IReadOnlyCollection<Type> TargetEntitiesOnObjectModified => TargetEntities;

        // ============================================================
        // 订阅的事件类型（Phase 5）
        // 命令生命周期恒订阅；对象事件按 TargetEntitiesOnXxx 是否非空订阅；
        // 文档级事件按子类是否覆写对应处理器订阅
        // ============================================================

        private IReadOnlyCollection<CadEventType> _subscribedEvents;

        /// <summary>
        /// 该模块关注的事件类型集合（精确计算）。
        /// <para>命令开始/结束恒订阅（生命周期必需）；对象事件仅当对应
        /// <c>TargetEntitiesOnObjectXxx</c> 非空才订阅；文档级事件按子类是否覆写处理器订阅。</para>
        /// </summary>
        public override IReadOnlyCollection<CadEventType> SubscribedEvents
        {
            get
            {
                if (_subscribedEvents == null)
                    _subscribedEvents = ComputeSubscribedEvents();
                return _subscribedEvents;
            }
        }

        /// <summary>
        /// 计算订阅的事件类型集合。
        /// </summary>
        private IReadOnlyCollection<CadEventType> ComputeSubscribedEvents()
        {
            var set = new HashSet<CadEventType>
            {
                // 命令生命周期必需
                CadEventType.CommandWillStart,
                CadEventType.CommandEnded,
            };

            // 对象事件：仅当对应采集类型集合非空才订阅
            if (TargetEntitiesOnObjectOpenedForModify.Count > 0) set.Add(CadEventType.ObjectOpenedForModify);
            if (TargetEntitiesOnObjectErased.Count > 0) set.Add(CadEventType.ObjectErased);
            if (TargetEntitiesOnObjectAppended.Count > 0) set.Add(CadEventType.ObjectAppended);
            if (TargetEntitiesOnObjectModified.Count > 0) set.Add(CadEventType.ObjectModified);

            // 文档级事件：若子类覆写了对应处理器则订阅
            AddIfOverridden(set, "OnDocumentCreated", CadEventType.DocumentCreated);
            AddIfOverridden(set, "OnDocumentActivated", CadEventType.DocumentActivated);
            AddIfOverridden(set, "OnDocumentToBeDestroyed", CadEventType.DocumentToBeDestroyed);
            AddIfOverridden(set, "OnBeginSave", CadEventType.BeginSave);

            return set.ToList();
        }

        /// <summary>
        /// 若子类在继承链中覆写了指定事件处理器，则把对应事件类型加入订阅集合。
        /// </summary>
        private void AddIfOverridden(HashSet<CadEventType> set, string handlerName, CadEventType eventType)
        {
            var method = GetType().GetMethod(
                handlerName, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (method != null && method.DeclaringType != typeof(ModuleEventBase))
                set.Add(eventType);
        }

        // ============================================================
        // OnXxxEvent 事件扩展点（按 AutoCAD 触发顺序排列）
        // 命令开始 → 打开待修改 → 删除 → 追加 → 修改 → 命令结束
        // ============================================================

        /// <summary>
        /// 命令开始事件：命令会话已启动后的扩展点（用于预热缓存/准备数据；禁止写库）。
        /// <para>对应<b>任意命令</b>（仅 <see cref="TargetCommands"/> 命中的命令回调）；
        /// 命令开始、采集会话已建立后触发，模块可在此做轻量准备工作。</para>
        /// </summary>
        protected virtual void OnCommandWillStartEvent(Database db, CommandWillStartArgs args) { }

        /// <summary>
        /// 打开修改前事件采集扩展点（仅采集，禁止写库）。
        /// <para>对应<b>修改类命令</b>（MOVE / GRIP_STRETCH / EATTEDIT / ATTEDIT / DDATTE）。
        /// <paramref name="identity"/> 为本实体对应的标识，可设置
        /// <see cref="EntityIdentity.BusinessData"/> 记录单个 Handle 的业务数据；
        /// 也可设置 <see cref="OperationContext.IntegratedBusinessData"/> 记录跨实体综合数据。</para>
        /// </summary>
        protected virtual void OnObjectOpenedForModifyEvent(OperationContext ctx, Entity entity, EntityIdentity identity) { }

        /// <summary>
        /// 删除事件采集扩展点（仅采集，禁止写库）。
        /// <para>对应<b>删除类命令</b>（ERASE / CUTCLIP）。⚠️ 对象已 Erased，只能读 Handle/GetType()。
        /// <paramref name="identity"/> 为本实体对应的标识，可设置
        /// <see cref="EntityIdentity.BusinessData"/> 记录单个 Handle 的业务数据；
        /// 也可设置 <see cref="OperationContext.IntegratedBusinessData"/> 记录跨实体综合数据。</para>
        /// </summary>
        protected virtual void OnObjectErasedEvent(OperationContext ctx, Entity entity, EntityIdentity identity) { }

        /// <summary>
        /// 追加事件采集扩展点（仅采集，禁止写库）。
        /// <para>对应<b>新增类命令</b>（PASTECLIP / DROPGEOM / COPY）。
        /// <paramref name="identity"/> 为本实体对应的标识，可设置
        /// <see cref="EntityIdentity.BusinessData"/> 记录单个 Handle 的业务数据；
        /// 也可设置 <see cref="OperationContext.IntegratedBusinessData"/> 记录跨实体综合数据。</para>
        /// </summary>
        protected virtual void OnObjectAppendedEvent(OperationContext ctx, Entity entity, EntityIdentity identity) { }

        /// <summary>
        /// 修改事件采集扩展点（仅采集，禁止写库）。
        /// <para>对应<b>修改类命令</b>（MOVE / GRIP_STRETCH / EATTEDIT / ATTEDIT / DDATTE）；
        /// 同一实体可能多次触发。
        /// <paramref name="identity"/> 为本实体对应的标识，可设置
        /// <see cref="EntityIdentity.BusinessData"/> 记录单个 Handle 的业务数据；
        /// 也可设置 <see cref="OperationContext.IntegratedBusinessData"/> 记录跨实体综合数据。</para>
        /// </summary>
        protected virtual void OnObjectModifiedEvent(OperationContext ctx, Entity entity, EntityIdentity identity) { }

        /// <summary>
        /// 命令结束事件：命令统一业务处理入口（在命令撤销步内执行）。
        /// <para>对应<b>任意命令</b>（仅 <see cref="TargetCommands"/> 命中的命令回调，可按
        /// <c>ctx.CommandName</c> 分发到不同业务方法）。唯一允许写库/写 NOD 的点；
        /// 基类会在 finally 中强制同步刷写，确保撤销一致性。</para>
        /// </summary>
        protected abstract void OnCommandEndedEvent(Database db, OperationContext ctx);

        // ============================================================
        // 基类强制接管生命周期（sealed，子类不可覆盖）
        // 同样按 AutoCAD 触发顺序排列
        // ============================================================

        /// <summary>
        /// 命令开始：命中 TargetCommands 才开启会话，并先清理上次取消残留的会话。
        /// <para>由基类强制接管，子类不可覆盖；会话启动后调用 <see cref="OnCommandWillStartEvent"/>。</para>
        /// </summary>
        protected sealed override void OnCommandWillStart(Database db, CommandWillStartArgs args)
        {
            if (!TargetCommands.Contains(args.GlobalCommandName)) return;

            // ★ 残留会话清理：本基类只订阅 WillStart/Ended，取消时收不到 Ended，会话栈可能残留；
            //   下次命中命令开始时先弹净，避免 OnCommandEnded 被误判为嵌套而跳过业务处理。
            //   注意：同模块采集命令不支持嵌套（嵌套时外层会话会被清理）。
            //   框架层的 OperationScope/深度已由 Cancelled/Failed 对称递减，与此处模块会话栈相互独立。
            
            while (OperationSessionManager.HasSession(db, _sessionId))
            {
                var stale = OperationSessionManager.PopSession(db, _sessionId) as IDisposable;
                stale?.Dispose();
            }

            OperationSessionManager.StartSession(db, _sessionId,
                new OperationContext { CommandName = args.GlobalCommandName });

            // ★ 会话启动后的扩展点：允许模块预热缓存/准备数据（如 LDEvent 命令开始时 GetList）
            OnCommandWillStartEvent(db, args);
        }

        /// <summary>
        /// 打开修改前事件：采集命中 <see cref="TargetEntitiesOnObjectOpenedForModify"/> 的实体。
        /// <para>由基类强制接管，子类不可覆盖；采集后调用 <see cref="OnObjectOpenedForModifyEvent"/>。</para>
        /// </summary>
        protected sealed override void OnObjectOpenedForModify(Database db, ObjectOpenedForModifyArgs args)
        {
            var ctx = GetActiveSession(db);
            if (ctx == null || !(args.DBObject is Entity e)) return;
            if (!TryMatchTargetEntity(TargetEntitiesOnObjectOpenedForModify, e, out var typeName)) return;
            var identity = ctx.AddEntity(e.Handle, typeName);
            // ★ 默认抑制扩展点内可能出现的实体写操作引发的再入事件（防递归）
            using (EventSuppressor.Suppress(db))
                OnObjectOpenedForModifyEvent(ctx, e, identity);
        }

        /// <summary>
        /// 删除事件：采集命中 <see cref="TargetEntitiesOnObjectErased"/> 的实体。
        /// <para>由基类强制接管，子类不可覆盖；采集后调用 <see cref="OnObjectErasedEvent"/>。</para>
        /// </summary>
        protected sealed override void OnObjectErased(Database db, ObjectErasedArgs args)
        {
            var ctx = GetActiveSession(db);
            if (ctx == null || !(args.ErasedObject is Entity e)) return;
            if (!TryMatchTargetEntity(TargetEntitiesOnObjectErased, e, out var typeName)) return;
            var identity = ctx.AddEntity(e.Handle, typeName);
            // ★ 默认抑制扩展点内可能出现的实体写操作引发的再入事件（防递归）
            using (EventSuppressor.Suppress(db))
                OnObjectErasedEvent(ctx, e, identity);
        }

        /// <summary>
        /// 追加事件：采集命中 <see cref="TargetEntitiesOnObjectAppended"/> 的实体。
        /// <para>由基类强制接管，子类不可覆盖；采集后调用 <see cref="OnObjectAppendedEvent"/>。</para>
        /// </summary>
        protected sealed override void OnObjectAppended(Database db, ObjectAppendedArgs args)
        {
            var ctx = GetActiveSession(db);
            if (ctx == null || !(args.AppendedObject is Entity e)) return;
            if (!TryMatchTargetEntity(TargetEntitiesOnObjectAppended, e, out var typeName)) return;
            var identity = ctx.AddEntity(e.Handle, typeName);
            // ★ 默认抑制扩展点内可能出现的实体写操作引发的再入事件（防递归）
            using (EventSuppressor.Suppress(db))
                OnObjectAppendedEvent(ctx, e, identity);
        }

        /// <summary>
        /// 修改事件：采集命中 <see cref="TargetEntitiesOnObjectModified"/> 的实体。
        /// <para>由基类强制接管，子类不可覆盖；采集后调用 <see cref="OnObjectModifiedEvent"/>。</para>
        /// </summary>
        protected sealed override void OnObjectModified(Database db, ObjectModifiedArgs args)
        {
            var ctx = GetActiveSession(db);
            if (ctx == null || !(args.ModifiedObject is Entity e)) return;
            if (!TryMatchTargetEntity(TargetEntitiesOnObjectModified, e, out var typeName)) return;
            var identity = ctx.AddEntity(e.Handle, typeName);
            // ★ 默认抑制扩展点内可能出现的实体写操作引发的再入事件（防递归）
            using (EventSuppressor.Suppress(db))
                OnObjectModifiedEvent(ctx, e, identity);
        }

        /// <summary>
        /// 命令结束：弹出会话，撤销/重做过滤、根命令判定后调用 <see cref="OnCommandEndedEvent"/>，
        /// 并在 finally 中强制同步刷写 NOD。
        /// <para>由基类强制接管，子类不可覆盖。</para>
        /// </summary>
        protected sealed override void OnCommandEnded(Database db, CommandEndedArgs args)
        {
            if (!TargetCommands.Contains(args.GlobalCommandName)) return;

            using (var ctx = OperationSessionManager.PopSession(db, _sessionId) as OperationContext)
            {
                // ★ 与采集端一致：撤销/重做类命令（UNDO/U/REDO/OOPS）不进入处理，
                //   防止在撤销时用脏数据覆写 NOD
                if (ctx == null || ctx.IsUndoRedo) return;
                if (OperationSessionManager.HasSession(db, _sessionId)) return; // 嵌套命令

                try
                {
                    OnCommandEndedEvent(db, ctx);   // 业务处理（命令撤销步内）
                }
                finally
                {
                    // ★ 强制同步刷写：确保 NOD 写入落在同一撤销步，撤销/重做一致
                    CacheInvalidatorFacade.Flush(db);
                }
            }
        }

        // ============================================================
        // 内部辅助
        // ============================================================

        /// <summary>
        /// 获取当前活动会话（已统一处理 IsSuppressed / 无会话 / 撤销重做过滤）。
        /// </summary>
        private OperationContext GetActiveSession(Database db)
        {
            if (EventSuppressor.IsSuppressed(db)) return null;
            var ctx = OperationSessionManager.GetSession<OperationContext>(db, _sessionId);
            if (ctx == null || ctx.IsUndoRedo) return null;
            return ctx;
        }

        /// <summary>
        /// 匹配实体是否属于目标类型集合；命中时输出用于记录的 TypeName。
        /// <para>优先精确类型匹配；其次按 <see cref="Type.IsInstanceOfType(object)"/> 匹配基类，
        /// 子类命中也记录声明类型名（保证业务侧 TypeName 判断稳定，如始终为 "BlockReference"/"Polyline"）。</para>
        /// </summary>
        private static bool TryMatchTargetEntity(IReadOnlyCollection<Type> targets, Entity entity, out string typeName)
        {
            typeName = null;
            if (targets == null || targets.Count == 0) return false;

            var actualType = entity.GetType();
            if (targets.Contains(actualType)) { typeName = actualType.Name; return true; }

            foreach (var t in targets)
            {
                if (t.IsInstanceOfType(entity)) { typeName = t.Name; return true; }
            }
            return false;
        }
    }
}
