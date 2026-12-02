using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Newtonsoft.Json;
using AcadKit.Primitives;
using DataTable = Autodesk.AutoCAD.DatabaseServices.DataTable;

namespace AcadKit.CadTools
{
    /// <summary>
    /// 扩展数据 / 自定义数据（XRecord / ExtensionDictionary / 命名对象字典）。
    /// 对应老 BaseTool region：扩展数据、实体的自定义数据。
    /// </summary>
    /// <remarks>
    /// 相对老实现的隐患修复与重构：
    /// 1) 全部经 CadTransaction.Run / Read 执行，消除隐式事务与 StartOpenCloseTransaction+Commit 混用；
    /// 2) 统一"实体扩展字典"的打开/创建/读取为私有助手，消除约 200 行重复代码；
    /// 3) 增加 ObjectId 有效性、entity 为 null、doc 为 null、dataList 为 null 等守卫；
    /// 4) 写操作统一先 Remove 再 SetAt，避免字典键覆盖产生孤儿记录；
    /// 5) 全部方法支持 addPrefix 参数（默认 true）：自动为存储键加隔离前缀
    ///    （见 <see cref="Primitives.CacheKeyHelper.BuildXRecordNodKey(string)"/> / <see cref="Primitives.CacheKeyHelper.BuildXRecordExtensionKey(string)"/>），
    ///    按存储位置二分——文档级 NOD 方法用 {前缀}_XREC_NOD_，实体级方法用 {前缀}_XREC_EXT_，
    ///    防止多插件键名冲突静默覆盖；
    ///    读取方法带裸键回退（老图纸存量数据仍可读），写入永远写带前缀键（读旧写新平滑迁移）；
    ///    传 addPrefix: false 可完全恢复旧裸键行为（跨框架互操作场景）。
    /// </remarks>
    public static partial class CadTools
    {
        #region 私有助手

        /// <summary>打开实体扩展字典（写）；实体无效或非 Entity 时返回 null。</summary>
        private static DBDictionary GetOrCreateExtensionDictionary(Transaction trans, ObjectId objectId)
        {
            if (objectId == ObjectId.Null || !objectId.IsValid || objectId.IsErased)
                return null;
            Entity entity = trans.GetObject(objectId, OpenMode.ForWrite) as Entity;
            if (entity == null)
                return null;
            if (entity.ExtensionDictionary == ObjectId.Null)
            {
                entity.CreateExtensionDictionary();
            }
            return trans.GetObject(entity.ExtensionDictionary, OpenMode.ForWrite) as DBDictionary;
        }

        /// <summary>打开实体扩展字典（读）；实体无效或没有扩展字典时返回 null。</summary>
        private static DBDictionary GetExtensionDictionaryForRead(Transaction trans, ObjectId objectId)
        {
            if (objectId == ObjectId.Null || !objectId.IsValid || objectId.IsErased)
                return null;
            Entity entity = trans.GetObject(objectId, OpenMode.ForRead) as Entity;
            if (entity == null || entity.ExtensionDictionary == ObjectId.Null)
                return null;
            return trans.GetObject(entity.ExtensionDictionary, OpenMode.ForRead) as DBDictionary;
        }

        /// <summary>
        /// 打开实体扩展字典（写，不创建）；实体无效、非 Entity 或没有扩展字典时返回 null。
        /// <para>与 <see cref="GetOrCreateExtensionDictionary"/> 的区别：不调用
        /// <c>CreateExtensionDictionary()</c>——删除操作不应在无扩展字典的实体上产生副作用。
        /// 实体本身以 ForRead 打开（仅读取 ExtensionDictionary 属性），
        /// 扩展字典作为独立 DBObject 以 ForWrite 打开。</para>
        /// </summary>
        private static DBDictionary GetExtensionDictionaryForWrite(Transaction trans, ObjectId objectId)
        {
            if (objectId == ObjectId.Null || !objectId.IsValid || objectId.IsErased)
                return null;
            Entity entity = trans.GetObject(objectId, OpenMode.ForRead) as Entity;
            if (entity == null || entity.ExtensionDictionary == ObjectId.Null)
                return null;
            return trans.GetObject(entity.ExtensionDictionary, OpenMode.ForWrite) as DBDictionary;
        }

        /// <summary>在字典中设置或替换键（先移除旧记录再写入，避免孤儿记录）。</summary>
        private static void SetOrReplace(Transaction trans, DBDictionary xDict, string dictName, DBObject dbObject)
        {
            if (xDict.Contains(dictName))
            {
                xDict.Remove(dictName);
            }
            xDict.SetAt(dictName, dbObject);
            trans.AddNewlyCreatedDBObject(dbObject, true);
        }

        /// <summary>
        /// 构造仅含序列化数据的 Xrecord（轻量级存储，替代 AutoCAD DataTable）。
        /// 通过 <see cref="JsonSerializer{T}"/> 处理大数据：小于 10KB 直接存文本，
        /// 超过则 GZip 压缩并按 127 字节分片，突破 Resbuf 单节点限制。
        /// </summary>
        private static Xrecord BuildXRecord<T>(T data)
        {
            return new Xrecord { Data = new JsonSerializer<T>().Serialize(data) };
        }

        /// <summary>从 Xrecord 反序列化数据；xRec 为 null 或数据为空时返回 default(T)。</summary>
        private static T ReadXRecord<T>(Xrecord xRec)
        {
            if (xRec == null || xRec.Data == null)
                return default(T);
            return new JsonSerializer<T>().Deserialize(xRec.Data);
        }

        /// <summary>
        /// 解析 XRecord 存储键（文档级 NOD 存储）：addPrefix 为 true 时自动加 {前缀}_XREC_NOD_ 隔离前缀
        /// （<see cref="Primitives.CacheKeyHelper.BuildXRecordNodKey(string)"/>），false 时使用原始键。
        /// </summary>
        /// <param name="rawKey">调用方传入的原始键</param>
        /// <param name="addPrefix">是否自动添加隔离前缀</param>
        private static string ResolveXRecordNodKey(string rawKey, bool addPrefix)
        {
            return addPrefix ? Primitives.CacheKeyHelper.BuildXRecordNodKey(rawKey) : rawKey;
        }

        /// <summary>
        /// 解析 XRecord 存储键（实体扩展字典存储）：addPrefix 为 true 时自动加 {前缀}_XREC_EXT_ 隔离前缀
        /// （<see cref="Primitives.CacheKeyHelper.BuildXRecordExtensionKey(string)"/>），false 时使用原始键。
        /// </summary>
        /// <param name="rawKey">调用方传入的原始键</param>
        /// <param name="addPrefix">是否自动添加隔离前缀</param>
        private static string ResolveXRecordExtKey(string rawKey, bool addPrefix)
        {
            return addPrefix ? Primitives.CacheKeyHelper.BuildXRecordExtensionKey(rawKey) : rawKey;
        }

        /// <summary>
        /// 解析字典中实际存在的键（读取路径专用，文档级 NOD 存储）：
        /// 带前缀键优先；addPrefix 为 true 且带前缀键不存在而裸键存在时，回退裸键（老图纸存量数据兼容）。
        /// </summary>
        /// <param name="dict">目标字典</param>
        /// <param name="rawKey">调用方传入的原始键</param>
        /// <param name="addPrefix">是否自动添加隔离前缀</param>
        private static string ResolveExistingNodKey(DBDictionary dict, string rawKey, bool addPrefix)
        {
            string finalKey = ResolveXRecordNodKey(rawKey, addPrefix);
            if (addPrefix && !string.IsNullOrEmpty(rawKey) && !dict.Contains(finalKey))
            {
                // 裸键回退：老图纸在加前缀机制之前写入的数据
                if (dict.Contains(rawKey)) return rawKey;

                // ★ 旧前缀回退：前缀由 Old 改为 New 后，旧图纸的 Old_XREC_NOD_K 仍可读。
                string legacyKey = Primitives.CacheKeyHelper.BuildLegacyXRecordNodKey(rawKey);
                if (!string.IsNullOrEmpty(legacyKey) && dict.Contains(legacyKey)) return legacyKey;
            }
            return finalKey;
        }

        /// <summary>
        /// 解析字典中实际存在的键（读取路径专用，实体扩展字典存储）：
        /// 带前缀键优先；addPrefix 为 true 且带前缀键不存在而裸键存在时，回退裸键（老图纸存量数据兼容）。
        /// </summary>
        /// <param name="dict">目标字典</param>
        /// <param name="rawKey">调用方传入的原始键</param>
        /// <param name="addPrefix">是否自动添加隔离前缀</param>
        private static string ResolveExistingExtKey(DBDictionary dict, string rawKey, bool addPrefix)
        {
            string finalKey = ResolveXRecordExtKey(rawKey, addPrefix);
            if (addPrefix && !string.IsNullOrEmpty(rawKey) && !dict.Contains(finalKey))
            {
                // 裸键回退：老图纸在加前缀机制之前写入的数据
                if (dict.Contains(rawKey)) return rawKey;

                // ★ 旧前缀回退：前缀迁移后旧带前缀数据仍可读（写入仍只写新前缀）。
                string legacyKey = Primitives.CacheKeyHelper.BuildLegacyXRecordExtensionKey(rawKey);
                if (!string.IsNullOrEmpty(legacyKey) && dict.Contains(legacyKey)) return legacyKey;
            }
            return finalKey;
        }

        #endregion

        #region 实体扩展字典（对应老 BaseTool「扩展数据」中的实体级存储）

        /// <summary>
        /// 将泛型对象（JSON 序列化）写入实体的扩展字典；已存在同键则覆盖。
        /// </summary>
        /// <typeparam name="T">数据类型（需可 JSON 序列化）</typeparam>
        /// <param name="db">数据库</param>
        /// <param name="objectId">宿主实体 ObjectId</param>
        /// <param name="dictName">扩展数据键</param>
        /// <param name="data">数据</param>
        /// <param name="addPrefix">是否自动添加 {前缀}_XREC_EXT_ 隔离前缀（默认 true，防多插件键名冲突）；false 时使用原始键</param>
        public static void AddDataXRecord<T>(Database db, ObjectId objectId, string dictName, T data, bool addPrefix = true)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans => AddDataXRecordCore(trans, objectId, dictName, data, addPrefix));
        }

        /// <summary>
        /// 在现有事务内将泛型对象（JSON 序列化）写入实体的扩展字典；已存在同键则覆盖。
        /// </summary>
        /// <typeparam name="T">数据类型</typeparam>
        /// <param name="trans">当前活动事务</param>
        /// <param name="objectId">宿主实体 ObjectId</param>
        /// <param name="dictName">扩展数据键</param>
        /// <param name="data">数据</param>
        /// <param name="addPrefix">是否自动添加 {前缀}_XREC_EXT_ 隔离前缀（默认 true，防多插件键名冲突）；false 时使用原始键</param>
        public static void AddDataXRecord<T>(Transaction trans, ObjectId objectId, string dictName, T data, bool addPrefix = true)
        {
            if (trans == null)
                throw new ArgumentNullException(nameof(trans));
            AddDataXRecordCore(trans, objectId, dictName, data, addPrefix);
        }

        private static void AddDataXRecordCore<T>(Transaction trans, ObjectId objectId, string dictName, T data, bool addPrefix)
        {
            DBDictionary xDict = GetOrCreateExtensionDictionary(trans, objectId);
            if (xDict == null || string.IsNullOrWhiteSpace(dictName))
                return;
            SetOrReplace(trans, xDict, ResolveXRecordExtKey(dictName, addPrefix), BuildXRecord(data));
        }

        /// <summary>
        /// 将字符串以 Xrecord 形式写入实体的扩展字典；已存在同键则覆盖。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="objectId">宿主实体 ObjectId</param>
        /// <param name="dictName">扩展数据键</param>
        /// <param name="data">字符串数据</param>
        /// <param name="addPrefix">是否自动添加 {前缀}_XREC_EXT_ 隔离前缀（默认 true，防多插件键名冲突）；false 时使用原始键</param>
        public static void AddStringXRecord(Database db, ObjectId objectId, string dictName, string data, bool addPrefix = true)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                DBDictionary xDict = GetOrCreateExtensionDictionary(trans, objectId);
                if (xDict == null || string.IsNullOrWhiteSpace(dictName))
                    return;

                Xrecord xRec = new Xrecord();
                ResultBuffer rb = new ResultBuffer
                {
                    new TypedValue((int)DxfCode.Text, data)
                };
                xRec.Data = rb;
                SetOrReplace(trans, xDict, ResolveXRecordExtKey(dictName, addPrefix), xRec);
            });
        }

        /// <summary>
        /// 读取实体扩展字典中的泛型数据。
        /// <para>addPrefix 为 true 时先查带前缀键，未命中则回退裸键（兼容老图纸存量数据）。</para>
        /// </summary>
        /// <typeparam name="T">数据类型</typeparam>
        /// <param name="db">数据库</param>
        /// <param name="objectId">宿主实体 ObjectId</param>
        /// <param name="dictName">扩展数据键</param>
        /// <param name="addPrefix">是否自动添加 {前缀}_XREC_EXT_ 隔离前缀（默认 true）；false 时使用原始键</param>
        /// <returns>反序列化后的数据；不存在或失败时返回 new T()</returns>
        public static T GetDataXRecord<T>(Database db, ObjectId objectId, string dictName, bool addPrefix = true) where T : new()
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));

            return CadTransaction.Read(db, trans =>
            {
                T data = new T();
                DBDictionary xDict = GetExtensionDictionaryForRead(trans, objectId);
                if (xDict == null)
                    return data;

                string lookupKey = ResolveExistingExtKey(xDict, dictName, addPrefix);
                if (!xDict.Contains(lookupKey))
                    return data;

                DBObject dbObj = trans.GetObject(xDict.GetAt(lookupKey), OpenMode.ForRead);
                Xrecord xRec = dbObj as Xrecord;
                if (xRec != null)
                {
                    T deserialized = ReadXRecord<T>(xRec);
                    data = deserialized != null ? deserialized : new T();
                }
                else if (dbObj is DataTable dt && dt.NumRows > 0 && dt.NumColumns > 0)
                {
                    data = JsonConvert.DeserializeObject<T>(dt.GetCellAt(0, 0).Value.ToString());
                }
                return data;
            });
        }

        /// <summary>
        /// 读取实体扩展字典中的字符串（Xrecord 文本）。
        /// <para>addPrefix 为 true 时先查带前缀键，未命中则回退裸键（兼容老图纸存量数据）。</para>
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="objectId">宿主实体 ObjectId</param>
        /// <param name="dictName">扩展数据键</param>
        /// <param name="addPrefix">是否自动添加 {前缀}_XREC_EXT_ 隔离前缀（默认 true）；false 时使用原始键</param>
        /// <returns>字符串数据；不存在时返回空串</returns>
        public static string GetStringXRecord(Database db, ObjectId objectId, string dictName, bool addPrefix = true)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));

            return CadTransaction.Read(db, trans =>
            {
                string data = string.Empty;
                DBDictionary xDict = GetExtensionDictionaryForRead(trans, objectId);
                if (xDict == null)
                    return data;

                string lookupKey = ResolveExistingExtKey(xDict, dictName, addPrefix);
                if (!xDict.Contains(lookupKey))
                    return data;

                Xrecord xRec = trans.GetObject(xDict.GetAt(lookupKey), OpenMode.ForRead) as Xrecord;
                if (xRec != null && xRec.Count() > 0)
                {
                    foreach (TypedValue tv in xRec.Data)
                    {
                        data = tv.Value.ToString();
                    }
                }
                return data;
            });
        }

        /// <summary>
        /// 移除实体扩展字典中的指定键。
        /// <para>addPrefix 为 true 时先删带前缀键；若带前缀键不存在而裸键存在，则删裸键（清理老图纸存量数据）。</para>
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="objectId">宿主实体 ObjectId</param>
        /// <param name="dictName">扩展数据键</param>
        /// <param name="addPrefix">是否自动添加 {前缀}_XREC_EXT_ 隔离前缀（默认 true）；false 时使用原始键</param>
        public static void RemoveDBDictionaryData(Database db, ObjectId objectId, string dictName, bool addPrefix = true)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                // 修复隐患：原实现用 ForRead 打开字典后调 Remove，AutoCAD API 要求写权限，命中路径会抛异常。
                // 现改用 ForWrite 打开（不创建扩展字典——删除操作不应产生副作用）。
                DBDictionary xDict = GetExtensionDictionaryForWrite(trans, objectId);
                if (xDict == null)
                    return;

                string finalKey = ResolveXRecordExtKey(dictName, addPrefix);
                if (xDict.Contains(finalKey))
                {
                    xDict.Remove(finalKey);
                }
                else if (addPrefix && !string.IsNullOrEmpty(dictName) && xDict.Contains(dictName))
                {
                    xDict.Remove(dictName); // 清理老图纸裸键数据
                }
            });
        }

        #endregion

        #region 实体的自定义数据（对应老 BaseTool「实体的自定义数据」）

        /// <summary>
        /// 将字符串列表写入实体的扩展字典（Xrecord 存储多条）。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="entity">宿主实体</param>
        /// <param name="dictName">扩展数据键</param>
        /// <param name="dataList">字符串列表</param>
        /// <param name="addPrefix">是否自动添加 {前缀}_XREC_EXT_ 隔离前缀（默认 true，防多插件键名冲突）；false 时使用原始键</param>
        public static void AddXRecordToEntity(Database db, Entity entity, string dictName, List<string> dataList, bool addPrefix = true)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (entity == null)
                return;
            CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans => AddXRecordToEntity(trans, entity, dictName, dataList, addPrefix));
        }

        /// <summary>
        /// 在现有事务内将字符串列表写入实体的扩展字典。
        /// </summary>
        /// <param name="trans">当前活动事务</param>
        /// <param name="entity">宿主实体</param>
        /// <param name="dictName">扩展数据键</param>
        /// <param name="dataList">字符串列表</param>
        /// <param name="addPrefix">是否自动添加 {前缀}_XREC_EXT_ 隔离前缀（默认 true，防多插件键名冲突）；false 时使用原始键</param>
        public static void AddXRecordToEntity(Transaction trans, Entity entity, string dictName, List<string> dataList, bool addPrefix = true)
        {
            if (trans == null)
                throw new ArgumentNullException(nameof(trans));
            if (entity == null || dataList == null || dataList.Count == 0 || string.IsNullOrWhiteSpace(dictName))
                return;

            DBDictionary xDict = GetOrCreateExtensionDictionary(trans, entity.ObjectId);
            if (xDict == null)
                return;

            Xrecord xRec = new Xrecord();
            ResultBuffer rb = new ResultBuffer();
            foreach (string data in dataList)
            {
                rb.Add(new TypedValue((int)DxfCode.Text, data));
            }
            xRec.Data = rb;
            SetOrReplace(trans, xDict, ResolveXRecordExtKey(dictName, addPrefix), xRec);
        }

        /// <summary>
        /// 编辑（覆盖）实体扩展字典中的字符串列表。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="objectId">宿主实体 ObjectId</param>
        /// <param name="dictName">扩展数据键</param>
        /// <param name="dataList">字符串列表</param>
        /// <param name="addPrefix">是否自动添加 {前缀}_XREC_EXT_ 隔离前缀（默认 true，防多插件键名冲突）；false 时使用原始键</param>
        public static void EditXRecordToEntity(Database db, ObjectId objectId, string dictName, List<string> dataList, bool addPrefix = true)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (dataList == null || dataList.Count == 0)
                return;
            CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                Entity entity = trans.GetObject(objectId, OpenMode.ForWrite) as Entity;
                if (entity == null)
                    return;
                AddXRecordToEntity(trans, entity, dictName, dataList, addPrefix);
            });
        }

        /// <summary>
        /// 读取实体扩展字典中的字符串列表。
        /// <para>addPrefix 为 true 时先查带前缀键，未命中则回退裸键（兼容老图纸存量数据）。</para>
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="entity">宿主实体</param>
        /// <param name="dictName">扩展数据键</param>
        /// <param name="addPrefix">是否自动添加 {前缀}_XREC_EXT_ 隔离前缀（默认 true）；false 时使用原始键</param>
        /// <returns>字符串列表</returns>
        public static List<string> GetXRecordFromEntity(Database db, Entity entity, string dictName, bool addPrefix = true)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (entity == null)
                return new List<string>();
            return GetXRecordFromId(db, entity.ObjectId, dictName, addPrefix);
        }

        /// <summary>
        /// 读取实体扩展字典中的字符串列表。
        /// <para>addPrefix 为 true 时先查带前缀键，未命中则回退裸键（兼容老图纸存量数据）。</para>
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="objectId">宿主实体 ObjectId</param>
        /// <param name="dictName">扩展数据键</param>
        /// <param name="addPrefix">是否自动添加 {前缀}_XREC_EXT_ 隔离前缀（默认 true）；false 时使用原始键</param>
        /// <returns>字符串列表</returns>
        public static List<string> GetXRecordFromId(Database db, ObjectId objectId, string dictName, bool addPrefix = true)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));

            return CadTransaction.Read(db, trans =>
            {
                List<string> dataList = new List<string>();
                DBDictionary xDict = GetExtensionDictionaryForRead(trans, objectId);
                if (xDict == null)
                    return dataList;

                string lookupKey = ResolveExistingExtKey(xDict, dictName, addPrefix);
                if (!xDict.Contains(lookupKey))
                    return dataList;

                Xrecord xRec = trans.GetObject(xDict.GetAt(lookupKey), OpenMode.ForRead) as Xrecord;
                if (xRec != null)
                {
                    foreach (TypedValue tv in xRec.Data)
                    {
                        dataList.Add(tv.Value.ToString());
                    }
                }
                return dataList;
            });
        }

        #endregion

        #region 文档级命名对象字典（对应老 BaseTool「扩展数据」中的文档级存储）

        /// <summary>
        /// 将泛型对象写入文档命名对象字典；已存在同键则覆盖。
        /// </summary>
        /// <typeparam name="T">数据类型</typeparam>
        /// <param name="db">数据库</param>
        /// <param name="dictName">扩展数据键</param>
        /// <param name="data">数据</param>
        /// <param name="addPrefix">是否自动添加 {前缀}_XREC_NOD_ 隔离前缀（默认 true，防多插件键名冲突）；false 时使用原始键</param>
        public static void AddDataXRecord<T>(Database db, string dictName, T data, bool addPrefix = true)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                DBDictionary xDict = trans.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForWrite) as DBDictionary;
                if (xDict == null || string.IsNullOrWhiteSpace(dictName))
                    return;
                SetOrReplace(trans, xDict, ResolveXRecordNodKey(dictName, addPrefix), BuildXRecord(data));
            });
        }

        /// <summary>
        /// 将字符串写入文档命名对象字典；已存在同键则覆盖。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="dictName">扩展数据键</param>
        /// <param name="data">字符串数据</param>
        /// <param name="addPrefix">是否自动添加 {前缀}_XREC_NOD_ 隔离前缀（默认 true，防多插件键名冲突）；false 时使用原始键</param>
        public static void AddDataXRecord(Database db, string dictName, string data, bool addPrefix = true)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                DBDictionary xDict = trans.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForWrite) as DBDictionary;
                if (xDict == null || string.IsNullOrWhiteSpace(dictName))
                    return;
                SetOrReplace(trans, xDict, ResolveXRecordNodKey(dictName, addPrefix), BuildXRecord(data));
            });
        }

        /// <summary>
        /// 读取文档命名对象字典中的泛型数据。
        /// <para>addPrefix 为 true 时先查带前缀键，未命中则回退裸键（兼容老图纸存量数据）。</para>
        /// </summary>
        /// <typeparam name="T">数据类型</typeparam>
        /// <param name="db">数据库</param>
        /// <param name="dictName">扩展数据键</param>
        /// <param name="addPrefix">是否自动添加 {前缀}_XREC_NOD_ 隔离前缀（默认 true）；false 时使用原始键</param>
        /// <returns>反序列化后的数据；不存在或失败时返回 new T()</returns>
        public static T GetDataXRecord<T>(Database db, string dictName, bool addPrefix = true) where T : new()
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));

            return CadTransaction.Read(db, trans =>
            {
                T data = new T();
                DBDictionary xDict = trans.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForRead) as DBDictionary;
                if (xDict == null)
                    return data;

                string lookupKey = ResolveExistingNodKey(xDict, dictName, addPrefix);
                if (!xDict.Contains(lookupKey))
                    return data;

                DBObject dbObj = trans.GetObject(xDict.GetAt(lookupKey), OpenMode.ForRead);
                Xrecord xRec = dbObj as Xrecord;
                if (xRec != null)
                {
                    T deserialized = ReadXRecord<T>(xRec);
                    data = deserialized != null ? deserialized : new T();
                }
                else if (dbObj is DataTable dt && dt.NumRows > 0 && dt.NumColumns > 0)
                {
                    data = JsonConvert.DeserializeObject<T>(dt.GetCellAt(0, 0).Value.ToString());
                }
                return data;
            });
        }

        /// <summary>
        /// 读取文档命名对象字典中的字符串数据。
        /// <para>addPrefix 为 true 时先查带前缀键，未命中则回退裸键（兼容老图纸存量数据）。</para>
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="dictName">扩展数据键</param>
        /// <param name="addPrefix">是否自动添加 {前缀}_XREC_NOD_ 隔离前缀（默认 true）；false 时使用原始键</param>
        /// <returns>字符串数据；不存在时返回空串</returns>
        public static string GetDataXRecord(Database db, string dictName, bool addPrefix = true)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));

            return CadTransaction.Read(db, trans =>
            {
                string data = string.Empty;
                DBDictionary xDict = trans.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForRead) as DBDictionary;
                if (xDict == null)
                    return data;

                string lookupKey = ResolveExistingNodKey(xDict, dictName, addPrefix);
                if (!xDict.Contains(lookupKey))
                    return data;

                DBObject dbObj = trans.GetObject(xDict.GetAt(lookupKey), OpenMode.ForRead);
                Xrecord xRec = dbObj as Xrecord;
                if (xRec != null)
                {
                    string deserialized = ReadXRecord<string>(xRec);
                    data = deserialized ?? string.Empty;
                }
                else if (dbObj is DataTable dt && dt.NumRows > 0 && dt.NumColumns > 0)
                {
                    data = dt.GetCellAt(0, 0).Value.ToString();
                }
                return data;
            });
        }

        /// <summary>
        /// 移除文档命名对象字典中的指定键。
        /// <para>addPrefix 为 true 时先删带前缀键；若带前缀键不存在而裸键存在，则删裸键（清理老图纸存量数据）。</para>
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="dictName">扩展数据键</param>
        /// <param name="addPrefix">是否自动添加 {前缀}_XREC_NOD_ 隔离前缀（默认 true）；false 时使用原始键</param>
        public static void RemoveDBDictionaryData(Database db, string dictName, bool addPrefix = true)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                DBDictionary xDict = trans.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForWrite) as DBDictionary;
                if (xDict == null)
                    return;

                string finalKey = ResolveXRecordNodKey(dictName, addPrefix);
                if (xDict.Contains(finalKey))
                {
                    xDict.Remove(finalKey);
                }
                else if (addPrefix && !string.IsNullOrEmpty(dictName) && xDict.Contains(dictName))
                {
                    xDict.Remove(dictName); // 清理老图纸裸键数据
                }
            });
        }

        /// <summary>
        /// 创建自定义字典并写入字符串（Xrecord），在现有事务内执行。
        /// <para>key 同时用作外层 NOD 字典名与内层 Xrecord 键（沿用旧设计）；addPrefix 为 true 时两处均加前缀。</para>
        /// </summary>
        /// <param name="trans">当前活动事务</param>
        /// <param name="db">数据库</param>
        /// <param name="key">字典/键名</param>
        /// <param name="value">字符串值</param>
        /// <param name="addPrefix">是否自动添加 {前缀}_XREC_NOD_ 隔离前缀（默认 true，防多插件键名冲突）；false 时使用原始键</param>
        public static void AddDictionary(Transaction trans, Database db, string key, string value, bool addPrefix = true)
        {
            if (trans == null)
                throw new ArgumentNullException(nameof(trans));
            if (db == null)
                throw new ArgumentNullException(nameof(db));

            string finalKey = ResolveXRecordNodKey(key, addPrefix);
            DBDictionary nod = (DBDictionary)trans.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForWrite);
            DBDictionary customDict;
            if (!nod.Contains(finalKey))
            {
                customDict = new DBDictionary();
                nod.SetAt(finalKey, customDict);
                trans.AddNewlyCreatedDBObject(customDict, true);
            }
            else
            {
                customDict = (DBDictionary)trans.GetObject(nod.GetAt(finalKey), OpenMode.ForWrite);
            }

            Xrecord xRec = new Xrecord();
            ResultBuffer rb = new ResultBuffer();
            rb.Add(new TypedValue((int)DxfCode.Text, value));
            xRec.Data = rb;
            customDict.SetAt(finalKey, xRec);
            trans.AddNewlyCreatedDBObject(xRec, true);
        }

        /// <summary>
        /// 读取自定义字典中指定 key 对应的字符串，在现有事务内执行。
        /// <para>addPrefix 为 true 时先查带前缀键（外层字典与内层键同步解析），
        /// 未命中则回退裸键（兼容老图纸存量数据）。</para>
        /// </summary>
        /// <param name="trans">当前活动事务</param>
        /// <param name="db">数据库</param>
        /// <param name="key">字典/键名</param>
        /// <param name="addPrefix">是否自动添加 {前缀}_XREC_NOD_ 隔离前缀（默认 true）；false 时使用原始键</param>
        /// <returns>字符串值；不存在时返回空串</returns>
        public static string GetStringXRecordInDictionary(Transaction trans, Database db, string key, bool addPrefix = true)
        {
            if (trans == null)
                throw new ArgumentNullException(nameof(trans));
            if (db == null)
                throw new ArgumentNullException(nameof(db));

            string value = string.Empty;
            DBDictionary nod = (DBDictionary)trans.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForRead);

            // 外层字典与内层键沿用 AddDictionary 的对称写法：同一键字符串
            string lookupKey = ResolveXRecordNodKey(key, addPrefix);
            if (addPrefix && !string.IsNullOrEmpty(key)
                && !nod.Contains(lookupKey) && nod.Contains(key))
            {
                lookupKey = key; // 裸键回退：老图纸在加前缀机制之前写入的数据
            }

            if (nod.Contains(lookupKey))
            {
                ObjectId xRecId = nod.GetAt(lookupKey);
                DBDictionary dic = trans.GetObject(xRecId, OpenMode.ForRead) as DBDictionary;
                if (dic != null && dic.Contains(lookupKey))
                {
                    Xrecord xRec = trans.GetObject(dic.GetAt(lookupKey), OpenMode.ForRead) as Xrecord;
                    if (xRec != null && xRec.Count() > 0)
                    {
                        TypedValue rec = xRec.FirstOrDefault(r => r.TypeCode == (int)DxfCode.Text);
                        value = rec.Value == null ? string.Empty : rec.Value.ToString();
                    }
                }
            }
            return value;
        }

        #endregion

        #region 扩展数据补充（对应老 BaseTool 扩展数据 剩余方法）

        /// <summary>
        /// 批量将泛型对象（JSON）写入多个实体的扩展字典；已存在同键则覆盖。
        /// </summary>
        /// <typeparam name="T">数据类型</typeparam>
        /// <param name="db">数据库</param>
        /// <param name="dictName">扩展数据键</param>
        /// <param name="dataList">实体 Id → 数据</param>
        /// <param name="addPrefix">是否自动添加 {前缀}_XREC_EXT_ 隔离前缀（默认 true，防多插件键名冲突）；false 时使用原始键</param>
        public static void AddDataXRecord<T>(Database db, string dictName, Dictionary<ObjectId, T> dataList, bool addPrefix = true) where T : new()
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (dataList == null || dataList.Count == 0)
                return;

            CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                string finalKey = ResolveXRecordExtKey(dictName, addPrefix);
                foreach (KeyValuePair<ObjectId, T> data in dataList)
                {
                    DBDictionary xDict = GetOrCreateExtensionDictionary(trans, data.Key);
                    if (xDict == null || string.IsNullOrWhiteSpace(dictName))
                        continue;
                    SetOrReplace(trans, xDict, finalKey, BuildXRecord(data.Value));
                }
            });
        }

        /// <summary>
        /// 读取实体扩展字典中的 DataTable（Xrecord 存储的 JSON 反序列化）。
        /// <para>addPrefix 为 true 时先查带前缀键，未命中则回退裸键（兼容老图纸存量数据）。</para>
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="objectId">宿主实体 ObjectId</param>
        /// <param name="dictName">扩展数据键</param>
        /// <param name="addPrefix">是否自动添加 {前缀}_XREC_EXT_ 隔离前缀（默认 true）；false 时使用原始键</param>
        /// <returns>System.Data.DataTable；不存在时返回空表</returns>
        public static System.Data.DataTable GetDataTableXRecord(Database db, ObjectId objectId, string dictName, bool addPrefix = true)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));

            return CadTransaction.Read(db, trans =>
            {
                DBDictionary xDict = GetExtensionDictionaryForRead(trans, objectId);
                if (xDict == null)
                    return new System.Data.DataTable();

                string lookupKey = ResolveExistingExtKey(xDict, dictName, addPrefix);
                if (!xDict.Contains(lookupKey))
                    return new System.Data.DataTable();

                DBObject dbObj = trans.GetObject(xDict.GetAt(lookupKey), OpenMode.ForRead);
                Xrecord xRec = dbObj as Xrecord;
                if (xRec != null)
                {
                    return ReadXRecord<System.Data.DataTable>(xRec) ?? new System.Data.DataTable();
                }
                return new System.Data.DataTable();
            });
        }

        #endregion

        #region 扩展数据补充（第⑤批移植：DataTable 扩展数据 / XRecord）

        /// <summary>将 System.Data.DataTable 写入实体扩展字典（原生 AutoCAD DataTable 存储）。</summary>
        /// <param name="db">数据库</param>
        /// <param name="objectId">宿主实体 ObjectId</param>
        /// <param name="extensionDataKey">扩展数据的键</param>
        /// <param name="dataTable">需要添加的数据</param>
        /// <param name="addPrefix">是否自动添加 {前缀}_XREC_EXT_ 隔离前缀（默认 true，防多插件键名冲突）；false 时使用原始键</param>
        public static void AddDataTableExtensionData(Database db, ObjectId objectId, string extensionDataKey, System.Data.DataTable dataTable, bool addPrefix = true)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (dataTable == null || string.IsNullOrWhiteSpace(extensionDataKey))
                return;

            CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                if (objectId == ObjectId.Null || !objectId.IsValid || objectId.IsErased)
                    return;
                DataTable dt = new DataTable { TableName = dataTable.TableName };
                foreach (System.Data.DataColumn col in dataTable.Columns)
                {
                    dt.AppendColumn(CellType.CharPtr, col.ToString());
                }
                foreach (System.Data.DataRow row in dataTable.Rows)
                {
                    DataCellCollection dataCellCollection = new DataCellCollection();
                    foreach (System.Data.DataColumn col in dataTable.Columns)
                    {
                        DataCell dataCell = new DataCell();
                        dataCell.SetString(row[col].ToString());
                        dataCellCollection.Add(dataCell);
                    }
                    dt.AppendRow(dataCellCollection, true);
                }

                DBDictionary extensionDic = GetOrCreateExtensionDictionary(trans, objectId);
                if (extensionDic != null)
                {
                    SetOrReplace(trans, extensionDic, ResolveXRecordExtKey(extensionDataKey, addPrefix), dt);
                }
            });
        }

        /// <summary>读取实体扩展字典中的原生 AutoCAD DataTable 并转为 System.Data.DataTable。</summary>
        /// <param name="db">数据库</param>
        /// <param name="objectId">宿主实体 ObjectId</param>
        /// <param name="extensionDataKey">扩展数据的键</param>
        /// <param name="addPrefix">是否自动添加 {前缀}_XREC_EXT_ 隔离前缀（默认 true）；false 时使用原始键</param>
        /// <returns>转换后的数据表；不存在时返回空表</returns>
        public static System.Data.DataTable GetDataTableExtDataWithNoHandle(Database db, ObjectId objectId, string extensionDataKey, bool addPrefix = true)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            System.Data.DataTable dataTable = new System.Data.DataTable();
            if (objectId == ObjectId.Null || !objectId.IsValid || objectId.IsErased)
                return dataTable;

            CadTransaction.Read<object>(db, trans =>
            {
                Entity entity = trans.GetObject(objectId, OpenMode.ForRead, true) as Entity;
                if (entity == null || entity.ExtensionDictionary == ObjectId.Null)
                    return null;
                DBDictionary extensionDic = trans.GetObject(entity.ExtensionDictionary, OpenMode.ForRead) as DBDictionary;
                if (extensionDic == null)
                    return null;

                string lookupKey = ResolveExistingExtKey(extensionDic, extensionDataKey, addPrefix);
                if (!extensionDic.Contains(lookupKey))
                    return null;
                DataTable dt = trans.GetObject(extensionDic.GetAt(lookupKey), OpenMode.ForRead) as DataTable;
                if (dt == null)
                    return null;
                dataTable.TableName = dt.TableName;
                for (int i = 0; i < dt.NumColumns; i++)
                {
                    dataTable.Columns.Add(dt.GetColumnNameAt(i));
                }
                for (int i = 0; i < dt.NumRows; i++)
                {
                    System.Data.DataRow dataRow = dataTable.NewRow();
                    for (int j = 0; j < dt.NumColumns; j++)
                    {
                        dataRow[j] = dt.GetCellAt(i, j).Value.ToString();
                    }
                    dataTable.Rows.Add(dataRow);
                }
                return null;
            });
            return dataTable;
        }

        /// <summary>读取实体扩展字典中的原生 AutoCAD DataTable 并转为 System.Data.DataTable（等价 GetDataTableExtDataWithNoHandle）。</summary>
        /// <param name="db">数据库</param>
        /// <param name="objectId">宿主实体 ObjectId</param>
        /// <param name="extensionDataKey">扩展数据的键</param>
        /// <param name="addPrefix">是否自动添加 {前缀}_XREC_EXT_ 隔离前缀（默认 true）；false 时使用原始键</param>
        /// <returns>转换后的数据表；不存在时返回空表</returns>
        public static System.Data.DataTable GetDataTableExtensionData(Database db, ObjectId objectId, string extensionDataKey, bool addPrefix = true)
        {
            return GetDataTableExtDataWithNoHandle(db, objectId, extensionDataKey, addPrefix);
        }

        /// <summary>将 System.Data.DataTable 序列化为 JSON 存入实体 XRecord。</summary>
        /// <param name="db">数据库</param>
        /// <param name="objectId">宿主实体 ObjectId</param>
        /// <param name="dictName">扩展数据的键</param>
        /// <param name="dataTable">需要添加的数据</param>
        /// <param name="addPrefix">是否自动添加 {前缀}_XREC_EXT_ 隔离前缀（默认 true，防多插件键名冲突）；false 时使用原始键</param>
        public static void AddDataTableXRecord(Database db, ObjectId objectId, string dictName, System.Data.DataTable dataTable, bool addPrefix = true)
        {
            AddDataXRecord(db, objectId, dictName, dataTable, addPrefix);
        }

        #endregion
    }
}
