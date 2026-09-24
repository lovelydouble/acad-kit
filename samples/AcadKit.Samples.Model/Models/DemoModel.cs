using Autodesk.AutoCAD.DatabaseServices;

namespace XX.CADPlugs.Model.Models
{
    /// <summary>
    /// 示例内存模型：运行期持有 AutoCAD 图元实体的<strong>强引用</strong>。
    ///
    /// <para>定位：</para>
    /// 内存模型只在命令执行期间存活，不落盘；需要持久化时通过 AutoMapper
    /// 转换为 <see cref="XX.CADPlugs.Model.Dtos.DemoDto"/>（实体 → HandleId 解耦）。
    /// </summary>
    public class DemoModel
    {
        /// <summary>
        /// 显示名称（普通业务字段，演示常规属性的一一映射）。
        /// </summary>
        public string Name { get; set; }

        /// <summary>
        /// 块参照实体（内存强引用）。
        /// 落盘时映射为 <see cref="XX.CADPlugs.Model.Dtos.DemoDto.BlockRefHandle"/>；
        /// 读取时由 HandleId 经 EntityTypeConverter 在当前事务内还原。
        /// </summary>
        public BlockReference BlockRef { get; set; }
    }
}
