namespace AcadKit.Bootstrapper
{
    /// <summary>
    /// 基础设施全局静态配置类。
    /// 所有配置项应在调用 <see cref="InfrastructureBootstrapper.Init"/> 之前设置。
    /// 
    /// <para><b>使用示例</b></para>
    /// <code>
    /// InfrastructureConfiguration.CustomCacheKeyPrefix = "MyPlugin";
    /// InfrastructureConfiguration.GlobalCacheSize = 10;
    /// InfrastructureConfiguration.EnableDiagnosticLogging = true; // 调试时开启诊断日志
    /// InfrastructureConfiguration.EnableVerboseLogging = true;    // 开启详细日志
    /// InfrastructureBootstrapper.Init(assemblies);
    /// </code>
    /// </summary>
    public static class InfrastructureConfiguration
    {
        /// <summary>
        /// 每个 CacheManager 允许缓存的最大图纸数量。
        /// 默认值为 5，适用于低配机器；若单张图纸数据极大，可调低至 2~3。
        /// LRU 淘汰机制保证缓存数量不超过此值。
        /// </summary>
        public static int GlobalCacheSize { get; set; } = 5;

        /// <summary>
        /// 是否启用性能监控中间件（观测型，默认关闭）。
        /// <para>开启后记录管道执行耗时，慢事件输出警告。</para>
        /// </summary>
        public static bool EnablePerformanceMonitor { get; set; } = false;

        /// <summary>
        /// 是否启用审计日志中间件（观测型，默认关闭）。
        /// <para>开启后记录每个事件的时间、图纸、命令与路由模块信息。</para>
        /// </summary>
        public static bool EnableAuditLog { get; set; } = false;

        /// <summary>
        /// ★★★ 自定义缓存 Key 前缀（必填，强烈建议在启动时设置）★★★
        /// 
        /// <para><b>用途</b></para>
        /// 作为 <see cref="NodCache"/> 和 <see cref="EntityCache"/> 的 Key 前缀，
        /// 用于区分不同插件或模块的数据，避免 Key 冲突。
        /// 
        /// <para><b>Key 生成规则</b></para>
        /// <list type="bullet">
        ///   <item><b>NodCache</b>：{CustomCacheKeyPrefix}_NOD_DATA_{用户标识}</item>
        ///   <item><b>EntityCache</b>：{CustomCacheKeyPrefix}_EXTENSION_DATA_{用户标识}</item>
        ///   <item><b>CadTools.XRecord（文档级 NOD 直存）</b>：{CustomCacheKeyPrefix}_XREC_NOD_{用户标识}</item>
        ///   <item><b>CadTools.XRecord（实体扩展字典直存）</b>：{CustomCacheKeyPrefix}_XREC_EXT_{用户标识}</item>
        /// </list>
        /// 
        /// <para><b>为什么必须设置？</b></para>
        /// 在 AutoCAD NETLOAD 环境中，无法通过程序集名称自动生成唯一前缀。
        /// 如果不设置，将使用后备值 "ACADKIT"，可能导致多插件 Key 冲突。
        /// 
        /// <para><b>推荐值</b></para>
        /// 建议使用插件名称或公司缩写，如 "MyPlugin"、"TSY_XX"。
        /// 
        /// <para><b>使用示例</b></para>
        /// <code>
        /// // 在启动入口（IExtensionApplication.Initialize）中设置
        /// InfrastructureConfiguration.CustomCacheKeyPrefix = "MyPlugin";
        /// InfrastructureBootstrapper.Init(assemblies);
        /// </code>
        /// </summary>
        public static string CustomCacheKeyPrefix { get; set; } = null;

        /// <summary>
        /// 旧缓存键前缀（前缀迁移时的只读回退来源，默认 null）。
        /// <para>当 <see cref="CustomCacheKeyPrefix"/> 由 Old 改为 New 后，旧图纸中仍存有
        /// "Old_XREC_NOD_K" 等键；设置本属性为 "Old"，读取路径会依次尝试
        /// 新前缀键 → 裸键 → 旧前缀键。写入永远只用新前缀（读旧写新平滑迁移）。</para>
        /// <para>未设置时行为与旧版本完全一致。</para>
        /// </summary>
        public static string LegacyCacheKeyPrefix { get; set; } = null;

        /// <summary>
        /// ★★★ 全局诊断日志开关（生产环境请设为 false）★★★
        /// 控制所有框架内部日志输出（包括启动信息、批量失效、性能警告等）。
        /// 默认为 false，以提升生产环境运行效率。
        /// </summary>
        public static bool EnableDiagnosticLogging { get; set; } = false;

        /// <summary>
        /// ★★★ 详细调试日志开关（仅当 EnableDiagnosticLogging 为 true 时生效）★★★
        /// 控制 Push/Pop、匹配详情等高频追踪日志。
        /// 默认为 false，开启后可能产生大量输出，仅用于问题诊断。
        /// </summary>
        public static bool EnableVerboseLogging { get; set; } = false;

        /// <summary>
        /// ★★★ 数据库对象事件优化总开关（P0′）★★★
        /// <para><b>默认开启</b>，控制两类优化（关闭 = 退回旧行为，用于排查/一键回滚，无需改码重编）：</para>
        /// <list type="number">
        ///   <item><b>ObjectModified 命令边界合并</b>：命令内按 Handle 去重缓冲，命令结束（CommandEnded 分发前）
        ///     冲刷一次，拖拽风暴从"每条事件走管道"降为"每唯一实体走一次"（削峰 1~2 个数量级），
        ///     冲刷仍落在命令撤销步内，不破坏撤销/重做一致性。</item>
        ///   <item><b>非实体源头过滤</b>：ObjectModified/Erased/Appended 的非实体（Xrecord/DBDictionary/Layer 等）
        ///     为框架自身写 NOD 的自写噪音，下游均 no-op，在事件源头直接跳过。</item>
        /// </list>
        /// <para>受"降级守护"约束：若任何已注册模块覆写了逐事件扩展点
        /// （<c>OnObjectModified/Erased/Appended</c> 或其 <c>*Event</c> 扩展点），
        /// 框架自动全局退回逐事件投递（本开关保持开启但实际不生效）。</para>
        /// </summary>
        public static bool EnableObjectEventOptimizations { get; set; } = true;
    }
}