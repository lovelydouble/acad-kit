using Autodesk.AutoCAD.DatabaseServices;
using AutoMapper;
using XX.CADPlugs.Model.AutoMapper.Profiles;
using XX.CADPlugs.Model.AutoMapper.TypeConverters;
using System.Collections.Generic;
using Polyline = Autodesk.AutoCAD.DatabaseServices.Polyline;

namespace XX.CADPlugs.Model
{
    /// <summary>
    /// AutoMapper扩展帮助类
    /// </summary>
    public static class AutoMapperHelper
    {
        /// <summary>
        /// 全局唯一映射配置。
        /// <para>映射由 <see cref="AutoMapperProfile"/> 定义，通用实体转换由 <see cref="CreateMaps"/> 注册；
        /// 配置以静态单例创建一次，避免重复注册同一类型映射。</para>
        /// </summary>
        private static readonly MapperConfiguration _config = new MapperConfiguration(cfg =>
        {
            cfg.AddProfile<AutoMapperProfile>();
            CreateMaps(cfg);
        });

        private static readonly IMapper _mapper = _config.CreateMapper();

        /// <summary>
        ///  类型映射,默认字段名字一一对应
        /// </summary>
        /// <typeparam name="TDestination">转化之后的实体</typeparam>
        /// <typeparam name="TSource">要被转化的实体，Entity</typeparam>
        /// <param name="source">可以使用这个扩展方法的类型，任何引用类型</param>
        /// <returns>转化之后的实体</returns>
        public static TDestination MapTo<TSource, TDestination>(this TSource source)
            where TDestination : class
            where TSource : class
        {
            if (source == null)
            {
                return default(TDestination);
            }
            return _mapper.Map<TDestination>(source);
        }

        /// <summary>
        /// 集合列表类型映射,默认字段名字一一对应
        /// </summary>
        /// <typeparam name="TDestination">转化之后的实体</typeparam>
        /// <typeparam name="TSource">要被转化的实体，Entity</typeparam>
        /// <param name="source">可以使用这个扩展方法的类型，任何引用类型</param>
        /// <returns>转化之后的实体列表</returns>
        public static IEnumerable<TDestination> MapToList<TSource, TDestination>(this IEnumerable<TSource> source)
            where TDestination : class
            where TSource : class
        {
            if (source == null)
            {
                return new List<TDestination>();
            }
            try
            {
                return _mapper.Map<List<TDestination>>(source);
            }
            catch (AutoMapperMappingException)
            {
                throw;
            }
        }

        private static void CreateMaps(IMapperConfigurationExpression cfg)
        {
            cfg.CreateMap<Entity, long>().ConvertUsing(s => s == null || s.Handle == null ? 0 : s.Handle.Value);
            cfg.CreateMap<long, BlockReference>().ConvertUsing<EntityTypeConverter<BlockReference>>();
            cfg.CreateMap<long, Polyline>().ConvertUsing<EntityTypeConverter<Polyline>>();
            cfg.CreateMap<long, Line>().ConvertUsing<EntityTypeConverter<Line>>();
            cfg.CreateMap<long, DBText>().ConvertUsing<EntityTypeConverter<DBText>>();
            cfg.CreateMap<long, MText>().ConvertUsing<EntityTypeConverter<MText>>();
        }

    }
}
