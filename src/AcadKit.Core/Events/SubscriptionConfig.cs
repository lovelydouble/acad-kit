using System;

namespace AcadKit.Events
{
    /// <summary>
    /// 事件订阅配置，为每个事件类型指定优先级与调试标识。
    ///
    /// <para><b>一致性契约（重要）</b></para>
    /// 事件从 <see cref="EventHub"/> 到 <see cref="Pipeline.EventPipeline"/> 的投递<b>固定为立即直投（Immediate）</b>，
    /// 不提供 Idle/Debounce/Throttle 等延迟策略。原因：命令/对象事件必须即时投递，保证
    /// 中间事件采集发生在命令撤销步内；任何延迟投递都会使采集晚于 <c>CommandEnded</c>、
    /// 落在命令撤销步之外，导致：① 采集丢失（业务数据缺失）② NOD 落盘错位（撤销/重做不一致）。
    /// 风暴削峰由"命令边界合并（CoalescingBuffer）"承担，而非投递端限流。
    /// 若未来需要处理"非命令上下文的高频通知"，应新增独立于命令一致性模型的专用通道，而非为本枚举恢复延迟策略。
    ///
    /// <para><b>职责</b></para>
    /// 仅为兼容旧的两参 <c>Subscribe</c> 签名而保留；不再参与调度。
    /// 事件顺序由 EventPipeline 的中间件链与 ModuleEventBase.Order 决定。
    ///
    /// <para><b>使用示例</b></para>
    /// <code>
    /// EventHub.Instance.Subscribe(CadEventType.ObjectModified);
    /// </code>
    /// </summary>
    public class SubscriptionConfig
    {
        /// <summary>
        /// 旧版优先级字段；不再参与调度，仅为旧签名兼容保留。
        /// </summary>
        [Obsolete("优先级不再参与调度，请改用 ModuleEventBase.Order。")]
        public int Priority { get; set; } = 0;

        /// <summary>
        /// 是否启用内部日志（用于调试）。
        /// 当前版本仅占位，预留用于未来扩展。
        /// </summary>
        public bool EnableLogging { get; set; } = true;

        /// <summary>
        /// 所属模块名称，仅用于标识和调试。
        /// <para>当前版本未被框架消费，预留用于未来扩展。</para>
        /// </summary>
        public string ModuleName { get; set; } = "Unspecified";
    }
}
