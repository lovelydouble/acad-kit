using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using System;

namespace TSY.XX.CADPlugs.Infrastructure.Core
{
    /// <summary>
    /// 命令外业务统一入口：撤销分组（命令外）+ 事件抑制 + 同步落盘。
    ///
    /// <para><b>适用场景</b></para>
    /// <list type="bullet">
    ///   <item><b>非模态窗体回调</b>（命令结束后执行）：必须用 <see cref="Execute(Database, Action)"/> 显式传
    ///     "窗体打开时捕获的 db"，避免用户在窗体打开期间切换图纸导致操作错图</item>
    ///   <item>Timer / Application.Idle / 后台回调、非窗体的即时业务</item>
    /// </list>
    ///
    /// <para><b>使用边界（重要）</b></para>
    /// <list type="bullet">
    ///   <item>仅用于<b>命令外</b>路径。命令内（Ribbon 直接处理 / 模态窗体 / 自定义命令）应由命令提供撤销分组，
    ///     用 <c>EventSuppressor.Suppress(db)</c> + <c>BusinessScope</c> 同步 Flush，无需本类</item>
    ///   <item>若<b>误用于命令内</b>：自动中和——不开启撤销标记，业务并入命令撤销步（不会产生嵌套标记/碎片化）</item>
    ///   <item>每次调用 = 一个撤销步（命令外）；需逐条撤销时，每条业务各调用一次本方法</item>
    ///   <item>必须在主线程调用（CAD API 限制）</item>
    ///   <item><b>自动文档锁</b>：命令外路径（非模态回调等，无命令自动锁）自动获取 <c>Document.LockDocument()</c>，
    ///     覆盖整段业务 + 落盘，避免写实体/写 NOD 时抛 <c>eLockViolation</c>；命令内不加锁（命令自带文档锁）</item>
    ///   <item><b>条件化落盘</b>：仅当业务产生了脏 NOD 数据才刷写（不修改 NOD 的业务不会提前落盘其他模块数据）</item>
    /// </list>
    ///
    /// <para><b>按业务场景选择</b></para>
    /// <list type="bullet">
    ///   <item><b>既改实体又写 NOD</b>：✅ 包（设计目标场景，实体+NOD 一步撤销）</item>
    ///   <item><b>只改实体 / 只写 NOD</b>：✅ 包（撤销分组正确）</item>
    ///   <item><b>既不改实体也不写 NOD</b>（纯计算/只读/UI）：❌ <b>不要包</b>——会生成空撤销步；
    ///     若确需包，传 <c>createUndoMark: false</c> 避免空标记</item>
    /// </list>
    ///
    /// <para><b>使用场景限制（重要）</b></para>
    /// <list type="bullet">
    ///   <item>内部撤销分组为 <b>COM 撤销标记</b>（StartUndoMark/EndUndoMark）：<b>REDO 时不会重建标记</b>，
    ///     因此 <b>多次操作、逐条反复撤销/重做不可靠</b>（第一次撤销/重做成功，第二次撤销会越过标记多撤销）</item>
    ///   <item><b>仅适用于"单次操作"</b>（一次操作一个标记，这一个操作可反复撤销/重做）；
    ///     或"多次操作但不要求逐条反复撤销/重做"的业务（如只撤销一次、不强求重复重做）</item>
    ///   <item>需要<b>"多次操作、逐条反复撤销/重做"</b>时（无论命令内还是命令外），
    ///     请改用 <see cref="MultipleStepsScope"/>：
    ///     <b>交互型循环流程</b>用 <see cref="MultipleStepsScope.RunCycle"/>，
    ///     <b>纯数据多次操作</b>用 <see cref="MultipleStepsScope.Execute"/>（每条操作一条独立命令）</item>
    /// </list>
    /// </summary>
    public static class NonCommandScope
    {
        /// <summary>
        /// 便捷重载：以"执行时刻的当前活动文档"为目标。
        /// <para>仅用于"确定当刻活动图即目标、且业务期间不切换图纸"的同步场景；
        /// <b>非模态窗体必须使用显式 db 重载</b>（避免窗体打开期间切图导致操作错图）。</para>
        /// </summary>
        public static void Execute(Action business)
        {
            var db = Application.DocumentManager.MdiActiveDocument?.Database;
            if (db == null)
                throw new InvalidOperationException("NonCommandScope.Execute 无法获取当前活动文档（无活动图纸）");
            Execute(db, business);
        }

        /// <summary>
        /// 命令外业务统一入口（推荐）：对<b>指定图纸</b>执行。
        /// <para>内部：事件抑制 + （命令外且 <paramref name="createUndoMark"/> 时）撤销分组 + <b>条件化落盘</b>
        /// （仅当业务产生了脏 NOD 数据才刷写）；命令内自动中和（不开启撤销标记）。</para>
        /// </summary>
        /// <param name="db">业务作用的目标图纸（非模态窗体传入打开时捕获的 db）</param>
        /// <param name="business">业务逻辑（可改实体 + UpdateData 等数据写入）</param>
        /// <param name="createUndoMark">是否开启撤销标记（默认 true）。
        /// 明确"可能不修改数据库"的纯计算/只读业务可传 <see langword="false"/>，避免产生空撤销步。</param>
        public static void Execute(Database db, Action business, bool createUndoMark = true)
        {
            if (db == null) throw new ArgumentNullException(nameof(db));
            if (business == null) throw new ArgumentNullException(nameof(business));

            // ★ CAD API 必须在主线程调用
            if (!MainThreadContext.IsMainThread)
                throw new InvalidOperationException("NonCommandScope.Execute 必须在主线程调用（CAD API 限制）");

            // ★ 命令内中和：目标图纸已处于命令/作用域内（Ribbon 命令、模态窗体、自定义命令）
            //   → 不开启撤销标记/作用域，由命令提供撤销分组（避免嵌套撤销标记、作用域污染）
            bool inCommand = OperationScope.IsActive(db);
            bool useMark = createUndoMark && !inCommand;

            // ★ 命令外自动加文档锁：非模态回调等无命令上下文 → 无自动文档锁，
            //   写实体/写 NOD 需 DocumentLock（否则 SaveToNod 写 NOD 抛 eLockViolation）。
            //   命令内不加锁（命令自带文档锁）；同线程嵌套 LockDocument 是安全的（引用计数）。
            using (var docLock = !inCommand ? TryLockDocument(db) : null)
            {
                using (EventSuppressor.Suppress(db))
                {
                    using (var scope = useMark ? BusinessScope.Start(db) : null)
                    {
                        business();

                        // ★ 条件化 Flush：仅当本图存在脏 NOD 数据才刷写。
                        //   业务既不改实体也不写 NOD（场景1）或只改实体（场景2）→ 无脏 → 跳过，
                        //   避免提前落盘其他模块的脏数据；写 NOD（场景3/4）→ 有脏 → 正常落盘。
                        if (CacheInvalidatorFacade.HasDirtyData(db))
                        {
                            if (scope != null) scope.Flush();
                            else CacheInvalidatorFacade.Flush(db);
                        }
                    }
                }
            }
        }

        /// <summary>
        /// 尝试获取目标图纸的文档锁（命令外写库必需）。
        /// <para>获取失败（找不到文档等异常）时静默降级返回 null，不阻断业务。</para>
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
    }
}
