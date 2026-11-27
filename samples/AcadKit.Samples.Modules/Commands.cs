using AcadKit.CadTools;
using AcadKit.Core;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using XX.CADPlugs.Model;
using XX.CADPlugs.Model.Dtos;
using XX.CADPlugs.Model.Models;
using XX.CADPlugs.Service.Cache;

namespace XX.CADPlugs.Modules
{
    /// <summary>
    /// 示例命令：演示使用 RuntimeCacheService 保存 / 读取 DemoDto 对应的 NOD 数据。
    ///
    /// <para>演示链路：</para>
    /// <list type="number">
    ///   <item><b>AKDEMO_SAVE</b>：拾取一个块参照 → 组装 DemoModel（实体强引用）
    ///         → AutoMapper 转 DemoDto（HandleId 解耦）→ 保存到图纸 NOD；</item>
    ///   <item><b>AKDEMO_LOAD</b>：从 NOD 读回 DemoDto → AutoMapper 还原 DemoModel
    ///         （HandleId → 实体）→ 输出校验。</item>
    /// </list>
    ///
    /// <para>撤销示例（框架能力之三：撤销重做数据一致性）：</para>
    /// <list type="number">
    ///   <item><b>AKDEMO_UNDO_SINGLE</b>：BusinessScope —— 单次操作（实体改动 + NOD 写入）
    ///         分组成一个撤销步，一次 U 全部回滚；</item>
    ///   <item><b>AKDEMO_UNDO_MULTI</b>：MultipleStepsScope.Execute —— 多条纯数据操作，
    ///         每条一个命令撤销组，可逐条反复撤销/重做；</item>
    ///   <item><b>AKDEMO_UNDO_CYCLE</b>：MultipleStepsScope.RunCycle —— 多轮循环交互
    ///         （连续选点画圆，所见即所得），每轮一个撤销组；</item>
    ///   <item><b>AKDEMO_UNDO_NONCMD</b>：NonCommandScope —— 命令外（非模态窗体回调）
    ///         场景的撤销分组调用形态。</item>
    /// </list>
    ///
    /// <para>撤销示例的共同效果：Undo/Redo 时缓存失效中间件自动失效缓存，
    ///       下一次读取从 NOD 取到与撤销状态一致的数据（不会脏读）。</para>
    ///
    /// <para>要点：</para>
    /// <list type="bullet">
    ///   <item>RuntimeCacheService 写路径 = 更新缓存 + 同步 Flush（同一撤销步落盘 NOD），
    ///         Undo/Redo 时由缓存失效中间件自动保持一致；</item>
    ///   <item>DTO 上已打 [AutoRegisterDataModel]，框架 Init 时自动纳入失效管理，
    ///         无需手写注册代码。</item>
    /// </list>
    /// </summary>
    public class Commands
    {
        /// <summary>演示数据在 NOD 中的用户标识（框架会自动附加插件前缀）</summary>
        private const string DemoKey = "DEMO_DATA";

        /// <summary>
        /// 保存演示：把选中的块参照以 HandleId 形式存入图纸 NOD。
        /// </summary>
        [CommandMethod("AKDEMO_SAVE")]
        public void SaveDemo()
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            Editor ed = doc.Editor;
            Database db = doc.Database;

            // 1. 拾取一个块参照
            PromptEntityResult per = ed.GetEntity("\n请选择一个块参照: ");
            if (per.Status != PromptStatus.OK) return;

            // 2. 组装内存模型（运行期强引用实体）
            DemoModel model;
            long blockRefHandleValue;
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                var blockRef = tr.GetObject(per.ObjectId, OpenMode.ForRead) as BlockReference;
                if (blockRef == null)
                {
                    ed.WriteMessage("\n[Demo] 所选对象不是块参照。");
                    return;
                }
                // ★ 在事务内取出 Handle 值：事务 Dispose 后 blockRef 为悬空对象，
                //   不能在事务外再访问 model.BlockRef.Handle。
                blockRefHandleValue = blockRef.Handle.Value;
                model = new DemoModel { Name = "DemoBlock", BlockRef = blockRef };
                tr.Commit();
            }

            // 3. 保存到 NOD：Model → Dto 由 AutoMapper 完成（实体 → HandleId），
            //    RuntimeCacheService 负责"更新缓存 + 同步 Flush 落盘"
            RuntimeCacheService<DemoDto, DemoModel>.SaveSingle(db, model, DemoKey,
                (m, d) => m.MapTo<DemoModel, DemoDto>());

            ed.WriteMessage("\n[Demo] 已保存到 NOD: key={0}, Name={1}, BlockRefHandle={2}",
                DemoKey, model.Name, blockRefHandleValue);
        }

        /// <summary>
        /// 读取演示：从图纸 NOD 取回 DemoDto 并还原为内存模型。
        /// </summary>
        [CommandMethod("AKDEMO_LOAD")]
        public void LoadDemo()
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            Editor ed = doc.Editor;
            Database db = doc.Database;

            // 从 NOD 读取：Dto → Model 由 AutoMapper 完成（HandleId → 实体）
            DemoModel model = RuntimeCacheService<DemoDto, DemoModel>.GetSingle(db, DemoKey,
                (dto, d) => dto.MapTo<DemoDto, DemoModel>());

            if (model?.BlockRef == null)
            {
                ed.WriteMessage("\n[Demo] NOD 中暂无数据，请先执行 AKDEMO_SAVE。");
                return;
            }

            ed.WriteMessage("\n[Demo] 读取成功: Name={0}, BlockRefHandle={1}",
                model.Name, model.BlockRef.Handle.Value);
        }

        // ============================ 撤销使用示例 ============================

        /// <summary>向模型空间画一个圆的公共助手（实体改动走 CadTransaction 统一入口）</summary>
        private static ObjectId AppendCircle(Database db, Document doc, Point3d center, double radius)
        {
            return CadTransaction.Run(db, doc, tr =>
            {
                var bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                var ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
                var circle = new Circle(center, Vector3d.ZAxis, radius);
                ObjectId id = ms.AppendEntity(circle);
                tr.AddNewlyCreatedDBObject(circle, true);
                return id;
            });
        }

        /// <summary>
        /// 撤销示例 1：BusinessScope —— 单次操作 = 一个撤销步。
        /// <para>把"画圆（实体改动）+ 写 NOD（数据持久化）"包进同一个 BusinessScope：
        /// 进入时开启 COM 撤销标记，<see cref="BusinessScope.Flush"/> 在标记内同步落盘，
        /// Dispose 关闭标记。执行后按一次 U：圆消失且 NOD 数据一并回滚。</para>
        /// <para>注意限制：COM 撤销标记 REDO 时不重建，仅适用于"单次操作可反复撤销/重做"；
        /// 需要多条逐条反复撤销/重做请改用 AKDEMO_UNDO_MULTI / AKDEMO_UNDO_CYCLE 的形态。</para>
        /// </summary>
        [CommandMethod("AKDEMO_UNDO_SINGLE")]
        public void UndoSingleDemo()
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            Editor ed = doc.Editor;
            Database db = doc.Database;

            using (BusinessScope scope = BusinessScope.Start(db))
            {
                // 1. 实体改动：画一个圆
                ObjectId circleId = AppendCircle(db, doc, Point3d.Origin, 50);

                // 2. 数据写入：同步落盘 NOD（与实体改动同一撤销步）
                var model = new DemoModel { Name = "UndoSingle" };
                RuntimeCacheService<DemoDto, DemoModel>.SaveSingle(db, model, "DEMO_UNDO_SINGLE",
                    (m, d) => m.MapTo<DemoModel, DemoDto>());

                scope.Flush(); // 确保缓存层挂起变更在撤销组内刷写
                ed.WriteMessage("\n[Demo-Undo1] 已画圆(Handle={0})并写入 NOD。按 U 一次即可全部回滚。",
                    circleId.Handle.Value);
            } // Dispose：关闭撤销标记（异常时由 finally 兜底，不污染撤销栈）
        }

        /// <summary>
        /// 撤销示例 2：MultipleStepsScope.Execute —— 纯数据多次操作，逐条反复撤销/重做。
        /// <para>一次调用排队 3 条操作，每条被路由到一条独立的顶层命令
        /// （TSY_XX_CADPLUGS_OPERATION）中执行 = 各自独立的命令撤销组。
        /// 命令级 UNDO/REDO 由 AutoCAD 原生机制保证，REDO 时正确重建撤销组——
        /// 这是"逐条撤销 + 可反复重做"唯一可靠的机制。</para>
        /// <para>执行后连续按 U：圆按 3→2→1 逆序逐个消失，REDO 可逐个恢复。</para>
        /// </summary>
        [CommandMethod("AKDEMO_UNDO_MULTI")]
        public void UndoMultiDemo()
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            Editor ed = doc.Editor;
            Database db = doc.Database;

            for (int i = 1; i <= 3; i++)
            {
                int step = i; // 闭包捕获：每条操作绑定自己的序号
                MultipleStepsScope.Execute(db, targetDb =>
                {
                    AppendCircle(targetDb, doc, new Point3d(step * 120, 0, 0), 30);

                    var model = new DemoModel { Name = "UndoMulti_" + step };
                    RuntimeCacheService<DemoDto, DemoModel>.SaveSingle(targetDb, model, "DEMO_UNDO_MULTI_" + step,
                        (m, d) => m.MapTo<DemoModel, DemoDto>());
                });
            }

            // 操作异步执行（本命令返回后由命令队列逐条驱动）
            ed.WriteMessage("\n[Demo-Undo2] 已排队 3 条操作（各一个撤销组）。连续 U 逐条撤销，REDO 逐条重做。");
        }

        /// <summary>
        /// 撤销示例 3：MultipleStepsScope.RunCycle —— 多轮循环交互，逐条反复撤销/重做。
        /// <para>连续选点画圆：interact 选点（ESC/右键返回 null 结束），modify 在独立命令撤销组内
        /// 画上一轮的圆 + 写 NOD，所见即所得。典型场景：线缆调整、批量放置。</para>
        /// <para>结束后按 U：圆按放置逆序逐个撤销，REDO 逐个恢复——每轮都是可靠的命令撤销组。</para>
        /// </summary>
        [CommandMethod("AKDEMO_UNDO_CYCLE")]
        public void UndoCycleDemo()
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            Editor ed = doc.Editor;
            Database db = doc.Database;

            ed.WriteMessage("\n[Demo-Undo3] 连续选点画圆，ESC/右键结束；结束后可逐条 U/REDO。");

            MultipleStepsScope.RunCycle(db,
                interact: targetDb =>
                {
                    // 交互下一段：选圆心（返回 null 表示用户停止，流程结束）
                    PromptPointResult ppr = doc.Editor.GetPoint("\n指定圆心 [ESC 结束]: ");
                    return ppr.Status == PromptStatus.OK ? (object)ppr.Value : null;
                },
                modify: (targetDb, data) =>
                {
                    // 改动上一段：在 TSY_XX_CADPLUGS_CYCLE_STEP 命令撤销组内执行
                    var center = (Point3d)data;
                    AppendCircle(targetDb, doc, center, 25);

                    var model = new DemoModel { Name = "UndoCycle" };
                    RuntimeCacheService<DemoDto, DemoModel>.SaveSingle(targetDb, model, "DEMO_UNDO_CYCLE",
                        (m, d) => m.MapTo<DemoModel, DemoDto>());
                });
        }

        /// <summary>
        /// 撤销示例 4：NonCommandScope —— 命令外（非模态窗体按钮回调）场景的撤销分组。
        /// <para>真实用法是非模态窗体的按钮事件里调用（本命令仅为演示调用形态）：
        /// Execute 内部自动 Document.LockDocument()、抑制事件风暴、开启撤销标记、
        /// 结束时落盘——窗体回调里一行解决"命令外改图"的全部样板。</para>
        /// <para>同样受 COM 标记限制：仅单次操作可靠；窗体里连续多次操作请逐次调用
        /// MultipleStepsScope.Execute（见 AKDEMO_UNDO_MULTI）。</para>
        /// </summary>
        [CommandMethod("AKDEMO_UNDO_NONCMD")]
        public void UndoNonCommandDemo()
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            Editor ed = doc.Editor;
            Database db = doc.Database;

            NonCommandScope.Execute(db, () =>
            {
                AppendCircle(db, doc, new Point3d(0, 120, 0), 40);

                var model = new DemoModel { Name = "UndoNonCmd" };
                RuntimeCacheService<DemoDto, DemoModel>.SaveSingle(db, model, "DEMO_UNDO_NONCMD",
                    (m, d) => m.MapTo<DemoModel, DemoDto>());
            });

            ed.WriteMessage("\n[Demo-Undo4] 命令外形态执行完毕（自动加锁+事件抑制+撤销标记+落盘），按 U 一次回滚。");
        }
    }
}
