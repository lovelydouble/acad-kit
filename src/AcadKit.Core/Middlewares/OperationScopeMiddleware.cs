using Autodesk.AutoCAD.DatabaseServices;
using System;
using System.Collections.Generic;
using AcadKit.Core;
using AcadKit.Events;
using AcadKit.Pipeline;

namespace AcadKit.Middlewares
{
    /// <summary>
    /// 操作作用域中间件：在命令开始时进入撤销作用域、命令结束时退出。
    ///
    /// <para><b>设计说明</b></para>
    /// 本中间件<b>只做作用域跟踪</b>（无 StartUndoMark/EndUndoMark、无刷写、无任何行为变更），
    /// 仅用于 <see cref="Caching.CacheManager{T}"/> 校验"裸写 NOD"（无撤销作用域的写入）。
    /// 因此对任意命令都不会产生副作用，可以安全地全局注册。
    ///
    /// <para><b>注册顺序</b></para>
    /// 必须注册在中间件链<b>最外层</b>，确保作用域覆盖所有后续中间件和业务模块处理。
    /// </summary>
    public class OperationScopeMiddleware : IEventMiddleware
    {
        /// <summary>功能型中间件：恒启用。</summary>
        public bool Enabled => true;

        /// <summary>关注的事件类型：命令生命周期 + 文档销毁（作用域跟踪必需）。</summary>
        public IReadOnlyCollection<CadEventType> HandledEventTypes { get; } =
            new[]
            {
                CadEventType.CommandWillStart,
                CadEventType.CommandEnded,
                CadEventType.CommandCancelled,
                CadEventType.CommandFailed,
                CadEventType.DocumentToBeDestroyed,
            };

        public void Invoke(EventContext context, Action<EventContext> next)
        {
            if (context?.OriginalArgs == null)
            {
                next(context);
                return;
            }

            // ---- 命令开始：仅根命令重置孤儿作用域并进入 ----
            if (context.OriginalArgs is CommandWillStartArgs cmdStart)
            {
                var db = cmdStart.Database;
                if (db != null && !db.IsDisposed)
                {
                    // 只有根命令才做孤儿兜底清理；嵌套/透明命令必须保留外层合法作用域。
                    // Esc 取消的对称递减改由 CommandCancelled/CommandFailed 订阅承担。
                    if (!OperationContext.IsNestedCommandStart())
                        OperationScope.Reset(db);
                    OperationScope.Enter(db);
                }
                next(context);
                return;
            }

            // ---- 命令结束：先执行业务处理（期间作用域仍有效），再退出 ----
            if (context.OriginalArgs is CommandEndedArgs cmdEnd)
            {
                var db = cmdEnd.Database;
                if (db != null && !db.IsDisposed)
                {
                    try { next(context); }
                    finally { OperationScope.Exit(db); }
                }
                else
                {
                    next(context);
                }
                return;
            }

            // ---- 命令取消/失败：与 CommandEnded 对称退出本次命令的作用域 ----
            if (context.OriginalArgs is CommandAbortedArgs cmdAbort)
            {
                var db = cmdAbort.Database;
                if (db != null && !db.IsDisposed)
                {
                    try { next(context); }
                    finally { OperationScope.Exit(db); }
                }
                else
                {
                    next(context);
                }
                return;
            }

            // ---- 文档销毁：清理残留作用域 ----
            if (context.OriginalArgs is DocumentToBeDestroyedArgs docDestroy)
            {
                if (docDestroy.Database != null)
                    OperationScope.Reset(docDestroy.Database);
            }

            next(context);
        }
    }
}
