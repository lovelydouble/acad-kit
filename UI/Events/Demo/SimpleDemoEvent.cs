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
    /// 【示例模块】演示如何基于 <see cref="SimpleModuleEventBase"/> 编写业务事件模块。
    ///
    /// <para><b>本示例覆盖</b></para>
    /// <list type="bullet">
    ///   <item><see cref="TargetCommands"/>：只关注"删除 + 粘贴"两类命令</item>
    ///   <item><see cref="TargetEntitiesOnObjectErased"/> / <see cref="TargetEntitiesOnObjectAppended"/>：
    ///     只采集 BlockReference / Polyline（修改/打开修改事件不订阅，自动走管道快速路径）</item>
    ///   <item><see cref="OnCommandWillStartEvent"/>：命令开始预热</item>
    ///   <item><see cref="OnCommandEndedEvent"/>：命令结束按命令名分发业务（唯一写库点）</item>
    ///   <item><see cref="OnObjectErasedEvent"/> / <see cref="OnObjectAppendedEvent"/>：轻量采集扩展点</item>
    ///   <item>文档级事件（OnBeginSave 等）仍可自由覆写</item>
    /// </list>
    ///
    /// <para><b>注意</b></para>
    /// 中间事件扩展点中<b>禁止写库/写 NOD</b>，只允许轻量采集；
    /// 真正的业务处理放在 <see cref="OnCommandEndedEvent"/>，由基类在命令撤销步内强制同步 Flush。
    /// </summary>
    //[AutoRegisterModule]
    public class SimpleDemoEvent : SimpleModuleEventBase
    {
        public override string Name => "简单示例模块";

        // ============================================================
        // 1. 关注哪些命令（命中才开启会话/采集/处理）
        // ============================================================
        public override IReadOnlyCollection<string> TargetCommands { get; } =
            new HashSet<string>
            {
                "ERASE",      // 删除（Del）
                "PASTECLIP",  // 粘贴（Ctrl+V）
            };

        // ============================================================
        // 2. 各事件分别关注哪些实体类型（声明式，空 = 该事件不采集）
        //    对应命令：删除(ERASE) / 追加(PASTECLIP)
        // ============================================================
        private static readonly Type[] _eraseTargets = { typeof(BlockReference), typeof(Polyline) };
        private static readonly Type[] _appendTargets = { typeof(BlockReference) };

        // 删除（ERASE）：采 BlockReference + Polyline
        protected override IReadOnlyCollection<Type> TargetEntitiesOnObjectErased => _eraseTargets;
        // 追加（PASTECLIP）：只采 BlockReference
        protected override IReadOnlyCollection<Type> TargetEntitiesOnObjectAppended => _appendTargets;
        // 修改（MOVE/GRIP_STRETCH） / 打开修改前：不覆写 → 空 → 自动不订阅（Phase 5：该事件不会被路由到本模块，甚至整条管道跳过）

        // ============================================================
        // 3. 命令开始事件（ERASE / PASTECLIP）：会话已启动，此处预热数据（禁止写库）
        // ============================================================

        /// <summary>
        /// 命令开始事件（ERASE / PASTECLIP）：会话已启动，此处预热数据（禁止写库）。
        /// </summary>
        protected override void OnCommandWillStartEvent(Database db, CommandWillStartArgs args)
        {
            // 示例：预热业务数据缓存（如 RuntimeCacheService.GetList(db, "Key")）
            // 此处仅演示，不写库。
        }

        // ============================================================
        // 4. 命令结束事件（ERASE / PASTECLIP）：按命令名分发业务（唯一写库点）
        // ============================================================

        /// <summary>
        /// 命令结束事件（ERASE / PASTECLIP）：按命令名分发业务（唯一写库点）。
        /// </summary>
        protected override void OnCommandEndedEvent(Database db, OperationContext ctx)
        {
            // 示例：读取采集阶段汇总的综合业务数据
            if (ctx.IntegratedBusinessData != null)
                Debug.WriteLine($"[SimpleDemo] 综合业务数据: {ctx.IntegratedBusinessData}");

            switch (ctx.CommandName)
            {
                case "ERASE":
                    HandleErase(db, ctx.Entities);
                    break;

                case "PASTECLIP":
                    HandlePaste(db, ctx.Entities);
                    break;

                default:
                    break;
            }
        }

        // ============================================================
        // 5. 中间事件采集扩展点（可选，仅采集，禁止写库）
        // ============================================================

        /// <summary>
        /// 删除事件采集扩展点（ERASE）：基类已记录 Handle + TypeName，这里可给
        /// <see cref="EntityIdentity.BusinessData"/> 附加单个 Handle 的业务数据。
        /// <para>⚠️ 注意：删除事件时对象已标记 Erased，只能访问 Handle/GetType()，
        /// 不能访问 Layer 等属性。</para>
        /// </summary>
        protected override void OnObjectErasedEvent(OperationContext ctx, Entity entity, EntityIdentity identity)
        {
            // 记录该 Handle 对应的业务数据（此处用类型名作示例，避免访问已删除对象的属性）
            identity.BusinessData = $"deleted:{entity.GetType().Name}";
        }

        /// <summary>
        /// 追加事件采集扩展点（PASTECLIP）：可同时记录单个 Handle 的业务数据和跨实体综合数据。
        /// </summary>
        protected override void OnObjectAppendedEvent(OperationContext ctx, Entity entity, EntityIdentity identity)
        {
            // 1. 记录单个 Handle 的业务数据
            identity.BusinessData = $"appended:{entity.GetType().Name}";

            // 2. 记录跨实体综合数据（累计计数）
            ctx.IntegratedBusinessData = ctx.IntegratedBusinessData == null
                ? 1
                : (int)ctx.IntegratedBusinessData + 1;
        }

        // ============================================================
        // 6. 业务处理方法（写库通过 SaveList 等，SaveList 内置同步 Flush）
        // ============================================================

        /// <summary>
        /// 处理删除（ERASE）。
        /// </summary>
        private void HandleErase(Database db, HashSet<EntityIdentity> entities)
        {
            foreach (var entity in entities)
            {
                // entity.TypeName 由基类按声明类型记录；entity.BusinessData 由采集扩展点附加
                //Debug.WriteLine($"[SimpleDemo] ERASE: {entity.TypeName} Handle={entity.Handle} BusinessData={entity.BusinessData}");
            }

            // ★ 真实业务示例（替换为你的 DTO/Model 类型）：
            // var list = RuntimeCacheService<YourDto, YourModel>.GetList(db, "YourKey");
            // foreach (var e in entities)
            //     if (e.TypeName == "Polyline") YourService.Delete(list, e.Handle, e.BusinessData);
            // RuntimeCacheService<YourDto, YourModel>.SaveList(db, list, "YourKey");
            // —— SaveList 内置同步 Flush，无需再手动 NodCache.Flush
        }

        /// <summary>
        /// 处理粘贴/新增（PASTECLIP）。
        /// </summary>
        private void HandlePaste(Database db, HashSet<EntityIdentity> entities)
        {
            foreach (var entity in entities)
            {
                //Debug.WriteLine($"[SimpleDemo] PASTECLIP: {entity.TypeName} Handle={entity.Handle} BusinessData={entity.BusinessData}");
            }
        }

        // ============================================================
        // 7. 文档级事件（可选，自由覆写）
        // ============================================================

        /// <summary>
        /// 文档创建事件（无命令对应）。
        /// </summary>
        protected override void OnDocumentCreated(DocumentCreatedArgs args)
        {
            Debug.WriteLine($"[SimpleDemo] 文档创建");
        }

        /// <summary>
        /// 保存前事件（QSAVE/SAVE/自动保存）。
        /// </summary>
        protected override void OnBeginSave(Database db, BeginSaveArgs args)
        {
            // 示例：保存前兜底（通常由框架 BeginSave 刷写处理，无需额外逻辑）
        }
    }
}
