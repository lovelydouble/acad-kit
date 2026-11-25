using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using System.Collections.Generic;
using AcadKit.Events;

namespace AcadKit.Pipeline
{
    /// <summary>
    /// 事件上下文，贯穿整个管道执行过程。
    /// 
    /// <para><b>核心职责</b></para>
    /// <list type="bullet">
    ///   <item>封装当前事件的所有上下文信息（<see cref="Database"/>、<see cref="Document"/>、原始事件参数）</item>
    ///   <item>提供 <see cref="Items"/> 字典，供中间件之间传递自定义数据</item>
    ///   <item>提供 <see cref="Handled"/> 标志，支持短路后续处理</item>
    ///   <item>记录最终路由到的模块名称（<see cref="CurrentModule"/>）</item>
    /// </list>
    /// 
    /// <para><b>设计原则</b></para>
    /// <list type="bullet">
    ///   <item><b>数据容器</b>：仅存储数据，不包含任何业务逻辑</item>
    ///   <item><b>可扩展</b>：通过 <see cref="Items"/> 字典支持任意自定义数据传递</item>
    ///   <item><b>不可变基础信息</b>：<see cref="OriginalArgs"/>、<see cref="Database"/>、<see cref="Document"/> 在管道创建上下文时设置（<see cref="EventPipeline.Process"/> 内对象初始化器赋值），后续不应修改</item>
    /// </list>
    /// 
    /// <para><b>使用示例</b></para>
    /// <code>
    /// // 在中间件中设置数据
    /// context.Items["CacheInvalidationPending"] = true;
    /// 
    /// // 在另一个中间件或模块中读取
    /// if (context.Items.ContainsKey("CacheInvalidationPending")) { ... }
    /// </code>
    /// </summary>
    public class EventContext
    {
        /// <summary>
        /// 原始 AutoCAD 事件参数（<see cref="CadEventArgs"/> 的派生类）。
        /// </summary>
        public CadEventArgs OriginalArgs { get; set; }

        /// <summary>
        /// 当前数据库对象（当前图纸）。
        /// </summary>
        public Database Database { get; set; }

        /// <summary>
        /// 当前文档对象。
        /// </summary>
        public Document Document { get; set; }

        /// <summary>
        /// 最终路由到的模块名称（由 <see cref="EventPipeline.RouteToModule"/> 设置）。
        /// </summary>
        public string CurrentModule { get; set; }

        /// <summary>
        /// 实际路由到的全部模块名称。默认 <see langword="null"/>，仅在审计日志启用时
        /// 由 AuditLogMiddleware 惰性创建；禁用时路由只做一次空判断，不产生任何分配。
        /// </summary>
        public List<string> RoutedModules { get; set; }

        /// <summary>
        /// 上下文数据字典，用于中间件之间传递数据。
        /// </summary>
        public Dictionary<string, object> Items { get; } = new Dictionary<string, object>();

        /// <summary>
        /// 是否已处理（短路标志）。
        /// 若某个中间件设置 <see langword="true"/>，后续中间件和模块将跳过执行。
        /// </summary>
        public bool Handled { get; set; }
    }
}