using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Security;
using AcadKit.Bootstrapper;
using AcadKit.Core;
using AcadKit.Events;
using AcadKit.Pipeline;

namespace AcadKit.Middlewares
{
    /// <summary>
    /// 审计日志中间件（管道第四个中间件 / 管道最后一个中间件）。
    /// 
    /// <para><b>核心职责</b></para>
    /// <list type="bullet">
    ///   <item>记录每个事件的类型、触发时间、图纸文件名</item>
    ///   <item>对于命令结束事件，额外记录命令名称（便于追踪 Undo/Redo）</item>
    ///   <item>记录实际路由到的全部模块名称（仅审计启用时惰性收集）</item>
    ///   <item>记录缓存失效标记状态</item>
    /// </list>
    /// 
    /// <para><b>设计原则</b></para>
    /// <list type="bullet">
    ///   <item><b>纯日志输出</b>：不影响管道执行，不修改上下文</item>
    ///   <item><b>异常安全</b>：访问 AutoCAD 对象时进行有效性检查，并标记 <see cref="HandleProcessCorruptedStateExceptionsAttribute"/> 
    ///        以捕获访问已释放对象时可能抛出的 <see cref="AccessViolationException"/>，防止崩溃。</item>
    ///   <item><b>低开销</b>：经 <c>FrameworkLogger.Log</c> 走 <see cref="System.Diagnostics.Trace.WriteLine(string)"/> 输出，不涉及文件 I/O；受 <see cref="InfrastructureConfiguration.EnableDiagnosticLogging"/> 控制</item>
    /// </list>
    /// 
    /// <para><b>用途</b></para>
    /// <list type="bullet">
    ///   <item>问题追踪（定位事件触发顺序和路由结果）</item>
    ///   <item>用户行为分析（了解用户操作习惯）</item>
    ///   <item>性能分析（结合 <see cref="PerformanceMonitorMiddleware"/> 定位慢事件）</item>
    /// </list>
    /// 
    /// <para><b>建议位置</b></para>
    /// 管道最后一个中间件，确保记录完整的事件处理链路信息。
    /// </summary>
    public class AuditLogMiddleware : IEventMiddleware
    {
        /// <summary>观测型中间件：默认关闭，由 <see cref="InfrastructureConfiguration.EnableAuditLog"/> 控制。</summary>
        public bool Enabled => InfrastructureConfiguration.EnableAuditLog;

        /// <summary>观测型中间件关注所有事件（启用时阻塞管道快速路径）。</summary>
        public IReadOnlyCollection<CadEventType> HandledEventTypes => null;

        /// <summary>
        /// 执行中间件逻辑：记录事件信息，然后调用下一个中间件。
        /// 
        /// <para><b>记录内容</b></para>
        /// <list type="bullet">
        ///   <item>时间戳（精确到毫秒）</item>
        ///   <item>事件类型（如 ObjectModifiedArgs、CommandEndedArgs）</item>
        ///   <item>图纸文件名（安全获取，处理已释放的数据库）</item>
        ///   <item>命令名称（CommandEnded 事件）</item>
        ///   <item>实际路由到的全部模块名称（执行完 next 后输出）</item>
        ///   <item>缓存失效标记状态</item>
        /// </list>
        /// </summary>
        /// <param name="context">事件上下文</param>
        /// <param name="next">下一个中间件的委托</param>
        /// <exception cref="ArgumentNullException">当 context 或 next 为 null 时抛出</exception>
        [HandleProcessCorruptedStateExceptions]
        [SecurityCritical]
        public void Invoke(EventContext context, Action<EventContext> next)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            if (next == null) throw new ArgumentNullException(nameof(next));

            // ---- 提取事件基本信息（安全获取数据库文件名） ----
            string dbName = "Unknown";
            try
            {
                var db = context.Database;
                if (db != null && !db.IsDisposed)
                {
                    dbName = string.IsNullOrEmpty(db.Filename) ? "Unsaved" : db.Filename;
                }
                else
                {
                    dbName = "Disposed/Invalid";
                }
            }
            catch (AccessViolationException)
            {
                dbName = "AccessViolation";
            }
            catch
            {
                dbName = "Error";
            }

            var eventType = context.OriginalArgs?.GetType().Name ?? "Unknown";
            var timestamp = DateTime.Now.ToString("HH:mm:ss.fff");

            // ---- 输出基础审计信息 ----
            FrameworkLogger.Log($"[Audit] {timestamp} | Event: {eventType} | DB: {dbName}");

            // ---- 如果是命令结束事件，额外输出命令名称 ----
            if (context.OriginalArgs is CommandEndedArgs cmdArgs)
            {
                FrameworkLogger.Log($"[Audit]   Command: {cmdArgs.GlobalCommandName}");
            }

            // ---- 若有缓存失效标记，也记录下来 ----
            // 注意：实际写入的 key 为 "CacheInvalidationPending"（由 CacheInvalidationMiddleware 设置）
            if (context.Items.ContainsKey("CacheInvalidationPending"))
            {
                FrameworkLogger.Log($"[Audit]   CacheInvalidationPending: {context.Items["CacheInvalidationPending"]}");
            }

            // ---- 惰性创建模块收集器：只有审计启用、执行到本中间件时才会分配 ----
            context.RoutedModules = new List<string>();
            try
            {
                // 继续执行下一个中间件（路由在此之后执行）
                next(context);
            }
            finally
            {
                // 路由完成后输出实际执行过的全部模块（支持多播）
                if (context.RoutedModules != null && context.RoutedModules.Count > 0)
                    FrameworkLogger.Log($"[Audit]   Modules: {string.Join(", ", context.RoutedModules)}");
                context.RoutedModules = null;
            }
        }
    }
}