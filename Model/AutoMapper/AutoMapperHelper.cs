using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.GraphicsInterface;
using AutoMapper;
using Crfsdi.Cabling.Common.CAD.Tools;
using Crfsdi.Cabling.Model.AutoMapper.Profiles;
using Crfsdi.Cabling.Model.AutoMapper.TypeConverters;
using Crfsdi.Cabling.Model.Dto;
using Crfsdi.Cabling.Model.Models;
using EasyElasticLogger.NETFramework.ES.Logging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using static Autodesk.AutoCAD.DatabaseServices.RenderGlobal;
using Mapper = AutoMapper.Mapper;
using Polyline = Autodesk.AutoCAD.DatabaseServices.Polyline;

namespace Crfsdi.Cabling.Model
{
    /// <summary>
    /// AutoMapper扩展帮助类
    /// </summary>
    public static class AutoMapperHelper
    {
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
            //创建映射关系
            //var config = new MapperConfiguration(cfg => cfg.CreateMap<TSource, TDestination>());
            var config = new MapperConfiguration(cfg =>
            {
                AddProfiles(cfg);
                CreateMaps(cfg);
                cfg.CreateMap<TSource, TDestination>();
            });
            //基于config生成mapper
            var mapper = config.CreateMapper();
            //执行转换
            return mapper.Map<TDestination>(source);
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
                //var config = new MapperConfiguration(cfg => cfg.CreateMap<TSource, TDestination>());
                var config = new MapperConfiguration(cfg =>
                {
                    AddProfiles(cfg);
                    CreateMaps(cfg);
                    cfg.CreateMap<TSource, TDestination>().ValidateMemberList(MemberList.Destination);
                });

                //基于config生成mapper
                var mapper = config.CreateMapper();
                //执行转换
                return mapper.Map<List<TDestination>>(source);
            }
            catch (AutoMapperMappingException ex)
            {
                ElasticLogger.ErrorAsync(ex.Message, ex);
                throw ex;
            }


        }


        private static void AddProfiles(IMapperConfigurationExpression cfg)
        {
            cfg.AddProfile<ShortRouteBRProfile>();
            cfg.AddProfile<ShortRouteProfile>();
            cfg.AddProfile<FloorHoleShortRouteProfile>();
            cfg.AddProfile<FloorHoleProfile>();
            cfg.AddProfile<GrooveProfile>();
            cfg.AddProfile<DistributionFrameProfile>();
            cfg.AddProfile<FloorDrawingProfile>();
            cfg.AddProfile<LayoutDesignProfile>();
            cfg.AddProfile<PlatformDrawSettingProfile>();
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
