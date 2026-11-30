using Autodesk.AutoCAD.DatabaseServices;
using System;
using System.Collections.Generic;

namespace AcadKit.Core
{
    /// <summary>
    /// 通用操作会话上下文。
    /// 
    /// <para><b>核心职责</b></para>
    /// 提供轻量级会话容器，存储命令执行期间收集的实体信息。
    /// 
    /// <para><b>设计原则</b></para>
    /// <list type="bullet">
    ///   <item><b>开箱即用</b>：大多数模块直接使用此类</item>
    ///   <item><b>可扩展</b>：特殊需求可继承此类添加额外属性</item>
    ///   <item><b>自动去重</b>：使用 <see cref="HashSet{T}"/> 存储 EntityIdentity</item>
    ///   <item><b>零负担撤销/重做/恢复删除过滤</b>：<see cref="IsUndoRedo"/> 根据 <see cref="CommandName"/> 自动判断</item>
    /// </list>
    /// 
        /// <para><b>自动过滤的命令列表</b></para>
        /// <list type="bullet">
        ///   <item>UNDO / U：撤销</item>
        ///   <item>REDO / MREDO：重做</item>
        ///   <item>OOPS：恢复最后删除的对象</item>
        ///   <item>其他命令可通过 <see cref="RegisterUndoRedoCommand"/> 追加（本地化别名 / 自定义撤销命令）</item>
        /// </list>
    /// 
    /// <para><b>使用示例</b></para>
    /// <code>
    /// // 1. 命令开始时创建会话，只需设置 CommandName
    /// protected override void OnCommandWillStart(Database db, CommandWillStartArgs args)
    /// {
    ///     var ctx = new OperationContext { CommandName = args.GlobalCommandName };
    ///     OperationSessionManager.StartSession(db, SESSION_ID, ctx);
    /// }
    /// 
    /// // 2. 中间事件中使用 AddEntity 添加实体
    /// protected override void OnObjectAppended(Database db, ObjectAppendedArgs args)
    /// {
    ///     var ctx = OperationSessionManager.GetSession&lt;OperationContext&gt;(db, SESSION_ID);
    ///     if (ctx == null || ctx.IsUndoRedo) return;
    ///     if (args.AppendedObject is BlockReference)
    ///         ctx.AddEntity(args.AppendedObject.Handle, "BlockReference");
    /// }
    /// 
    /// // 3. 命令结束时遍历 Entities 执行业务
    /// protected override void OnCommandEnded(Database db, CommandEndedArgs args)
    /// {
    ///     using (var ctx = OperationSessionManager.PopSession(db, SESSION_ID) as OperationContext)
    ///     {
    ///         if (ctx == null) return;
    ///         foreach (var entity in ctx.Entities) { /* 处理 */ }
    ///     }
    /// }
    /// </code>
    /// </summary>
    public class OperationContext : IDisposable
    {
        /// <summary>
        /// 当前命令名称。
        /// <para>由业务层在模块的 <see cref="AcadKit.Pipeline.ModuleEventBase.OnCommandWillStart"/> 中设置，用于自动判断 <see cref="IsUndoRedo"/>。</para>
        /// </summary>
        public string CommandName { get; set; }

        /// <summary>
        /// 撤销/重做类命令名集合（忽略大小写），集中定义供框架各层共用。
        /// <para>默认包含 UNDO / U / REDO / MREDO / OOPS；本地化别名或自定义撤销命令可通过
        /// <see cref="RegisterUndoRedoCommand"/> 追加，追加后对所有消费方立即生效。</para>
        /// </summary>
        private static readonly HashSet<string> _undoRedoCommands =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "UNDO", "U", "REDO", "MREDO", "OOPS" };

        /// <summary>
        /// 判断命令名是否属于撤销/重做/恢复删除类。
        /// <para>集中入口：<see cref="AcadKit.Middlewares.CacheInvalidationMiddleware"/> 与本类
        /// <see cref="IsUndoRedo"/> 共用，避免多处硬编码漂移。</para>
        /// </summary>
        /// <param name="commandName">AutoCAD 全局命令名</param>
        public static bool IsUndoRedoCommand(string commandName)
        {
            if (string.IsNullOrWhiteSpace(commandName)) return false;
            lock (_undoRedoCommands)
                return _undoRedoCommands.Contains(commandName.Trim());
        }

        /// <summary>
        /// 注册额外的撤销/重做类命令名（如本地化别名、自定义撤销命令）。
        /// <para>幂等；空值忽略。对所有使用 <see cref="IsUndoRedoCommand"/> 的框架组件立即生效。</para>
        /// </summary>
        /// <param name="commandName">要追加的命令名（忽略大小写）</param>
        public static void RegisterUndoRedoCommand(string commandName)
        {
            if (string.IsNullOrWhiteSpace(commandName)) return;
            lock (_undoRedoCommands)
                _undoRedoCommands.Add(commandName.Trim());
        }

        /// <summary>
        /// ★ 是否为撤销/重做/恢复删除类命令（自动计算，委托 <see cref="IsUndoRedoCommand"/>） ★
        /// </summary>
        public bool IsUndoRedo => IsUndoRedoCommand(CommandName);

        /// <summary>
        /// CMDACTIVE 中"嵌套/透明命令"标志位。
        /// <para>AutoCAD 2022（R24.1）实机实测：根命令 = 5；<c>ed.Command("LINE")</c> 同步嵌套 = 37；
        /// 透明 <c>'.ZOOM</c> = 39；后两者恰好多 0x20 位。</para>
        /// </summary>
        private const int NestedCommandActiveBit = 0x20;

        /// <summary>
        /// 当前 <c>CommandWillStart</c> 是否由嵌套/透明命令触发。
        /// <para>框架三处命令深度维护（OperationScopeMiddleware / CacheInvalidationMiddleware /
        /// EventHub 合并缓冲）共用此判据，避免各自实现漂移。读取 CMDACTIVE 失败时保守返回 false，
        /// 即沿用历史"根命令清零"兜底行为。</para>
        /// </summary>
        public static bool IsNestedCommandStart()
        {
            try
            {
                object value = Autodesk.AutoCAD.ApplicationServices.Application.GetSystemVariable("CMDACTIVE");
                int active = Convert.ToInt32(value);
                return (active & NestedCommandActiveBit) != 0;
            }
            catch (Exception ex)
            {
                if (FrameworkLogger.VerboseEnabled)
                    FrameworkLogger.Verbose("[OperationContext] 读取 CMDACTIVE 失败，按根命令处理: " + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// 存储实体标识（Handle + 类型名称），自动去重。
        /// </summary>
        public HashSet<EntityIdentity> Entities { get; } = new HashSet<EntityIdentity>();

        /// <summary>
        /// 综合业务数据（可选）。
        /// <para>记录命令周期内<b>跨实体</b>的汇总业务数据（如统计、汇总、状态等），
        /// 由中间事件采集扩展点写入，供命令结束统一处理时使用。</para>
        /// </summary>
        public object IntegratedBusinessData { get; set; }

        /// <summary>
        /// ★ 添加实体到会话（由业务层调用）；同一 Handle 自动去重。
        /// <para>若已存在同 Handle 的实体，返回<b>集合中已存在的</b> <see cref="EntityIdentity"/>，
        /// 便于后续通过返回值附加/更新 <see cref="EntityIdentity.BusinessData"/>。</para>
        /// </summary>
        /// <param name="handle">实体 Handle</param>
        /// <param name="typeName">业务类型名称（如 "BlockReference"、"Polyline"）</param>
        /// <returns>实体标识（首次为新建，重复为集合中已存在的那个）</returns>
        public EntityIdentity AddEntity(Handle handle, string typeName)
        {
            var identity = new EntityIdentity(handle, typeName);
            if (Entities.TryGetValue(identity, out var existing))
                return existing;   // ★ 重复 → 返回已存在的，确保后续 BusinessData 附加生效
            Entities.Add(identity);
            return identity;
        }

        /// <summary>
        /// ★ 添加实体到会话并附带业务数据；同一 Handle 自动去重。
        /// <para>若已存在同 Handle 的实体，用新的 <paramref name="businessData"/> 更新其
        /// <see cref="EntityIdentity.BusinessData"/>（后到者覆盖），并返回集合中已存在的那个。</para>
        /// </summary>
        /// <param name="handle">实体 Handle</param>
        /// <param name="typeName">业务类型名称</param>
        /// <param name="businessData">该实体对应的业务数据</param>
        /// <returns>实体标识（首次为新建，重复为集合中已存在的那个）</returns>
        public EntityIdentity AddEntity(Handle handle, string typeName, object businessData)
        {
            var identity = new EntityIdentity(handle, typeName);
            if (Entities.TryGetValue(identity, out var existing))
            {
                existing.BusinessData = businessData;   // ★ 重复 → 更新已有实体的业务数据
                return existing;
            }
            identity.BusinessData = businessData;
            Entities.Add(identity);
            return identity;
        }

        public virtual void Dispose()
        {
            Entities.Clear();
        }
    }
}