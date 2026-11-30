using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Security;
using System.Threading;
using AcadKit.Bootstrapper;
using AcadKit.Core;
using AcadKit.Events;
using AcadKit.Pipeline;

namespace AcadKit.Middlewares
{
    /// <summary>
    /// 缓存失效中间件（管道第三个中间件，注册于操作作用域、性能监控之后）。
    /// 
    /// <para><b>核心职责</b></para>
    /// <list type="bullet">
    ///   <item>监听图形实体变更事件（删除、追加、修改）</item>
    ///   <item>监听命令生命周期（开始/结束），实现命令级状态隔离</item>
    ///   <item>实体变更统一标记待失效，pending 集合 + <see cref="Application.Idle"/> 批量冲刷（真正的风暴削减）</item>
    ///   <item>过滤 <see cref="Xrecord"/> 自身修改，防止死循环</item>
    /// </list>
    ///
    /// <para><b>优化说明（v3）</b></para>
    /// <list type="bullet">
    ///   <item>命令上下文按 Database 隔离，消除嵌套命令和多文档污染</item>
    ///   <item>实体变更判定已简化为 O(1)（<c>is Entity</c>），不再需要计数/决策缓存/批量阈值；
    ///     原 BATCH_THRESHOLD 机制保护的是 v1 的昂贵匹配（图层前缀 + 模块匹配器），v2 简化后已无摊销对象</item>
    /// </list>
    /// </summary>
    public class CacheInvalidationMiddleware : IEventMiddleware
    {
        /// <summary>功能型中间件：恒启用。</summary>
        public bool Enabled => true;

        /// <summary>关注的事件类型：命令生命周期 + 删除/追加/修改（缓存失效与撤销处理必需）。</summary>
        public IReadOnlyCollection<CadEventType> HandledEventTypes { get; } =
            new[]
            {
                CadEventType.CommandWillStart,
                CadEventType.CommandEnded,
                CadEventType.CommandCancelled,
                CadEventType.CommandFailed,
                CadEventType.ObjectErased,
                CadEventType.ObjectAppended,
                CadEventType.ObjectModified,
            };

        // ============================================================
        // 命令上下文（按 Database 隔离）
        // ============================================================
        private class CommandContext
        {
            /// <summary>命令嵌套深度（0 表示根命令外）</summary>
            public int NestingDepth;
        }

        // 每个 Database 独立的命令上下文
        private static readonly ConcurrentDictionary<Database, CommandContext> _commandContexts
            = new ConcurrentDictionary<Database, CommandContext>();

        // ============================================================
        // 全局批量失效状态
        // ============================================================
        private static readonly HashSet<Database> _pendingInvalidation = new HashSet<Database>();
        private static readonly object _pendingLock = new object();
        private static bool _idleHooked = false;

        // ============================================================
        // 中间件入口
        // ============================================================
        public void Invoke(EventContext context, Action<EventContext> next)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            if (next == null) throw new ArgumentNullException(nameof(next));

            var db = context.Database;
            if (!IsDatabaseValid(db))
            {
                next(context);
                return;
            }

            // ---- 1. 处理命令开始事件 ----
            if (context.OriginalArgs is CommandWillStartArgs cmdStartArgs)
            {
                HandleCommandWillStart(db, cmdStartArgs);
                next(context);
                return;
            }

            // ---- 2. 处理命令结束事件 ----
            if (context.OriginalArgs is CommandEndedArgs cmdEndArgs)
            {
                HandleCommandEnded(db, cmdEndArgs);
                next(context);
                return;
            }

            // ---- 2b. 处理命令取消/失败事件（Esc 取消不触发 CommandEnded） ----
            if (context.OriginalArgs is CommandAbortedArgs cmdAbortArgs)
            {
                HandleCommandAborted(db, cmdAbortArgs);
                next(context);
                return;
            }

            // ---- 3. 处理对象修改事件（删除/追加/修改） ----
            DBObject modifiedObject = null;
            if (context.OriginalArgs is ObjectErasedArgs erasedArgs)
                modifiedObject = erasedArgs.ErasedObject;
            else if (context.OriginalArgs is ObjectAppendedArgs appendedArgs)
                modifiedObject = appendedArgs.AppendedObject;
            else if (context.OriginalArgs is ObjectModifiedArgs modifiedArgs)
                modifiedObject = modifiedArgs.ModifiedObject;

            // 廉价判断先行：仅实体（天然排除 Xrecord，Xrecord 不是 Entity）才可能触发缓存失效；
            // 再做原生有效性校验（ObjectId/IsErased），防止访问失效对象。
            if (modifiedObject == null || !(modifiedObject is Entity) || !IsDBObjectValid(modifiedObject))
            {
                next(context);
                return;
            }

            // 简化：任何有效实体变更都可能影响 NOD 缓存（保守失效），统一标记待失效。
            // 真正的风暴削减由 MarkPendingInvalidation 的 pending 集合 + Application.Idle 批量冲刷承担；
            // 不再需要计数/决策缓存/批量阈值（匹配已简化为 O(1)，无昂贵工作可摊销）。
            MarkPendingInvalidation(db);
            context.Items["CacheInvalidationPending"] = true;

            next(context);
        }

        // ============================================================
        // 命令生命周期处理
        // ============================================================
        private void HandleCommandWillStart(Database db, CommandWillStartArgs args)
        {
            var cmdCtx = _commandContexts.GetOrAdd(db, _ => new CommandContext());
            lock (cmdCtx)
            {
                // ★ 仅根命令做孤儿兜底清理：同步嵌套（ed.Command）与透明命令（'.ZOOM）
                //   同样会触发 CommandWillStart，无条件清零会抹掉外层合法深度，使内层结束即被
                //   判为 isRoot → 缓存提前冲刷、命令上下文被移除（AutoCAD 2022 实机确认）。
                //   孤儿来源已由 CommandCancelled/CommandFailed 订阅对称递减覆盖。
                if (cmdCtx.NestingDepth > 0 && !OperationContext.IsNestedCommandStart())
                    cmdCtx.NestingDepth = 0;
                cmdCtx.NestingDepth++;
            }
            if (FrameworkLogger.VerboseEnabled)
                FrameworkLogger.Verbose($"[CacheInvalidation] Command start: {args.GlobalCommandName}, depth={cmdCtx.NestingDepth}");
        }

        private void HandleCommandEnded(Database db, CommandEndedArgs args)
        {
            // ★ 撤销/重做命令：无条件失效缓存（此刻数据库已完成撤销/重做），不依赖命令嵌套深度。
            //   实机实测异常命令仍触发 CommandEnded；真正的孤儿只来自 Esc 取消，现由
            //   CommandCancelled 订阅对称递减。此处继续无条件执行（幂等），保证撤销后
            //   CacheManager/RuntimeCache 一定失效并回读 NOD。
            //   命令名判定统一走 OperationContext.IsUndoRedoCommand，本地化别名可通过
            //   OperationContext.RegisterUndoRedoCommand 注册，避免与模块层硬编码列表漂移。
            string cmd = args.GlobalCommandName;
            bool isUndo = OperationContext.IsUndoRedoCommand(cmd);
            if (isUndo)
            {
                try
                {
                    // 丢弃待写入脏数据 + 使 CacheManager 条目失效（下次 NodCache 读取从 NOD 重载）
                    // + 清空 RuntimeCache（强制从已回滚的 NOD 完整重载模型）
                    CacheInvalidatorFacade.DiscardPendingChanges(db);
                    CacheInvalidatorFacade.Invalidate(db);
                    try { RuntimeCacheManager.CleanupDocument(db); } catch { }
                    if (FrameworkLogger.VerboseEnabled)
                        FrameworkLogger.Verbose($"[CacheInvalidation] 撤销/重做命令: {cmd}，已失效缓存");
                }
                catch (Exception ex)
                {
                    FrameworkLogger.Log($"[CacheInvalidation] Undo/Redo 处理异常: {ex.Message}");
                }
            }

            if (!_commandContexts.TryGetValue(db, out var cmdCtx))
                return;

            bool isRoot = false;
            lock (cmdCtx)
            {
                cmdCtx.NestingDepth--;
                if (cmdCtx.NestingDepth <= 0)
                {
                    isRoot = true;
                    cmdCtx.NestingDepth = 0;
                }
            }

            // 仅在根命令结束时刷新待失效缓存并清理上下文
            if (isRoot)
            {
                try
                {
                    // 刷新所有待失效数据库
                    FlushPendingInvalidation();
                }
                catch (Exception ex)
                {
                    FrameworkLogger.Log($"[CacheInvalidation] 批量失效异常: {ex.Message}");
                }

                // ★ 移除命令上下文（释放内存）
                _commandContexts.TryRemove(db, out _);
            }
        }

        /// <summary>
        /// 命令取消/失败：与 <see cref="HandleCommandEnded"/> 对称递减深度。
        /// <para>Esc 取消只触发 CommandCancelled、不触发 CommandEnded，若不处理会永久残留深度，
        /// 导致后续根命令的 isRoot 永远为 false。若 Ended 已先归零，本方法幂等跳过。</para>
        /// </summary>
        private void HandleCommandAborted(Database db, CommandAbortedArgs args)
        {
            if (!_commandContexts.TryGetValue(db, out var cmdCtx))
                return;

            bool isRoot = false;
            lock (cmdCtx)
            {
                if (cmdCtx.NestingDepth <= 0) return; // 幂等：Ended/Failed 可能已经处理过
                cmdCtx.NestingDepth--;
                if (cmdCtx.NestingDepth <= 0)
                {
                    isRoot = true;
                    cmdCtx.NestingDepth = 0;
                }
            }

            if (!isRoot) return;

            // 命令已终止：冲刷待失效集合（取消后的实体变更通常已回滚，保守失效成本低），
            // 并移除命令上下文，避免 Database 滞留在静态集合中无法 GC。
            try { FlushPendingInvalidation(); }
            catch (Exception ex)
            {
                FrameworkLogger.Log($"[CacheInvalidation] 取消命令失效异常: {ex.Message}");
            }
            _commandContexts.TryRemove(db, out _);

            if (FrameworkLogger.VerboseEnabled)
                FrameworkLogger.Verbose($"[CacheInvalidation] Command aborted: {args.GlobalCommandName}, context removed");
        }

        // ============================================================
        // 批量失效机制
        // ============================================================
        private static void MarkPendingInvalidation(Database db)
        {
            if (db == null || db.IsDisposed) return;

            lock (_pendingLock)
            {
                _pendingInvalidation.Add(db);
                if (!_idleHooked)
                {
                    _idleHooked = true;
                    Application.Idle += OnIdleFlushPending;
                }
            }
        }

        private static void OnIdleFlushPending(object sender, EventArgs e)
        {
            FlushPendingInvalidation();
        }

        private static void FlushPendingInvalidation()
        {
            List<Database> dbsToInvalidate;
            lock (_pendingLock)
            {
                if (_pendingInvalidation.Count == 0) return;

                dbsToInvalidate = _pendingInvalidation.ToList();
                _pendingInvalidation.Clear();

                if (_idleHooked)
                {
                    _idleHooked = false;
                    Application.Idle -= OnIdleFlushPending;
                }
            }

            if (FrameworkLogger.LogEnabled)
                FrameworkLogger.Log($"[CacheInvalidation] 批量失效: {dbsToInvalidate.Count} 个图纸");

            foreach (var db in dbsToInvalidate)
            {
                try
                {
                    if (db != null && !db.IsDisposed)
                    {
                        CacheInvalidatorFacade.Invalidate(db);
                    }
                }
                catch (Exception ex)
                {
                    FrameworkLogger.Log($"[CacheInvalidation] 批量失效失败: {ex.Message}");
                }
            }
        }

        // ============================================================
        // 生命周期清理（由 Bootstrapper 在文档销毁 / Terminate 时调用）
        // ============================================================

        /// <summary>
        /// 移除指定文档在本中间件静态集合中残留的条目。
        /// <para>原实现只在 CommandEnded(isRoot) 时移除 commandContexts；若命令被取消导致
        /// CommandEnded 未触发，Database 会永久滞留在静态集合中无法 GC。文档销毁时必须主动清理。</para>
        /// </summary>
        internal static void CleanupDocument(Database db)
        {
            if (db == null) return;
            _commandContexts.TryRemove(db, out _);
            lock (_pendingLock)
            {
                _pendingInvalidation.Remove(db);
            }
        }

        /// <summary>
        /// 退订 Application.Idle 并清空所有静态集合。
        /// <para>原实现仅在 FlushPendingInvalidation 内部退订 Idle；若 Terminate 时
        /// _idleHooked=true 但尚未触发 Idle，委托会残留。EventPipeline.Clear 不会退订它。</para>
        /// </summary>
        internal static void Shutdown()
        {
            lock (_pendingLock)
            {
                if (_idleHooked)
                {
                    Application.Idle -= OnIdleFlushPending;
                    _idleHooked = false;
                }
                _pendingInvalidation.Clear();
            }
            _commandContexts.Clear();
        }

        // ============================================================
        // 辅助方法（有效性检查）
        // ============================================================
        private bool IsDatabaseValid(Database db)
        {
            try { return db != null && !db.IsDisposed; }
            catch { return false; }
        }

        [HandleProcessCorruptedStateExceptions]
        [SecurityCritical]
        private bool IsDBObjectValid(DBObject dbObject)
        {
            try
            {
                if (dbObject == null) return false;
                ObjectId id;
                try { id = dbObject.ObjectId; }
                catch (AccessViolationException) { return false; }
                catch { return false; }

                if (id == ObjectId.Null) return false;

                try { return !id.IsErased; }
                catch (AccessViolationException) { return false; }
                catch { return false; }
            }
            catch (AccessViolationException) { return false; }
            catch { return false; }
        }
    }
}