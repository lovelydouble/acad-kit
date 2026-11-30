using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using System;
using System.Collections.Generic;

namespace AcadKit.Events
{
    /// <summary>
    /// 自定义事件参数基类，封装 AutoCAD 通用上下文信息。
    /// 
    /// <para><b>核心职责</b></para>
    /// 所有具体事件参数均从此派生，将 AutoCAD 原生事件参数统一为框架内部类型，
    /// 便于在 <see cref="Pipeline.EventPipeline"/> 中统一处理。
    /// 
    /// <para><b>设计原则</b></para>
    /// <list type="bullet">
    ///   <item><b>统一抽象</b>：屏蔽 AutoCAD 不同事件参数类型的差异</item>
    ///   <item><b>最小信息集</b>：只包含管道处理必需的通用信息</item>
    ///   <item><b>可扩展</b>：派生类可添加特定事件类型的额外属性</item>
    /// </list>
    /// </summary>
    public class CadEventArgs : EventArgs
    {
        /// <summary>引发事件的数据库对象（当前图纸的 Database）</summary>
        public Database Database { get; set; }

        /// <summary>引发事件的文档对象（当前图纸的 Document）</summary>
        public Document Document { get; set; }

        /// <summary>
        /// 当前命令名称（预留，当前版本未赋值，恒为 null）。
        /// <para>命令名称请使用 <see cref="CommandWillStartArgs.GlobalCommandName"/> /
        /// <see cref="CommandEndedArgs.GlobalCommandName"/>；会话内的命令名使用
        /// <see cref="AcadKit.Core.Session.OperationContext.CommandName"/>。</para>
        /// </summary>
        public string CommandName { get; set; }

        /// <summary>事件触发时间戳，精确到毫秒，用于审计和性能分析</summary>
        public DateTime Timestamp { get; set; } = DateTime.Now;

        /// <summary>
        /// 原始 AutoCAD 事件源引用（预留扩展点，当前版本未赋值，恒为 null）。
        /// <para>框架适配器目前只填充统一上下文（Database/Document/对象引用）；
        /// 若业务需要原生事件参数，请从各派生 Args 的专用属性（如 <see cref="ObjectModifiedArgs.ModifiedObject"/>）获取。</para>
        /// </summary>
        public object OriginalSource { get; set; }

        /// <summary>
        /// 事件参数类型 → CadEventType 的静态映射。
        /// </summary>
        private static readonly Dictionary<Type, CadEventType> _eventTypeMap =
            new Dictionary<Type, CadEventType>
            {
                [typeof(DocumentCreatedArgs)] = CadEventType.DocumentCreated,
                [typeof(DocumentActivatedArgs)] = CadEventType.DocumentActivated,
                [typeof(DocumentToBeDestroyedArgs)] = CadEventType.DocumentToBeDestroyed,
                [typeof(CommandWillStartArgs)] = CadEventType.CommandWillStart,
                [typeof(CommandEndedArgs)] = CadEventType.CommandEnded,
                [typeof(CommandCancelledArgs)] = CadEventType.CommandCancelled,
                [typeof(CommandFailedArgs)] = CadEventType.CommandFailed,
                [typeof(ObjectOpenedForModifyArgs)] = CadEventType.ObjectOpenedForModify,
                [typeof(ObjectErasedArgs)] = CadEventType.ObjectErased,
                [typeof(ObjectAppendedArgs)] = CadEventType.ObjectAppended,
                [typeof(ObjectModifiedArgs)] = CadEventType.ObjectModified,
                [typeof(BeginSaveArgs)] = CadEventType.BeginSave,
            };

        /// <summary>
        /// 当前事件参数对应的事件类型（用于按模块过滤与管道快速路径）。
        /// </summary>
        public CadEventType EventType
        {
            get
            {
                // 沿继承链向上查找：派生事件参数（业务扩展点）归到最近的已注册基类，
                // 避免精确 GetType() 未命中时返回 default(DocumentCreated) 造成错路由。
                for (var t = GetType(); t != null && t != typeof(CadEventArgs); t = t.BaseType)
                {
                    if (_eventTypeMap.TryGetValue(t, out var eventType)) return eventType;
                }
                return default;
            }
        }
    }

    // ============================================================
    // 第一组：文档级事件参数
    // ============================================================

    /// <summary>
    /// 文档创建事件参数。
    /// 对应 AutoCAD 的 <see cref="Autodesk.AutoCAD.ApplicationServices.DocumentCollection.DocumentCreated"/> 事件。
    /// </summary>
    public class DocumentCreatedArgs : CadEventArgs { }

    /// <summary>
    /// 文档激活事件参数。
    /// 对应 AutoCAD 的 <see cref="Autodesk.AutoCAD.ApplicationServices.DocumentCollection.DocumentActivated"/> 事件。
    /// </summary>
    public class DocumentActivatedArgs : CadEventArgs { }

    /// <summary>
    /// 文档销毁前事件参数。
    /// 对应 AutoCAD 的 <see cref="Autodesk.AutoCAD.ApplicationServices.DocumentCollection.DocumentToBeDestroyed"/> 事件。
    /// </summary>
    public class DocumentToBeDestroyedArgs : CadEventArgs { }

    // ============================================================
    // 第二组：命令级事件参数
    // ============================================================

    /// <summary>
    /// 命令开始执行事件参数。
    /// 对应 AutoCAD 的 <see cref="Autodesk.AutoCAD.ApplicationServices.Document.CommandWillStart"/> 事件。
    /// </summary>
    public class CommandWillStartArgs : CadEventArgs
    {
        /// <summary>AutoCAD 全局命令名称（如 "PASTECLIP"、"MOVE"、"UNDO"）</summary>
        public string GlobalCommandName { get; set; }
    }

    /// <summary>
    /// 命令结束执行事件参数。
    /// 对应 AutoCAD 的 <see cref="Autodesk.AutoCAD.ApplicationServices.Document.CommandEnded"/> 事件。
    /// </summary>
    public class CommandEndedArgs : CadEventArgs
    {
        /// <summary>AutoCAD 全局命令名称（如 "UNDO"、"REDO"、"COPY"）</summary>
        public string GlobalCommandName { get; set; }
    }

    /// <summary>
    /// 命令非正常终止（取消 / 失败）事件参数的公共基类。
    /// <para>框架各层统一按本类型识别需要"对称递减深度"的命令终止路径。</para>
    /// </summary>
    public abstract class CommandAbortedArgs : CadEventArgs
    {
        /// <summary>AutoCAD 全局命令名称</summary>
        public string GlobalCommandName { get; set; }
    }

    /// <summary>
    /// 命令被用户取消（Esc）事件参数。
    /// 对应 AutoCAD 的 <see cref="Autodesk.AutoCAD.ApplicationServices.Document.CommandCancelled"/> 事件。
    /// </summary>
    public class CommandCancelledArgs : CommandAbortedArgs { }

    /// <summary>
    /// 命令执行失败事件参数。
    /// 对应 AutoCAD 的 <see cref="Autodesk.AutoCAD.ApplicationServices.Document.CommandFailed"/> 事件。
    /// </summary>
    public class CommandFailedArgs : CommandAbortedArgs { }

    // ============================================================
    // 第三组：数据库级事件参数
    // ============================================================

    /// <summary>
    /// 对象被打开准备修改事件参数。
    /// 对应 AutoCAD 的 <see cref="Autodesk.AutoCAD.DatabaseServices.Database.ObjectOpenedForModify"/> 事件。
    /// </summary>
    public class ObjectOpenedForModifyArgs : CadEventArgs
    {
        /// <summary>被打开准备修改的 DBObject</summary>
        public DBObject DBObject { get; set; }
    }

    /// <summary>
    /// 对象删除事件参数。
    /// 对应 AutoCAD 的 <see cref="Autodesk.AutoCAD.DatabaseServices.Database.ObjectErased"/> 事件。
    /// 
    /// <para><b>⚠️ 警告</b>：此时对象已标记为 Erased，只能访问 Handle，不能访问对象属性。</para>
    /// </summary>
    public class ObjectErasedArgs : CadEventArgs
    {
        /// <summary>被删除的 DBObject</summary>
        public DBObject ErasedObject { get; set; }
    }

    /// <summary>
    /// 对象追加事件参数。
    /// 对应 AutoCAD 的 <see cref="Autodesk.AutoCAD.DatabaseServices.Database.ObjectAppended"/> 事件。
    /// 
    /// <para><b>⚠️ 警告</b>：此时对象可能属性未完全初始化，只能访问 Handle。</para>
    /// </summary>
    public class ObjectAppendedArgs : CadEventArgs
    {
        /// <summary>被追加的 DBObject</summary>
        public DBObject AppendedObject { get; set; }
    }

    /// <summary>
    /// 对象修改事件参数。
    /// 对应 AutoCAD 的 <see cref="Autodesk.AutoCAD.DatabaseServices.Database.ObjectModified"/> 事件。
    /// <para><b>注意</b>：此事件不含删除/追加操作，仅属性或几何变更。</para>
    /// </summary>
    public class ObjectModifiedArgs : CadEventArgs
    {
        /// <summary>被修改的 DBObject</summary>
        public DBObject ModifiedObject { get; set; }
    }

    /// <summary>
    /// 文档保存前事件参数。
    /// 对应 AutoCAD 的 <see cref="Autodesk.AutoCAD.DatabaseServices.Database.BeginSave"/> 事件。
    /// 框架利用此事件在保存前将脏数据刷入 NOD。
    /// </summary>
    public class BeginSaveArgs : CadEventArgs { }
}