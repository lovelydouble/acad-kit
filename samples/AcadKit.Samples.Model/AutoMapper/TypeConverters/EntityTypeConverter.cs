using AcadKit.CadTools;
using Autodesk.AutoCAD.DatabaseServices;
using AutoMapper;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace XX.CADPlugs.Model.AutoMapper.TypeConverters
{
    public class EntityTypeConverter<T> : ITypeConverter<long, T> where T : Entity
    {
        public T Convert(long source, T destination, ResolutionContext context)
        {
            ObjectId objectId = CadTools.ToObjectId(source);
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
                T destination = null;
                ObjectId objectId = CadTools.ToObjectId(source);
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
                        ObjectId objectId = CadTools.ToObjectId(sourceId);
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
