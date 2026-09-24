using System;

namespace TSY.XX.CADPlugs.Infrastructure.Attributes
{
    /// <summary>
    /// 标记一个类为自动注册的业务模块。
    /// 
    /// <para><b>核心职责</b></para>
    /// 框架启动时扫描程序集，自动实例化该类并注册到 <see cref="Pipeline.EventPipeline"/>，
    /// 使模块能够接收匹配的事件。
    /// 
    /// <para><b>设计原则</b></para>
    /// <list type="bullet">
    ///   <item><b>零配置接入</b>：业务程序员只需在模块类上添加此特性，无需编写任何注册代码</item>
    ///   <item><b>优先级控制</b>：通过 <see cref="Order"/> 控制多模块执行顺序</item>
    /// </list>
    /// 
    /// <para><b>使用示例</b></para>
    /// <code>
    /// // 公共模块（优先执行）
    /// [AutoRegisterModule(Order = -100)]
    /// public class AuditModule : ModuleEventBase { ... }
    /// 
    /// // 业务模块（默认优先级）
    /// [AutoRegisterModule]
    /// public class LayoutModule : ModuleEventBase { ... }
    /// </code>
    /// </summary>
    [AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = false)]
    public sealed class AutoRegisterModuleAttribute : Attribute
    {
        /// <summary>
        /// 模块注册优先级，数值越小越先执行。
        /// 
        /// <para><b>推荐值</b></para>
        /// <list type="bullet">
        ///   <item>公共模块（权限、审计）：-200 ~ -100</item>
        ///   <item>业务模块：0 ~ 100（顺序不敏感）</item>
        ///   <item>收尾模块：101 ~ 200</item>
        /// </list>
        /// </summary>
        public int Order { get; set; } = 0;
    }
}