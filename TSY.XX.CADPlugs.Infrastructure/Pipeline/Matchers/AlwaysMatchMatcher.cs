using System.Collections.Generic;

namespace TSY.XX.CADPlugs.Infrastructure.Pipeline.Matchers
{
    /// <summary>
    /// 始终匹配的匹配器，用于全局通用模块。
    ///
    /// <para><b>核心职责</b></para>
    /// 无条件返回 <see langword="true"/>，使模块匹配所有事件。
    ///
    /// <para><b>设计原则</b></para>
    /// 最简单的匹配器，适用于不需要任何筛选条件的全局模块。
    ///
    /// <para><b>内置默认</b></para>
    /// <see cref="ModuleEventBase.Matcher"/> 的默认实现即本匹配器——
    /// 业务模块<b>不覆写 Matcher</b> 时默认走 <see cref="Instance"/>。
    /// 需要按条件过滤时覆写（如 <see cref="AndMatcher"/> / <see cref="OrMatcher"/> 组合等）。
    ///
    /// <para><b>使用场景</b></para>
    /// 全局审计、全局统计、全局事件监听等不区分图纸/场景/系统的模块。
    /// </summary>
    public class AlwaysMatchMatcher : ModuleMatcherBase
    {
        /// <summary>
        /// 共享单例实例（本匹配器无状态，可安全复用，避免每次访问分配）。
        /// </summary>
        public static readonly IModuleMatcher Instance = new AlwaysMatchMatcher();

        /// <summary>
        /// 始终返回 <see langword="true"/>。
        /// </summary>
        public override bool IsMatch(EventContext context) => true;
    }
}