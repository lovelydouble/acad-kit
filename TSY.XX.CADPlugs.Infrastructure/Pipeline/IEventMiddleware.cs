using System;
using System.Collections.Generic;
using TSY.XX.CADPlugs.Infrastructure.Events;

namespace TSY.XX.CADPlugs.Infrastructure.Pipeline
{
    /// <summary>
    /// 中间件接口，定义事件管道中的处理器。
    /// 
    /// <para><b>核心职责</b></para>
    /// 每个中间件负责一个独立的横切关注点（如缓存失效、日志、性能监控等），
    /// 通过 <see cref="Invoke"/> 方法处理 <see cref="EventContext"/>，并决定是否调用下一个中间件。
    /// 
    /// <para><b>设计原则（参考 ASP.NET Core 中间件）</b></para>
    /// <list type="bullet">
    ///   <item><b>链式调用</b>：通过 <paramref name="next"/> 委托串联，执行顺序由注册顺序决定</item>
    ///   <item><b>前置/后置处理</b>：可在调用 <paramref name="next"/> 前后执行自定义逻辑（AOP 风格）</item>
    ///   <item><b>短路机制</b>：可通过不调用 <paramref name="next"/> 来终止管道执行</item>
    ///   <item><b>无状态</b>：中间件本身不保存状态，所有状态通过 <see cref="EventContext"/> 传递</item>
    /// </list>
    /// 
    /// <para><b>使用示例</b></para>
    /// <code>
    /// public class CustomMiddleware : IEventMiddleware
    /// {
    ///     public void Invoke(EventContext context, Action&lt;EventContext&gt; next)
    ///     {
    ///         // 前置处理
    ///         context.Items["StartTime"] = DateTime.Now;
    ///         
    ///         // 调用下一个中间件
    ///         next(context);
    ///         
    ///         // 后置处理
    ///         var duration = DateTime.Now - (DateTime)context.Items["StartTime"];
    ///         Debug.WriteLine($"Elapsed: {duration.TotalMilliseconds}ms");
    ///     }
    /// }
    /// </code>
    /// </summary>
    public interface IEventMiddleware
    {
        /// <summary>
        /// 该中间件是否启用；未启用则完全跳过（不参与管道执行与快速路径判定）。
        /// <para>观测型中间件（性能监控、审计日志）默认关闭，由
        /// <see cref="Bootstrapper.InfrastructureConfiguration"/> 配置开启。</para>
        /// </summary>
        bool Enabled { get; }

        /// <summary>
        /// 该中间件关注的事件类型集合。
        /// <para>返回 <see langword="null"/> 表示关注所有事件（启用时会阻塞管道快速路径）；
        /// 返回具体集合时，仅这些类型会被该中间件处理，未覆盖的类型不阻塞快速路径。</para>
        /// </summary>
        IReadOnlyCollection<CadEventType> HandledEventTypes { get; }

        /// <summary>
        /// 处理事件上下文。
        /// </summary>
        /// <param name="context">事件上下文，可在中间件间传递数据</param>
        /// <param name="next">下一个中间件的委托，调用它继续管道执行</param>
        void Invoke(EventContext context, Action<EventContext> next);
    }
}