using System;
using System.Collections.Generic;
using System.Diagnostics;
using TSY.XX.CADPlugs.Infrastructure.Bootstrapper;
using TSY.XX.CADPlugs.Infrastructure.Core;
using TSY.XX.CADPlugs.Infrastructure.Events;
using TSY.XX.CADPlugs.Infrastructure.Pipeline;

namespace TSY.XX.CADPlugs.Infrastructure.Middlewares
{
    /// <summary>
    /// 性能监控中间件（管道第二个中间件，注册于操作作用域之后）。
    /// 
    /// <para><b>核心职责</b></para>
    /// <list type="bullet">
    ///   <item>记录管道执行的总耗时</item>
    ///   <item>当耗时超过设定阈值时输出警告信息，帮助定位性能瓶颈</item>
    /// </list>
    /// 
    /// <para><b>设计原则</b></para>
    /// <list type="bullet">
    ///   <item><b>零侵入</b>：使用 <see cref="Stopwatch"/> 精确计时，对业务逻辑零侵入</item>
    ///   <item><b>可配置</b>：阈值由构造函数传入，默认 100ms，可根据实际场景调整</item>
    ///   <item><b>轻量级</b>：仅记录耗时，不执行任何 I/O 操作</item>
    ///   <item><b>异常安全</b>：访问 AutoCAD 对象时进行有效性检查，防止访问已释放对象导致崩溃</item>
    /// </list>
    /// 
    /// <para><b>使用示例</b></para>
    /// <code>
    /// // 注册中间件时指定阈值
    /// pipeline.UseMiddleware(new PerformanceMonitorMiddleware(200));
    /// </code>
    /// 
    /// <para><b>建议位置</b></para>
    /// 管道第一个中间件，以便准确测量后续所有中间件和模块的总耗时。
    /// </summary>
    public class PerformanceMonitorMiddleware : IEventMiddleware
    {
        /// <summary>观测型中间件：默认关闭，由 <see cref="InfrastructureConfiguration.EnablePerformanceMonitor"/> 控制。</summary>
        public bool Enabled => InfrastructureConfiguration.EnablePerformanceMonitor;

        /// <summary>观测型中间件关注所有事件（启用时阻塞管道快速路径）。</summary>
        public IReadOnlyCollection<CadEventType> HandledEventTypes => null;

        /// <summary>
        /// 慢事件阈值（毫秒），超过此值将输出警告。
        /// </summary>
        private readonly int _slowThresholdMs;

        /// <summary>
        /// 构造性能监控中间件。
        /// </summary>
        /// <param name="slowThresholdMs">慢事件阈值（毫秒），超过此值将输出警告。默认 100ms。</param>
        /// <exception cref="ArgumentOutOfRangeException">当阈值小于 0 时抛出</exception>
        public PerformanceMonitorMiddleware(int slowThresholdMs = 100)
        {
            if (slowThresholdMs < 0)
                throw new ArgumentOutOfRangeException(nameof(slowThresholdMs), "阈值不能为负数");
            _slowThresholdMs = slowThresholdMs;
        }

        /// <summary>
        /// 执行中间件逻辑：记录开始时间，调用下一个中间件，然后计算耗时。
        /// 
        /// <para><b>执行流程</b></para>
        /// <list type="number">
        ///   <item>启动 <see cref="Stopwatch"/> 开始计时</item>
        ///   <item>调用 <paramref name="next"/> 执行后续管道</item>
        ///   <item>停止计时，计算耗时</item>
        ///   <item>若耗时超过阈值，输出警告信息（安全获取图纸名称）</item>
        /// </list>
        /// </summary>
        /// <param name="context">事件上下文</param>
        /// <param name="next">下一个中间件的委托</param>
        /// <exception cref="ArgumentNullException">当 context 或 next 为 null 时抛出</exception>
        public void Invoke(EventContext context, Action<EventContext> next)
        {
            if (context == null) throw new ArgumentNullException(nameof(context));
            if (next == null) throw new ArgumentNullException(nameof(next));

            // 开始计时
            var sw = Stopwatch.StartNew();

            // 调用下一个中间件（执行后续管道逻辑）
            next(context);

            // 停止计时
            sw.Stop();

            // 若超过阈值，输出警告信息（安全获取数据库名称）
            if (sw.ElapsedMilliseconds > _slowThresholdMs)
            {
                var eventType = context.OriginalArgs?.GetType().Name ?? "Unknown";
                var dbName = GetSafeDatabaseName(context.Database);
                FrameworkLogger.Log($"[Perf] ⚠️  Slow event: {sw.ElapsedMilliseconds}ms | Type: {eventType} | DB: {dbName}");
            }
        }

        /// <summary>
        /// 安全获取数据库名称，防止访问已释放对象。
        /// </summary>
        private string GetSafeDatabaseName(Autodesk.AutoCAD.DatabaseServices.Database db)
        {
            try
            {
                if (db == null) return "null";
                if (db.IsDisposed) return "Disposed";
                var filename = db.Filename;
                return string.IsNullOrEmpty(filename) ? "Unsaved" : filename;
            }
            catch
            {
                return "Error";
            }
        }
    }
}