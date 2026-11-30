using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;

namespace AcadKit.CadTools
{
    /// <summary>
    /// 块操作：BlockTableRecord / BlockReference / 属性 / 动态块 / 炸块。
    /// 对应老 BaseTool region：普通块操作、属性块操作、动态块操作、炸块。
    /// </summary>
    /// <remarks>
    /// 相对老实现的隐患修复：
    /// 1) GetBlockIDByName / GetAllBlockReferenceByName 原内部调用 SetAllLayerLockStatus(doc,false)，
    ///    作为"读方法"却会解锁所有图层，属严重副作用，已移除；
    /// 2) 属性块操作原使用隐式 GetObject 与 db.TransactionManager.AddNewlyCreatedDBObject，统一改为显式 trans；
    /// 3) ExplodeEntity 系列移除模块耦合的 ElasticLogger，异常时静默返回空列表（行为等价）；
    /// 4) 增加 ObjectId/entity/db/doc 有效性守卫；SanitizeBlockName 对非法字符做最小替换。
    /// </remarks>
    public static partial class CadTools
    {
        #region 私有助手

        /// <summary>块名最小清理：去除前后空白，替换非法字符。</summary>
        private static string SanitizeBlockName(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return string.Empty;
            name = name.Trim();
            char[] illegal = { '\\', '/', ':', '*', '?', '"', '<', '>', '|' };
            foreach (char c in illegal)
            {
                name = name.Replace(c, '_');
            }
            return name;
        }

        /// <summary>将块的属性定义追加为属性参照（共享逻辑）。</summary>
        private static void AppendAttributeReferences(Transaction trans, BlockReference br)
        {
            BlockTableRecord blockRecord = trans.GetObject(br.BlockTableRecord, OpenMode.ForRead) as BlockTableRecord;
            if (blockRecord == null || !blockRecord.HasAttributeDefinitions)
                return;

            foreach (ObjectId item in blockRecord)
            {
                DBObject obj = trans.GetObject(item, OpenMode.ForRead);
                if (obj is AttributeDefinition)
                {
                    AttributeReference attrRef = new AttributeReference();
                    attrRef.SetAttributeFromBlock((AttributeDefinition)obj, br.BlockTransform);
                    br.AttributeCollection.AppendAttribute(attrRef);
                    trans.AddNewlyCreatedDBObject(attrRef, true);
                }
            }
        }

        /// <summary>新增或修改块参照属性（共享逻辑，trans 内执行）。</summary>
        private static void AddOrEditBlockAttr(Transaction trans, BlockReference br, Dictionary<string, string> attrNameValues, bool visible = true)
        {
            if (attrNameValues == null)
                return;

            foreach (KeyValuePair<string, string> attr in attrNameValues)
            {
                AttributeReference existing = null;
                foreach (ObjectId item in br.AttributeCollection)
                {
                    AttributeReference ar = trans.GetObject(item, OpenMode.ForRead) as AttributeReference;
                    if (ar != null && ar.Tag == attr.Key)
                    {
                        existing = ar;
                        break;
                    }
                }

                if (existing != null)
                {
                    existing.UpgradeOpen();
                    existing.TextString = attr.Value;
                }
                else
                {
                    AttributeReference attributeReference = new AttributeReference
                    {
                        Tag = attr.Key,
                        TextString = attr.Value,
                        // ★ 两个可见性标志必须一致：原 Invisible=true 与 Visible=true 矛盾。
                        Invisible = !visible,
                        Visible = visible,
                        // ★ br.Position 已是 WCS 插入点，再 TransformBy(BlockTransform) 会重复叠加平移/旋转。
                        Position = br.Position,
                        Rotation = br.Rotation
                    };
                    attributeReference.AdjustAlignment(br.Database);
                    br.AttributeCollection.AppendAttribute(attributeReference);
                    trans.AddNewlyCreatedDBObject(attributeReference, true);
                }
            }
        }

        #endregion

        #region 普通块操作（对应老 BaseTool「普通块操作」核心方法）

        /// <summary>
        /// 新建块表记录（块定义），已存在则返回其 Id。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="btrName">块名</param>
        /// <param name="ents">块内实体</param>
        /// <returns>块表记录 Id；无效块名返回 ObjectId.Null</returns>
        public static ObjectId AddBlockTableRecord(Database db, string btrName, List<Entity> ents)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            string name = SanitizeBlockName(btrName);
            if (string.IsNullOrWhiteSpace(name))
                return ObjectId.Null;
            if (ents == null)
                return ObjectId.Null;

            return CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                BlockTable bt = (BlockTable)trans.GetObject(db.BlockTableId, OpenMode.ForRead);
                if (!bt.Has(name))
                {
                    BlockTableRecord btr = new BlockTableRecord { Name = name };
                    for (int i = 0; i < ents.Count; i++)
                    {
                        btr.AppendEntity(ents[i]);
                    }
                    bt.UpgradeOpen();
                    bt.Add(btr);
                    trans.AddNewlyCreatedDBObject(btr, true);
                    bt.DowngradeOpen();
                }
                return bt[name];
            });
        }

        /// <summary>
        /// 新建块表记录并指定基点，已存在则返回其 Id。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="btrName">块名</param>
        /// <param name="origin">块的基点</param>
        /// <param name="ents">块内实体</param>
        /// <returns>块表记录 Id</returns>
        public static ObjectId AddBlockTableRecord(Database db, string btrName, Point3d origin, List<Entity> ents)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            string name = SanitizeBlockName(btrName);
            if (string.IsNullOrWhiteSpace(name))
                return ObjectId.Null;
            if (ents == null)
                return ObjectId.Null;

            return CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                BlockTable bt = (BlockTable)trans.GetObject(db.BlockTableId, OpenMode.ForRead);
                if (!bt.Has(name))
                {
                    BlockTableRecord btr = new BlockTableRecord { Name = name, Origin = origin };
                    for (int i = 0; i < ents.Count; i++)
                    {
                        btr.AppendEntity(ents[i]);
                    }
                    bt.UpgradeOpen();
                    bt.Add(btr);
                    trans.AddNewlyCreatedDBObject(btr, true);
                    bt.DowngradeOpen();
                }
                return bt[name];
            });
        }

        /// <summary>
        /// 向模型空间插入块参照。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="blockRecordId">块表记录 Id</param>
        /// <param name="position">插入位置</param>
        /// <returns>块参照 ObjectId；块不存在时返回 ObjectId.Null</returns>
        public static ObjectId InsertBlockReference(Database db, ObjectId blockRecordId, Point3d position)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));

            return CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                BlockTable bt = (BlockTable)trans.GetObject(db.BlockTableId, OpenMode.ForRead);
                if (!bt.Has(blockRecordId))
                    return ObjectId.Null;

                BlockReference br = new BlockReference(position, blockRecordId);
                BlockTableRecord btr = (BlockTableRecord)trans.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
                ObjectId id = btr.AppendEntity(br);
                trans.AddNewlyCreatedDBObject(br, true);
                return id;
            });
        }

        /// <summary>
        /// 向模型空间插入块参照（指定图层、旋转角与缩放）。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="layer">图层</param>
        /// <param name="blockRecordId">块表记录 Id</param>
        /// <param name="position">插入位置</param>
        /// <param name="rotation">旋转角度（弧度）</param>
        /// <param name="scale">缩放比例</param>
        /// <returns>块参照 ObjectId</returns>
        public static ObjectId InsertBlockReference(Database db, string layer, ObjectId blockRecordId, Point3d position, double rotation, Scale3d scale)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));

            return CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                BlockTable bt = (BlockTable)trans.GetObject(db.BlockTableId, OpenMode.ForRead);
                if (!bt.Has(blockRecordId))
                    return ObjectId.Null;

                BlockReference br = new BlockReference(position, blockRecordId)
                {
                    Rotation = rotation,
                    ScaleFactors = scale,
                    Layer = layer
                };
                BlockTableRecord btr = (BlockTableRecord)trans.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
                ObjectId id = btr.AppendEntity(br);
                trans.AddNewlyCreatedDBObject(br, true);
                return id;
            });
        }

        /// <summary>
        /// 向模型空间插入块参照（指定旋转角与缩放）。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="blockRecordId">块表记录 Id</param>
        /// <param name="position">插入位置</param>
        /// <param name="rotation">旋转角度（弧度）</param>
        /// <param name="scale">缩放比例</param>
        /// <returns>块参照 ObjectId</returns>
        public static ObjectId InsertBlockReference(Database db, ObjectId blockRecordId, Point3d position, double rotation, Scale3d scale)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));

            return CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                BlockTable bt = (BlockTable)trans.GetObject(db.BlockTableId, OpenMode.ForRead);
                if (!bt.Has(blockRecordId))
                    return ObjectId.Null;

                BlockReference br = new BlockReference(position, blockRecordId)
                {
                    Rotation = rotation,
                    ScaleFactors = scale
                };
                BlockTableRecord btr = (BlockTableRecord)trans.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
                ObjectId id = btr.AppendEntity(br);
                trans.AddNewlyCreatedDBObject(br, true);
                return id;
            });
        }

        /// <summary>
        /// 根据块名获取块表记录 Id。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="blockName">块名称</param>
        /// <returns>块表记录 Id；不存在时返回 ObjectId.Null</returns>
        public static ObjectId GetBlockIDByName(Database db, string blockName)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (string.IsNullOrWhiteSpace(blockName))
                return ObjectId.Null;

            return CadTransaction.Read(db, trans =>
            {
                BlockTable blockTable = trans.GetObject(db.BlockTableId, OpenMode.ForRead) as BlockTable;
                foreach (ObjectId bt in blockTable)
                {
                    BlockTableRecord blockTableRecord = trans.GetObject(bt, OpenMode.ForRead) as BlockTableRecord;
                    if (blockTableRecord != null && blockTableRecord.Name == blockName)
                    {
                        return blockTableRecord.ObjectId;
                    }
                }
                return ObjectId.Null;
            });
        }

        /// <summary>
        /// 获取模型空间中所有指定名称的块参照。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="blockName">块参照名称</param>
        /// <returns>块参照集合（只读事务内有效）</returns>
        public static List<BlockReference> GetAllBlockReferenceByName(Database db, string blockName)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (string.IsNullOrWhiteSpace(blockName))
                return new List<BlockReference>();

            return CadTransaction.Read(db, trans =>
            {
                List<BlockReference> result = new List<BlockReference>();
                BlockTableRecord modelSpace = (BlockTableRecord)trans.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
                foreach (ObjectId btr in modelSpace)
                {
                    Entity entity = trans.GetObject(btr, OpenMode.ForRead, false) as Entity;
                    if (entity is BlockReference br && br.Name == blockName)
                    {
                        result.Add(br);
                    }
                }
                return result;
            });
        }

        /// <summary>
        /// 校验实体是否可用。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="objectId">实体 Id</param>
        /// <returns>true 表示可用</returns>
        public static bool CheckEntityAvailability(Database db, ObjectId objectId)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));

            return CadTransaction.Read(db, trans =>
            {
                if (objectId == ObjectId.Null)
                    return false;
                Entity entity = trans.GetObject(objectId, OpenMode.ForRead, false) as Entity;
                return entity != null && !entity.IsErased;
            });
        }

        /// <summary>
        /// 校验实体（按句柄）是否可用。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="handle">实体句柄</param>
        /// <returns>true 表示可用</returns>
        public static bool CheckEntityAvailability(Database db, Handle handle)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));

            return CadTransaction.Read(db, trans =>
            {
                ObjectId objectId = db.GetObjectId(false, handle, 0);
                if (objectId == ObjectId.Null)
                    return false;
                Entity entity = trans.GetObject(objectId, OpenMode.ForRead, false) as Entity;
                return entity != null && !entity.IsErased;
            });
        }

        /// <summary>
        /// 修改块名称。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="oldName">旧块名</param>
        /// <param name="newName">新块名</param>
        public static void AlterBlockName(Database db, string oldName, string newName)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (string.IsNullOrWhiteSpace(oldName) || string.IsNullOrWhiteSpace(newName))
                return;
            string cleanNew = SanitizeBlockName(newName);
            if (string.IsNullOrWhiteSpace(cleanNew))
                return;

            CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                BlockTable bt = (BlockTable)trans.GetObject(db.BlockTableId, OpenMode.ForRead);
                foreach (ObjectId btrId in bt)
                {
                    BlockTableRecord btrd = trans.GetObject(btrId, OpenMode.ForWrite) as BlockTableRecord;
                    if (btrd != null && btrd.Name == oldName && !bt.Has(cleanNew))
                    {
                        btrd.Name = cleanNew;
                    }
                }
            });
        }

        #endregion

        #region 属性块操作（对应老 BaseTool「属性块操作」核心方法）

        /// <summary>
        /// 在现有事务内插入属性块参照（含属性定义与属性值）。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="trans">当前活动事务</param>
        /// <param name="blockRecordId">块表记录 Id</param>
        /// <param name="position">插入位置</param>
        /// <param name="degree">旋转角度（度，内部转弧度）</param>
        /// <param name="scale">缩放比例</param>
        /// <param name="layer">图层</param>
        /// <param name="attrNameValues">属性名→值</param>
        /// <returns>块参照 ObjectId</returns>
        public static ObjectId InsertAttrBlockReference(Database db, Transaction trans, ObjectId blockRecordId, Point3d position, double degree, Scale3d scale, string layer, Dictionary<string, string> attrNameValues)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (trans == null)
                throw new ArgumentNullException(nameof(trans));

            BlockTable bt = (BlockTable)trans.GetObject(db.BlockTableId, OpenMode.ForRead);
            if (!bt.Has(blockRecordId))
                return ObjectId.Null;

            BlockReference br = new BlockReference(position, blockRecordId)
            {
                Rotation = degree.DegreeToRadius(),
                ScaleFactors = scale,
                Layer = layer
            };
            BlockTableRecord btr = (BlockTableRecord)trans.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
            ObjectId blkReferId = btr.AppendEntity(br);
            AppendAttributeReferences(trans, br);
            trans.AddNewlyCreatedDBObject(br, true);
            AddOrEditBlockAttr(trans, br, attrNameValues);
            return blkReferId;
        }

        /// <summary>
        /// 向模型空间插入属性块参照（无属性值）。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="blockRecordId">块表记录 Id</param>
        /// <param name="position">插入位置</param>
        /// <param name="rotation">旋转角度（弧度）</param>
        /// <param name="scale">缩放比例</param>
        /// <returns>块参照 ObjectId</returns>
        public static ObjectId InsertAttrBlockReference(Database db, ObjectId blockRecordId, Point3d position, double rotation, Scale3d scale)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));

            return CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                BlockTable bt = (BlockTable)trans.GetObject(db.BlockTableId, OpenMode.ForRead);
                if (!bt.Has(blockRecordId))
                    return ObjectId.Null;

                BlockReference br = new BlockReference(position, blockRecordId)
                {
                    Rotation = rotation,
                    ScaleFactors = scale
                };
                BlockTableRecord btr = (BlockTableRecord)trans.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
                ObjectId id = btr.AppendEntity(br);
                AppendAttributeReferences(trans, br);
                trans.AddNewlyCreatedDBObject(br, true);
                return id;
            });
        }

        /// <summary>
        /// 向模型空间插入属性块参照（指定图层、旋转、缩放）。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="layer">图层</param>
        /// <param name="blockRecordId">块表记录 Id</param>
        /// <param name="position">插入位置</param>
        /// <param name="rotation">旋转角度（弧度）</param>
        /// <param name="scale">缩放比例</param>
        /// <param name="visible">块参照是否可见</param>
        /// <returns>块参照 ObjectId</returns>
        public static ObjectId InsertAttrBlockReference(Database db, string layer, ObjectId blockRecordId, Point3d position, double rotation, Scale3d scale, bool visible = true)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));

            return CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                BlockTable bt = (BlockTable)trans.GetObject(db.BlockTableId, OpenMode.ForRead);
                if (!bt.Has(blockRecordId))
                    return ObjectId.Null;

                BlockReference br = new BlockReference(position, blockRecordId)
                {
                    Rotation = rotation,
                    ScaleFactors = scale,
                    Layer = layer,
                    Visible = visible
                };
                BlockTableRecord btr = (BlockTableRecord)trans.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
                ObjectId id = btr.AppendEntity(br);
                AppendAttributeReferences(trans, br);
                trans.AddNewlyCreatedDBObject(br, true);
                return id;
            });
        }

        /// <summary>
        /// 向模型空间插入属性块参照并设置属性值。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="blockRecordId">块表记录 Id</param>
        /// <param name="layer">图层</param>
        /// <param name="position">插入位置</param>
        /// <param name="rotateAngle">旋转角度（弧度）</param>
        /// <param name="scale">缩放比例</param>
        /// <param name="attNameValues">属性名→值</param>
        /// <returns>块参照 ObjectId</returns>
        public static ObjectId InsertAttrBlockReference(Database db, ObjectId blockRecordId, string layer, Point3d position, double rotateAngle, Scale3d scale, Dictionary<string, string> attNameValues)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));

            return CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                BlockTable bt = (BlockTable)trans.GetObject(db.BlockTableId, OpenMode.ForRead);
                if (!bt.Has(blockRecordId))
                    return ObjectId.Null;

                BlockReference br = new BlockReference(position, blockRecordId)
                {
                    Rotation = rotateAngle,
                    ScaleFactors = scale,
                    Layer = layer
                };
                BlockTableRecord btr = (BlockTableRecord)trans.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
                ObjectId id = btr.AppendEntity(br);
                AppendAttributeReferences(trans, br);
                trans.AddNewlyCreatedDBObject(br, true);
                AddOrEditBlockAttr(trans, br, attNameValues);
                return id;
            });
        }

        /// <summary>
        /// 获取块参照指定标签（Tag）的属性值。
        /// </summary>
        /// <param name="blockRefId">块参照 ObjectId</param>
        /// <param name="tag">属性标签</param>
        /// <returns>属性文本；不存在时返回空串</returns>
        public static string FindBlockAttrValue(ObjectId blockRefId, string tag)
        {
            if (blockRefId == ObjectId.Null || !blockRefId.IsValid)
                return string.Empty;
            Database db = blockRefId.Database;
            if (db == null)
                return string.Empty;

            return CadTransaction.Read(db, trans =>
            {
                if (blockRefId.IsErased)
                    return string.Empty;
                BlockReference br = trans.GetObject(blockRefId, OpenMode.ForRead, false) as BlockReference;
                if (br == null)
                    return string.Empty;
                foreach (ObjectId attId in br.AttributeCollection)
                {
                    AttributeReference ar = trans.GetObject(attId, OpenMode.ForRead, false) as AttributeReference;
                    if (ar != null && ar.Tag == tag)
                    {
                        return ar.TextString;
                    }
                }
                return string.Empty;
            });
        }

        /// <summary>
        /// 获取块参照指定标签的属性值（在现有事务内执行，可选读取已删除块）。
        /// </summary>
        /// <param name="blockRefId">块参照 ObjectId</param>
        /// <param name="tag">属性标签</param>
        /// <param name="trans">可选的外部事务；未传入时复用顶层或自开只读事务</param>
        /// <param name="allowErased">是否允许读取已删除块参照的属性</param>
        /// <returns>属性文本</returns>
        public static string FindBlockAttrValue(ObjectId blockRefId, string tag, Transaction trans = null, bool allowErased = false)
        {
            if (blockRefId == ObjectId.Null || !blockRefId.IsValid)
                return string.Empty;
            if (!allowErased && blockRefId.IsErased)
                return string.Empty;

            Database db = blockRefId.Database;
            if (db == null)
                return string.Empty;

            Transaction trToUse = trans ?? db.TransactionManager.TopTransaction;
            bool needDispose = trToUse == null;
            if (trToUse == null)
            {
                trToUse = db.TransactionManager.StartOpenCloseTransaction();
            }

            try
            {
                BlockReference br = trToUse.GetObject(blockRefId, OpenMode.ForRead, allowErased) as BlockReference;
                if (br == null)
                {
                    return string.Empty;
                }

                foreach (ObjectId attId in br.AttributeCollection)
                {
                    AttributeReference ar = trToUse.GetObject(attId, OpenMode.ForRead, allowErased) as AttributeReference;
                    if (ar != null && ar.Tag == tag)
                    {
                        return ar.TextString;
                    }
                }
                return string.Empty;
            }
            finally
            {
                if (needDispose)
                {
                    trToUse.Dispose();
                }
            }
        }

        /// <summary>
        /// 修改块参照的属性值。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="blockRefId">块参照 ObjectId</param>
        /// <param name="attrNameValues">属性名→值</param>
        public static void UpdateBlockAttr(Database db, ObjectId blockRefId, Dictionary<string, string> attrNameValues)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                if (blockRefId == ObjectId.Null || !blockRefId.IsValid || blockRefId.IsErased)
                    return;
                BlockReference br = trans.GetObject(blockRefId, OpenMode.ForWrite) as BlockReference;
                if (br == null)
                    return;
                AddOrEditBlockAttr(trans, br, attrNameValues);
            });
        }

        /// <summary>
        /// 在已存在的事务内更新块参照属性（避免嵌套事务；调用方负责事务生命周期与 Commit）。
        /// </summary>
        /// <param name="trans">已开启的事务</param>
        /// <param name="blockRefId">块参照 ObjectId</param>
        /// <param name="attrNameValues">属性名→值</param>
        public static void UpdateBlockAttr(Transaction trans, ObjectId blockRefId, Dictionary<string, string> attrNameValues)
        {
            if (trans == null)
                throw new ArgumentNullException(nameof(trans));
            if (blockRefId == ObjectId.Null || !blockRefId.IsValid || blockRefId.IsErased)
                return;
            BlockReference br = trans.GetObject(blockRefId, OpenMode.ForWrite) as BlockReference;
            if (br == null)
                return;
            AddOrEditBlockAttr(trans, br, attrNameValues);
        }

        /// <summary>
        /// 设置单个块参照的属性（存在则改，不存在则新增）。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="blockRefId">块参照 ObjectId</param>
        /// <param name="attrNameValues">属性名→值</param>
        /// <param name="visible">新增属性是否可见</param>
        public static void SetBlockAttr(Database db, ObjectId blockRefId, Dictionary<string, string> attrNameValues, bool visible = true)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                if (blockRefId == ObjectId.Null || !blockRefId.IsValid || blockRefId.IsErased)
                    return;
                BlockReference br = trans.GetObject(blockRefId, OpenMode.ForWrite) as BlockReference;
                if (br == null)
                    return;
                AddOrEditBlockAttr(trans, br, attrNameValues, visible);
            });
        }

        /// <summary>
        /// 批量设置块参照的属性。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="blockRefIds">块参照 ObjectId 集合</param>
        /// <param name="attrNameValues">属性名→值</param>
        /// <param name="visible">新增属性是否可见</param>
        public static void SetBlockAttr(Database db, List<ObjectId> blockRefIds, Dictionary<string, string> attrNameValues, bool visible = true)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (blockRefIds == null || blockRefIds.Count == 0)
                return;

            CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                foreach (ObjectId item in blockRefIds)
                {
                    if (item == ObjectId.Null || item.IsErased)
                        continue;
                    BlockReference br = trans.GetObject(item, OpenMode.ForWrite) as BlockReference;
                    if (br != null)
                    {
                        AddOrEditBlockAttr(trans, br, attrNameValues, visible);
                    }
                }
            });
        }

        /// <summary>
        /// 向指定空间（模型/图纸空间）插入属性块参照（按块名，CAD 中定义的属性块）。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="spaceId">目标空间 ObjectId（模型空间或图纸空间）</param>
        /// <param name="layer">层名</param>
        /// <param name="blockName">块名</param>
        /// <param name="position">插入点</param>
        /// <param name="scale">缩放比例</param>
        /// <param name="rotateAngle">旋转角度（弧度）</param>
        /// <param name="attNameValues">属性名→值（键大小写不敏感匹配）</param>
        /// <returns>块参照 ObjectId；块不存在或空间无效时返回 ObjectId.Null</returns>
        public static ObjectId InsertAttrBlockReference(Database db, ObjectId spaceId, string layer, string blockName, Point3d position, Scale3d scale, double rotateAngle, Dictionary<string, string> attNameValues)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (spaceId == ObjectId.Null || !spaceId.IsValid)
                return ObjectId.Null;
            if (string.IsNullOrWhiteSpace(blockName))
                return ObjectId.Null;

            return CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                BlockTable bt = (BlockTable)trans.GetObject(db.BlockTableId, OpenMode.ForRead);
                if (!bt.Has(blockName))
                    return ObjectId.Null;

                BlockTableRecord space = (BlockTableRecord)trans.GetObject(spaceId, OpenMode.ForWrite);
                if (space == null)
                    return ObjectId.Null;

                BlockReference br = new BlockReference(position, bt[blockName])
                {
                    ScaleFactors = scale,
                    Layer = layer,
                    Rotation = rotateAngle
                };
                space.AppendEntity(br);
                trans.AddNewlyCreatedDBObject(br, true);

                BlockTableRecord record = (BlockTableRecord)trans.GetObject(bt[blockName], OpenMode.ForRead);
                if (record != null && record.HasAttributeDefinitions)
                {
                    foreach (ObjectId id in record)
                    {
                        AttributeDefinition attDef = trans.GetObject(id, OpenMode.ForRead) as AttributeDefinition;
                        if (attDef == null)
                            continue;

                        AttributeReference attribute = new AttributeReference();
                        attribute.SetAttributeFromBlock(attDef, br.BlockTransform);
                        attribute.Position = attDef.Position.TransformBy(br.BlockTransform);
                        attribute.Rotation = attDef.Rotation;
                        attribute.AdjustAlignment(db);
                        string value;
                        if (attNameValues != null &&
                            (attNameValues.TryGetValue(attDef.Tag, out value) ||
                             attNameValues.TryGetValue(attDef.Tag.ToUpper(), out value)))
                        {
                            attribute.TextString = value;
                        }
                        br.AttributeCollection.AppendAttribute(attribute);
                        trans.AddNewlyCreatedDBObject(attribute, true);
                    }
                }
                return br.ObjectId;
            });
        }

        /// <summary>
        /// 判断块参照属性中是否包含指定属性名（兼容旧实现：命中 Tag 即返回 1）。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="blockRefId">块参照 ObjectId</param>
        /// <param name="tag">属性名称</param>
        /// <param name="contain">属性值（旧实现保留参数，不影响结果）</param>
        /// <returns>1 表示包含，0 表示不包含</returns>
        public static int ReadBlockAttr(Database db, ObjectId blockRefId, string tag, string contain)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (blockRefId == ObjectId.Null || !blockRefId.IsValid)
                return 0;

            return CadTransaction.Read(db, trans =>
            {
                if (blockRefId.IsErased)
                    return 0;
                BlockReference br = trans.GetObject(blockRefId, OpenMode.ForRead, false) as BlockReference;
                if (br == null)
                    return 0;
                foreach (ObjectId item in br.AttributeCollection)
                {
                    AttributeReference attRef = trans.GetObject(item, OpenMode.ForRead, false) as AttributeReference;
                    if (attRef != null && attRef.Tag == tag)
                    {
                        return 1;
                    }
                }
                return 0;
            });
        }

        /// <summary>
        /// 获取块参照指定标签（Tag）的属性值（兼容旧 FindBlockAttrValue1 行为）。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="blockRefId">块参照 ObjectId</param>
        /// <param name="tag">属性名称</param>
        /// <returns>属性值；不存在或不可读时返回空串</returns>
        public static string FindBlockAttrValue1(Database db, ObjectId blockRefId, string tag)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (blockRefId == ObjectId.Null || !blockRefId.IsValid)
                return string.Empty;

            return CadTransaction.Read(db, trans =>
            {
                if (blockRefId.IsErased || blockRefId.IsObjectIdOccupied())
                    return string.Empty;
                BlockReference br = trans.GetObject(blockRefId, OpenMode.ForRead, false) as BlockReference;
                if (br == null)
                    return string.Empty;
                foreach (ObjectId item in br.AttributeCollection)
                {
                    AttributeReference attRef = trans.GetObject(item, OpenMode.ForRead, false) as AttributeReference;
                    if (attRef != null && attRef.Tag == tag)
                    {
                        return attRef.TextString;
                    }
                }
                return string.Empty;
            });
        }

        /// <summary>
        /// 获取块参照指定标签（Tag）的属性值。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="br">块参照</param>
        /// <param name="tag">属性名称</param>
        /// <returns>属性值；不存在时返回空串</returns>
        public static string FindBlockAttrValue(Database db, BlockReference br, string tag)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (br == null)
                return string.Empty;

            return CadTransaction.Read(db, trans =>
            {
                foreach (ObjectId item in br.AttributeCollection)
                {
                    try
                    {
                        AttributeReference attRef = trans.GetObject(item, OpenMode.ForRead, false) as AttributeReference;
                        if (attRef != null && attRef.Tag == tag)
                        {
                            return attRef.TextString;
                        }
                    }
                    catch (System.Exception)
                    {
                        continue;
                    }
                }
                return string.Empty;
            });
        }

        /// <summary>
        /// 获取块参照中多个指定标签（Tag）的属性值（追加到返回列表；兼容旧实现：同名多次命中会重复追加）。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="blockRefId">块参照 ObjectId</param>
        /// <param name="returnTexts">返回值列表（追加写入）</param>
        /// <param name="tags">要读取的属性名称集合</param>
        public static void FindBlockAttrValue(Database db, ObjectId blockRefId, List<string> returnTexts, params string[] tags)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (blockRefId == ObjectId.Null || !blockRefId.IsValid || returnTexts == null || tags == null)
                return;

            CadTransaction.Read<object>(db, trans =>
            {
                if (blockRefId.IsErased)
                    return null;
                BlockReference br = trans.GetObject(blockRefId, OpenMode.ForRead, false) as BlockReference;
                if (br == null)
                    return null;
                foreach (ObjectId item in br.AttributeCollection)
                {
                    AttributeReference attRef = trans.GetObject(item, OpenMode.ForRead, false) as AttributeReference;
                    if (attRef == null)
                        continue;
                    foreach (string attTag in tags)
                    {
                        if (attRef.Tag == attTag)
                        {
                            returnTexts.Add(attRef.TextString);
                        }
                    }
                }
                return null;
            });
        }

        /// <summary>
        /// 更新块参照中已存在属性的值（不新增）。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="br">块参照</param>
        /// <param name="attrNameValues">属性名→值</param>
        public static void UpdateBlockAttr(Database db, BlockReference br, Dictionary<string, string> attrNameValues)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (br == null || attrNameValues == null)
                return;

            CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                foreach (KeyValuePair<string, string> attr in attrNameValues)
                {
                    foreach (ObjectId item in br.AttributeCollection)
                    {
                        if (item == ObjectId.Null || item.IsErased)
                            continue;
                        AttributeReference attRef = trans.GetObject(item, OpenMode.ForWrite) as AttributeReference;
                        if (attRef != null && attRef.Tag == attr.Key)
                        {
                            attRef.TextString = attr.Value;
                            break;
                        }
                    }
                }
            });
        }

        /// <summary>
        /// 定义属性（生成 AttributeDefinition 对象，不落库）。
        /// </summary>
        /// <param name="label">属性名称（Tag）</param>
        /// <param name="prompt">属性提示信息</param>
        /// <param name="value">属性值</param>
        /// <param name="pt">属性位置</param>
        /// <param name="constant">属性是否为常量</param>
        /// <param name="visible">是否可见</param>
        /// <returns>定义的属性</returns>
        public static AttributeDefinition AttributeDefinition(string label, string prompt, string value, Point3d pt, bool constant, bool visible)
        {
            AttributeDefinition ad = new AttributeDefinition
            {
                Constant = constant,
                Tag = label,
                Prompt = prompt,
                TextString = value,
                Position = pt,
                Visible = visible
            };
            return ad;
        }

        /// <summary>
        /// 新建块表记录并插入属性定义；块名已存在时返回 ObjectId.Null。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="btrName">块表名称</param>
        /// <param name="label">属性名称</param>
        /// <param name="prompt">属性提示信息</param>
        /// <param name="value">属性值</param>
        /// <param name="pt">属性位置</param>
        /// <param name="constant">属性是否为常量</param>
        /// <param name="visible">是否可见</param>
        /// <returns>属性定义 ObjectId</returns>
        public static ObjectId InsertAttributeDefinition(Database db, string btrName, string label, string prompt, string value, Point3d pt, bool constant, bool visible = true)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            string name = SanitizeBlockName(btrName);
            if (string.IsNullOrWhiteSpace(name))
                return ObjectId.Null;

            return CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                BlockTable bt = (BlockTable)trans.GetObject(db.BlockTableId, OpenMode.ForWrite);
                if (bt.Has(name))
                    return ObjectId.Null;

                BlockTableRecord btr = new BlockTableRecord { Name = name };
                AttributeDefinition ad = AttributeDefinition(label, prompt, value, pt, constant, visible);
                ObjectId blkReferId = btr.AppendEntity(ad);
                bt.Add(btr);
                trans.AddNewlyCreatedDBObject(btr, true);
                return blkReferId;
            });
        }

        /// <summary>
        /// 类型转换（兼容旧 ConvertTo：支持 Nullable 泛型）。
        /// </summary>
        /// <param name="convertibleValue">待转换值</param>
        /// <param name="type">目标类型</param>
        /// <returns>转换后的值</returns>
        /// <exception cref="InvalidCastException">无法转换时抛出</exception>
        public static object ConvertTo(object convertibleValue, Type type)
        {
            if (type == null)
                throw new ArgumentNullException(nameof(type));

            if (!type.IsGenericType)
            {
                return Convert.ChangeType(convertibleValue, type);
            }
            Type genericTypeDefinition = type.GetGenericTypeDefinition();
            if (genericTypeDefinition == typeof(Nullable<>))
            {
                return Convert.ChangeType(convertibleValue, Nullable.GetUnderlyingType(type));
            }
            // ★ convertibleValue 为 null 时 GetType() 抛 NRE，掩盖真正的 InvalidCastException。
            throw new InvalidCastException(string.Format("Invalid cast from type \"{0}\" to type \"{1}\".",
                convertibleValue == null ? "null" : convertibleValue.GetType().FullName, type.FullName));
        }

        #endregion

        #region 动态块操作（对应老 BaseTool「动态块操作」）

        /// <summary>动态块属性类型码（动态属性只有以下四种，无 int）。</summary>
        public enum DynBlockPropTypeCode
        {
            String = 1,
            Real = 40,
            Short = 70,
            Long = 90
        }

        /// <summary>
        /// 获取动态块的动态属性集合。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="blockId">动态块 ObjectId</param>
        /// <returns>动态属性集合；非动态块返回 default</returns>
        public static DynamicBlockReferencePropertyCollection GetDynProperties(Database db, ObjectId blockId)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));

            return CadTransaction.Read(db, trans =>
            {
                BlockReference br = trans.GetObject(blockId, OpenMode.ForRead) as BlockReference;
                if (br == null || !br.IsDynamicBlock)
                    return default;
                return br.DynamicBlockReferencePropertyCollection;
            });
        }

        /// <summary>
        /// 获取动态块的动态属性值。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="blockId">动态块 ObjectId</param>
        /// <param name="propName">动态属性名</param>
        /// <returns>属性值字符串；不存在时返回 null</returns>
        public static string GetDynBlockValue(Database db, ObjectId blockId, string propName)
        {
            DynamicBlockReferencePropertyCollection props = GetDynProperties(db, blockId);
            if (props == null)
                return null;
            foreach (DynamicBlockReferenceProperty prop in props)
            {
                if (prop.PropertyName == propName)
                {
                    return prop.Value == null ? null : prop.Value.ToString();
                }
            }
            return null;
        }

        /// <summary>
        /// 设置动态块的动态属性值。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="blockId">动态块 ObjectId</param>
        /// <param name="propName">动态属性名</param>
        /// <param name="value">属性值</param>
        public static void SetDynBlockValue(Database db, ObjectId blockId, string propName, object value)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));

            CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                BlockReference br = trans.GetObject(blockId, OpenMode.ForWrite) as BlockReference;
                if (br == null || !br.IsDynamicBlock)
                    return;

                foreach (DynamicBlockReferenceProperty prop in br.DynamicBlockReferencePropertyCollection)
                {
                    if (prop.ReadOnly || prop.PropertyName != propName)
                        continue;

                    switch (prop.PropertyTypeCode)
                    {
                        case (short)DynBlockPropTypeCode.Short:
                            prop.Value = Convert.ToInt16(value);
                            break;
                        case (short)DynBlockPropTypeCode.Long:
                            prop.Value = Convert.ToInt64(value);
                            break;
                        case (short)DynBlockPropTypeCode.Real:
                            prop.Value = Convert.ToDouble(value);
                            break;
                        default:
                            prop.Value = value;
                            break;
                    }
                    break;
                }
            });
        }

        #endregion

        #region 炸块（对应老 BaseTool「炸块」核心方法）

        /// <summary>
        /// 炸开实体，返回炸开后的实体列表。
        /// </summary>
        /// <param name="entity">要炸开的实体</param>
        /// <returns>炸开后的实体列表；异常时返回空列表</returns>
        public static List<Entity> ExplodeEntity(Entity entity)
        {
            List<Entity> entityList = new List<Entity>();
            if (entity == null)
                return entityList;

            try
            {
                DBObjectCollection objCo = new DBObjectCollection();
                entity.Explode(objCo);
                for (int i = 0; i < objCo.Count; i++)
                {
                    if (objCo[i] is Entity)
                    {
                        entityList.Add((Entity)objCo[i]);
                    }
                }
            }
            catch (System.Exception)
            {
                return entityList;
            }
            return entityList;
        }

        /// <summary>
        /// 安全方式炸开实体（非均匀缩放的块参照不炸开）。
        /// </summary>
        /// <param name="entity">要炸开的实体</param>
        /// <returns>炸开后的实体列表；异常或不可炸时返回空列表</returns>
        public static List<Entity> ExplodeEntitySafely(Entity entity)
        {
            List<Entity> entityList = new List<Entity>();
            if (entity == null)
                return entityList;

            BlockReference br = entity as BlockReference;
            if (br != null)
            {
                Scale3d scaleFactors = br.ScaleFactors;
                if (!IsScaleUniform(scaleFactors))
                {
                    return entityList;
                }
            }

            DBObjectCollection explodedObjects = new DBObjectCollection();
            try
            {
                entity.Explode(explodedObjects);
                for (int i = 0; i < explodedObjects.Count; i++)
                {
                    if (explodedObjects[i] is Entity)
                    {
                        entityList.Add((Entity)explodedObjects[i]);
                    }
                }
            }
            catch (System.Exception)
            {
                return entityList;
            }
            return entityList;
        }

        /// <summary>
        /// 炸开均匀缩放的实体（非均匀缩放的块参照不炸开）。
        /// </summary>
        /// <param name="entity">要炸开的实体</param>
        /// <returns>炸开后的实体列表；异常或不可炸时返回空列表</returns>
        public static List<Entity> ExplodeScaleUniformEntity(Entity entity)
        {
            return ExplodeEntitySafely(entity);
        }

        /// <summary>判断缩放比例是否均匀（各分量在容差范围内相等）。</summary>
        public static bool IsScaleUniform(Scale3d scale)
        {
            const double tolerance = 1e-6;
            return Math.Abs(scale.X - scale.Y) < tolerance && Math.Abs(scale.Y - scale.Z) < tolerance;
        }

        #endregion

        #region 块操作补充（对应老 BaseTool 普通块/属性块/属性操作 剩余方法）

        /// <summary>
        /// 更新块表记录（清空原有实体并重新写入，可指定基点）；块不存在则新建。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="btrName">块名</param>
        /// <param name="origin">块的基点</param>
        /// <param name="ents">块内实体</param>
        /// <returns>块表记录 Id</returns>
        public static ObjectId UpdateBlockTableRecord(Database db, string btrName, Point3d origin, List<Entity> ents)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            string name = SanitizeBlockName(btrName);
            if (string.IsNullOrWhiteSpace(name))
                return ObjectId.Null;
            if (ents == null)
                return ObjectId.Null;

            return CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                BlockTable bt = (BlockTable)trans.GetObject(db.BlockTableId, OpenMode.ForWrite);
                if (bt.Has(name))
                {
                    BlockTableRecord btr = (BlockTableRecord)trans.GetObject(bt[name], OpenMode.ForWrite);
                    foreach (ObjectId item in btr)
                    {
                        DBObject obj = trans.GetObject(item, OpenMode.ForWrite);
                        if (obj != null)
                        {
                            obj.Erase();
                        }
                    }
                    for (int i = 0; i < ents.Count; i++)
                    {
                        btr.AppendEntity(ents[i]);
                        trans.AddNewlyCreatedDBObject(ents[i], true);
                    }
                    btr.Origin = origin;
                    return bt[name];
                }

                BlockTableRecord newBtr = new BlockTableRecord { Name = name, Origin = origin };
                for (int i = 0; i < ents.Count; i++)
                {
                    newBtr.AppendEntity(ents[i]);
                }
                bt.UpgradeOpen();
                bt.Add(newBtr);
                trans.AddNewlyCreatedDBObject(newBtr, true);
                bt.DowngradeOpen();
                return bt[name];
            });
        }

        /// <summary>
        /// 更新块表记录（清空原有实体并重新写入）；块不存在时返回 ObjectId.Null。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="btrName">块名</param>
        /// <param name="ents">块内实体</param>
        /// <returns>块表记录 Id</returns>
        public static ObjectId UpdateBlockTableRecord(Database db, string btrName, List<Entity> ents)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            string name = SanitizeBlockName(btrName);
            if (string.IsNullOrWhiteSpace(name))
                return ObjectId.Null;
            if (ents == null)
                return ObjectId.Null;

            return CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                BlockTable bt = (BlockTable)trans.GetObject(db.BlockTableId, OpenMode.ForWrite);
                if (!bt.Has(name))
                    return ObjectId.Null;

                BlockTableRecord btr = (BlockTableRecord)trans.GetObject(bt[name], OpenMode.ForWrite);
                foreach (ObjectId item in btr)
                {
                    DBObject obj = trans.GetObject(item, OpenMode.ForWrite);
                    if (obj != null)
                    {
                        obj.Erase();
                    }
                }
                for (int i = 0; i < ents.Count; i++)
                {
                    btr.AppendEntity(ents[i]);
                    trans.AddNewlyCreatedDBObject(ents[i], true);
                }
                return bt[name];
            });
        }

        /// <summary>
        /// 插入属性块参照（缩放 + 旋转矩阵，属性不可见可选）。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="blockRecordId">块表记录 Id</param>
        /// <param name="position">插入位置</param>
        /// <param name="scale">缩放比例</param>
        /// <param name="roat">旋转矩阵</param>
        /// <param name="layerName">图层名称；空串表示默认</param>
        /// <param name="invisible">属性是否不可见</param>
        /// <returns>块参照 ObjectId</returns>
        public static ObjectId InsertAttBlockReference(Database db, ObjectId blockRecordId, Point3d position, double scale, Matrix3d roat, string layerName = "", bool invisible = false)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));

            return CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                BlockTable blockTable = trans.GetObject(db.BlockTableId, OpenMode.ForRead) as BlockTable;
                if (!blockTable.Has(blockRecordId))
                    return ObjectId.Null;

                BlockReference br = new BlockReference(position, blockRecordId);
                if (!string.IsNullOrEmpty(layerName))
                {
                    br.Layer = layerName;
                }
                br.TransformBy(Matrix3d.Scaling(scale, position));
                br.TransformBy(roat);

                BlockTableRecord btr = (BlockTableRecord)trans.GetObject(blockTable[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
                ObjectId blkReferId = btr.AppendEntity(br);

                BlockTableRecord blockRecord = trans.GetObject(blockRecordId, OpenMode.ForRead) as BlockTableRecord;
                if (blockRecord != null && blockRecord.HasAttributeDefinitions)
                {
                    foreach (ObjectId attDefId in blockRecord)
                    {
                        AttributeDefinition attDef = trans.GetObject(attDefId, OpenMode.ForRead) as AttributeDefinition;
                        if (attDef != null)
                        {
                            AttributeReference attRef = new AttributeReference();
                            attRef.SetAttributeFromBlock(attDef, br.BlockTransform);
                            attRef.Invisible = invisible;
                            if (!string.IsNullOrEmpty(layerName))
                            {
                                attRef.Layer = layerName;
                            }
                            br.AttributeCollection.AppendAttribute(attRef);
                            trans.AddNewlyCreatedDBObject(attRef, true);
                        }
                    }
                }
                trans.AddNewlyCreatedDBObject(br, true);
                return blkReferId;
            });
        }

        /// <summary>
        /// 删除块参照中指定名称的属性。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="blockIds">块参照 ObjectId 集合</param>
        /// <param name="attrName">要删除的属性名集合</param>
        public static void DeleteBlockAttr(Database db, List<ObjectId> blockIds, List<string> attrName)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (blockIds == null || blockIds.Count == 0 || attrName == null)
                return;

            CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                foreach (ObjectId item in blockIds)
                {
                    if (item == ObjectId.Null || item.IsErased)
                        continue;
                    BlockReference block = trans.GetObject(item, OpenMode.ForWrite) as BlockReference;
                    if (block == null)
                        continue;
                    foreach (ObjectId attr in block.AttributeCollection)
                    {
                        AttributeReference attRef = trans.GetObject(attr, OpenMode.ForWrite) as AttributeReference;
                        if (attRef != null && attrName.Contains(attRef.Tag.ToString()))
                        {
                            attRef.Erase();
                        }
                    }
                }
            });
        }

        /// <summary>
        /// 获取指定 ObjectId 的块参照。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="objectId">对象 Id</param>
        /// <returns>块参照；非块参照时返回 null</returns>
        public static BlockReference GetBlockReference(Database db, ObjectId objectId)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));

            return CadTransaction.Read(db, trans =>
            {
                return trans.GetObject(objectId, OpenMode.ForRead, false) as BlockReference;
            });
        }

        /// <summary>
        /// 根据 ObjectId 获取块参照；isUCS 为 true 时将其变换到 UCS 坐标（会修改图形）。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="objectId">对象 Id</param>
        /// <param name="isUCS">是否转换为 UCS 坐标</param>
        /// <returns>块参照；非块参照或无效时返回 null</returns>
        public static BlockReference GetBlockReference(Database db, ObjectId objectId, bool isUCS = false)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));

            return CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                if (objectId == ObjectId.Null || !objectId.IsValid || objectId.IsErased)
                    return null;
                BlockReference br = trans.GetObject(objectId, OpenMode.ForWrite) as BlockReference;
                if (br == null)
                    return null;
                if (isUCS)
                {
                    br.ToUCS();
                }
                return br;
            });
        }

        /// <summary>
        /// 检查 ObjectId 在当前数据库中是否指向一个有效、可被打开的对象。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="objId">对象 Id</param>
        /// <returns>true 表示有效且可打开</returns>
        public static bool IsObjectIdValid(Database db, ObjectId objId)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (objId == ObjectId.Null || !objId.IsValid)
                return false;

            return CadTransaction.Read(db, trans =>
            {
                try
                {
                    trans.GetObject(objId, OpenMode.ForRead, false, false);
                    return true;
                }
                catch (System.Exception)
                {
                    return false;
                }
            });
        }

        /// <summary>
        /// 批量获取指定 ObjectId 的块参照。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="objectIds">对象 Id 集合</param>
        /// <returns>块参照集合</returns>
        public static List<BlockReference> GetBlockReferencesByIds(Database db, IEnumerable<ObjectId> objectIds)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (objectIds == null)
                return new List<BlockReference>();

            return CadTransaction.Read(db, trans =>
            {
                List<BlockReference> list = new List<BlockReference>();
                foreach (ObjectId id in objectIds)
                {
                    if (id == ObjectId.Null || id.IsErased)
                        continue;
                    BlockReference br = trans.GetObject(id, OpenMode.ForRead, false) as BlockReference;
                    if (br != null)
                    {
                        list.Add(br);
                    }
                }
                return list;
            });
        }

        /// <summary>
        /// 按 ObjectId 集合删除实体。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="objectIds">实体 ObjectId 集合</param>
        /// <returns>删除的实体数量</returns>
        public static int EraserEntityByIds(Database db, IEnumerable<ObjectId> objectIds)
        {
            return DeleteEntities(db, objectIds);
        }

        #endregion

        #region 块补充（第⑤批移植）

        /// <summary>获取块参照的中心点。</summary>
        /// <param name="br">块参照</param>
        /// <returns>中心点</returns>
        public static Point3d GetBlockCenterPoint(BlockReference br)
        {
            Point3d center = new Point3d();
            if (br != null)
            {
                try
                {
                    Extents3d border = br.GeometryExtentsBestFit();
                    center = new Point3d((border.MinPoint.X + border.MaxPoint.X) / 2, (border.MinPoint.Y + border.MaxPoint.Y) / 2, 0);
                }
                catch (System.Exception)
                {
                    if (br.Position.Z != 0)
                    {
                        center = new Point3d(br.Position.X, br.Position.Y, 0);
                    }
                    else
                    {
                        center = br.Position;
                    }
                }
            }
            return center;
        }

        /// <summary>获取块参照的中心点。</summary>
        /// <param name="blockRef">块参照</param>
        /// <returns>中心点</returns>
        public static Point3d GetBlockReferenceCenterPoint(BlockReference blockRef)
        {
            if (blockRef == null)
                return new Point3d();
            Extents3d brBorder = blockRef.GeometryExtentsBestFit();
            double x = (brBorder.MinPoint.X + brBorder.MaxPoint.X) / 2;
            double y = (brBorder.MinPoint.Y + brBorder.MaxPoint.Y) / 2;
            return new Point3d(x, y, 0);
        }

        /// <summary>获取块参照的边界。</summary>
        /// <param name="br">块参照</param>
        /// <returns>边界</returns>
        public static Extents3d GetBlockReferenceExtents(BlockReference br)
        {
            if (br == null)
                return new Extents3d();
            Extents3d border = new Extents3d(br.Position, br.Position);
            try
            {
                border = br.Bounds ?? br.GeometricExtents;
            }
            catch (System.Exception)
            {
                Point3d centerPoint = GetBlockCenterPoint(br);
                border = new Extents3d(centerPoint, centerPoint);
            }
            return border;
        }

        /// <summary>获取块参照的最小值与最大值。</summary>
        /// <param name="brt">块参照</param>
        /// <returns>最小点与最大点</returns>
        public static List<Point3d> GetBlockMixMax(BlockReference brt)
        {
            if (brt == null || brt.Bounds == null)
                return new List<Point3d>();
            return new List<Point3d>
            {
                brt.Bounds.Value.MinPoint,
                brt.Bounds.Value.MaxPoint
            };
        }

        /// <summary>
        /// 批量获取块参照及其属性字典（含回调）。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="objectIds">对象 Id 集合</param>
        /// <param name="func">可选回调（属性字典、块参照）</param>
        /// <returns>(ObjectId, 属性名→值) 列表</returns>
        public static List<(ObjectId, Dictionary<string, string>)> GetBlockReferencesAttributeByIds(Database db, IEnumerable<ObjectId> objectIds, Action<Dictionary<string, string>, BlockReference> func = null)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (objectIds == null)
                return new List<(ObjectId, Dictionary<string, string>)>();

            return CadTransaction.Read(db, trans => GetBlockReferencesAttributeByIds(db, trans, objectIds, func));
        }

        /// <summary>
        /// 在现有事务内批量获取块参照及其属性字典（含回调）。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="trans">当前活动事务（不能为 null）</param>
        /// <param name="objectIds">对象 Id 集合</param>
        /// <param name="func">可选回调（属性字典、块参照）</param>
        /// <returns>(ObjectId, 属性名→值) 列表</returns>
        public static List<(ObjectId, Dictionary<string, string>)> GetBlockReferencesAttributeByIds(Database db, Transaction trans, IEnumerable<ObjectId> objectIds, Action<Dictionary<string, string>, BlockReference> func = null)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (trans == null)
                throw new ArgumentNullException(nameof(trans));
            List<(ObjectId, Dictionary<string, string>)> rets = new List<(ObjectId, Dictionary<string, string>)>();
            if (objectIds == null)
                return rets;

            foreach (ObjectId item in objectIds)
            {
                if (item == ObjectId.Null || item.IsErased)
                    continue;
                Entity entity = trans.GetObject(item, OpenMode.ForRead, false) as Entity;
                if (entity is BlockReference br)
                {
                    Dictionary<string, string> atDict = new Dictionary<string, string>();
                    foreach (ObjectId at in br.AttributeCollection)
                    {
                        AttributeReference attRef = trans.GetObject(at, OpenMode.ForRead, false) as AttributeReference;
                        if (attRef != null && attRef.Tag != null && !atDict.ContainsKey(attRef.Tag))
                        {
                            atDict.Add(attRef.Tag, attRef.TextString);
                        }
                    }
                    func?.Invoke(atDict, br);
                    rets.Add((item, atDict));
                }
            }
            return rets;
        }

        /// <summary>查找块表记录中的属性定义。</summary>
        /// <param name="db">数据库</param>
        /// <param name="btrName">块表名称</param>
        /// <param name="label">属性名称</param>
        /// <returns>属性定义；不存在时返回 null</returns>
        public static AttributeDefinition FindAttributeDefinition(Database db, string btrName, string label)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));

            return CadTransaction.Read(db, trans =>
            {
                BlockTable bt = (BlockTable)trans.GetObject(db.BlockTableId, OpenMode.ForRead);
                if (!bt.Has(btrName))
                    return null;
                BlockTableRecord btr = (BlockTableRecord)trans.GetObject(bt[btrName], OpenMode.ForRead);
                if (btr == null || !btr.HasAttributeDefinitions)
                    return null;
                foreach (ObjectId item in btr)
                {
                    DBObject obj = trans.GetObject(item, OpenMode.ForRead, false);
                    if (obj is AttributeDefinition ad && ad.Tag == label)
                    {
                        return ad;
                    }
                }
                return null;
            });
        }

        /// <summary>修改属性定义的值。</summary>
        /// <param name="db">数据库</param>
        /// <param name="adObjId">属性定义 ObjectId</param>
        /// <param name="value">属性值</param>
        /// <returns>修改后的属性定义；无效时返回 null</returns>
        public static AttributeDefinition ModifyAttributeDefinition(Database db, ObjectId adObjId, string value)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));

            return CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                if (adObjId == ObjectId.Null || !adObjId.IsValid || adObjId.IsErased)
                    return null;
                AttributeDefinition attributeDefinition = trans.GetObject(adObjId, OpenMode.ForWrite) as AttributeDefinition;
                if (attributeDefinition != null)
                {
                    attributeDefinition.TextString = value;
                }
                return attributeDefinition;
            });
        }

        /// <summary>获取块参照的属性字典。</summary>
        /// <param name="db">数据库</param>
        /// <param name="objectId">块参照 ObjectId</param>
        /// <returns>属性名→值</returns>
        public static Dictionary<string, string> FindAttributeDefinitionList(Database db, ObjectId objectId)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            Dictionary<string, string> attributeDefinition = new Dictionary<string, string>();
            if (objectId == ObjectId.Null || !objectId.IsValid)
                return attributeDefinition;

            CadTransaction.Read<object>(db, trans =>
            {
                if (objectId.IsErased)
                    return null;
                BlockReference br = trans.GetObject(objectId, OpenMode.ForRead, false) as BlockReference;
                if (br == null)
                    return null;
                foreach (ObjectId item in br.AttributeCollection)
                {
                    AttributeReference attRef = trans.GetObject(item, OpenMode.ForRead, false) as AttributeReference;
                    if (attRef != null && !attributeDefinition.ContainsKey(attRef.Tag))
                    {
                        attributeDefinition.Add(attRef.Tag, attRef.TextString);
                    }
                }
                return null;
            });
            return attributeDefinition;
        }

        /// <summary>将文本（单行、多行）转换为块参照。</summary>
        /// <param name="db">数据库</param>
        /// <param name="textEntity">文本实体</param>
        /// <returns>生成的块参照 ObjectId</returns>
        public static ObjectId SetTextToBlock(Database db, Entity textEntity)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (textEntity == null)
                return ObjectId.Null;

            return CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans => SetTextToBlockCore(db, trans, textEntity));
        }

        /// <summary>在现有事务内将文本（单行、多行）转换为块参照。</summary>
        /// <param name="db">数据库</param>
        /// <param name="trans">当前活动事务（不能为 null）</param>
        /// <param name="textEntity">文本实体</param>
        /// <returns>生成的块参照 ObjectId</returns>
        public static ObjectId SetTextToBlock(Database db, Transaction trans, Entity textEntity)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (trans == null)
                throw new ArgumentNullException(nameof(trans));
            if (textEntity == null)
                return ObjectId.Null;

            return SetTextToBlockCore(db, trans, textEntity);
        }

        private static ObjectId SetTextToBlockCore(Database db, Transaction trans, Entity textEntity)
        {
            Entity entity = trans.GetObject(textEntity.ObjectId, OpenMode.ForWrite) as Entity;
            if (entity == null)
                return ObjectId.Null;

            if (entity is DBText acText)
            {
                DBText acText1 = (DBText)acText.Clone();
                List<Entity> entities = new List<Entity> { acText1 };
                ObjectId objectId = AddBlockTableRecordCore(db, trans, acText.TextString, acText.Position, entities);
                ObjectId brObjectId = InsertBlockReferenceCore(db, trans, objectId, acText.Position);
                entity.Visible = false;
                return brObjectId;
            }
            if (entity is MText acMText)
            {
                MText acMText1 = (MText)acMText.Clone();
                List<Entity> entities = new List<Entity> { acMText1 };
                ObjectId objectId = AddBlockTableRecordCore(db, trans, acMText.Text, acMText.Location, entities);
                ObjectId brObjectId = InsertBlockReferenceCore(db, trans, objectId, acMText.Location);
                entity.Visible = false;
                return brObjectId;
            }
            return ObjectId.Null;
        }

        private static ObjectId AddBlockTableRecordCore(Database db, Transaction trans, string name, Point3d origin, List<Entity> ents)
        {
            BlockTable bt = (BlockTable)trans.GetObject(db.BlockTableId, OpenMode.ForRead);

            // ★ 文本直接作块名且未查重：AutoCAD 块名禁止 < > / \ " : ; ? * | = ` 等字符，
            // MText.Text 常含 \P / \fSimSun|b0 等控制码 → 必然非法；重名也会抛异常。
            name = System.Text.RegularExpressions.Regex.Replace(name ?? string.Empty, "[<>/\\\\\":;?*|=`]", "_");
            if (string.IsNullOrWhiteSpace(name)) name = "TextBlock";
            string uniqueName = name;
            while (bt.Has(uniqueName))
                uniqueName = name + "_" + Guid.NewGuid().ToString("N").Substring(0, 6);

            BlockTableRecord btr = new BlockTableRecord { Name = uniqueName, Origin = origin };
            for (int i = 0; i < ents.Count; i++)
            {
                btr.AppendEntity(ents[i]);
            }
            bt.UpgradeOpen();
            bt.Add(btr);
            trans.AddNewlyCreatedDBObject(btr, true);
            bt.DowngradeOpen();
            return btr.ObjectId;
        }

        private static ObjectId InsertBlockReferenceCore(Database db, Transaction trans, ObjectId btrId, Point3d position)
        {
            BlockTable bt = (BlockTable)trans.GetObject(db.BlockTableId, OpenMode.ForRead);
            if (!bt.Has(btrId))
                return ObjectId.Null;
            BlockReference br = new BlockReference(position, btrId);
            BlockTableRecord btr = (BlockTableRecord)trans.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
            ObjectId id = btr.AppendEntity(br);
            trans.AddNewlyCreatedDBObject(br, true);
            return id;
        }

        private static ObjectId InsertAttrBlockReferenceCore(Database db, Transaction trans, ObjectId blockRecordId, Point3d position, double rotation, Scale3d scale, string layer, bool visible)
        {
            BlockTable bt = (BlockTable)trans.GetObject(db.BlockTableId, OpenMode.ForRead);
            if (!bt.Has(blockRecordId))
                return ObjectId.Null;
            BlockReference br = new BlockReference(position, blockRecordId)
            {
                Rotation = rotation,
                ScaleFactors = scale,
                Layer = layer,
                Visible = visible
            };
            BlockTableRecord btr = (BlockTableRecord)trans.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
            ObjectId id = btr.AppendEntity(br);
            AppendAttributeReferences(trans, br);
            trans.AddNewlyCreatedDBObject(br, true);
            return id;
        }

        /// <summary>向指定点位插入属性块参照。</summary>
        /// <param name="db">数据库</param>
        /// <param name="blockRecordId">块表记录 Id</param>
        /// <param name="factor">缩放比例</param>
        /// <param name="layer">图层名</param>
        /// <param name="point">插入点</param>
        /// <param name="visible">是否可见</param>
        /// <returns>块参照 ObjectId</returns>
        public static ObjectId InsertBlockReferenceToPromptPoint(Database db, ObjectId blockRecordId, double factor, string layer, Point3d point, bool visible = true)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            Document doc = CadTransaction.DocumentOf(db);
            AddLayer(db, layer);

            return CadTransaction.Run(db, doc, trans => InsertAttrBlockReferenceCore(db, trans, blockRecordId, point, 0, new Scale3d(factor), layer, visible));
        }

        /// <summary>交互式选取插入点并插入属性块参照。</summary>
        /// <param name="doc">文档（不能为 null）</param>
        /// <param name="blockRecordId">块表记录 Id</param>
        /// <param name="factor">缩放比例</param>
        /// <param name="layer">图层名</param>
        /// <param name="visible">是否可见</param>
        /// <returns>(块参照 ObjectId, 交互状态)</returns>
        public static (ObjectId, PromptStatus) InsertBlockReferenceToPromptPoint(Document doc, ObjectId blockRecordId, double factor, string layer, bool visible = true)
        {
            if (doc == null)
                throw new ArgumentNullException(nameof(doc));
            Database db = doc.Database;
            Editor editor = doc.Editor;
            ObjectId objectId = ObjectId.Null;
            PromptStatus status = PromptStatus.None;

            AddLayer(db, layer);

            CadTransaction.RunInteractive(doc, trans =>
            {
                PromptPointOptions ppo = new PromptPointOptions("\n请选取插入点") { AllowNone = true };
                PromptPointResult promptPointResult = editor.GetPoint(ppo);
                status = promptPointResult.Status;
                if (promptPointResult.Status == PromptStatus.OK)
                {
                    Point3d result = promptPointResult.Value;
                    double rotation = 0;
                    if (!IsCurrentUCSEqualToWCS(editor))
                    {
                        result = result.PointToWCS();
                        rotation = editor.GetUCSRotationAngle();
                    }
                    objectId = InsertAttrBlockReferenceCore(db, trans, blockRecordId, result, rotation, new Scale3d(factor), layer, visible);
                }
                return objectId;
            });
            return (objectId, status);
        }

        /// <summary>基于原始块参照创建均匀缩放的新块。</summary>
        /// <param name="db">数据库</param>
        /// <param name="originalBr">原始块参照</param>
        /// <returns>新块参照；无效时返回 null</returns>
        public static BlockReference CreateUniformScaledBlockReference(Database db, BlockReference originalBr)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (originalBr == null)
                return null;
            BlockReference newBr = null;

            CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                BlockReference br = trans.GetObject(originalBr.ObjectId, OpenMode.ForWrite) as BlockReference;
                if (br == null)
                    return;

                BlockTable bt = (BlockTable)trans.GetObject(db.BlockTableId, OpenMode.ForRead);
                BlockTableRecord originalBtr = (BlockTableRecord)trans.GetObject(br.BlockTableRecord, OpenMode.ForRead);

                string newBlockName = GenerateUniqueBlockName(bt, br.Name);
                BlockTableRecord newBtr = new BlockTableRecord { Name = newBlockName };
                bt.UpgradeOpen();
                bt.Add(newBtr);
                trans.AddNewlyCreatedDBObject(newBtr, true);

                foreach (ObjectId id in originalBtr)
                {
                    Entity ent = trans.GetObject(id, OpenMode.ForRead, false) as Entity;
                    if (ent != null)
                    {
                        Entity clonedEnt = (Entity)ent.Clone();
                        newBtr.AppendEntity(clonedEnt);
                        trans.AddNewlyCreatedDBObject(clonedEnt, true);
                    }
                }

                newBr = new BlockReference(br.Position, newBtr.ObjectId)
                {
                    ScaleFactors = new Scale3d(1.0),
                    Position = br.Position,
                    Rotation = br.Rotation,
                    Layer = br.Layer
                };

                BlockTableRecord currentSpace = (BlockTableRecord)trans.GetObject(db.CurrentSpaceId, OpenMode.ForWrite);
                currentSpace.AppendEntity(newBr);
                trans.AddNewlyCreatedDBObject(newBr, true);

                br.Erase();
            });
            return newBr;
        }

        private static string GenerateUniqueBlockName(BlockTable blockTable, string baseName)
        {
            string candidateName = baseName;
            int suffix = 0;
            while (blockTable.Has(candidateName))
            {
                suffix++;
                candidateName = baseName + "_" + suffix;
                if (suffix > 1000)
                {
                    throw new InvalidOperationException("无法在合理尝试次数内生成唯一的块名称。");
                }
            }
            return candidateName;
        }

        /// <summary>炸开块参照并把实体写入模型空间（可指定图层）。</summary>
        /// <param name="db">数据库</param>
        /// <param name="blockReferenceId">块参照 ObjectId</param>
        /// <param name="layerName">指定图层；null 表示保持原图层</param>
        /// <returns>炸开后的实体集合</returns>
        public static List<Entity> ExplodeBlockAndAddEntityToModelSpace(Database db, ObjectId blockReferenceId, string layerName)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));

            return CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                List<Entity> entities = new List<Entity>();
                if (blockReferenceId == ObjectId.Null || !blockReferenceId.IsValid || blockReferenceId.IsErased)
                    return entities;
                BlockReference newBlockReference = trans.GetObject(blockReferenceId, OpenMode.ForWrite) as BlockReference;
                if (newBlockReference == null)
                    return entities;

                DBObjectCollection objCo = new DBObjectCollection();
                newBlockReference.Explode(objCo);
                for (int i = 0; i < objCo.Count; i++)
                {
                    if (objCo[i] is Entity e)
                    {
                        entities.Add(e);
                    }
                }

                BlockTable bt = (BlockTable)trans.GetObject(db.BlockTableId, OpenMode.ForRead);
                BlockTableRecord btr = (BlockTableRecord)trans.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
                foreach (Entity item in entities)
                {
                    if (layerName != null)
                    {
                        item.Layer = layerName;
                    }
                    btr.AppendEntity(item);
                    trans.AddNewlyCreatedDBObject(item, true);
                }
                newBlockReference.Erase();
                return entities;
            });
        }

        /// <summary>炸开块参照并把实体写入模型空间。</summary>
        /// <param name="db">数据库</param>
        /// <param name="blockReferenceId">块参照 ObjectId</param>
        /// <returns>炸开后的实体集合</returns>
        public static List<Entity> ExplodeBlockAndAddEntityToModelSpace(Database db, ObjectId blockReferenceId)
        {
            return ExplodeBlockAndAddEntityToModelSpace(db, blockReferenceId, null);
        }

        /// <summary>将指定名称的块插入到指定位置并炸开。</summary>
        /// <param name="db">数据库</param>
        /// <param name="blockName">块表记录名称</param>
        /// <param name="factor">缩放比例</param>
        /// <param name="layerName">图层</param>
        /// <param name="position">插入位置</param>
        /// <param name="degree">旋转角度（弧度，兼容旧签名）</param>
        /// <param name="explodeWithLayer">炸开后的实体是否使用指定图层</param>
        /// <returns>炸开后的实体集合</returns>
        public static List<Entity> InsertBlockAndExplode(Database db, string blockName, double factor, string layerName, Point3d position, double degree = 0, bool explodeWithLayer = false)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            List<Entity> entities = new List<Entity>();
            ObjectId blockRecordId = GetBlockIDByName(db, blockName);
            if (blockRecordId != ObjectId.Null)
            {
                ObjectId objectId = InsertBlockReference(db, layerName, blockRecordId, position, degree, new Scale3d(factor));
                entities = explodeWithLayer
                    ? ExplodeBlockAndAddEntityToModelSpace(db, objectId, layerName)
                    : ExplodeBlockAndAddEntityToModelSpace(db, objectId);
            }
            return entities;
        }

        /// <summary>炸开块参照并保留属性为文本写入当前空间。</summary>
        /// <param name="db">数据库</param>
        /// <param name="objectId">块参照 ObjectId</param>
        public static void ExplodeBlockWithAttributes(Database db, ObjectId objectId)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (objectId == ObjectId.Null || !objectId.IsValid || objectId.IsErased)
                return;

            CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                try
                {
                    BlockReference blockRef = trans.GetObject(objectId, OpenMode.ForWrite) as BlockReference;
                    if (blockRef == null)
                        return;

                    Dictionary<string, string> attValues = new Dictionary<string, string>();
                    foreach (ObjectId attId in blockRef.AttributeCollection)
                    {
                        AttributeReference attRef = trans.GetObject(attId, OpenMode.ForRead) as AttributeReference;
                        if (attRef != null)
                        {
                            attValues[attRef.Tag] = attRef.TextString;
                        }
                    }
                    string layerName = blockRef.Layer;
                    DBObjectCollection explodedEntities = new DBObjectCollection();
                    blockRef.Explode(explodedEntities);

                    BlockTableRecord currentSpace = trans.GetObject(db.CurrentSpaceId, OpenMode.ForWrite) as BlockTableRecord;
                    foreach (DBObject obj in explodedEntities)
                    {
                        Entity entity = obj as Entity;
                        if (entity == null)
                            continue;
                        if (entity is AttributeDefinition attDef)
                        {
                            Point3d originalPos = attDef.Position;
                            if (attDef.IsMTextAttributeDefinition)
                            {
                                string content = attValues.ContainsKey(attDef.Tag) ? attValues[attDef.Tag] : attDef.TextString;
                                string[] contentArray = content.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
                                int maxLength = contentArray.Length == 0 ? 0 : contentArray.Max(x => x.Length);
                                MText text = new MText
                                {
                                    Location = originalPos,
                                    Contents = content,
                                    Layer = layerName,
                                    Rotation = attDef.Rotation,
                                    TextHeight = attDef.Height,
                                    ColorIndex = attDef.ColorIndex,
                                    Width = attDef.WidthFactor * attDef.Height * maxLength * 1.5,
                                    TextStyleId = attDef.TextStyleId,
                                    Attachment = attDef.Justify
                                };
                                currentSpace.AppendEntity(text);
                                trans.AddNewlyCreatedDBObject(text, true);
                            }
                            else
                            {
                                DBText text = new DBText
                                {
                                    Position = originalPos,
                                    TextString = attValues.ContainsKey(attDef.Tag) ? attValues[attDef.Tag] : attDef.TextString,
                                    Layer = layerName,
                                    Rotation = attDef.Rotation,
                                    Height = attDef.Height,
                                    ColorIndex = attDef.ColorIndex,
                                    WidthFactor = attDef.WidthFactor,
                                    TextStyleId = attDef.TextStyleId
                                };
                                text.Justify = attDef.Justify;
                                text.AlignmentPoint = originalPos;
                                currentSpace.AppendEntity(text);
                                trans.AddNewlyCreatedDBObject(text, true);
                            }
                        }
                        else
                        {
                            entity.Layer = layerName;
                            currentSpace.AppendEntity(entity);
                            trans.AddNewlyCreatedDBObject(entity, true);
                        }
                    }

                    blockRef.Erase();
                    // ★ 原代码此处调用 db.Purge(new ObjectIdCollection())：传空集合没有任何清理效果，删除。
                }
                catch (System.Exception ex)
                {
                    // ★ 空 catch 会静默吞掉整段炸开逻辑的失败，至少留下诊断线索。
                    System.Diagnostics.Debug.WriteLine($"[CadTools] ExplodeBlock 失败: {ex.Message}");
                }
            });
        }

        /// <summary>在当前块后面再添加一个块。</summary>
        /// <param name="db">数据库</param>
        /// <param name="objectId">基准块参照 ObjectId</param>
        /// <param name="scale">缩放比例</param>
        /// <param name="layerName">图层名</param>
        /// <param name="blockName">新块名称</param>
        /// <returns>新块参照 ObjectId</returns>
        public static ObjectId AddBlockAfterParamBlock(Database db, ObjectId objectId, double scale, string layerName, string blockName)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));

            return CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                BlockReference block = trans.GetObject(objectId, OpenMode.ForRead, false) as BlockReference;
                if (block == null)
                    return ObjectId.Null;
                Extents3d? bounds = block.Bounds ?? block.GeometricExtents;
                if (bounds == null)
                    return ObjectId.Null;
                Point3d rightMindPoint = new Point3d(bounds.Value.MaxPoint.X, bounds.Value.MaxPoint.Y, 0);

                BlockTable bt = (BlockTable)trans.GetObject(db.BlockTableId, OpenMode.ForRead);
                if (!bt.Has(blockName))
                    return ObjectId.Null;
                ObjectId blockRecordId = bt[blockName];

                Editor editor = CadTransaction.DocumentOf(db)?.Editor;
                // 保持历史行为：原 GetWcsToUcsAngle() 实际返回 UCS→WCS 矩阵，
                // 这里改用语义正确的新方法（返回值完全相同），同时消除 Obsolete 警告。
                Matrix3d roat = editor != null ? editor.GetUcsToWcsMatrix() : Matrix3d.Identity;

                Point3d origin = new Point3d(0, 0, 0);
                BlockReference br = new BlockReference(origin, blockRecordId);
                if (!string.IsNullOrEmpty(layerName))
                {
                    br.Layer = layerName;
                }
                br.TransformBy(Matrix3d.Scaling(scale, origin));
                br.TransformBy(roat);

                BlockTableRecord btr = (BlockTableRecord)trans.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
                ObjectId insertedId = btr.AppendEntity(br);
                trans.AddNewlyCreatedDBObject(br, true);

                BlockTableRecord blockRecord = (BlockTableRecord)trans.GetObject(blockRecordId, OpenMode.ForRead);
                if (blockRecord != null && blockRecord.HasAttributeDefinitions)
                {
                    foreach (ObjectId attDefId in blockRecord)
                    {
                        AttributeDefinition attDef = trans.GetObject(attDefId, OpenMode.ForRead) as AttributeDefinition;
                        if (attDef != null)
                        {
                            AttributeReference attRef = new AttributeReference();
                            attRef.SetAttributeFromBlock(attDef, br.BlockTransform);
                            attRef.Invisible = false;
                            if (!string.IsNullOrEmpty(layerName))
                            {
                                attRef.Layer = layerName;
                            }
                            br.AttributeCollection.AppendAttribute(attRef);
                            trans.AddNewlyCreatedDBObject(attRef, true);
                        }
                    }
                }

                BlockReference inserted = trans.GetObject(insertedId, OpenMode.ForWrite) as BlockReference;
                if (inserted != null)
                {
                    Extents3d? b = inserted.Bounds ?? inserted.GeometricExtents;
                    if (b != null)
                    {
                        double blockWIdht = (b.Value.MaxPoint.X - b.Value.MinPoint.X) / 2;
                        Point3d newPoint = new Point3d(rightMindPoint.X + blockWIdht + 1 * scale, rightMindPoint.Y, 0);
                        inserted.Position = newPoint;
                    }
                }
                return insertedId;
            });
        }

        /// <summary>从外部 DWG 文件导入块定义。</summary>
        /// <param name="desdb">目标数据库</param>
        /// <param name="sourceFileName">完整的外部文件名</param>
        /// <returns>true 表示成功</returns>
        public static bool ImportBlocksFromDwg(Database desdb, string sourceFileName)
        {
            return ImportBlocksFromDwg(desdb, sourceFileName, DuplicateRecordCloning.Replace);
        }

        /// <summary>从外部 DWG 文件导入块定义（指定重复记录复制方式）。</summary>
        /// <param name="desdb">目标数据库</param>
        /// <param name="sourceFileName">完整的外部文件名</param>
        /// <param name="cloning">重复记录复制方式</param>
        /// <returns>true 表示成功</returns>
        public static bool ImportBlocksFromDwg(Database desdb, string sourceFileName, DuplicateRecordCloning cloning)
        {
            if (desdb == null)
                throw new ArgumentNullException(nameof(desdb));
            if (string.IsNullOrWhiteSpace(sourceFileName))
                return false;

            bool result = false;
            Database sourceDb = new Database(false, true);
            try
            {
                sourceDb.ReadDwgFile(sourceFileName, System.IO.FileShare.Read, true, null);
                ObjectIdCollection blocks = new ObjectIdCollection();
                using (Transaction tran = sourceDb.TransactionManager.StartTransaction())
                {
                    BlockTable bt = (BlockTable)tran.GetObject(sourceDb.BlockTableId, OpenMode.ForRead, false);
                    foreach (ObjectId btrId in bt)
                    {
                        BlockTableRecord btr = tran.GetObject(btrId, OpenMode.ForRead, false) as BlockTableRecord;
                        if (btr != null && !btr.IsAnonymous && !btr.IsLayout)
                        {
                            blocks.Add(btrId);
                        }
                    }
                }

                IdMapping mapping = new IdMapping();
                CadTransaction.Run(desdb, CadTransaction.DocumentOf(desdb), trans =>
                {
                    sourceDb.WblockCloneObjects(blocks, desdb.BlockTableId, mapping, cloning, false);
                });
                result = true;
            }
            catch (System.Exception)
            {
                result = false;
            }
            finally
            {
                sourceDb.Dispose();
            }
            return result;
        }

        /// <summary>从外部 DWG 文件导入块定义（兼容旧拼写 Frm，建议改用 <see cref="ImportBlocksFromDwg(Database, string)"/>）。</summary>
        [Obsolete("Use ImportBlocksFromDwg instead.")]
        public static bool ImportBlocksFrmDwg(Database desdb, string sourceFileName)
            => ImportBlocksFromDwg(desdb, sourceFileName);

        /// <summary>从外部 DWG 文件导入块定义（兼容旧拼写 Frm，建议改用 <see cref="ImportBlocksFromDwg(Database, string, DuplicateRecordCloning)"/>）。</summary>
        [Obsolete("Use ImportBlocksFromDwg instead.")]
        public static bool ImportBlocksFrmDwg(Database desdb, string sourceFileName, DuplicateRecordCloning cloning)
            => ImportBlocksFromDwg(desdb, sourceFileName, cloning);

        /// <summary>根据块表与块名获取块表记录 Id。</summary>
        /// <param name="blockTable">块表</param>
        /// <param name="blockName">块名</param>
        /// <returns>块表记录 Id；不存在时返回 ObjectId.Null</returns>
        public static ObjectId GetBlockObjectId(BlockTable blockTable, string blockName)
        {
            if (blockTable == null || string.IsNullOrWhiteSpace(blockName))
                return ObjectId.Null;
            return blockTable.Has(blockName) ? blockTable[blockName] : ObjectId.Null;
        }

        /// <summary>检查块表中是否缺少指定块。</summary>
        /// <param name="blockTable">块表</param>
        /// <param name="blkList">块名列表</param>
        /// <returns>任一缺失返回 true</returns>
        public static bool CheckIsNeedBlock(BlockTable blockTable, string[] blkList)
        {
            if (blockTable == null || blkList == null)
                return false;
            foreach (string key in blkList)
            {
                if (!blockTable.Has(key))
                {
                    return true;
                }
            }
            return false;
        }

        #endregion
    }
}
