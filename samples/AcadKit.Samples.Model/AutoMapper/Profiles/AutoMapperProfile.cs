using AutoMapper;
using XX.CADPlugs.Model.Dtos;
using XX.CADPlugs.Model.Models;

namespace XX.CADPlugs.Model.AutoMapper.Profiles
{
    /// <summary>
    /// 示例映射配置：DemoModel（内存实体强引用）↔ DemoDto（HandleId 落盘形态）。
    ///
    /// <para>映射策略：</para>
    /// <list type="bullet">
    ///   <item><b>Model → Dto</b>：实体 → <c>Handle.Value</c>（long），安全序列化进 NOD；</item>
    ///   <item><b>Dto → Model</b>：HandleId（long）→ 实体，依赖
    ///         <see cref="AutoMapperHelper"/> 中全局注册的 <c>long → BlockReference</c>
    ///         转换（<c>EntityTypeConverter&lt;BlockReference&gt;</c>，在当前事务内解析）。</item>
    /// </list>
    /// </summary>
    public class AutoMapperProfile : Profile
    {
        public AutoMapperProfile()
        {
            // 内存模型 → 落盘 DTO：实体 → HandleId
            CreateMap<DemoModel, DemoDto>()
                .ForMember(d => d.BlockRefHandle,
                    opt => opt.MapFrom(s => s.BlockRef == null ? 0 : s.BlockRef.Handle.Value));

            // 落盘 DTO → 内存模型：HandleId → 实体
            // （走 AutoMapperHelper.CreateMaps 里全局注册的 long → BlockReference 转换）
            CreateMap<DemoDto, DemoModel>()
                .ForMember(d => d.BlockRef,
                    opt => opt.MapFrom(s => s.BlockRefHandle));
        }
    }
}
