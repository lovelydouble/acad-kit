using Autodesk.AutoCAD.DatabaseServices;
using AutoMapper;
using XX.CADPlugs.Common.CAD.Tools;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace XX.CADPlugs.Model.AutoMapper.TypeConverters
{
    public class BlockTypeConverter : ITypeConverter<long, BlockReference>
    {
        public BlockReference Convert(long source, BlockReference destination, ResolutionContext context)
        {
            ObjectId objectId = BaseTool.ToObjectId(source);
            if (objectId != ObjectId.Null && !objectId.IsErased)
            {
                destination = objectId.GetObject(OpenMode.ForRead) as BlockReference;
            }
            return destination;
        }
    }

}
