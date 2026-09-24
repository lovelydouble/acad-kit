using Autodesk.AutoCAD.DatabaseServices;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace TSY.XX.CADPlugs.Infrastructure.Core
{
    /// <summary>
    /// 数据序列化契约接口。
    /// 
    /// <para>核心职责：</para>
    /// 将业务数据 T 与 AutoCAD 的 ResultBuffer 互转，以便存入 Xrecord。
    /// 
    /// <para>设计原则：</para>
    /// 实现者需处理分片存储和合并，确保突破 Resbuf 单节点 127 字节限制。
    /// </summary>
    /// <typeparam name="T">业务数据类型</typeparam>
    public interface IDataSerializer<T>
    {
        /// <summary>
        /// 将业务数据序列化为 ResultBuffer。
        /// </summary>
        /// <param name="data"></param>
        /// <returns></returns>
        ResultBuffer Serialize(T data);

        /// <summary>
        /// 从 ResultBuffer 反序列化为业务数据。
        /// </summary>
        /// <param name="buffer"></param>
        /// <returns></returns>
        T Deserialize(ResultBuffer buffer);
    }
}