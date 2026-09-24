using Autodesk.AutoCAD.DatabaseServices;
using AutoMapper;
using Crfsdi.Cabling.Common.CAD.Tools;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Crfsdi.Cabling.Model.AutoMapper.TypeConverters
{
    public class EntityTypeConverter<T> : ITypeConverter<long, T> where T : Entity
    {
        public T Convert(long source, T destination, ResolutionContext context)
        {
            ObjectId objectId = BaseTool.ToObjectId(source);
            if (objectId != ObjectId.Null && !objectId.IsErased)
            {
                destination = objectId.GetObject(OpenMode.ForRead) as T;
            }
            return destination;
        }

        public T Convert(long source)
        {
            try
            {
                if (source==4229)
                {

                }

                T destination = null;
                ObjectId objectId = BaseTool.ToObjectId(source);
                if (objectId != ObjectId.Null && !objectId.IsErased)
                {
                    destination = objectId.GetObject(OpenMode.ForRead) as T;
                }
                return destination;
            }
            catch (Exception ex)
            {
                throw;
            }
        }

        public List<T> Convert(List<long> source)
        {
            try
            {
                List<T> list = new List<T>();
                if (source != null && source.Count > 0)
                {
                    foreach (long sourceId in source)
                    {
                        T destination = null;
                        ObjectId objectId = BaseTool.ToObjectId(sourceId);
                        if (objectId != ObjectId.Null && !objectId.IsErased)
                        {
                            destination = objectId.GetObject(OpenMode.ForRead) as T;
                            if (destination != null)
                            {
                                list.Add(destination);
                            }
                        }
                    }
                }
                return list;
            }
            catch (Exception ex)
            {
                throw;
            }
        }
    }
}
