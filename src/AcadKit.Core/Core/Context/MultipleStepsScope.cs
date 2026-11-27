using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;
using System;
using System.Collections.Concurrent;

namespace AcadKit.Core
{
    /// <summary>
    /// 多步骤作用域：把"一次业务 = 多个独立撤销/重做步骤"落地为
    /// <b>「每条顶层命令 = 一个命令撤销组」</b>的通用原语。
    ///
    /// <para><b>解决的问题</b></para>
    /// <see cref="BusinessScope"/> / <see cref="NonCommandScope"/>（COM StartUndoMark/EndUndoMark）
    /// 在<b>多次操作</b>场景下 <b>REDO 不可靠</b>：UNDO 会消费撤销标记，REDO 只重放数据记录、不重建标记，
    /// 导致"第一次撤销/重做成功，第二次撤销/重做失效"（会越过标记多撤销）。
    /// 唯一能同时满足"逐条撤销 + 可反复重做"的机制是：<b>每条业务 = 一条顶层命令 = 一个命令撤销组</b>
    /// （命令级 UNDO/REDO 由 AutoCAD 原生可靠机制保证，REDO 时正确重建撤销组）。
    ///
    /// <para><b>两个入口</b></para>
    /// <list type="bullet">
    ///   <item><see cref="RunCycle"/>：<b>多轮循环交互流程</b>（选点/拖拽 + 改动，如线缆调整/合并/打断）。
    ///     每条 <see cref="CycleRouterCommandName"/> 命令执行一轮，命令内"改动上一段 + 交互下一段"，
    ///     改动立即生效（所见即所得）。ESC 退出的那一轮已含上一条改动 → 命令撤销组非空 → 无空撤销步。</item>
    ///   <item><see cref="Execute"/>：<b>纯数据多次操作</b>（无编辑器交互，需逐条反复撤销/重做）。
    ///     每条 <see cref="OperationRouterCommandName"/> 命令执行一次操作 = 一个撤销组。
    ///     命令内/命令外均可调用（命令内可一次排队多条；命令外每次回调排队一条）。</item>
    /// </list>
    ///
    /// <para><b>Scope 使用场景总览</b></para>
    /// <list type="table">
    ///   <listheader><term>业务形态</term><description>推荐 Scope</description></listheader>
    ///   <item><term>多轮循环交互流程（命令内：Ribbon/模态；命令外：非模态窗体）</term>
    ///     <description><see cref="RunCycle"/>（本类）</description></item>
    ///   <item><term>纯数据多次操作，需逐条反复撤销/重做（命令内/命令外）</term>
    ///     <description><see cref="Execute"/>（本类）</description></item>
    ///   <item><term>纯数据单次操作（命令内）</term><description>无需处理——命令天然一个撤销组</description></item>
    ///   <item><term>纯数据单次操作（命令外，非模态窗体）</term><description><see cref="NonCommandScope"/>（COM 标记，单次可靠）</description></item>
    /// </list>
    ///
    /// <para><b>为什么不能用 while 循环 + 异步发命令</b></para>
    /// 编辑器交互提示（GetPoint 等）是阻塞式输入，与 <see cref="SendCommand"/> 排队输入（含 \x001b ESC）
    /// 共用同一输入通道；若当前命令还有活动提示时排队命令，队列里的 ESC 会取消提示。
    /// 故"交互"与"发命令"必须分配在不同的命令执行周期——由命令队列驱动"循环"，而不是 C# while 循环。
    ///
    /// <para><b>约束</b></para>
    /// <list type="bullet">
    ///   <item>同一图纸同时只允许一个分步流程（覆盖式登记 / FIFO 队列）</item>
    ///   <item>两个入口都必须在命令/主线程上下文调用（CAD API 限制）</item>
    ///   <item>跨命令传递的数据必须能安全存内存字典（不落盘）</item>
    ///   <item>命令名带 TSY.XX 前缀，避免与其它插件命令冲突</item>
    /// </list>
    /// </summary>
    public static class MultipleStepsScope
    {
        /// <summary>多轮循环交互流程的路由命令名</summary>
        internal const string CycleRouterCommandName = "TSY_XX_CADPLUGS_CYCLE_STEP";

        /// <summary>纯数据多次操作的路由命令名</summary>
        internal const string OperationRouterCommandName = "TSY_XX_CADPLUGS_OPERATION";

        // ======================== RunCycle：多轮循环交互流程 ========================

        /// <summary>交互委托：交互下一段；返回 null 表示用户停止（如 ESC），流程结束</summary>
        public delegate object InteractAction(Database db);

        /// <summary>改动委托：执行一段改动（运行在独立命令撤销组内）</summary>
        public delegate void ModifyAction(Database db, object data);

        /// <summary>循环步骤业务</summary>
        private sealed class Cycle
        {
            public InteractAction Interact;
            public ModifyAction Modify;
        }

        /// <summary>按图纸登记的循环业务</summary>
        private static readonly ConcurrentDictionary<IntPtr, Cycle> _pendingCycle =
            new ConcurrentDictionary<IntPtr, Cycle>();

        /// <summary>按图纸登记的"上一段待改动数据"（标记：识别到标记才执行改动片段）</summary>
        private static readonly ConcurrentDictionary<IntPtr, object> _pendingCycleData =
            new ConcurrentDictionary<IntPtr, object>();

        // ======================== Execute：纯数据多次操作 ========================

        /// <summary>按图纸登记的待执行操作队列（FIFO，每次 Execute 入队一段，每条操作命令消费一段）</summary>
        private static readonly ConcurrentDictionary<IntPtr, ConcurrentQueue<Action<Database>>> _pendingOperations =
            new ConcurrentDictionary<IntPtr, ConcurrentQueue<Action<Database>>>();

        /// <summary>
        /// 启动并驱动"多轮循环交互流程"。
        /// <para><b>首轮交互在调用方（当前命令/窗体回调）上下文执行</b>（ESC 直接退出、不发送任何命令 → 无空撤销步）；
        /// 确认一段后发送独立命令，命令内执行"modify(上一段) + interact(下一段)"，直到 interact 返回 null。</para>
        /// <para>命令内场景（Ribbon 按钮/模态窗体/自定义命令）在按钮命令中调用；
        /// 命令外场景（非模态窗体）在窗体回调中调用（注意：交互期间需隐藏/禁用窗体、确保图纸空闲）。</para>
        /// </summary>
        /// <param name="db">目标图纸</param>
        /// <param name="interact">交互下一段；返回 null 表示结束</param>
        /// <param name="modify">执行上一段交互产生的改动（在 TSY_XX_CADPLUGS_CYCLE_STEP 命令撤销组内）</param>
        public static void RunCycle(Database db, InteractAction interact, ModifyAction modify)
        {
            if (db == null) throw new ArgumentNullException(nameof(db));
            if (interact == null) throw new ArgumentNullException(nameof(interact));
            if (modify == null) throw new ArgumentNullException(nameof(modify));

            var ptr = db.UnmanagedObject;

            // 首轮：交互在调用方（当前命令）上下文执行，不产生命令/撤销组；
            // 用户 ESC 直接返回，无任何命令 → 无空撤销步。
            object firstData;
            using (EventSuppressor.Suppress(db))
            {
                firstData = interact(db);
            }
            if (firstData == null) return;

            _pendingCycle[ptr] = new Cycle { Interact = interact, Modify = modify };
            _pendingCycleData[ptr] = firstData;
            SendCommand(db, CycleRouterCommandName);
        }

        /// <summary>
        /// 将"纯数据操作"排入一条 TSY_XX_CADPLUGS_OPERATION 顶层命令执行（一个命令撤销组）。
        /// <para>适合多条纯数据操作、需要逐条反复撤销/重做的场景；命令内/命令外均可调用。
        /// 操作按 FIFO 顺序执行；命令在本命令/回调返回后运行（异步）。</para>
        /// </summary>
        /// <param name="db">目标图纸</param>
        /// <param name="operation">需要独立撤销/重做的操作片段</param>
        public static void Execute(Database db, Action<Database> operation)
        {
            if (db == null) throw new ArgumentNullException(nameof(db));
            if (operation == null) throw new ArgumentNullException(nameof(operation));

            var ptr = db.UnmanagedObject;
            var queue = _pendingOperations.GetOrAdd(ptr, _ => new ConcurrentQueue<Action<Database>>());
            queue.Enqueue(operation);
            SendCommand(db, OperationRouterCommandName);
        }

        /// <summary>
        /// 循环路由命令入口：取出当前活动文档对应的循环业务并执行一轮。
        /// <para>每轮：① 改动上一段（并入本命令撤销组，立即生效）② 交互下一段；成功则续调。</para>
        /// </summary>
        internal static void ExecutePendingCycle()
        {
            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null || doc.Database == null || doc.Database.IsDisposed) return;

            var db = doc.Database;
            var ptr = db.UnmanagedObject;

            if (!_pendingCycle.TryGetValue(ptr, out var cycle)) return;
            if (!_pendingCycleData.TryRemove(ptr, out var prevData)) return;

            object nextData;
            try
            {
                // ① 改动上一段（并入本命令撤销组）
                using (EventSuppressor.Suppress(db))
                {
                    cycle.Modify(db, prevData);
                }

                // ② 交互下一段（可 ESC 退出）
                using (EventSuppressor.Suppress(db))
                {
                    nextData = cycle.Interact(db);
                }
            }
            catch
            {
                // 数据已 TryRemove，若 Modify/Interact 抛异常而在此残留 cycle，
                // 下次调用会在 :154 因取不到 data 静默 return，流程永久卡死。
                // 异常路径必须成对清理，让本次流程结束（异常继续上抛由路由命令记录）。
                _pendingCycle.TryRemove(ptr, out _);
                _pendingCycleData.TryRemove(ptr, out _);
                throw;
            }

            if (nextData == null)
            {
                // 用户停止（如 ESC）→ 流程结束；本命令已含上一条改动，撤销组非空
                _pendingCycle.TryRemove(ptr, out _);
                return;
            }

            _pendingCycleData[ptr] = nextData;
            SendCommand(db, CycleRouterCommandName);
        }

        /// <summary>
        /// 操作路由命令入口：取出当前活动文档对应的待执行操作并执行一次（一个命令撤销组）。
        /// </summary>
        internal static void ExecutePendingOperation()
        {
            var doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null || doc.Database == null || doc.Database.IsDisposed) return;

            var db = doc.Database;
            var ptr = db.UnmanagedObject;

            if (!_pendingOperations.TryGetValue(ptr, out var queue)) return;
            if (!queue.TryDequeue(out var operation)) return;

            using (EventSuppressor.Suppress(db))
            {
                operation(db);
            }
        }

        /// <summary>
        /// 发送路由命令触发执行。
        /// <para>只在"本轮所有交互提示均已结束、命令即将返回"时调用，确保队列中的 ESC 不会被活动提示消费。</para>
        /// </summary>
        private static void SendCommand(Database db, string commandName)
        {
            var doc = Application.DocumentManager.GetDocument(db);
            if (doc == null) return;
            doc.SendStringToExecute($"\x001b{commandName}\n", true, false, false);
        }
    }

    /// <summary>
    /// 多步骤路由命令（架构级、业务无关）。
    /// <para>顶层命令：每次执行为一个独立命令撤销组，UNDO/REDO 由命令级机制保证可靠。</para>
    /// <list type="bullet">
    ///   <item><c>TSY_XX_CADPLUGS_CYCLE_STEP</c>：多轮循环交互流程（<see cref="MultipleStepsScope.RunCycle"/>）</item>
    ///   <item><c>TSY_XX_CADPLUGS_OPERATION</c>：纯数据多次操作（<see cref="MultipleStepsScope.Execute"/>）</item>
    /// </list>
    /// </summary>
    public class MultipleStepsRouterCommand
    {
        /// <summary>
        /// 执行当前活动文档的一轮循环步骤。
        /// </summary>
        [CommandMethod("TSY_XX_CADPLUGS_CYCLE_STEP")]
        public void RunCycleStep()
        {
            try
            {
                MultipleStepsScope.ExecutePendingCycle();
            }
            catch (System.Exception ex)
            {
                FrameworkLogger.Log($"[MultipleStepsScope] 循环步骤路由命令异常: {ex.Message}");
            }
        }

        /// <summary>
        /// 执行当前活动文档的一次纯数据操作。
        /// </summary>
        [CommandMethod("TSY_XX_CADPLUGS_OPERATION")]
        public void RunOperation()
        {
            try
            {
                MultipleStepsScope.ExecutePendingOperation();
            }
            catch (System.Exception ex)
            {
                FrameworkLogger.Log($"[MultipleStepsScope] 操作路由命令异常: {ex.Message}");
            }
        }
    }
}
