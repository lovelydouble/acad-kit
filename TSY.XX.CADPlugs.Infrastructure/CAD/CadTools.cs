namespace TSY.XX.CADPlugs.Infrastructure.CAD
{
    /// <summary>
    /// CAD 通用工具入口类（共享层）。
    /// 采用 partial 按领域拆分文件，业务层统一通过 CadTools.Xxx 调用，
    /// 与文件组织无关。所有事务与文档锁操作统一经 CadTransaction 执行。
    /// </summary>
    /// <remarks>
    /// 领域文件：
    ///   CadTools.Entity.cs       实体：Add/Delete/Get/Move/Copy/Rotate/Mirror/Scale/Change*
    ///   CadTools.Block.cs        块：BlockTableRecord / BlockReference / 属性
    ///   CadTools.Layer.cs        图层 / 线形 / 获取图层内实体
    ///   CadTools.Text.cs         文字样式 / 标注 / 堆叠
    ///   CadTools.Geometry.cs     纯计算：角度 / 坐标 / 包含 / 重叠
    ///   CadTools.Utility.cs      转换 / 判断 / 注册 / 组
    ///   CadTools.XRecord.cs      扩展数据 / 自定义数据
    ///   CadTools.Interaction.cs  选择 / 聚焦 / 缩放
    /// </remarks>
    public static partial class CadTools
    {
    }
}
