using System.Collections.Generic;

namespace TSY.XX.CADPlugs.Infrastructure.Pipeline
{
    /// <summary>
    /// 模块匹配器接口，用于判断事件上下文是否匹配某个模块。
    /// 
    /// <para><b>核心职责</b></para>
    /// 定义匹配规则，实现 <see cref="IsMatch"/> 方法判断当前 <see cref="EventContext"/> 是否符合模块的处理条件。
    /// 
    /// <para><b>设计原则</b></para>
    /// <list type="bullet">
    ///   <item><b>可组合</b>：通过 <see cref="Matchers.AndMatcher"/> 和 <see cref="Matchers.OrMatcher"/> 实现复杂逻辑</item>
    ///   <item><b>无状态</b>：匹配器不保存状态，所有判断基于 <see cref="EventContext"/> 上下文</item>
    ///   <item><b>异常安全</b>：匹配器内部异常不应传播，由 <see cref="EventPipeline.RouteToModule"/> 捕获隔离</item>
    /// </list>
    /// 
    /// <para><b>内置匹配器</b></para>
    /// <list type="bullet">
    ///   <item><see cref="Matchers.AlwaysMatchMatcher"/>：始终匹配</item>
    ///   <item><see cref="Matchers.AndMatcher"/> / <see cref="Matchers.OrMatcher"/>：组合匹配</item>
    /// </list>
    /// </summary>
    public interface IModuleMatcher
    {
        /// <summary>
        /// 判断当前上下文是否匹配。
        /// </summary>
        /// <param name="context">事件上下文</param>
        /// <returns><see langword="true"/> 表示匹配，<see langword="false"/> 表示不匹配</returns>
        bool IsMatch(EventContext context);
    }
}