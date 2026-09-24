using System;

namespace TSY.XX.CADPlugs.Infrastructure.Pipeline
{
    /// <summary>
    /// 模块匹配器抽象基类，为 <see cref="IModuleMatcher"/> 提供默认实现。
    ///
    /// <para><b>核心职责</b></para>
    /// 提供 <see cref="IsMatch"/> 的抽象定义，子类只需实现匹配逻辑。
    ///
    /// <para><b>设计原则</b></para>
    /// <list type="bullet">
    ///   <item><b>模板方法</b>：子类只需实现 <see cref="IsMatch"/></item>
    ///   <item><b>零负担扩展</b>：新增匹配器直接继承本类，实现 IsMatch 即可</item>
    /// </list>
    ///
    /// <para><b>使用示例</b></para>
    /// <code>
    /// public class MyMatcher : ModuleMatcherBase
    /// {
    ///     public override bool IsMatch(EventContext context) =&gt; ...;
    /// }
    /// </code>
    /// </summary>
    public abstract class ModuleMatcherBase : IModuleMatcher
    {
        /// <summary>
        /// 判断当前上下文是否匹配（由子类强制实现）。
        /// </summary>
        /// <param name="context">事件上下文</param>
        /// <returns>匹配返回 true，否则 false</returns>
        public abstract bool IsMatch(EventContext context);
    }
}