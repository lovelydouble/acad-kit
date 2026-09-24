using TSY.XX.CADPlugs.Infrastructure.Pipeline;
using TSY.XX.CADPlugs.Infrastructure.Pipeline.Matchers;

namespace TSY.XX.CADPlugs.Infrastructure
{
    /// <summary>
    /// 模块匹配器构建器，提供语义化的复合匹配能力。
    /// 
    /// <para><b>核心职责</b></para>
    /// 简化初级程序员组合匹配器的复杂度，提供直观的工厂方法，
    /// 避免直接创建 <see cref="AndMatcher"/> 和 <see cref="OrMatcher"/> 的繁琐代码。
    /// 
    /// <para><b>设计原则</b></para>
    /// <list type="bullet">
    ///   <item><b>语义化</b>：方法名表达业务意图（如 <see cref="All"/> / <see cref="Any"/>）</item>
    ///   <item><b>链式友好</b>：返回 <see cref="IModuleMatcher"/> 可直接赋值给 <see cref="ModuleEventBase.Matcher"/></item>
    ///   <item><b>可扩展</b>：支持任意数量匹配器的 <see cref="All"/> 和 <see cref="Any"/> 组合</item>
    /// </list>
    /// 
    /// <para><b>使用示例</b></para>
    /// <code>
    /// public override IModuleMatcher Matcher => ModuleMatcherBuilder.All(
    ///     new CustomMatcher1(),
    ///     new CustomMatcher2()
    /// );
    /// </code>
    /// </summary>
    public static class ModuleMatcherBuilder
    {
        /// <summary>
        /// 所有条件均满足（AND 组合）。
        /// </summary>
        /// <param name="matchers">匹配器数组（至少一个）</param>
        /// <returns>AND 组合匹配器</returns>
        public static IModuleMatcher All(params IModuleMatcher[] matchers)
        {
            return new AndMatcher(matchers);
        }

        /// <summary>
        /// 任意条件满足（OR 组合）。
        /// </summary>
        /// <param name="matchers">匹配器数组（至少一个）</param>
        /// <returns>OR 组合匹配器</returns>
        public static IModuleMatcher Any(params IModuleMatcher[] matchers)
        {
            return new OrMatcher(matchers);
        }
    }
}