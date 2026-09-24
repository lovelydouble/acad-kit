using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using TSY.XX.CADPlugs.Infrastructure.Attributes;
using TSY.XX.CADPlugs.Infrastructure.Core;
using TSY.XX.CADPlugs.Infrastructure.Events;
using TSY.XX.CADPlugs.Infrastructure.Pipeline;

namespace Crfsdi.Cabling.UI.Events.Demo
{
    /// <summary>
    /// 【示例模块】演示继承 <see cref="ModuleEventBase"/>（约定式基类）时，
    /// <b>全部事件</b>的完整用法。
    ///
    /// <para><b>约定式 vs 强制式</b></para>
    /// <list type="bullet">
    ///   <item><see cref="ModuleEventBase"/>：生命周期方法可自由重写，会话/采集/撤销判定需手动编写
    ///     （本示例）；适合需要完全自定义流程的模块</item>
    ///   <item><see cref="SimpleModuleEventBase"/>：sealed 接管生命周期，只开放结构化扩展点，
    ///     自动保证事件风暴治理与撤销一致性（见 SimpleDemoEvent）</item>
    /// </list>
    ///
    /// <para><b>本示例覆盖全部事件</b></para>
    /// <list type="number">
    ///   <item>文档级：<see cref="OnDocumentCreated"/> / <see cref="OnDocumentActivated"/> / <see cref="OnDocumentToBeDestroyed"/></item>
    ///   <item>命令级：<see cref="OnCommandWillStart"/> / <see cref="OnCommandEnded"/></item>
    ///   <item>数据库级：<see cref="OnObjectOpenedForModify"/> / <see cref="OnObjectErased"/> /
    ///     <see cref="OnObjectAppended"/> / <see cref="OnObjectModified"/> / <see cref="OnBeginSave"/></item>
    /// </list>
    /// </summary>
    //[AutoRegisterModule]
    public class DemoEvent : ModuleEventBase
    {
        // ============================================================
        // 1. 模块基本要素
        // ============================================================

        public override string Name => "全部事件示例模块";

        /// <summary>
        /// 会话标识：必须独立唯一，禁止与其他模块共享。
        /// </summary>
        private const string SESSION_ID = "DemoModule";

        // ============================================================
        // 2. 文档级事件
        // ============================================================

        /// <summary>
        /// 文档创建：图纸新建或打开时触发（无命令对应）。
        /// </summary>
        protected override void OnDocumentCreated(DocumentCreatedArgs args)
        {
            Debug.WriteLine($"[Demo] 文档创建: {args.Document?.Name}");
            // 示例：初始化本模块所需的运行时数据
        }

        /// <summary>
        /// 文档激活：用户切换到不同图纸时触发（无命令对应）。
        /// </summary>
        protected override void OnDocumentActivated(DocumentActivatedArgs args)
        {
            Debug.WriteLine($"[Demo] 文档激活: {args.Document?.Name}");
            // 示例：刷新界面状态、切换当前图纸上下文
        }

        /// <summary>
        /// 文档销毁前：图纸关闭时触发（无命令对应）。
        /// </summary>
        protected override void OnDocumentToBeDestroyed(DocumentToBeDestroyedArgs args)
        {
            Debug.WriteLine($"[Demo] 文档销毁: {args.Document?.Name}");
            // 示例：释放本模块缓存、清理会话
            if (args.Document?.Database != null)
                OperationSessionManager.EndSession(args.Document.Database);
        }

        // ============================================================
        // 3. 命令级事件
        // ============================================================

        /// <summary>
        /// 命令开始：命中关注命令（ERASE / PASTECLIP）才开启会话。
        /// </summary>
        protected override void OnCommandWillStart(Database db, CommandWillStartArgs args)
        {
            if (!IsTargetCommand(args.GlobalCommandName)) return;

            // 预热业务缓存（可选）
            // RuntimeCacheService<YourDto, YourModel>.GetList(db, "YourKey");

            // 开启会话（记录命令名，用于 IsUndoRedo 自动判定）
            OperationSessionManager.StartSession(db, SESSION_ID,
                new OperationContext { CommandName = args.GlobalCommandName });
        }

        /// <summary>
        /// 命令结束（ERASE / PASTECLIP）：弹出会话、判根命令、按命令名分发业务（唯一写库点）。
        /// </summary>
        protected override void OnCommandEnded(Database db, CommandEndedArgs args)
        {
            if (!IsTargetCommand(args.GlobalCommandName)) return;

            using (var ctx = OperationSessionManager.PopSession(db, SESSION_ID) as OperationContext)
            {
                if (ctx == null) return;
                // 根命令判定 + 撤销/重做命令过滤（防止撤销时用脏数据覆写 NOD）
                if (OperationSessionManager.HasSession(db, SESSION_ID) || ctx.IsUndoRedo)
                    return;

                switch (ctx.CommandName)
                {
                    case "ERASE":
                        HandleErase(db, ctx);
                        break;
                    case "PASTECLIP":
                        HandleAppend(db, ctx);
                        break;
                    default:
                        break;
                }
            }
        }

        // ============================================================
        // 4. 数据库级事件（中间事件：只采集 Handle + 类型 + 业务数据）
        // ============================================================

        /// <summary>
        /// 打开待修改：对应<b>修改类命令</b>（MOVE / GRIP_STRETCH / EATTEDIT / ATTEDIT / DDATTE），
        /// 对象被打开为写、尚未修改时触发（修改前最先触发）。
        /// <para>⚠️ 只能访问 Handle，读取属性可能抛异常。
        /// 注：本模块 IsTargetCommand 仅含 ERASE/PASTECLIP，故修改类命令不会为本模块开启会话。</para>
        /// </summary>
        protected override void OnObjectOpenedForModify(Database db, ObjectOpenedForModifyArgs args)
        {
            var ctx = GetActiveSession(db);
            if (ctx == null) return;
            if (args.DBObject is Entity e)
                ctx.AddEntity(e.Handle, e.GetType().Name);
        }

        /// <summary>
        /// 删除：对应<b>删除类命令</b>（ERASE / CUTCLIP）。
        /// <para>⚠️ 对象已被标记 Erased，只能访问 Handle / GetType()，不能访问 Layer 等属性。</para>
        /// </summary>
        protected override void OnObjectErased(Database db, ObjectErasedArgs args)
        {
            var ctx = GetActiveSession(db);
            if (ctx == null) return;
            if (args.ErasedObject is Entity e)
                ctx.AddEntity(e.Handle, e.GetType().Name);
        }

        /// <summary>
        /// 追加：对应<b>新增类命令</b>（PASTECLIP / DROPGEOM / COPY）。
        /// <para>⚠️ 新对象属性可能未完全初始化，只能访问 Handle。</para>
        /// </summary>
        protected override void OnObjectAppended(Database db, ObjectAppendedArgs args)
        {
            var ctx = GetActiveSession(db);
            if (ctx == null) return;
            if (args.AppendedObject is Entity e)
            {
                // 使用带业务数据的重载：单个 Handle 对应的业务数据
                ctx.AddEntity(e.Handle, e.GetType().Name, $"appended:{e.GetType().Name}");

                // ★ 跨实体综合业务数据：累计追加数量（IntegratedBusinessData 为 object，可放任意汇总数据）
                ctx.IntegratedBusinessData = ctx.IntegratedBusinessData == null
                    ? 1
                    : (int)ctx.IntegratedBusinessData + 1;
            }
        }

        /// <summary>
        /// 修改：对应<b>修改类命令</b>（MOVE / GRIP_STRETCH / EATTEDIT / ATTEDIT / DDATTE），
        /// 对象属性/几何变更后触发（不含删除/追加）；同一实体可能多次触发需去重。
        /// </summary>
        protected override void OnObjectModified(Database db, ObjectModifiedArgs args)
        {
            var ctx = GetActiveSession(db);
            if (ctx == null) return;
            if (args.ModifiedObject is Entity e)
                ctx.AddEntity(e.Handle, e.GetType().Name);
        }

        /// <summary>
        /// 保存前：对应<b>保存操作</b>（QSAVE / SAVE / SAVEAS / 自动保存），框架在此刷写脏数据到 NOD。
        /// </summary>
        protected override void OnBeginSave(Database db, BeginSaveArgs args)
        {
            Debug.WriteLine($"[Demo] 保存前事件: {db?.Filename}");
            // 示例：通常无需额外处理——框架 BeginSave 已统一刷写；此处可用于保存前自检
        }

        // ============================================================
        // 5. 业务处理方法
        // ============================================================

        /// <summary>
        /// 处理删除。
        /// </summary>
        private void HandleErase(Database db, OperationContext ctx)
        {
            foreach (var entity in ctx.Entities)
            {
                //Debug.WriteLine($"[Demo] ERASE: {entity.TypeName} Handle={entity.Handle} BusinessData={entity.BusinessData}");
            }

            // ★ 真实业务写库示例（替换为你的 DTO/Model 类型）：
            // var list = RuntimeCacheService<YourDto, YourModel>.GetList(db, "YourKey");
            // foreach (var e in ctx.Entities)
            //     if (e.TypeName == "Polyline") YourService.Delete(list, e.Handle);
            // RuntimeCacheService<YourDto, YourModel>.SaveList(db, list, "YourKey");
            // —— SaveList 内置同步 Flush（在命令撤销步内落盘）
        }

        /// <summary>
        /// 处理粘贴/新增。
        /// </summary>
        private void HandleAppend(Database db, OperationContext ctx)
        {
            // ★ 读取采集阶段汇总的综合业务数据（如本次追加的实体总数）
            if (ctx.IntegratedBusinessData != null)
                Debug.WriteLine($"[Demo] 综合业务数据(本次追加数): {ctx.IntegratedBusinessData}");

            foreach (var entity in ctx.Entities)
            {
                //Debug.WriteLine($"[Demo] PASTECLIP: {entity.TypeName} Handle={entity.Handle} BusinessData={entity.BusinessData}");
            }

            // 若此业务路径不在命令内（如 Ribbon 直接回调），用 BusinessScope 提供撤销分组 + 同步刷写：
            // using (var scope = BusinessScope.Start(db))
            // {
            //     ...业务（UpdateData/SaveList）...
            //     scope.Flush();
            // }
        }

        // ============================================================
        // 6. 辅助方法
        // ============================================================

        /// <summary>
        /// 关注哪些命令（命中才开启会话/处理）。
        /// </summary>
        private bool IsTargetCommand(string commandName)
            => commandName == "ERASE" || commandName == "PASTECLIP";

        /// <summary>
        /// 获取当前活动会话（已统一处理 程序化操作抑制 / 无会话 / 撤销重做 过滤）。
        /// </summary>
        private OperationContext GetActiveSession(Database db)
        {
            // 程序化写入实体时跳过（如本模块/其他模块通过代码创建实体）——按当前文档判断
            if (EventSuppressor.IsSuppressed(db)) return null;

            var ctx = OperationSessionManager.GetSession<OperationContext>(db, SESSION_ID);
            if (ctx == null || ctx.IsUndoRedo) return null;
            return ctx;
        }
    }
}
