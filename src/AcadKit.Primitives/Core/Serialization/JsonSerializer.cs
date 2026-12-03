using Autodesk.AutoCAD.DatabaseServices;
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;   // ★ 必须添加
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text;

namespace AcadKit.Primitives
{
    /// <summary>
    /// 基于 Newtonsoft.Json 的序列化实现，用于将业务数据存入 AutoCAD Xrecord。
    /// 
    /// <para><b>核心职责</b></para>
    /// <list type="bullet">
    ///   <item>将业务数据对象序列化为 <see cref="ResultBuffer"/>，供 <c>CacheManager&lt;T&gt;</c>（位于 AcadKit.Core）存入 NOD</item>
    ///   <item>从 <see cref="ResultBuffer"/> 反序列化为业务数据对象</item>
    ///   <item>智能选择存储策略：极小数据存文本，大数据压缩后分片</item>
    ///   <item>跨版本兼容：忽略程序集版本号，支持插件升级后读取旧数据</item>
    /// </list>
    /// 
    /// <para><b>设计原则</b></para>
    /// <list type="bullet">
    ///   <item><b>性能优先</b>：数据小于 10KB 时直接存文本（<see cref="DxfCode.Text"/>），避免压缩/解压开销</item>
    ///   <item><b>突破限制</b>：按 127 字节分片存储（<see cref="DxfCode.BinaryChunk"/>），彻底避开 Resbuf 单节点容量限制</item>
    ///   <item><b>向后兼容</b>：保留自定义 <see cref="ISerializationBinder"/> 以忽略程序集版本号；当前 <see cref="TypeNameHandling.None"/> 下不写入类型名，binder 仅在显式开启类型名时生效</item>
    ///   <item><b>平滑升级</b>：同时支持旧版本 Base64+GZip 格式，确保升级后数据不丢失</item>
    /// </list>
    /// 
    /// <para><b>存储策略决策树</b></para>
    /// <code>
    /// JSON 大小 &lt; 10KB ──► 直接存文本 (DxfCode.Text)，最快
    ///        │
    ///        ▼
    ///    GZip 压缩
    ///        │
    ///        ├─ 压缩后 ≤ 127 字节 ──► 单个 BinaryChunk
    ///        │
    ///        └─ 压缩后 > 127 字节 ──► 多个 BinaryChunk（每片 ≤ 127 字节）
    /// </code>
    /// 
    /// <para><b>使用示例</b></para>
    /// <code>
    /// var serializer = new JsonSerializer&lt;MyData&gt;();
    /// var buffer = serializer.Serialize(myData);      // buffer 可直接赋值给 Xrecord.Data
    /// var data = serializer.Deserialize(buffer);      // 从 Xrecord 读取后反序列化
    /// </code>
    /// </summary>
    /// <typeparam name="T">业务数据类型</typeparam>
    public class JsonSerializer<T> : IDataSerializer<T>
    {
        // ---- 常量定义 ----

        /// <summary>
        /// JSON 原始大小阈值（10KB）。
        /// 小于此值时不压缩，直接存为文本（DxfCode.Text），避免压缩/解压的 CPU 开销。
        /// </summary>
        private const int RAW_TEXT_LIMIT = 10 * 1024;

        /// <summary>
        /// Resbuf 二进制单节点上限（127 字节）。
        /// 这是 AutoCAD 底层对 BinaryChunk 类型的硬限制，每个 BinaryChunk 节点最多存储 127 字节。
        /// 超过此大小必须分片存储。
        /// </summary>
        private const int RESBUF_BINARY_CHUNK_SIZE = 127;

        // ---- 字段 ----

        /// <summary>
        /// Newtonsoft.Json 序列化设置。
        /// </summary>
        private readonly JsonSerializerSettings _settings;

        /// <summary>
        /// 自定义序列化绑定器，用于忽略程序集版本号。
        /// </summary>
        private readonly IgnoreVersionBinder _binder;

        // ---- 构造函数 ----

        /// <summary>
        /// 初始化序列化器，配置 JsonSerializerSettings 并绑定自定义版本忽略器。
        /// </summary>
        public JsonSerializer()
        {
            _binder = new IgnoreVersionBinder();
            _settings = new JsonSerializerSettings
            {
                TypeNameHandling = TypeNameHandling.None,
                Formatting = Formatting.None,
                NullValueHandling = NullValueHandling.Ignore,
                SerializationBinder = _binder   // ★ 现在可以正常赋值，因为 _binder 实现了 ISerializationBinder
            };
        }

        // ---- 公共方法 ----

        /// <summary>
        /// 将业务数据序列化为 <see cref="ResultBuffer"/>。
        /// 
        /// <para><b>执行流程</b></para>
        /// <list type="number">
        ///   <item>将对象序列化为 JSON 字符串</item>
        ///   <item>若 JSON 字节数 &lt; 10KB，直接存为文本（<see cref="DxfCode.Text"/>）</item>
        ///   <item>否则使用 GZip 压缩</item>
        ///   <item>若压缩后 ≤ 127 字节，存为单个 <see cref="DxfCode.BinaryChunk"/></item>
        ///   <item>若压缩后 > 127 字节，按 127 字节分片存储为多个 <see cref="DxfCode.BinaryChunk"/></item>
        /// </list>
        /// </summary>
        /// <param name="data">业务数据对象</param>
        /// <returns>ResultBuffer 对象，可直接赋值给 <see cref="Xrecord.Data"/></returns>
        public ResultBuffer Serialize(T data)
        {
            // ---- 步骤1：序列化为 JSON ----
            var json = JsonConvert.SerializeObject(data, _settings);
            byte[] jsonBytes = Encoding.UTF8.GetBytes(json);

            // ---- 步骤2：极小数据直接存文本 ----
            // 当数据很小时，压缩带来的 CPU 开销 > 存储空间收益，直接存文本最快。
            if (jsonBytes.Length < RAW_TEXT_LIMIT)
                return new ResultBuffer(new TypedValue((int)DxfCode.Text, json));

            // ---- 步骤3：GZip 压缩 ----
            byte[] compressed;
            using (var ms = new MemoryStream())
            {
                using (var gz = new GZipStream(ms, CompressionLevel.Optimal))
                    gz.Write(jsonBytes, 0, jsonBytes.Length);
                compressed = ms.ToArray();
            }

            // ---- 步骤4：判断是否需要分片 ----
            // 若压缩后数据 ≤ 127 字节，单个 BinaryChunk 即可容纳。
            if (compressed.Length <= RESBUF_BINARY_CHUNK_SIZE)
                return new ResultBuffer(new TypedValue((int)DxfCode.BinaryChunk, compressed));

            // ---- 步骤5：多节点分片存储 ----
            // 每个节点最多存储 127 字节，依次切分存储。
            var values = new List<TypedValue>();
            int offset = 0;
            while (offset < compressed.Length)
            {
                // 计算当前分片长度（最后一片可能不足 127 字节）
                int len = Math.Min(RESBUF_BINARY_CHUNK_SIZE, compressed.Length - offset);

                // 复制分片数据
                byte[] chunk = new byte[len];
                Array.Copy(compressed, offset, chunk, 0, len);

                // 添加为 BinaryChunk 节点
                values.Add(new TypedValue((int)DxfCode.BinaryChunk, chunk));

                offset += len;
            }
            return new ResultBuffer(values.ToArray());
        }

        /// <summary>
        /// 从 <see cref="ResultBuffer"/> 反序列化为业务数据。
        /// 
        /// <para><b>执行流程</b></para>
        /// <list type="number">
        ///   <item>尝试读取 <see cref="DxfCode.Text"/> 条目 → 直接反序列化（未压缩的极小数据）</item>
        ///   <item>否则收集所有 <see cref="DxfCode.BinaryChunk"/> 分片 → 合并 → GZip 解压 → 反序列化</item>
        ///   <item>若以上均失败 → 尝试兼容旧版本 Base64+GZip 格式</item>
        /// </list>
        /// </summary>
        /// <param name="buffer">从 Xrecord 读取的 ResultBuffer</param>
        /// <returns>反序列化后的业务数据对象，若失败则返回默认值</returns>
        public T Deserialize(ResultBuffer buffer)
        {
            if (buffer == null) return default(T);
            var items = buffer.AsArray();
            if (items == null || items.Length == 0) return default(T);

            // ---- 步骤1：检查纯文本格式（未压缩） ----
            // 对应 Serialize 中 RAW_TEXT_LIMIT 分支存入的数据。
            // TypedValue 是结构体，未命中时 FirstOrDefault 返回 default(TypedValue)，
            // 只能通过 TypeCode 判断是否找到文本节点，不能判 null，也不能用 Value 是否为 null 代替。
            var textItem = items.FirstOrDefault(tv => tv.TypeCode == (int)DxfCode.Text);
            if (textItem.TypeCode == (int)DxfCode.Text)
            {
                string json = textItem.Value as string;
                if (!string.IsNullOrEmpty(json))
                {
                    try
                    {
                        return JsonConvert.DeserializeObject<T>(json, _settings);
                    }
                    catch
                    {
                        // 可能被误判为纯文本，实际为旧版压缩格式（Base64），继续尝试
                    }
                }
            }

            // ---- 步骤2：收集并合并 BinaryChunk 分片 ----
            // 对应 Serialize 中分片存储的数据。
            byte[][] chunks = items
                .Where(tv => tv.TypeCode == (int)DxfCode.BinaryChunk)
                .Select(tv => tv.Value as byte[])
                .Where(b => b != null && b.Length > 0)
                .ToArray();

            if (chunks.Length > 0)
            {
                try
                {
                    // 计算总长度并合并所有分片
                    int totalLen = 0;
                    foreach (var c in chunks) totalLen += c.Length;
                    byte[] fullData = new byte[totalLen];
                    int pos = 0;
                    foreach (var chunk in chunks)
                    {
                        Array.Copy(chunk, 0, fullData, pos, chunk.Length);
                        pos += chunk.Length;
                    }

                    // GZip 解压 + JSON 反序列化
                    using (var ms = new MemoryStream(fullData))
                    using (var gz = new GZipStream(ms, CompressionMode.Decompress))
                    using (var reader = new StreamReader(gz, Encoding.UTF8))
                    {
                        string json = reader.ReadToEnd();
                        return JsonConvert.DeserializeObject<T>(json, _settings);
                    }
                }
                catch
                {
                    // 分片损坏、GZip 数据无效或 JSON 格式异常时不要向上抛出：
                    // 与步骤1一致继续尝试旧格式兼容分支，由 DeserializeLegacy 返回默认值。
                }
            }

            // ---- 步骤3：兼容旧版本 Base64+GZip 格式 ----
            // 在引入分片存储之前，使用的是 Base64 + GZip 方案。
            // 为平滑升级，保留此兼容逻辑。
            return DeserializeLegacy(items);
        }

        /// <summary>
        /// 兼容旧版本序列化格式（Base64 + GZip）。
        /// 用于插件升级后仍能读取旧版本保存的缓存数据。
        /// </summary>
        /// <param name="items">ResultBuffer 的 TypedValue 数组</param>
        /// <returns>反序列化后的数据对象</returns>
        private T DeserializeLegacy(IEnumerable<TypedValue> items)
        {
            // 旧版本将压缩后的数据以 Base64 字符串形式存储在 Text 节点中
            // TypedValue 是结构体，textItem == null 永为 false，必须按 TypeCode 判定节点是否存在。
            var textItem = items.FirstOrDefault(tv => tv.TypeCode == (int)DxfCode.Text);
            if (textItem.TypeCode != (int)DxfCode.Text) return default(T);

            string text = textItem.Value as string;
            if (string.IsNullOrEmpty(text)) return default(T);

            try
            {
                // 尝试 Base64 解码 + GZip 解压
                var compressed = Convert.FromBase64String(text);
                using (var ms = new MemoryStream(compressed))
                using (var gz = new GZipStream(ms, CompressionMode.Decompress))
                using (var reader = new StreamReader(gz, Encoding.UTF8))
                {
                    string json = reader.ReadToEnd();
                    return JsonConvert.DeserializeObject<T>(json, _settings);
                }
            }
            catch
            {
                // 若失败，最后尝试当作纯 JSON 文本处理（极小数据但可能被误判）
                try
                {
                    return JsonConvert.DeserializeObject<T>(text, _settings);
                }
                catch
                {
                    return default(T);
                }
            }
        }

        /// <summary>
        /// 自定义序列化绑定器（实现 <see cref="ISerializationBinder"/> 接口）。
        /// 
        /// <para><b>核心职责</b></para>
        /// 反序列化时忽略程序集版本号和公钥令牌，仅根据类型全名在当前程序集中查找类型。
        /// 
        /// <para><b>为什么需要这个绑定器？</b></para>
        /// 当插件版本升级时，程序集的版本号会变化（如从 1.0.0.0 变为 1.0.1.0）。
        /// 如果不忽略版本号，反序列化时会因版本不匹配抛出 <see cref="TypeLoadException"/>，
        /// 导致所有已保存的缓存数据无法读取。
        /// 
        /// <para><b>为什么实现 ISerializationBinder 接口而非继承抽象类？</b></para>
        /// 在 Newtonsoft.Json 10.0+ 中，<see cref="JsonSerializerSettings.SerializationBinder"/>
        /// 属性类型为 <see cref="ISerializationBinder"/> 接口。直接实现接口可避免命名空间混淆，
        /// 且兼容性更好。
        /// 
        /// <para><b>实现原理</b></para>
        /// <list type="bullet">
        ///   <item><b>BindToType</b>：反序列化时调用，根据 assemblyName 和 typeName 查找类型</item>
        ///   <item><b>BindToName</b>：序列化时调用，留空（使用 Newtonsoft 默认行为）</item>
        /// </list>
        /// </summary>
        private class IgnoreVersionBinder : ISerializationBinder
        {
            /// <summary>
            /// 反序列化时根据程序集名称和类型名称绑定类型。
            /// 
            /// <para><b>查找策略</b></para>
            /// <list type="number">
            ///   <item>在 T 所在的当前程序集中按类型全名查找（忽略版本）</item>
            ///   <item>若找到唯一匹配，则返回该类型</item>
            ///   <item>若找不到，回退到默认加载方式（按 assemblyName 加载）</item>
            /// </list>
            /// </summary>
            /// <param name="assemblyName">JSON 中存储的程序集名称（含版本号，但我们忽略它）</param>
            /// <param name="typeName">JSON 中存储的类型全名</param>
            /// <returns>实际绑定的 Type 对象</returns>
            public Type BindToType(string assemblyName, string typeName)
            {
                // 1. 优先在当前程序集（T 所在的程序集）中按类型全名查找
                var currentAssembly = typeof(T).Assembly;
                var types = currentAssembly.GetTypes().Where(t => t.FullName == typeName).ToArray();
                if (types.Length == 1)
                    return types[0];

                // 2. 若找不到，回退到默认加载方式（仍可能因版本不匹配失败，但已尽力）
                var assembly = Assembly.Load(assemblyName);
                return assembly.GetType(typeName, throwOnError: true);
            }

            /// <summary>
            /// 序列化时绑定类型到程序集名称和类型名称。
            /// 设为 null，让 Newtonsoft.Json 使用默认行为（不做特殊干预）。
            /// </summary>
            public void BindToName(Type serializedType, out string assemblyName, out string typeName)
            {
                // 不干预序列化过程，使用 Newtonsoft 默认逻辑
                assemblyName = null;
                typeName = null;
            }
        }
    }
}