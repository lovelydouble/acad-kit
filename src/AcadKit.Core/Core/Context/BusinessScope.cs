using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using System;

namespace AcadKit.Core
{
    /// <summary>
    /// 业务作用域：通用撤销标记原语——把一段业务分组为<b>一个撤销步</b>。
    ///
    /// <para><b>适用场景</b></para>
    /// <list type="bullet">
    ///   <item><b>命令外</b>（非模态窗体回调、定时器业务等）：把"实体改动 + NOD 写入"分组成一个撤销步，
    ///     一次 UNDO 全部回滚——一般通过 <see cref="NonCommandScope"/> 便捷入口使用</item>
    ///   <item><b>命令内</b>（Ribbon 命令 / 自定义命令）：逐条 <c>Start</c> 实现"命令内逐条撤销"
    ///     （如连续画多条线，每条线一个 <c>BusinessScope</c> = 一个撤销标记 = 一个撤销步）</item>
    /// </list>
    ///
    /// <para><b>使用方式</b></para>
    /// <code>
    /// using (var scope = BusinessScope.Start(db))
    /// {
    ///     // 业务逻辑：改模型、UpdateData（数据写入）
    ///     scope.Flush();  // 同步刷写 NOD（在撤销组内）
    /// } // 关闭撤销标记 + 退出作用域
    /// </code>
    ///
    /// <para><b>要点</b></para>
    /// <list type="bullet">
    ///   <item>进入时开启撤销标记（StartUndoMark），保证实体改动与 NOD 写入同一撤销步</item>
    ///   <item>Dispose 用 try/finally 确保异常时也关闭撤销标记，避免孤儿标记污染撤销栈</item>
    ///   <item><b>不支持嵌套</b>：内层 BusinessScope 将被 <see cref="NonCommandScope"/> 自动中和（并入外层撤销步）；
    ///     需逐条撤销时，各条业务<b>串行</b>使用各自 BusinessScope，而非嵌套</item>
    ///   <item>命令外"整段一步"优先用 <see cref="NonCommandScope.Execute(Database, Action, bool)"/>（含事件抑制 + 落盘）</item>
    /// </list>
    ///
    /// <para><b>使用场景限制（重要）</b></para>
    /// <list type="bullet">
    ///   <item>撤销分组为 <b>COM 撤销标记</b>（StartUndoMark/EndUndoMark）：<b>REDO 时不会重建标记</b>，
    ///     因此 <b>多次操作、逐条反复撤销/重做不可靠</b>（第一次撤销/重做成功，第二次撤销会越过标记多撤销）。
    ///     命令内"逐条撤销"（连续多个 <c>BusinessScope</c>）同样受此限制</item>
    ///   <item><b>仅适用于"单次操作"</b>（一次操作一个标记，这一个操作可反复撤销/重做）；
    ///     或"多次操作但不要求逐条反复撤销/重做"的业务（如只撤销一次、不强求重复重做）</item>
    ///   <item>需要<b>"多次操作、逐条反复撤销/重做"</b>时（无论命令内还是命令外），
    ///     请改用 <see cref="MultipleStepsScope"/>：
    ///     <b>交互型循环流程</b>用 <see cref="MultipleStepsScope.RunCycle"/>，
    ///     <b>纯数据多次操作</b>用 <see cref="MultipleStepsScope.Execute"/>（每条操作一条独立命令）</item>
    /// </list>
    /// </summary>
    public sealed class BusinessScope : IDisposable
    {
        private readonly Database _db;
        private readonly DocumentLock _docLock;
        private bool _disposed;

        private BusinessScope(Database db, DocumentLock docLock)
        {
            _db = db;
            _docLock = docLock;
        }

        /// <summary>
        /// 开启业务作用域：进入操作作用域并开启撤销标记。
        /// <para>命令外（无活动命令/作用域）自动获取 <c>Document.LockDocument()</c> 并随作用域释放，
        /// 保证作用域内的实体改动 + NOD 写入不会抛 <c>eLockViolation</c>；命令内不加锁（命令自带文档锁）。</para>
        /// </summary>
        public static BusinessScope Start(Database db)
        {
            if (db == null) throw new ArgumentNullException(nameof(db));

            // ★ 嵌套诊断：BusinessScope 不支持嵌套，Nested 时两个 StartUndoMark 会叠加，
            // 撤销分组语义不可靠。仅告警不抛异常，避免破坏公开语义。
            if (OperationScope.IsActive(db))
                FrameworkLogger.Log("[BusinessScope] 检测到嵌套启动，撤销分组可能不可靠；请串行使用各 BusinessScope。");

            // ★ 命令外自动加文档锁（命令内已有命令自带文档锁，无需重复加锁）
            var scope = new BusinessScope(db, TryLockDocument(db));
            OperationScope.Enter(db);
            StartUndoMark(db);
            return scope;
        }

        /// <summary>
        /// 尝试获取目标图纸的文档锁（命令外写库必需），失败时静默降级返回 null。
        /// </summary>
        private static DocumentLock TryLockDocument(Database db)
        {
            try
            {
                return Application.DocumentManager.GetDocument(db)?.LockDocument();
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// 在作用域内同步刷写当前图纸的所有脏数据到 NOD。
        /// </summary>
        public void Flush()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(BusinessScope));
            CacheInvalidatorFacade.Flush(_db);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try
            {
                EndUndoMark(_db);
            }
            finally
            {
                OperationScope.Exit(_db);
                _docLock?.Dispose();
            }
        }

        private static void StartUndoMark(Database db)
        {
            try
            {
                Document doc = Application.DocumentManager.GetDocument(db);
                if (doc != null)
                {
                    dynamic comDoc = doc.GetAcadDocument();
                    comDoc.StartUndoMark();
                }
            }
            catch (Exception ex)
            {
                // COM 不可用时降级（如非交互式会话），但必须告警：
                // 撤销标记未建立意味着本次写入落在撤销步外，UNDO 无法回滚。
                FrameworkLogger.Log($"[BusinessScope] StartUndoMark 失败，撤销分组失效: {ex.Message}");
            }
        }

        private static void EndUndoMark(Database db)
        {
            try
            {
                Document doc = Application.DocumentManager.GetDocument(db);
                if (doc != null)
                {
                    dynamic comDoc = doc.GetAcadDocument();
                    comDoc.EndUndoMark();
                }
            }
            catch (Exception ex)
            {
                FrameworkLogger.Log($"[BusinessScope] EndUndoMark 失败，撤销分组可能残留: {ex.Message}");
            }
        }
    }
}
