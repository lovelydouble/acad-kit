using System;

namespace AcadKit.Events
{
    /// <summary>
    /// 事件类型枚举，用于 <see cref="EventHub"/> 内部路由和订阅配置。
    /// 
    /// <para><b>核心职责</b></para>
    /// 定义 AutoCAD 中需要被框架捕获和处理的各类事件类型，
    /// 每个枚举值对应一种 AutoCAD 原生事件。
    /// 
    /// <para><b>设计原则</b></para>
    /// <list type="bullet">
    ///   <item><b>独立订阅</b>：ObjectErased、ObjectAppended、ObjectModified 各自独立，
    ///       业务层可分别重写 <see cref="Pipeline.ModuleEventBase.OnObjectErased"/>、
    ///       <see cref="Pipeline.ModuleEventBase.OnObjectAppended"/>、
    ///       <see cref="Pipeline.ModuleEventBase.OnObjectModified"/></item>
    ///   <item><b>分层隔离</b>：枚举层独立，中间件层统一处理，业务层细分</item>
    ///   <item><b>扩展性</b>：预留新事件类型的添加空间，不影响已有逻辑</item>
    /// </list>
    /// 
    /// <para><b>事件分组（按生命周期触发顺序）</b></para>
    /// <list type="number">
    ///   <item><b>文档级</b>：DocumentCreated → DocumentActivated → DocumentToBeDestroyed</item>
    ///   <item><b>命令级</b>：CommandWillStart → CommandEnded</item>
    ///   <item><b>数据库级</b>：ObjectOpenedForModify → ObjectErased / ObjectAppended / ObjectModified → BeginSave</item>
    /// </list>
    /// 
    /// <para><b>使用示例</b></para>
    /// <code>
    /// // 三个数据库级事件均可直接登记（投递固定为立即直投，见 SubscriptionConfig 的一致性契约）
    /// EventHub.Instance.Subscribe(CadEventType.ObjectErased);
    /// EventHub.Instance.Subscribe(CadEventType.ObjectAppended);
    /// EventHub.Instance.Subscribe(CadEventType.ObjectModified);
    /// </code>
    /// </summary>
    public enum CadEventType
    {
        // ============================================================
        // 第一组：文档级事件（生命周期最高层）
        // ============================================================

        /// <summary>
        /// 文档创建事件：新建或打开图纸时触发。
        /// 对应 AutoCAD 的 <see cref="Autodesk.AutoCAD.ApplicationServices.DocumentCollection.DocumentCreated"/> 事件。
        /// </summary>
        DocumentCreated,

        /// <summary>
        /// 文档激活事件：用户切换到不同图纸时触发。
        /// 对应 AutoCAD 的 <see cref="Autodesk.AutoCAD.ApplicationServices.DocumentCollection.DocumentActivated"/> 事件。
        /// </summary>
        DocumentActivated,

        /// <summary>
        /// 文档销毁前事件：图纸关闭前触发。
        /// 对应 AutoCAD 的 <see cref="Autodesk.AutoCAD.ApplicationServices.DocumentCollection.DocumentToBeDestroyed"/> 事件。
        /// </summary>
        DocumentToBeDestroyed,

        // ============================================================
        // 第二组：命令级事件（用户交互层）
        // ============================================================

        /// <summary>
        /// 命令开始执行事件：任意 AutoCAD 命令开始执行时触发。
        /// 对应 AutoCAD 的 <see cref="Autodesk.AutoCAD.ApplicationServices.Document.CommandWillStart"/> 事件。
        /// 用于在用户操作开始时创建操作会话，初始化临时状态。
        /// </summary>
        CommandWillStart,

        /// <summary>
        /// 命令结束事件：任意 AutoCAD 命令执行结束时触发（含 Undo/Redo）。
        /// 对应 AutoCAD 的 <see cref="Autodesk.AutoCAD.ApplicationServices.Document.CommandEnded"/> 事件。
        /// </summary>
        CommandEnded,

        /// <summary>
        /// 命令被用户取消（Esc）事件。
        /// <para>AutoCAD 取消命令时只触发本事件、不触发 <see cref="CommandEnded"/>；
        /// 框架据此对称递减命令深度，消除"开始清零"兜底对合法嵌套的误伤。</para>
        /// 对应 AutoCAD 的 <see cref="Autodesk.AutoCAD.ApplicationServices.Document.CommandCancelled"/> 事件。
        /// </summary>
        CommandCancelled,

        /// <summary>
        /// 命令执行失败事件。
        /// <para>实机实测普通异常仍会触发 <see cref="CommandEnded"/>，本事件仅作额外兜底；
        /// 处理逻辑对"Ended 已先归零"做了幂等保护，不会重复递减。</para>
        /// 对应 AutoCAD 的 <see cref="Autodesk.AutoCAD.ApplicationServices.Document.CommandFailed"/> 事件。
        /// </summary>
        CommandFailed,

        // ============================================================
        // 第三组：数据库级事件（图形数据层）—— 各自独立，业务层可分别订阅
        // ============================================================

        /// <summary>
        /// 对象被打开准备修改事件：在对象被修改前触发。
        /// 对应 AutoCAD 的 <see cref="Autodesk.AutoCAD.DatabaseServices.Database.ObjectOpenedForModify"/> 事件。
        /// 用于采集原始数据（如移动前的原始位置）。
        /// </summary>
        ObjectOpenedForModify,

        /// <summary>
        /// 对象删除事件：实体被删除时触发。
        /// 对应 AutoCAD 的 <see cref="Autodesk.AutoCAD.DatabaseServices.Database.ObjectErased"/> 事件。
        /// 业务层重写 <see cref="Pipeline.ModuleEventBase.OnObjectErased"/> 独立处理。
        /// </summary>
        ObjectErased,

        /// <summary>
        /// 对象追加事件：新实体被添加到数据库时触发（如粘贴、撤销删除）。
        /// 对应 AutoCAD 的 <see cref="Autodesk.AutoCAD.DatabaseServices.Database.ObjectAppended"/> 事件。
        /// 业务层重写 <see cref="Pipeline.ModuleEventBase.OnObjectAppended"/> 独立处理。
        /// </summary>
        ObjectAppended,

        /// <summary>
        /// 对象修改事件：实体属性或几何发生变更时触发（不含删除/追加）。
        /// 对应 AutoCAD 的 <see cref="Autodesk.AutoCAD.DatabaseServices.Database.ObjectModified"/> 事件。
        /// 业务层重写 <see cref="Pipeline.ModuleEventBase.OnObjectModified"/> 独立处理。
        /// </summary>
        ObjectModified,

        /// <summary>
        /// 文档保存前事件：用户执行保存操作，文件写入磁盘之前触发。
        /// 对应 AutoCAD 的 <see cref="Autodesk.AutoCAD.DatabaseServices.Database.BeginSave"/> 事件。
        /// 框架利用此事件在保存前将脏数据刷入 NOD，确保数据随本次保存写入文件。
        /// </summary>
        BeginSave
    }
}