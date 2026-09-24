using System;
using System.Linq;

namespace TSY.XX.CADPlugs.Infrastructure.Pipeline.Matchers
{
    /// <summary>
    /// 组合匹配器（AND 逻辑）。
    ///
    /// <para><b>核心职责</b></para>
    /// 所有子匹配器均返回 <see langword="true"/> 时才匹配。
    ///
    /// <para><b>设计原则</b></para>
    /// <list type="bullet">
    ///   <item>支持任意数量的子匹配器组合</item>
    ///   <item>短路求值：遇到第一个不匹配的立即返回 <see langword="false"/></item>
    /// </list>
    ///
    /// <para><b>使用示例</b></para>
    /// <code>
    /// new AndMatcher(new AlwaysMatchMatcher(), new CustomMatcher())
    /// </code>
    /// </summary>
    public class AndMatcher : ModuleMatcherBase
    {
        private readonly IModuleMatcher[] _matchers;

        /// <summary>
        /// 构造 AND 组合匹配器。
        /// </summary>
        /// <param name="matchers">子匹配器数组（至少一个）</param>
        /// <exception cref="ArgumentException">当 matchers 为 null 或为空时抛出</exception>
        public AndMatcher(params IModuleMatcher[] matchers)
        {
            if (matchers == null || matchers.Length == 0)
                throw new ArgumentException("至少需要一个子匹配器", nameof(matchers));
            _matchers = matchers;
        }

        /// <summary>
        /// 所有子匹配器均返回 <see langword="true"/> 时返回 <see langword="true"/>。
        /// </summary>
        public override bool IsMatch(EventContext context) => _matchers.All(m => m.IsMatch(context));
    }
}