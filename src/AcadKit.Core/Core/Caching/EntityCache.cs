using Autodesk.AutoCAD.DatabaseServices;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using AcadKit.Core;
using AcadKit.Primitives;

namespace AcadKit.Core
{
    /// <summary>
    /// 实体扩展数据缓存（存储到实体的扩展字典 / XRecord）。
    /// 
    /// <para><b>核心职责</b></para>
    /// <list type="bullet">
    ///   <item>为单个 AutoCAD 实体存储扩展数据</item>
    ///   <item>支持泛型，自动 JSON 序列化（复用 <see cref="JsonSerializer{T}"/> 的压缩/分片逻辑）</item>
    ///   <item>同时支持 <see cref="Entity"/> 和 <see cref="ObjectId"/> 两种访问方式</item>
    /// </list>
    /// 
    /// <para><b>Key 格式</b></para>
    /// <code>{缓存前缀}_EXTENSION_DATA_{用户标识}</code>
    /// <list type="bullet">
    ///   <item><b>缓存前缀</b>：由 <see cref="CacheKeyHelper.GetCacheKeyPrefix()"/> 获取（用户配置或后备值）</item>
    ///   <item><b>用户标识</b>：用户传入的 Key，若不传则为 "DEFAULT"</item>
    /// </list>
    /// 
    /// <para><b>与 NodCache 的对比</b></para>
    /// <list type="bullet">
    ///   <item><see cref="NodCache"/>：存储到图纸的 NOD（与图纸关联，跨实体共享）</item>
    ///   <item><see cref="EntityCache"/>：存储到实体的扩展字典（与单个实体关联）</item>
    ///   <item><see cref="RuntimeCache{T}"/>：存储到内存（纯运行时，当前会话有效）</item>
    /// </list>
    /// 
    /// <para><b>技术说明</b></para>
    /// <list type="bullet">
    ///   <item>使用 XRecord（扩展记录）而非 XData，因为 XData 已弃用且有 16KB 大小限制</item>
    ///   <item>XRecord 支持任意大小数据，配合 <see cref="JsonSerializer{T}"/> 自动分片存储</item>
    /// </list>
    /// 
    /// <para><b>修改说明</b></para>
    /// <list type="bullet">
    ///   <item>使用 <see cref="CacheKeyHelper.BuildExtensionKey(string)"/> 统一生成 Key</item>
    ///   <item>Key 格式统一为 {缓存前缀}_EXTENSION_DATA_{用户标识}</item>
    /// </list>
    /// </summary>
    public static class EntityCache
    {
        // 按具体类型 T 缓存序列化器实例。
        // 关键：JsonSerializer<T>.Deserialize 内部以 T 为目标调用 JsonConvert.DeserializeObject<T>；
        // 若图省事用 JsonSerializer<object>，TypeNameHandling.None 下 JSON 对象会被还原成
        // JObject，"as T" 恒为 null（写入正常但读取永远拿不到数据）。
        // 静态泛型字段保证每个封闭类型只构造一次，且由 CLR 保证线程安全初始化。
        private static class SerializerFor<T>
        {
            public static readonly JsonSerializer<T> Instance = new JsonSerializer<T>();
        }

        // ============================================================
        // Key 构建
        // ============================================================

        /// <summary>
        /// 构建实体扩展字典的完整 Key（无泛型参数：按调用栈探测插件身份）。
        /// </summary>
        private static string BuildExtensionKey(string userKey)
        {
            return CacheKeyHelper.BuildExtensionKey(userKey);
        }

        /// <summary>
        /// 构建实体扩展字典的完整 Key（泛型 API 用 typeof(T).Assembly 显式指定身份，零栈扫描）。
        /// </summary>
        private static string BuildExtensionKey<T>(string userKey)
        {
            return CacheKeyHelper.BuildExtensionKey(userKey, typeof(T).Assembly);
        }

        // ============================================================
        // 核心私有方法（接受 Transaction 和 Entity）
        // 这些方法不包含事务管理，由调用者负责事务的生命周期
        // ============================================================

        /// <summary>
        /// 获取或创建实体的扩展字典。
        /// 如果实体已有扩展字典，直接返回；否则创建新的扩展字典并附加到实体。
        /// </summary>
        /// <param name="entity">目标实体</param>
        /// <param name="tr">当前事务</param>
        /// <returns>实体的扩展字典（DBDictionary）</returns>
        private static DBDictionary GetOrCreateExtensionDictionary(Entity entity, Transaction tr)
        {
            // 如果实体已有扩展字典，直接打开并返回
            if (entity.ExtensionDictionary != ObjectId.Null)
                return tr.GetObject(entity.ExtensionDictionary, OpenMode.ForRead) as DBDictionary;

            // 创建新的扩展字典（CreateExtensionDictionary 方法会自动附加到实体）
            entity.CreateExtensionDictionary();

            // 重新获取新创建的字典（此时 ExtensionDictionary 属性已被赋值）
            return tr.GetObject(entity.ExtensionDictionary, OpenMode.ForWrite) as DBDictionary;
        }

        /// <summary>
        /// 从扩展字典中获取指定 Key 的 XRecord。
        /// </summary>
        /// <param name="dict">扩展字典</param>
        /// <param name="key">Key</param>
        /// <param name="tr">当前事务</param>
        /// <returns>XRecord 对象，若不存在则返回 null</returns>
        private static Xrecord GetXRecord(DBDictionary dict, string key, Transaction tr)
        {
            if (!dict.Contains(key)) return null;
            var id = dict.GetAt(key);
            return tr.GetObject(id, OpenMode.ForRead) as Xrecord;
        }

        /// <summary>
        /// 在扩展字典中设置指定 Key 的 XRecord。
        /// 如果已存在则先删除再创建。
        /// </summary>
        /// <param name="dict">扩展字典</param>
        /// <param name="key">Key</param>
        /// <param name="data">ResultBuffer 数据</param>
        /// <param name="tr">当前事务</param>
        private static void SetXRecord(DBDictionary dict, string key, ResultBuffer data, Transaction tr)
        {
            // 确保字典可写
            dict.UpgradeOpen();

            // 如果已存在，先删除
            if (dict.Contains(key))
                dict.Remove(key);

            // 创建新的 XRecord
            var xrec = new Xrecord { Data = data };
            dict.SetAt(key, xrec);
            tr.AddNewlyCreatedDBObject(xrec, true);
        }

        // ----- 核心数据操作（内部核心） -----

        /// <summary>
        /// 核心：检查是否有数据。
        /// </summary>
        private static bool HasDataCore(Entity entity, Transaction tr, string finalKey)
        {
            if (entity.ExtensionDictionary == ObjectId.Null) return false;
            var dict = tr.GetObject(entity.ExtensionDictionary, OpenMode.ForRead) as DBDictionary;
            if (dict == null) return false;
            return dict.Contains(finalKey);
        }

        /// <summary>
        /// 核心：读取数据。
        /// </summary>
        private static T GetDataCore<T>(Entity entity, Transaction tr, string finalKey) where T : class, new()
        {
            if (entity.ExtensionDictionary == ObjectId.Null) return default(T);
            var dict = tr.GetObject(entity.ExtensionDictionary, OpenMode.ForRead) as DBDictionary;
            if (dict == null) return default(T);

            var xrec = GetXRecord(dict, finalKey, tr);
            if (xrec == null || xrec.Data == null) return default(T);

            return SerializerFor<T>.Instance.Deserialize(xrec.Data);
        }

        /// <summary>
        /// 核心：存储数据。
        /// </summary>
        private static void SetDataCore<T>(Entity entity, Transaction tr, T data, string finalKey) where T : class, new()
        {
            var dict = GetOrCreateExtensionDictionary(entity, tr);
            var resultBuffer = SerializerFor<T>.Instance.Serialize(data);
            SetXRecord(dict, finalKey, resultBuffer, tr);
        }

        /// <summary>
        /// 核心：删除指定 Key 的数据。
        /// </summary>
        private static void RemoveDataCore(Entity entity, Transaction tr, string finalKey)
        {
            if (entity.ExtensionDictionary == ObjectId.Null) return;
            var dict = tr.GetObject(entity.ExtensionDictionary, OpenMode.ForRead) as DBDictionary;
            if (dict == null || !dict.Contains(finalKey)) return;
            dict.UpgradeOpen();
            dict.Remove(finalKey);
        }

        /// <summary>
        /// 核心：清除实体的扩展数据。
        /// <para>allKeys 为 false（默认）时只删除以当前缓存前缀（{前缀}_）开头的键——
        /// 即本框架写入的 _EXTENSION_DATA_ 与 _XREC_EXT_ 域数据，不影响其他插件存储的数据；
        /// allKeys 为 true 时删除全部键（含其他插件数据，危险）。</para>
        /// </summary>
        private static void ClearAllDataCore(Entity entity, Transaction tr, bool allKeys)
        {
            if (entity.ExtensionDictionary == ObjectId.Null) return;
            var dict = tr.GetObject(entity.ExtensionDictionary, OpenMode.ForWrite) as DBDictionary;
            if (dict == null) return;

            // 前缀匹配：{前缀}_ 开头（覆盖 _EXTENSION_DATA_ / _XREC_EXT_ 等本框架写入的全部域）
            string ownedPrefix = CacheKeyHelper.GetCacheKeyPrefix() + "_";

            // 收集待删除的 Key（遍历时不能修改字典）
            var keys = new List<string>();
            foreach (DBDictionaryEntry entry in dict)
            {
                if (allKeys ||
                    (entry.Key != null && entry.Key.StartsWith(ownedPrefix, StringComparison.Ordinal)))
                {
                    keys.Add(entry.Key);
                }
            }

            // 删除命中的条目（无命中时不产生任何变更）
            foreach (var key in keys)
                dict.Remove(key);
        }

        /// <summary>
        /// 核心：获取 XRecord 节点数量（用于调试）。
        /// </summary>
        private static int GetDataSizeCore(Entity entity, Transaction tr, string finalKey)
        {
            if (entity.ExtensionDictionary == ObjectId.Null) return 0;
            var dict = tr.GetObject(entity.ExtensionDictionary, OpenMode.ForRead) as DBDictionary;
            if (dict == null || !dict.Contains(finalKey)) return 0;
            var xrec = tr.GetObject(dict.GetAt(finalKey), OpenMode.ForRead) as Xrecord;
            if (xrec == null || xrec.Data == null) return 0;
            return xrec.Data.AsArray().Length;
        }

        // ============================================================
        // 公开 API（通过 Entity 对象）
        // 所有方法自动管理事务
        // ============================================================

        /// <summary>
        /// 检查实体是否包含指定 Key 的扩展数据。
        /// </summary>
        public static bool HasData(Entity entity, string userKey)
        {
            if (entity == null || entity.IsDisposed) return false;
            string finalKey = BuildExtensionKey(userKey);
            using (var tr = entity.Database.TransactionManager.StartOpenCloseTransaction())
            {
                return HasDataCore(entity, tr, finalKey);
            }
        }

        /// <summary>
        /// 从实体读取指定 Key 的扩展数据。
        /// </summary>
        public static T GetData<T>(Entity entity, string userKey) where T : class, new()
        {
            if (entity == null || entity.IsDisposed) return default(T);
            string finalKey = BuildExtensionKey<T>(userKey);
            using (var tr = entity.Database.TransactionManager.StartOpenCloseTransaction())
            {
                return GetDataCore<T>(entity, tr, finalKey);
            }
        }

        /// <summary>
        /// 将数据存储到实体的扩展字典（指定 Key）。
        /// 如果 Key 已存在，则覆盖。
        /// </summary>
        public static void SetData<T>(Entity entity, T data, string userKey) where T : class, new()
        {
            if (entity == null || entity.IsDisposed) return;
            string finalKey = BuildExtensionKey<T>(userKey);
            using (var tr = entity.Database.TransactionManager.StartTransaction())
            {
                SetDataCore(entity, tr, data, finalKey);
                tr.Commit();
            }
        }

        /// <summary>
        /// 删除实体中指定 Key 的扩展数据。
        /// </summary>
        public static void RemoveData(Entity entity, string userKey)
        {
            if (entity == null || entity.IsDisposed) return;
            string finalKey = BuildExtensionKey(userKey);
            using (var tr = entity.Database.TransactionManager.StartTransaction())
            {
                RemoveDataCore(entity, tr, finalKey);
                tr.Commit();
            }
        }

        /// <summary>
        /// 清除实体的扩展数据。
        /// <para><b>默认（allKeys = false）只删除本前缀的键</b>——以 {前缀}_ 开头的数据
        /// （含 EntityCache 的 _EXTENSION_DATA_ 域与 CadTools.XRecord 的 _XREC_EXT_ 域），
        /// 不影响其他插件存储的数据。</para>
        /// <para><b>警告：</b>allKeys = true 时会删除该实体上所有 Key 的扩展数据，包括其他插件存储的数据。</para>
        /// <para>如需删除特定 Key，请使用 <see cref="RemoveData(Entity, string)"/>。</para>
        /// </summary>
        /// <param name="entity">目标实体</param>
        /// <param name="allKeys">是否删除全部键（默认 false，仅删本前缀的键）</param>
        public static void ClearAllData(Entity entity, bool allKeys = false)
        {
            if (entity == null || entity.IsDisposed) return;
            using (var tr = entity.Database.TransactionManager.StartTransaction())
            {
                ClearAllDataCore(entity, tr, allKeys);
                tr.Commit();
            }
        }

        /// <summary>
        /// 获取存储的 XRecord 节点数量（用于调试，反映分片情况）。
        /// </summary>
        public static int GetDataSize(Entity entity, string userKey)
        {
            if (entity == null || entity.IsDisposed) return 0;
            string finalKey = BuildExtensionKey(userKey);
            using (var tr = entity.Database.TransactionManager.StartOpenCloseTransaction())
            {
                return GetDataSizeCore(entity, tr, finalKey);
            }
        }

        // ============================================================
        // 公开 API（通过 ObjectId）
        // 自动打开实体并管理事务
        // ============================================================

        /// <summary>
        /// 通过 ObjectId 检查实体是否包含指定 Key 的扩展数据。
        /// </summary>
        public static bool HasData(ObjectId id, string userKey)
        {
            if (id.IsNull || id.IsErased) return false;
            string finalKey = BuildExtensionKey(userKey);
            using (var tr = id.Database.TransactionManager.StartOpenCloseTransaction())
            {
                var entity = tr.GetObject(id, OpenMode.ForRead) as Entity;
                if (entity == null) return false;
                return HasDataCore(entity, tr, finalKey);
            }
        }

        /// <summary>
        /// 通过 ObjectId 读取实体的扩展数据。
        /// </summary>
        public static T GetData<T>(ObjectId id, string userKey) where T : class, new()
        {
            if (id.IsNull || id.IsErased) return default(T);
            string finalKey = BuildExtensionKey<T>(userKey);
            using (var tr = id.Database.TransactionManager.StartOpenCloseTransaction())
            {
                var entity = tr.GetObject(id, OpenMode.ForRead) as Entity;
                if (entity == null) return default(T);
                return GetDataCore<T>(entity, tr, finalKey);
            }
        }

        /// <summary>
        /// 通过 ObjectId 存储数据到实体的扩展字典。
        /// </summary>
        public static void SetData<T>(ObjectId id, T data, string userKey) where T : class, new()
        {
            if (id.IsNull || id.IsErased) return;
            string finalKey = BuildExtensionKey<T>(userKey);
            using (var tr = id.Database.TransactionManager.StartTransaction())
            {
                var entity = tr.GetObject(id, OpenMode.ForWrite) as Entity;
                if (entity == null) return;
                SetDataCore(entity, tr, data, finalKey);
                tr.Commit();
            }
        }

        /// <summary>
        /// 通过 ObjectId 删除实体指定 Key 的扩展数据。
        /// </summary>
        public static void RemoveData(ObjectId id, string userKey)
        {
            if (id.IsNull || id.IsErased) return;
            string finalKey = BuildExtensionKey(userKey);
            using (var tr = id.Database.TransactionManager.StartTransaction())
            {
                var entity = tr.GetObject(id, OpenMode.ForWrite) as Entity;
                if (entity == null) return;
                RemoveDataCore(entity, tr, finalKey);
                tr.Commit();
            }
        }

        /// <summary>
        /// 通过 ObjectId 清除实体的扩展数据。
        /// <para><b>默认（allKeys = false）只删除本前缀的键</b>，不影响其他插件存储的数据；
        /// allKeys = true 时删除全部键（危险）。</para>
        /// </summary>
        /// <param name="id">目标实体 ObjectId</param>
        /// <param name="allKeys">是否删除全部键（默认 false，仅删本前缀的键）</param>
        public static void ClearAllData(ObjectId id, bool allKeys = false)
        {
            if (id.IsNull || id.IsErased) return;
            using (var tr = id.Database.TransactionManager.StartTransaction())
            {
                var entity = tr.GetObject(id, OpenMode.ForWrite) as Entity;
                if (entity == null) return;
                ClearAllDataCore(entity, tr, allKeys);
                tr.Commit();
            }
        }

        /// <summary>
        /// 通过 ObjectId 获取 XRecord 节点数量（调试用）。
        /// </summary>
        public static int GetDataSize(ObjectId id, string userKey)
        {
            if (id.IsNull || id.IsErased) return 0;
            string finalKey = BuildExtensionKey(userKey);
            using (var tr = id.Database.TransactionManager.StartOpenCloseTransaction())
            {
                var entity = tr.GetObject(id, OpenMode.ForRead) as Entity;
                if (entity == null) return 0;
                return GetDataSizeCore(entity, tr, finalKey);
            }
        }
    }
}