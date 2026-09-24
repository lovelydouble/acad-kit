using AcadKit.Attributes;
using System;

namespace XX.CADPlugs.Model.Dtos
{
    /// <summary>
    /// 示例数据模型（NOD 落盘形态）：AutoCAD 图元实体以 HandleId 解耦存储。
    ///
    /// <para>设计要点：</para>
    /// <list type="bullet">
    ///   <item>DTO 不持有任何实体强引用，只存 <see cref="BlockRefHandle"/>，
    ///         保证序列化进 NOD 后跨会话、跨撤销步安全；</item>
    ///   <item><see cref="AutoRegisterDataModelAttribute"/> 使框架启动时自动
    ///         把本类型纳入缓存失效中间件统一管理（Undo/Redo 自动失效）。</item>
    /// </list>
    /// </summary>
    [Serializable]
    [AutoRegisterDataModel]
    public class DemoDto
    {
        /// <summary>
        /// 显示名称（与 DemoModel.Name 一一映射）。
        /// </summary>
        public string Name { get; set; }

        /// <summary>
        /// 块参照的 HandleId（内存实体的持久化解耦形式）。
        /// 对应 <see cref="XX.CADPlugs.Model.Models.DemoModel.BlockRef"/> 的
        /// <c>BlockRef.Handle.Value</c>。
        /// </summary>
        public long BlockRefHandle { get; set; }
    }
}
