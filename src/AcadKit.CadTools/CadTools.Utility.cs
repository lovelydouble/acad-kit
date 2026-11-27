using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using Group = Autodesk.AutoCAD.DatabaseServices.Group;

namespace AcadKit.CadTools
{
    /// <summary>
    /// 转换 / 判断 / 注册 / 组。对应老 BaseTool region：
    /// ObjectId与Handle互相转化、实体转换（SetTextToBlock 依赖块操作，移至 Block 批次）、注册应用名称、组。
    /// </summary>
    public static partial class CadTools
    {
        #region ObjectId / Handle 转换（对应老 BaseTool「ObjectId与Handle互相转化」）

        /// <summary>
        /// 将 Handle 值（long）转换为当前工作数据库中的 ObjectId。
        /// </summary>
        /// <param name="id">Handle 值</param>
        /// <returns>对应的 ObjectId；无效时返回 ObjectId.Null</returns>
        public static ObjectId ToObjectId(long id)
        {
            ObjectId ent = ObjectId.Null;
            if (id <= 0)
            {
                return ent;
            }

            Database db = HostApplicationServices.WorkingDatabase;
            Handle hand = new Handle(id);
            // ★ TryGetObjectId 的结果就是目标 ObjectId，原实现随即用 GetObjectId 覆盖，
            // 后者在句柄不存在时会创建"悬空"ObjectId。直接返回 TryGetObjectId 的结果。
            if (!db.TryGetObjectId(hand, out ent))
                return ObjectId.Null;
            return ent;
        }

        /// <summary>
        /// 将 Handle 值（long）转换为指定数据库中的 ObjectId。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="id">Handle 值</param>
        /// <returns>对应的 ObjectId；无效时返回 ObjectId.Null</returns>
        public static ObjectId ToObjectId(Database db, long id)
        {
            if (id <= 0)
            {
                return ObjectId.Null;
            }

            try
            {
                return db.GetObjectId(false, new Handle(id), 0);
            }
            catch (Autodesk.AutoCAD.Runtime.Exception)
            {
                return ObjectId.Null;
            }
        }

        /// <summary>
        /// 将 Handle 转换为指定数据库中的 ObjectId。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="handle">Handle</param>
        /// <returns>对应的 ObjectId；无效时返回 ObjectId.Null</returns>
        public static ObjectId ToObjectId(Database db, Handle handle)
        {
            if (handle.Value <= 0)
            {
                return ObjectId.Null;
            }

            try
            {
                return db.GetObjectId(false, handle, 0);
            }
            catch (Autodesk.AutoCAD.Runtime.Exception)
            {
                return ObjectId.Null;
            }
        }

        /// <summary>
        /// 将 ObjectId 转换为 Handle 值（long）。
        /// </summary>
        /// <param name="entId">ObjectId</param>
        /// <returns>Handle 值；无效时返回 0</returns>
        public static long ToHandle(ObjectId entId)
        {
            long returnValue = 0;
            if (entId != ObjectId.Null)
            {
                returnValue = entId.Handle.Value;
            }
            return returnValue;
        }

        /// <summary>
        /// 获取实体的 Handle 值。
        /// </summary>
        /// <param name="entity">实体</param>
        /// <returns>Handle 值；实体为 null 或已删除时返回 0</returns>
        public static long GetEntityHandle(Entity entity)
        {
            if (entity != null && !entity.IsErased)
            {
                return entity.Handle.Value;
            }
            return 0;
        }

        /// <summary>
        /// 将纯数字字符串转换为 ObjectId。
        /// </summary>
        /// <param name="strId">纯数字字符串（含非数字字符会被去除）</param>
        /// <returns>对应的 ObjectId</returns>
        public static ObjectId StringToObjectId(string strId)
        {
            if (string.IsNullOrWhiteSpace(strId))
                return ObjectId.Null;

            string num = strId.RemoveNotNumberAndDot();
            if (string.IsNullOrEmpty(num))
                return ObjectId.Null;

            long intId = Convert.ToInt64(num);
            IntPtr init = new IntPtr(intId);
            ObjectId obj = new ObjectId(init);
            return obj;
        }

        /// <summary>
        /// 去掉字符串中的非数字字符。
        /// </summary>
        /// <param name="key">输入字符串</param>
        /// <returns>仅含数字的字符串</returns>
        public static string RemoveNotNumberAndDot(this string key)
        {
            return Regex.Replace(key, @"[^\d]*", "");
        }

        #endregion

        #region 实体判断

        /// <summary>
        /// 判断 ObjectId 是否有效（非 Null、有效、未删除）。
        /// </summary>
        /// <param name="objectId">ObjectId</param>
        /// <returns>true 表示有效</returns>
        public static bool IsValidateObjectId(this ObjectId objectId)
        {
            return objectId != ObjectId.Null && objectId.IsValid && !objectId.IsErased;
        }

        /// <summary>
        /// 判断实体是否被占用（被其他以写模式打开而无法以读模式打开）。
        /// 仅 eLockViolation 判定为占用；已删除/不存在等情况返回 false。
        /// 事务可从外部传入；未传入时复用顶层事务，仍无则自开轻量只读事务。
        /// </summary>
        /// <param name="objId">ObjectId</param>
        /// <param name="trans">可选的外部事务</param>
        /// <returns>true 表示被占用</returns>
        public static bool IsObjectIdOccupied(this ObjectId objId, Transaction trans = null)
        {
            if (objId == ObjectId.Null || !objId.IsValid)
            {
                return false;
            }

            Database db = objId.Database;
            Transaction trToUse = trans ?? db.TransactionManager.TopTransaction;
            bool needDispose = trToUse == null;
            if (trToUse == null)
            {
                trToUse = db.TransactionManager.StartOpenCloseTransaction();
            }

            try
            {
                using (DBObject obj = trToUse.GetObject(objId, OpenMode.ForRead, false))
                {
                    return false;
                }
            }
            catch (Autodesk.AutoCAD.Runtime.Exception ex)
            {
                return ex.ErrorStatus == ErrorStatus.LockViolation;
            }
            finally
            {
                if (needDispose)
                {
                    trToUse.Dispose();
                }
            }
        }

        #endregion

        #region 组操作（对应老 BaseTool「组」）

        /// <summary>
        /// 将多个实体设置为一组。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="objectIds">实体 ID 集合</param>
        /// <param name="groupName">组名称</param>
        public static void SetGroup(Database db, ObjectIdCollection objectIds, string groupName)
        {
            CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                DBDictionary groupDic = trans.GetObject(db.GroupDictionaryId, OpenMode.ForWrite) as DBDictionary;
                if (groupDic == null)
                    return;

                if (groupDic.Contains(groupName))
                {
                    ObjectId oldGroupId = groupDic.GetAt(groupName);
                    if (oldGroupId.IsValid && !oldGroupId.IsErased)
                    {
                        Group oldGroup = trans.GetObject(oldGroupId, OpenMode.ForWrite) as Group;
                        if (oldGroup != null)
                            oldGroup.Erase();
                    }
                }

                Group group = new Group();
                groupDic.SetAt(groupName, group);
                group.Append(objectIds);
                trans.AddNewlyCreatedDBObject(group, true);
            });
        }

        #endregion

        #region 注册应用名称（对应老 BaseTool「注册应用名称」）

        /// <summary>
        /// 注册应用名称。
        /// </summary>
        /// <param name="appName">应用名称</param>
        public static void RegisterAppName(string appName)
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null)
                return;

            Database db = doc.Database;
            CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                RegAppTable rat = (RegAppTable)trans.GetObject(db.RegAppTableId, OpenMode.ForRead);

                if (!rat.Has(appName))
                {
                    rat.UpgradeOpen();
                    RegAppTableRecord ratr = new RegAppTableRecord();
                    ratr.Name = appName;
                    rat.Add(ratr);
                    trans.AddNewlyCreatedDBObject(ratr, true);
                }
            });
        }

        #endregion

        #region 对象状态/属性/文件（第⑤批移植）

        /// <summary>对象 ID 状态枚举。</summary>
        public enum ObjectIdStatus
        {
            Valid,
            Invalid,
            Null,
            WrongDatabase,
            Erased,
            Disposed,
            Locked,
            UnresolvedXref,
            OtherError
        }

        /// <summary>将块参照属性转换为泛型对象（属性名与 Tag 大小写不敏感匹配）。</summary>
        /// <typeparam name="T">目标类型</typeparam>
        /// <param name="db">数据库</param>
        /// <param name="blockRefId">块参照 ObjectId</param>
        /// <returns>填充后的对象</returns>
        public static T ToGeneric<T>(Database db, ObjectId blockRefId) where T : class
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            T model = Activator.CreateInstance<T>();
            PropertyInfo[] propInfoArray = typeof(T).GetProperties();

            CadTransaction.Read<object>(db, trans =>
            {
                if (blockRefId == ObjectId.Null || !blockRefId.IsValid || blockRefId.IsErased)
                    return null;
                BlockReference br = trans.GetObject(blockRefId, OpenMode.ForRead, false) as BlockReference;
                if (br == null)
                    return null;
                foreach (PropertyInfo prop in propInfoArray)
                {
                    foreach (ObjectId item in br.AttributeCollection)
                    {
                        AttributeReference attRef = trans.GetObject(item, OpenMode.ForRead, false) as AttributeReference;
                        if (attRef != null && !string.IsNullOrEmpty(attRef.Tag) && attRef.Tag.ToUpper() == prop.Name.ToUpper())
                        {
                            try
                            {
                                prop.SetValue(model, ConvertTo(attRef.TextString, prop.PropertyType), null);
                            }
                            catch (System.Exception)
                            {
                                continue;
                            }
                        }
                    }
                }
                return null;
            });
            return model;
        }

        /// <summary>判断当前空间是否存在指定 ObjectId。</summary>
        /// <param name="db">数据库</param>
        /// <param name="objectId">对象 Id</param>
        /// <returns>true 表示存在</returns>
        public static bool IsHasObjectId(Database db, ObjectId objectId)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));

            return CadTransaction.Read(db, trans =>
            {
                BlockTableRecord blocktableRecord = (BlockTableRecord)trans.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
                foreach (ObjectId objId in blocktableRecord)
                {
                    if (objectId == objId && !objId.IsErased)
                    {
                        return true;
                    }
                }
                return false;
            });
        }

        /// <summary>判断当前空间是否存在所有指定 ObjectId。</summary>
        /// <param name="db">数据库</param>
        /// <param name="objectIds">对象 Id 集合</param>
        /// <returns>全部存在返回 true</returns>
        public static bool IsHasObjectIds(Database db, List<ObjectId> objectIds)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            bool isHas = true;
            Dictionary<ObjectId, bool> dic = new Dictionary<ObjectId, bool>();
            if (objectIds != null)
            {
                foreach (ObjectId objid in objectIds)
                {
                    if (!dic.ContainsKey(objid))
                    {
                        dic.Add(objid, false);
                    }
                }
            }

            CadTransaction.Read<object>(db, trans =>
            {
                BlockTableRecord blocktableRecord = (BlockTableRecord)trans.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
                foreach (ObjectId objId in blocktableRecord)
                {
                    if (dic.ContainsKey(objId) && !objId.IsErased)
                    {
                        dic[objId] = true;
                    }
                }
                return null;
            });

            foreach (ObjectId key in dic.Keys)
            {
                if (!dic[key])
                {
                    isHas = false;
                    break;
                }
            }
            return isHas;
        }

        /// <summary>判断当前空间是否存在所有指定 ObjectId，存在则删除对应实体。</summary>
        /// <param name="db">数据库</param>
        /// <param name="objectIds">对象 Id 集合</param>
        /// <returns>全部存在并删除返回 true</returns>
        public static bool IsHasObjectIdsAndDelete(Database db, List<ObjectId> objectIds)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            bool isHas = true;
            Dictionary<ObjectId, bool> dic = new Dictionary<ObjectId, bool>();
            if (objectIds != null)
            {
                foreach (ObjectId objid in objectIds)
                {
                    dic[objid] = false;
                }
            }

            CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                BlockTableRecord blocktableRecord = (BlockTableRecord)trans.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
                foreach (ObjectId objId in blocktableRecord)
                {
                    if (dic.ContainsKey(objId) && !objId.IsErased)
                    {
                        try
                        {
                            Entity ent = trans.GetObject(objId, OpenMode.ForWrite) as Entity;
                            if (ent != null)
                            {
                                ent.Erase();
                            }
                        }
                        catch (System.Exception)
                        {
                        }
                        dic[objId] = true;
                    }
                }
            });

            foreach (ObjectId key in dic.Keys)
            {
                if (!dic[key])
                {
                    isHas = false;
                    break;
                }
            }
            return isHas;
        }

        /// <summary>聚焦到指定位置（发送 zoom 命令）。</summary>
        /// <param name="location">位置坐标字符串</param>
        /// <param name="multiple">缩放倍数</param>
        public static void EnlargeLocation(string location, decimal multiple)
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null)
                return;
            string command = "zoom\nc\n" + location + "\n" + multiple.ToString("####") + "\n";
            doc.SendStringToExecute(command, true, false, true);
        }

        /// <summary>将指定文件夹下所有 DWG 的块定义复制到当前图形数据库。</summary>
        /// <param name="db">目标数据库</param>
        /// <param name="paperType">构件类型（组件子文件夹名）</param>
        /// <param name="componentFolder">DLL 旁组件目录名（默认 "component"）</param>
        /// <returns>100 表示成功，否则 0</returns>
        public static int GetblocksFromDwgs(Database db, string paperType, string componentFolder = "component")
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (string.IsNullOrWhiteSpace(paperType))
                return 0;
            string dllPath = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
            string folderPath = dllPath + "\\" + componentFolder + "\\" + paperType;
            if (!Directory.Exists(folderPath))
                return 0;
            string[] fileNames = Directory.GetFiles(folderPath, "*.dwg", SearchOption.AllDirectories);
            int result = 0;

            CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                foreach (string fileName in fileNames)
                {
                    string destName = SymbolUtilityServices.GetSymbolNameFromPathName(fileName, "dwg");
                    destName = SymbolUtilityServices.RepairSymbolName(destName, false);
                    using (Database dwgDb = new Database(false, true))
                    {
                        try
                        {
                            dwgDb.ReadDwgFile(fileName, FileShare.Read, true, null);
                            dwgDb.CloseInput(true);
                            bool isAnno = dwgDb.AnnotativeDwg;
                            ObjectId btrId = db.Insert(destName, dwgDb, false);
                            if (isAnno)
                            {
                                BlockTableRecord btr = (BlockTableRecord)trans.GetObject(btrId, OpenMode.ForWrite);
                                btr.Annotative = AnnotativeStates.True;
                            }
                            result = 100;
                        }
                        catch (System.Exception)
                        {
                        }
                    }
                }
            });
            return result;
        }

        /// <summary>获取当前活动文档、数据库与编辑器。</summary>
        /// <param name="doc">文档</param>
        /// <param name="db">数据库</param>
        /// <param name="ed">编辑器</param>
        /// <returns>false 表示无活动文档</returns>
        public static bool LoadCADDB(out Document doc, out Database db, out Editor ed)
        {
            doc = null;
            db = null;
            ed = null;
            Document mdiActiveDocument = Autodesk.AutoCAD.ApplicationServices.Core.Application.DocumentManager.MdiActiveDocument;
            if (mdiActiveDocument == null)
            {
                return false;
            }
            doc = mdiActiveDocument;
            db = mdiActiveDocument.Database;
            ed = mdiActiveDocument.Editor;
            return true;
        }

        /// <summary>详细检查对象 ID 的状态。</summary>
        /// <param name="db">数据库</param>
        /// <param name="objId">对象 Id</param>
        /// <param name="dbObject">打开的对象（仅在事务内有效）</param>
        /// <param name="errorMessage">错误信息</param>
        /// <returns>对象状态</returns>
        public static ObjectIdStatus CheckObjectIdStatus(Database db, ObjectId objId, out DBObject dbObject, out string errorMessage)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            dbObject = null;
            errorMessage = string.Empty;
            if (objId == ObjectId.Null)
            {
                errorMessage = "对象ID为空";
                return ObjectIdStatus.Null;
            }
            if (!objId.IsValid)
            {
                errorMessage = "对象ID格式无效";
                return ObjectIdStatus.Invalid;
            }
            if (objId.Database != null && objId.Database != db)
            {
                errorMessage = "对象属于另一个数据库";
                return ObjectIdStatus.WrongDatabase;
            }

            DBObject openedObj = null;
            string msgOut = string.Empty;
            ObjectIdStatus status = CadTransaction.Read(db, trans =>
            {
                try
                {
                    openedObj = trans.GetObject(objId, OpenMode.ForRead, false, true);
                    if (openedObj.IsErased)
                    {
                        msgOut = "对象已被标记为删除";
                        return ObjectIdStatus.Erased;
                    }
                    if (openedObj.IsDisposed)
                    {
                        msgOut = "对象已被释放";
                        return ObjectIdStatus.Disposed;
                    }
                    return ObjectIdStatus.Valid;
                }
                catch (Autodesk.AutoCAD.Runtime.Exception ex)
                {
                    msgOut = "AutoCAD异常: " + ex.ErrorStatus + " - " + ex.Message;
                    switch (ex.ErrorStatus)
                    {
                        case ErrorStatus.OnLockedLayer:
                            return ObjectIdStatus.Locked;
                        case ErrorStatus.WasErased:
                        case ErrorStatus.WasNotOpenForWrite:
                            return ObjectIdStatus.Erased;
                        case ErrorStatus.WrongDatabase:
                            return ObjectIdStatus.WrongDatabase;
                        case ErrorStatus.InvalidInput:
                            return ObjectIdStatus.Invalid;
                        default:
                            return ObjectIdStatus.OtherError;
                    }
                }
                catch (System.Exception ex)
                {
                    msgOut = "系统异常: " + ex.Message;
                    return ObjectIdStatus.OtherError;
                }
            });
            dbObject = openedObj;
            errorMessage = msgOut;
            return status;
        }

        /// <summary>简化的占用检查：对象是否有效且可访问。</summary>
        /// <param name="db">数据库</param>
        /// <param name="objId">对象 Id</param>
        /// <returns>true 表示有效</returns>
        public static bool IsObjectIdOccupiedEx(Database db, ObjectId objId)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            ObjectIdStatus status = CheckObjectIdStatus(db, objId, out _, out _);
            return status == ObjectIdStatus.Valid;
        }

        /// <summary>批量检查对象 ID 是否有效且未被删除。</summary>
        /// <param name="db">数据库</param>
        /// <param name="objectIds">对象 Id 集合</param>
        /// <returns>对象 Id → 是否有效</returns>
        public static Dictionary<ObjectId, bool> BatchCheckObjectIdsOccupied(Database db, IEnumerable<ObjectId> objectIds)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            Dictionary<ObjectId, bool> result = new Dictionary<ObjectId, bool>();
            if (objectIds == null)
                return result;

            CadTransaction.Read<object>(db, trans =>
            {
                List<ObjectId> idsToCheck = new List<ObjectId>();
                foreach (ObjectId id in objectIds)
                {
                    if (id == ObjectId.Null || !id.IsValid)
                    {
                        result[id] = false;
                        continue;
                    }
                    if (id.Database != null && id.Database != db)
                    {
                        result[id] = false;
                        continue;
                    }
                    idsToCheck.Add(id);
                }

                foreach (ObjectId id in idsToCheck)
                {
                    try
                    {
                        DBObject obj = trans.GetObject(id, OpenMode.ForRead, false, true);
                        result[id] = !obj.IsErased && !obj.IsDisposed;
                    }
                    catch (System.Exception)
                    {
                        result[id] = false;
                    }
                }
                return null;
            });
            return result;
        }

        #endregion

        #region 组与实体集合补充（SAG 批次移植）

        /// <summary>删除指定名称的一组或多组（组对象擦除并从组字典移除）。</summary>
        /// <param name="db">数据库</param>
        /// <param name="groupNames">需要删除的组名集合</param>
        public static void Ungroup(Database db, List<string> groupNames)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (groupNames == null || groupNames.Count == 0)
                return;

            CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                DBDictionary groupDict = trans.GetObject(db.GroupDictionaryId, OpenMode.ForWrite) as DBDictionary;
                if (groupDict == null)
                    return;

                HashSet<string> keyStr = new HashSet<string>();
                foreach (DBDictionaryEntry entry in groupDict)
                {
                    if (!groupNames.Contains(entry.Key))
                        continue;
                    Group group = trans.GetObject(entry.Value, OpenMode.ForWrite, false) as Group;
                    if (group != null)
                    {
                        group.Erase();
                    }
                    keyStr.Add(entry.Key);
                }

                foreach (string item in keyStr)
                {
                    groupDict.Remove(item);
                }
            });
        }

        /// <summary>将一个实体集合追加到另一个实体集合末尾。</summary>
        /// <param name="entityList">目标集合</param>
        /// <param name="newEntityList">待追加的集合</param>
        public static void AddEntityList(List<Entity> entityList, List<Entity> newEntityList)
        {
            if (entityList == null || newEntityList == null)
                return;
            entityList.AddRange(newEntityList);
        }

        #endregion
    }
}
