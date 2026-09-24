using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using XX.CADPlugs.Model;
using XX.CADPlugs.Model.Dtos;
using XX.CADPlugs.Model.Models;
using XX.CADPlugs.Service.Service.Cache;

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
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                var blockRef = tr.GetObject(per.ObjectId, OpenMode.ForRead) as BlockReference;
                if (blockRef == null)
                {
                    ed.WriteMessage("\n[Demo] 所选对象不是块参照。");
                    return;
                }
                model = new DemoModel { Name = "DemoBlock", BlockRef = blockRef };
                tr.Commit();
            }

            // 3. 保存到 NOD：Model → Dto 由 AutoMapper 完成（实体 → HandleId），
            //    RuntimeCacheService 负责"更新缓存 + 同步 Flush 落盘"
            RuntimeCacheService<DemoDto, DemoModel>.SaveSingle(db, model, DemoKey,
                (m, d) => m.MapTo<DemoModel, DemoDto>());

            ed.WriteMessage("\n[Demo] 已保存到 NOD: key={0}, Name={1}, BlockRefHandle={2}",
                DemoKey, model.Name, model.BlockRef.Handle.Value);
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
    }
}
