using Autodesk.AutoCAD.DatabaseServices;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace TSY.XX.CADPlugs.Infrastructure.Core
{
    /// <summary>
    /// 实体标识：包含 Handle 和类型名称
    /// 用于在命令周期内临时存储实体信息，支持去重
    /// </summary>
    public sealed class EntityIdentity : IEquatable<EntityIdentity>
    {
        public Handle Handle { get; }
        public string TypeName { get; }

        /// <summary>
        /// 该实体对应的业务数据（可选）。
        /// <para>由中间事件采集扩展点记录单个 Handle 对应的业务数据，供命令结束统一处理时使用。</para>
        /// </summary>
        public object BusinessData { get; set; }

        public EntityIdentity(Handle handle, string typeName)
        {
            Handle = handle;
            TypeName = typeName;
        }

        public EntityIdentity(Handle handle, string typeName, object businessData)
            : this(handle, typeName)
        {
            BusinessData = businessData;
        }

        public bool Equals(EntityIdentity other)
        {
            if (other is null) return false;
            return Handle == other.Handle;
        }

        public override bool Equals(object obj)
        {
            return Equals(obj as EntityIdentity);
        }

        public override int GetHashCode()
        {
            return Handle.GetHashCode();
        }
    }
}