using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace AcadKit.CadTools
{
    /// <summary>
    /// 图层 / 线形 / 获取图层内实体。对应老 BaseTool region：图层操作、线形操作。
    /// 所有写操作经 CadTransaction.Run，读操作经 CadTransaction.Read，避免事务嵌套。
    /// </summary>
    /// <remarks>
    /// 相对老实现的隐患修复：
    /// 1) 统一显式 trans.GetObject，消灭隐式 GetObject（依赖活动事务）；
    /// 2) 所有"按图层名取记录"先 Has 判断再 GetObject，避免不存在图层抛异常；
    /// 3) ChangeLayerProperty 的锁定逻辑从 else-if 中提出，独立生效；
    /// 4) GetAllLayer / GetEntityListFromLayer 改为返回 ObjectId，避免返回事务结束后失效的 DBObject；
    /// 5) ShowHideLayer 与 ShowHideBlockByLayerByName 共享同一事务，消除内部嵌套。
    /// </remarks>
    public static partial class CadTools
    {
        #region 线形操作（对应老 BaseTool「线形操作」）

        /// <summary>
        /// 创建一个新的线型；已存在则直接返回其 Id。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="typeName">线型名</param>
        /// <returns>线型的 ObjectId；无效线型名返回 ObjectId.Null</returns>
        public static ObjectId AddLineType(this Database db, string typeName)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (string.IsNullOrWhiteSpace(typeName))
                return ObjectId.Null;

            return CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                LinetypeTable lt = (LinetypeTable)trans.GetObject(db.LinetypeTableId, OpenMode.ForRead);
                if (!lt.Has(typeName))
                {
                    lt.UpgradeOpen();
                    LinetypeTableRecord ltr = new LinetypeTableRecord { Name = typeName };
                    lt.Add(ltr);
                    trans.AddNewlyCreatedDBObject(ltr, true);
                    lt.DowngradeOpen();
                }
                return lt[typeName];
            });
        }

        /// <summary>
        /// 从 "acad.lin" 线型文件中装载指定线型；已存在则直接返回其 Id。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="typeName">线型名</param>
        /// <returns>线型的 ObjectId</returns>
        public static ObjectId LoadLineType(this Database db, string typeName)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (string.IsNullOrWhiteSpace(typeName))
                return ObjectId.Null;

            return CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                LinetypeTable lt = (LinetypeTable)trans.GetObject(db.LinetypeTableId, OpenMode.ForRead);
                if (!lt.Has(typeName))
                {
                    db.LoadLineTypeFile(typeName, "acad.lin");
                }
                return lt[typeName];
            });
        }

        /// <summary>
        /// 设置当前线型。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="typeName">线型名</param>
        public static void SetCurrentLineType(this Database db, string typeName)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (string.IsNullOrWhiteSpace(typeName))
                return;

            CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                LinetypeTable lt = (LinetypeTable)trans.GetObject(db.LinetypeTableId, OpenMode.ForRead);
                if (lt.Has(typeName))
                {
                    db.Celtype = lt[typeName];
                }
            });
        }

        #endregion

        #region 图层操作（对应老 BaseTool「图层操作」）

        /// <summary>
        /// 新建图层（已存在则忽略）。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="layerName">图层名称，空字符与非法符号直接忽略</param>
        public static void AddLayer(this Database db, string layerName)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (string.IsNullOrWhiteSpace(layerName))
                return;

            CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                LayerTable lt = (LayerTable)trans.GetObject(db.LayerTableId, OpenMode.ForRead);
                if (!lt.Has(layerName))
                {
                    LayerTableRecord ltr = new LayerTableRecord { Name = layerName };
                    lt.UpgradeOpen();
                    lt.Add(ltr);
                    lt.DowngradeOpen();
                    trans.AddNewlyCreatedDBObject(ltr, true);
                }
            });
        }

        /// <summary>
        /// 新建图层（基于活动文档，已存在则忽略）。
        /// </summary>
        /// <param name="layerName">图层名称</param>
        public static void AddLayer(string layerName)
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null)
                return;
            AddLayer(doc.Database, layerName);
        }

        /// <summary>
        /// 新建图层并设置是否可打印（基于活动文档，已存在则忽略）。
        /// </summary>
        /// <param name="layerName">图层名称</param>
        /// <param name="isPlotable">图层是否可打印</param>
        public static void AddLayer(string layerName, bool isPlotable = true)
        {
            if (string.IsNullOrWhiteSpace(layerName))
                return;
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null)
                return;
            Database db = doc.Database;

            CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                LayerTable lt = (LayerTable)trans.GetObject(db.LayerTableId, OpenMode.ForRead);
                if (!lt.Has(layerName))
                {
                    LayerTableRecord ltr = new LayerTableRecord
                    {
                        Name = layerName,
                        IsPlottable = isPlotable
                    };
                    lt.UpgradeOpen();
                    lt.Add(ltr);
                    lt.DowngradeOpen();
                    trans.AddNewlyCreatedDBObject(ltr, true);
                }
            });
        }

        /// <summary>
        /// 创建图层（可指定颜色）；已存在则忽略。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="layerName">图层名称</param>
        /// <param name="color">颜色索引；-1 表示不指定颜色</param>
        public static void CreateLayer(this Database db, string layerName, short color)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (string.IsNullOrWhiteSpace(layerName))
                return;

            CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                LayerTable lt = (LayerTable)trans.GetObject(db.LayerTableId, OpenMode.ForRead);
                if (lt.Has(layerName))
                    return;

                LayerTableRecord ltr = new LayerTableRecord { Name = layerName };
                if (color != -1)
                {
                    ltr.Color = Color.FromColorIndex(ColorMethod.ByAci, color);
                }

                lt.UpgradeOpen();
                lt.Add(ltr);
                trans.AddNewlyCreatedDBObject(ltr, true);
            });
        }

        /// <summary>
        /// 打开图层（存在时取消关闭状态）。
        /// </summary>
        /// <param name="layerName">图层名称</param>
        public static void OpenLayer(string layerName)
        {
            if (string.IsNullOrWhiteSpace(layerName))
                return;
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null)
                return;
            Database db = doc.Database;

            CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                LayerTable lt = (LayerTable)trans.GetObject(db.LayerTableId, OpenMode.ForRead);
                if (lt.Has(layerName))
                {
                    LayerTableRecord ltr = (LayerTableRecord)trans.GetObject(lt[layerName], OpenMode.ForWrite);
                    ltr.IsOff = false;
                }
            });
        }

        /// <summary>
        /// 关闭图层（存在时设置关闭状态）。
        /// </summary>
        /// <param name="layerName">图层名称</param>
        public static void CloseLayer(string layerName)
        {
            if (string.IsNullOrWhiteSpace(layerName))
                return;
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null)
                return;
            Database db = doc.Database;

            CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                LayerTable lt = (LayerTable)trans.GetObject(db.LayerTableId, OpenMode.ForRead);
                if (lt.Has(layerName))
                {
                    LayerTableRecord ltr = (LayerTableRecord)trans.GetObject(lt[layerName], OpenMode.ForWrite);
                    ltr.IsOff = true;
                }
            });
        }

        /// <summary>
        /// 切换图层开/关状态（存在时取反）。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="layerName">图层名称</param>
        public static void CloseOpenLayer(this Database db, string layerName)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (string.IsNullOrWhiteSpace(layerName))
                return;

            CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                LayerTable lt = (LayerTable)trans.GetObject(db.LayerTableId, OpenMode.ForRead);
                if (lt.Has(layerName))
                {
                    LayerTableRecord ltr = (LayerTableRecord)trans.GetObject(lt[layerName], OpenMode.ForWrite);
                    ltr.IsOff = !ltr.IsOff;
                }
            });
        }

        /// <summary>
        /// 获取图层的关闭状态。
        /// </summary>
        /// <param name="layerName">图层名称</param>
        /// <returns>true 表示图层关闭；图层不存在或活动文档为 null 时返回 false</returns>
        public static bool GetLayerOffStatus(string layerName)
        {
            if (string.IsNullOrWhiteSpace(layerName))
                return false;
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null)
                return false;
            Database db = doc.Database;

            return CadTransaction.Read(db, trans =>
            {
                LayerTable lt = (LayerTable)trans.GetObject(db.LayerTableId, OpenMode.ForRead);
                if (lt.Has(layerName))
                {
                    LayerTableRecord ltr = (LayerTableRecord)trans.GetObject(lt[layerName], OpenMode.ForRead);
                    return ltr.IsOff;
                }
                return false;
            });
        }

        /// <summary>
        /// 修改图层属性（颜色 / 锁定 / 线宽）。图层不存在时忽略。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="layerName">图层名称</param>
        /// <param name="colorIndex">颜色索引</param>
        /// <param name="lockIndex">是否锁定</param>
        /// <param name="lineWeight">线宽；可为 null 表示不改</param>
        public static void ChangeLayerProperty(this Database db, string layerName, short colorIndex, bool lockIndex, LineWeight? lineWeight)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (string.IsNullOrWhiteSpace(layerName))
                return;

            CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                LayerTable lt = (LayerTable)trans.GetObject(db.LayerTableId, OpenMode.ForRead);
                if (!lt.Has(layerName))
                    return;

                LayerTableRecord ltr = (LayerTableRecord)trans.GetObject(lt[layerName], OpenMode.ForWrite);
                ltr.Color = Color.FromColorIndex(ColorMethod.ByAci, colorIndex);
                ltr.IsLocked = lockIndex;
                if (lineWeight != null)
                {
                    ltr.LineWeight = (LineWeight)lineWeight;
                }
            });
        }

        /// <summary>
        /// 设定当前图层。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="doc">文档（用于加锁）</param>
        /// <param name="layerName">图层名称</param>
        public static void SetCurrentLayer(this Database db, Document doc, string layerName)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (doc == null)
                throw new ArgumentNullException(nameof(doc));
            if (string.IsNullOrWhiteSpace(layerName))
                return;

            CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                LayerTable lt = (LayerTable)trans.GetObject(db.LayerTableId, OpenMode.ForRead);
                if (lt.Has(layerName) && db.Clayer != lt[layerName])
                {
                    db.Clayer = lt[layerName];
                }
            });
        }

        /// <summary>
        /// 按图层记录 ObjectId 设定当前图层。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="doc">文档（用于加锁）</param>
        /// <param name="layer">图层记录 ObjectId</param>
        public static void SetCurrentLayer(Database db, Document doc, ObjectId layer)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (doc == null)
                throw new ArgumentNullException(nameof(doc));
            if (layer == ObjectId.Null || !layer.IsValid || layer.IsErased)
                return;

            CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                LayerTable lt = (LayerTable)trans.GetObject(db.LayerTableId, OpenMode.ForRead);
                if (lt.Has(layer) && db.Clayer != layer)
                {
                    db.Clayer = layer;
                }
            });
        }

        /// <summary>
        /// 返回所有图层记录 Id。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <returns>图层 ObjectId 集合</returns>
        public static List<ObjectId> GetAllLayer(this Database db)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));

            return CadTransaction.Read(db, trans =>
            {
                List<ObjectId> ids = new List<ObjectId>();
                LayerTable lt = (LayerTable)trans.GetObject(db.LayerTableId, OpenMode.ForRead);
                foreach (ObjectId item in lt)
                {
                    ids.Add(item);
                }
                return ids;
            });
        }

        /// <summary>
        /// 返回所有图层名称。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <returns>图层名称集合</returns>
        public static List<string> GetAllLayerName(this Database db)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));

            return CadTransaction.Read(db, trans =>
            {
                List<string> names = new List<string>();
                LayerTable lt = (LayerTable)trans.GetObject(db.LayerTableId, OpenMode.ForRead);
                foreach (ObjectId item in lt)
                {
                    LayerTableRecord ltr = (LayerTableRecord)trans.GetObject(item, OpenMode.ForRead);
                    names.Add(ltr.Name);
                }
                return names;
            });
        }

        /// <summary>
        /// 设置所有图层的锁定状态。
        /// </summary>
        /// <param name="doc">文档</param>
        /// <param name="locked">锁定状态</param>
        public static void SetAllLayerLockStatus(this Document doc, bool locked)
        {
            if (doc == null)
                return;
            Database db = doc.Database;

            CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                LayerTable lt = (LayerTable)trans.GetObject(db.LayerTableId, OpenMode.ForRead);
                foreach (ObjectId item in lt)
                {
                    LayerTableRecord ltr = (LayerTableRecord)trans.GetObject(item, OpenMode.ForWrite);
                    if (ltr.IsLocked != locked)
                    {
                        ltr.IsLocked = locked;
                    }
                }
            });
        }

        /// <summary>
        /// 解锁所有图层。
        /// </summary>
        /// <param name="doc">文档</param>
        public static void UnLockAllLayer(this Document doc)
        {
            if (doc == null)
                return;
            Database db = doc.Database;

            CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                LayerTable lt = (LayerTable)trans.GetObject(db.LayerTableId, OpenMode.ForRead);
                foreach (ObjectId item in lt)
                {
                    LayerTableRecord ltr = (LayerTableRecord)trans.GetObject(item, OpenMode.ForWrite);
                    if (ltr.IsLocked)
                    {
                        ltr.IsLocked = false;
                    }
                }
            });
        }

        /// <summary>
        /// 解锁所有图层（基于活动文档）。
        /// </summary>
        public static void UnLockAllLayer()
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null)
                return;
            UnLockAllLayer(doc);
        }

        /// <summary>
        /// 删除图层。
        /// </summary>
        /// <param name="layerName">图层名称</param>
        public static void DeleteLayer(string layerName)
        {
            if (string.IsNullOrWhiteSpace(layerName))
                return;
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null)
                return;
            Database db = doc.Database;

            CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                LayerTable lt = (LayerTable)trans.GetObject(db.LayerTableId, OpenMode.ForWrite);
                if (!lt.Has(layerName))
                    return;

                LayerTableRecord ltr = (LayerTableRecord)trans.GetObject(lt[layerName], OpenMode.ForWrite);
                lt.GenerateUsageData();
                ltr.Erase(true);
            });
        }

        /// <summary>
        /// 按图层名设置图层显隐，并同步显隐该图层中的实体。
        /// 图层与实体在同一事务内处理，避免嵌套事务。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="trans">图层表所在事务（由调用方持有，本方法不提交）</param>
        /// <param name="layerName">图层名称</param>
        /// <param name="visible">true 显示，false 隐藏</param>
        private static void ShowHideLayerCore(Database db, Transaction trans, string layerName, bool visible)
        {
            LayerTable lt = (LayerTable)trans.GetObject(db.LayerTableId, OpenMode.ForWrite);
            if (!lt.Has(layerName))
                return;

            LayerTableRecord ltr = (LayerTableRecord)trans.GetObject(lt[layerName], OpenMode.ForWrite);
            ltr.IsOff = !visible;
            ShowHideBlockByLayerCore(db, trans, layerName, visible);
        }

        /// <summary>
        /// 按图层名显隐图层中的实体（与调用方共享事务）。
        /// </summary>
        private static void ShowHideBlockByLayerCore(Database db, Transaction trans, string layerName, bool visible)
        {
            LayerTable lt = (LayerTable)trans.GetObject(db.LayerTableId, OpenMode.ForRead);
            if (!lt.Has(layerName))
                return;

            BlockTableRecord btr = (BlockTableRecord)trans.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
            foreach (ObjectId objId in btr)
            {
                Entity ent = trans.GetObject(objId, OpenMode.ForWrite) as Entity;
                if (ent != null && ent.Layer.Equals(layerName))
                {
                    ent.Visible = visible;
                }
            }
        }

        /// <summary>
        /// 切换图层显隐状态（反转当前状态，并同步显隐图层中的实体）。
        /// </summary>
        /// <param name="layerName">图层名称</param>
        public static void ShowHideLayer(string layerName)
        {
            if (string.IsNullOrWhiteSpace(layerName))
                return;
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null)
                return;
            Database db = doc.Database;

            CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                LayerTable lt = (LayerTable)trans.GetObject(db.LayerTableId, OpenMode.ForRead);
                if (lt.Has(layerName))
                {
                    LayerTableRecord ltr = (LayerTableRecord)trans.GetObject(lt[layerName], OpenMode.ForRead);
                    bool visible = !ltr.IsOff;
                    ShowHideLayerCore(db, trans, layerName, visible);
                }
            });
        }

        /// <summary>
        /// 设置图层显隐状态，并同步显隐图层中的实体。
        /// </summary>
        /// <param name="layerName">图层名称</param>
        /// <param name="visible">true 显示，false 隐藏</param>
        public static void ShowHideLayer(string layerName, bool visible)
        {
            if (string.IsNullOrWhiteSpace(layerName))
                return;
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null)
                return;
            Database db = doc.Database;

            CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                ShowHideLayerCore(db, trans, layerName, visible);
            });
        }

        /// <summary>
        /// 批量设置图层的显隐状态。
        /// </summary>
        /// <param name="layerNames">图层名称集合</param>
        /// <param name="visible">true 显示，false 隐藏</param>
        public static void ShowHideLayer(List<string> layerNames, bool visible)
        {
            if (layerNames == null || layerNames.Count == 0)
                return;
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null)
                return;
            Database db = doc.Database;

            CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                LayerTable lt = (LayerTable)trans.GetObject(db.LayerTableId, OpenMode.ForWrite);
                foreach (string layerName in layerNames)
                {
                    if (lt.Has(layerName))
                    {
                        LayerTableRecord ltr = (LayerTableRecord)trans.GetObject(lt[layerName], OpenMode.ForWrite);
                        ltr.IsOff = !visible;
                        // ★ 与单图层路径 ShowHideLayer(string) 保持一致：同步实体 Visible，
                        // 否则批量隐藏后图层 IsOff=true 但块参照实体仍 Visible=true。
                        ShowHideBlockByLayerCore(db, trans, layerName, visible);
                    }
                }
            });
        }

        /// <summary>
        /// 按图层名显隐图层中的实体。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="layerName">图层名称</param>
        /// <param name="visible">true 显示，false 隐藏</param>
        public static void ShowHideBlockByLayerByName(Database db, string layerName, bool visible)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (string.IsNullOrWhiteSpace(layerName))
                return;

            CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                ShowHideBlockByLayerCore(db, trans, layerName, visible);
            });
        }

        /// <summary>
        /// 按 ObjectId 集合显隐实体。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="ids">实体 ObjectId 集合</param>
        /// <param name="showBlock">true 显示，false 隐藏</param>
        public static void ShowHideBlockByObjectIds(Database db, IEnumerable<ObjectId> ids, bool showBlock)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (ids == null)
                return;

            CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                foreach (ObjectId id in ids)
                {
                    if (id == ObjectId.Null || !id.IsValid || id.IsErased)
                        continue;
                    Entity ent = trans.GetObject(id, OpenMode.ForWrite) as Entity;
                    if (ent != null)
                    {
                        ent.Visible = showBlock;
                    }
                }
            });
        }

        /// <summary>
        /// 返回指定图层中的实体 ObjectId 集合（当前空间）。
        /// 返回 ObjectId 而非 Entity，避免返回事务结束后失效的对象。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="layerName">图层名称</param>
        /// <returns>图层中的实体 ObjectId 集合</returns>
        public static List<ObjectId> GetEntityListFromLayer(Database db, string layerName)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (string.IsNullOrWhiteSpace(layerName))
                return new List<ObjectId>();

            return CadTransaction.Read(db, trans =>
            {
                List<ObjectId> ids = new List<ObjectId>();
                LayerTable lt = (LayerTable)trans.GetObject(db.LayerTableId, OpenMode.ForRead);
                if (!lt.Has(layerName))
                    return ids;

                BlockTableRecord btr = (BlockTableRecord)trans.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
                foreach (ObjectId objId in btr)
                {
                    Entity ent = trans.GetObject(objId, OpenMode.ForRead) as Entity;
                    if (ent != null && ent.Layer == layerName)
                    {
                        ids.Add(objId);
                    }
                }
                return ids;
            });
        }

        /// <summary>
        /// 返回多个指定图层中的实体 ObjectId（按图层分组，当前空间）。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="layerNames">图层名称集合</param>
        /// <returns>图层名 → 实体 ObjectId 集合</returns>
        public static Dictionary<string, List<ObjectId>> GetEntityListFromLayerList(Database db, List<string> layerNames)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (layerNames == null)
                return new Dictionary<string, List<ObjectId>>();

            return CadTransaction.Read(db, trans =>
            {
                Dictionary<string, List<ObjectId>> result = new Dictionary<string, List<ObjectId>>();
                BlockTableRecord btr = (BlockTableRecord)trans.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
                foreach (ObjectId objId in btr)
                {
                    Entity ent = trans.GetObject(objId, OpenMode.ForRead) as Entity;
                    if (ent != null && layerNames.Contains(ent.Layer))
                    {
                        if (!result.ContainsKey(ent.Layer))
                        {
                            result[ent.Layer] = new List<ObjectId>();
                        }
                        result[ent.Layer].Add(objId);
                    }
                }
                return result;
            });
        }

        /// <summary>
        /// 删除指定图层中的所有实体。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="layerName">图层名称</param>
        /// <returns>删除的实体数量</returns>
        public static int ClearByLayerName(Database db, string layerName)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (string.IsNullOrWhiteSpace(layerName))
                return 0;

            List<ObjectId> ids = GetEntityListFromLayer(db, layerName);
            return DeleteEntities(db, ids);
        }

        /// <summary>
        /// 删除多个指定图层中的所有实体。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="layerNames">图层名称集合</param>
        /// <returns>删除的实体数量</returns>
        public static int ClearByLayerName(Database db, List<string> layerNames)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (layerNames == null || layerNames.Count == 0)
                return 0;

            int total = 0;
            foreach (string layerName in layerNames)
            {
                total += ClearByLayerName(db, layerName);
            }
            return total;
        }

        /// <summary>
        /// 删除指定图层中的所有实体（基于活动文档）。
        /// </summary>
        /// <param name="layerName">图层名称</param>
        /// <returns>删除的实体数量</returns>
        public static int HandleEntitiesFromLayerDelete(string layerName)
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null)
                return 0;
            return ClearByLayerName(doc.Database, layerName);
        }

        #endregion

        #region 图层补充（对应老 BaseTool 图层/改名/锁定 剩余方法）

        /// <summary>
        /// 切换图层开/关状态（基于活动文档）。
        /// </summary>
        /// <param name="layerName">图层名称</param>
        public static void CloseOpenLayer(string layerName)
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null)
                return;
            CloseOpenLayer(doc.Database, layerName);
        }

        /// <summary>
        /// 修改实体所在图层。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="entId">实体 ObjectId</param>
        /// <param name="layerName">目标图层</param>
        public static void ChangeLayerName(Database db, ObjectId entId, string layerName)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                if (entId == ObjectId.Null || !entId.IsValid || entId.IsErased)
                    return;
                Entity ent = trans.GetObject(entId, OpenMode.ForWrite) as Entity;
                if (ent != null)
                {
                    ent.Layer = layerName;
                }
            });
        }

        /// <summary>
        /// 修改实体所在图层（未加入数据库直接改；已加入则按 ObjectId 修改）。
        /// </summary>
        /// <param name="ent">实体</param>
        /// <param name="layerName">目标图层</param>
        public static void ChangeLayerName(Entity ent, string layerName)
        {
            if (ent == null)
                return;
            if (ent.IsNewObject)
            {
                ent.Layer = layerName;
            }
            else
            {
                ChangeLayerName(ent.Database, ent.ObjectId, layerName);
            }
        }

        /// <summary>
        /// 批量修改实体所在图层。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="entIdList">实体 ObjectId 集合</param>
        /// <param name="layerName">目标图层</param>
        public static void ChangeLayerName(Database db, IEnumerable<ObjectId> entIdList, string layerName)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (entIdList == null)
                return;
            CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                foreach (ObjectId id in entIdList)
                {
                    if (id == ObjectId.Null || !id.IsValid || id.IsErased)
                        continue;
                    Entity ent = trans.GetObject(id, OpenMode.ForWrite) as Entity;
                    if (ent != null)
                    {
                        ent.Layer = layerName;
                    }
                }
            });
        }

        /// <summary>
        /// 批量修改实体所在图层（自动建图层）。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="ids">实体 ObjectId 集合</param>
        /// <param name="layerName">目标图层</param>
        public static void ChangeEntityLayerName(Database db, IEnumerable<ObjectId> ids, string layerName)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (ids == null || string.IsNullOrWhiteSpace(layerName))
                return;
            AddLayer(db, layerName);
            ChangeLayerName(db, ids, layerName);
        }

        /// <summary>
        /// 修改实体所在图层，并收集多段线的起终点到 tuples（供调用方记录）。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="entId">实体 ObjectId</param>
        /// <param name="layerName">目标图层</param>
        /// <param name="tuples">多段线起终点收集列表</param>
        public static void ChangeLayerName(Database db, ObjectId entId, string layerName, List<(Point3d, Point3d)> tuples)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                if (entId == ObjectId.Null || !entId.IsValid || entId.IsErased)
                    return;
                Entity ent = trans.GetObject(entId, OpenMode.ForWrite) as Entity;
                if (ent == null)
                    return;
                if (ent is Polyline line && tuples != null)
                {
                    tuples.Add((line.StartPoint, line.EndPoint));
                }
                ent.Layer = layerName;
            });
        }

        /// <summary>
        /// 根据图层生成选择集过滤条件（单图层）。
        /// </summary>
        /// <param name="layerName">图层名称</param>
        /// <returns>过滤条件</returns>
        public static TypedValue[] GetTvsByLayerName(string layerName)
        {
            return new TypedValue[]
            {
                new TypedValue((int)DxfCode.LayerName, layerName)
            };
        }

        /// <summary>
        /// 根据图层生成选择集过滤条件（多图层 OR）。
        /// </summary>
        /// <param name="layerNames">图层名称集合</param>
        /// <returns>过滤条件</returns>
        public static List<TypedValue> GetTvsByLayerName(List<string> layerNames)
        {
            List<TypedValue> returnValue = new List<TypedValue>
            {
                new TypedValue((int)DxfCode.Operator, "<OR")
            };
            if (layerNames != null)
            {
                for (int i = 0; i < layerNames.Count; i++)
                {
                    returnValue.Add(new TypedValue((int)DxfCode.LayerName, layerNames[i]));
                }
            }
            returnValue.Add(new TypedValue((int)DxfCode.Operator, "OR>"));
            return returnValue;
        }

        /// <summary>
        /// 返回指定图层中第一个实体的 ObjectId。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="layerName">图层名称</param>
        /// <returns>实体 ObjectId；无匹配时返回 ObjectId.Null</returns>
        public static ObjectId GetEntityFromLayer(Database db, string layerName)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (string.IsNullOrWhiteSpace(layerName))
                return ObjectId.Null;

            return CadTransaction.Read(db, trans =>
            {
                ObjectId result = ObjectId.Null;
                LayerTable layertable = trans.GetObject(db.LayerTableId, OpenMode.ForRead) as LayerTable;
                if (layertable == null || !layertable.Has(layerName))
                    return result;

                BlockTableRecord blocktableRecord = trans.GetObject(db.CurrentSpaceId, OpenMode.ForRead) as BlockTableRecord;
                foreach (ObjectId objId in blocktableRecord)
                {
                    Entity ent = trans.GetObject(objId, OpenMode.ForRead) as Entity;
                    if (ent != null && ent.Layer == layerName)
                    {
                        result = objId;
                        // ★ 注释承诺返回"第一个"实体，找到后立即退出（原实现无 break，返回最后一个）。
                        break;
                    }
                }
                return result;
            });
        }

        /// <summary>
        /// 返回当前模型空间中指定图层上的所有多段线。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="layerName">图层名称</param>
        /// <param name="isForWrite">是否以写方式打开</param>
        /// <returns>多段线集合</returns>
        public static List<Polyline> GetLayerAllPolyLine(Database db, string layerName, bool isForWrite = false)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (string.IsNullOrWhiteSpace(layerName))
                return new List<Polyline>();

            return CadTransaction.Read(db, trans =>
            {
                List<Polyline> list = new List<Polyline>();
                LayerTable lt = trans.GetObject(db.LayerTableId, OpenMode.ForRead) as LayerTable;
                if (lt == null || !lt.Has(layerName))
                    return list;

                BlockTableRecord btr = trans.GetObject(db.CurrentSpaceId, OpenMode.ForRead) as BlockTableRecord;
                foreach (ObjectId id in btr)
                {
                    Polyline pl = trans.GetObject(id, isForWrite ? OpenMode.ForWrite : OpenMode.ForRead) as Polyline;
                    if (pl != null && pl.Layer == layerName)
                    {
                        list.Add(pl);
                    }
                }
                return list;
            });
        }

        /// <summary>
        /// 返回当前模型空间中指定图层上的所有实体 ObjectId。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="layerName">图层名称</param>
        /// <returns>实体 ObjectId 集合</returns>
        public static List<ObjectId> GetLayerAllObjectId(Database db, string layerName)
        {
            return GetEntityListFromLayer(db, layerName);
        }

        /// <summary>
        /// 返回当前模型空间中多个指定图层上的所有实体 ObjectId。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="layerNames">图层名称集合</param>
        /// <returns>实体 ObjectId 集合</returns>
        public static List<ObjectId> GetLayerAllObjectId(Database db, List<string> layerNames)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (layerNames == null || layerNames.Count == 0)
                return new List<ObjectId>();

            return CadTransaction.Read(db, trans =>
            {
                List<ObjectId> list = new List<ObjectId>();
                BlockTableRecord btr = trans.GetObject(db.CurrentSpaceId, OpenMode.ForRead) as BlockTableRecord;
                foreach (ObjectId id in btr)
                {
                    Entity ent = trans.GetObject(id, OpenMode.ForRead) as Entity;
                    if (ent != null && layerNames.Contains(ent.Layer))
                    {
                        list.Add(id);
                    }
                }
                return list;
            });
        }

        /// <summary>
        /// 返回当前模型空间中指定图层上的指定类型实体。
        /// </summary>
        /// <typeparam name="T">实体类型</typeparam>
        /// <param name="db">数据库</param>
        /// <param name="layerNames">图层名称集合</param>
        /// <param name="isForWrite">是否以写方式打开</param>
        /// <returns>实体集合</returns>
        public static List<T> GetLayerSpecificEntity<T>(Database db, List<string> layerNames, bool isForWrite = false) where T : Entity
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (layerNames == null || layerNames.Count == 0)
                return new List<T>();

            return CadTransaction.Read(db, trans =>
            {
                List<T> result = new List<T>();
                BlockTableRecord btr = trans.GetObject(db.CurrentSpaceId, OpenMode.ForRead) as BlockTableRecord;
                foreach (ObjectId id in btr)
                {
                    Entity entity = trans.GetObject(id, isForWrite ? OpenMode.ForWrite : OpenMode.ForRead) as Entity;
                    if (entity != null && layerNames.Contains(entity.Layer) && entity is T typed)
                    {
                        result.Add(typed);
                    }
                }
                return result;
            });
        }

        /// <summary>
        /// 解锁指定图层。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="layerName">图层名称</param>
        public static void UnLockLayer(Database db, string layerName)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (string.IsNullOrWhiteSpace(layerName))
                return;
            CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                LayerTable lt = trans.GetObject(db.LayerTableId, OpenMode.ForRead) as LayerTable;
                if (lt == null || !lt.Has(layerName))
                    return;
                LayerTableRecord ltr = trans.GetObject(lt[layerName], OpenMode.ForWrite) as LayerTableRecord;
                if (ltr != null && ltr.IsLocked)
                {
                    ltr.IsLocked = false;
                }
            });
        }

        /// <summary>
        /// 锁定指定图层。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="layerName">图层名称</param>
        public static void LockLayer(Database db, string layerName)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (string.IsNullOrWhiteSpace(layerName))
                return;
            CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                LayerTable lt = trans.GetObject(db.LayerTableId, OpenMode.ForRead) as LayerTable;
                if (lt == null || !lt.Has(layerName))
                    return;
                LayerTableRecord ltr = trans.GetObject(lt[layerName], OpenMode.ForWrite) as LayerTableRecord;
                if (ltr != null && !ltr.IsLocked)
                {
                    ltr.IsLocked = true;
                }
            });
        }

        /// <summary>
        /// 判断当前模型空间是否空白（无实体）。
        /// </summary>
        /// <returns>true 表示空白</returns>
        public static bool IsDrawingBlank()
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null)
                return true;
            Database db = doc.Database;

            return CadTransaction.Read(db, trans =>
            {
                BlockTable bt = trans.GetObject(db.BlockTableId, OpenMode.ForRead) as BlockTable;
                BlockTableRecord btr = trans.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead) as BlockTableRecord;
                int count = 0;
                foreach (ObjectId id in btr)
                {
                    count++;
                    if (count > 0)
                    {
                        break;
                    }
                }
                return count == 0;
            });
        }

        /// <summary>
        /// 按 ObjectId 集合删除实体（等价 DeleteEntities）。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="entIds">实体 ObjectId 集合</param>
        /// <returns>删除的实体数量</returns>
        public static int EraseEntity(Database db, IEnumerable<ObjectId> entIds)
        {
            return DeleteEntities(db, entIds);
        }

        #endregion

        #region 图层补充（第⑤批移植）

        /// <summary>读取外部 DWG 文件的图层（遍历占位，供扩展）。</summary>
        /// <param name="fileName">CAD 文件名称</param>
        public static void GetLayer(string fileName)
        {
            if (string.IsNullOrWhiteSpace(fileName) || !System.IO.File.Exists(fileName))
                return;
            Database db = new Database(false, true);
            try
            {
                db.ReadDwgFile(fileName, System.IO.FileShare.Read, true, null);
                using (Transaction trans = db.TransactionManager.StartTransaction())
                {
                    LayerTable layertable = (LayerTable)trans.GetObject(db.LayerTableId, OpenMode.ForRead);
                    foreach (ObjectId layerId in layertable)
                    {
                        LayerTableRecord layertableRecord = trans.GetObject(layerId, OpenMode.ForRead, false) as LayerTableRecord;
                        if (layertableRecord != null)
                        {
                            // 对图层进行操作（预留）
                        }
                    }
                    trans.Commit();
                }
            }
            finally
            {
                db.Dispose();
            }
        }

        /// <summary>遍历指定图层上的实体（占位，供扩展）。</summary>
        /// <param name="db">数据库</param>
        /// <param name="layerName">图层名</param>
        public static void HandleEntitiesFromLayer(Database db, string layerName)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));

            CadTransaction.Read<object>(db, trans =>
            {
                LayerTable layertable = (LayerTable)trans.GetObject(db.LayerTableId, OpenMode.ForRead);
                if (!layertable.Has(layerName))
                    return null;
                BlockTableRecord blocktableRecord = (BlockTableRecord)trans.GetObject(db.CurrentSpaceId, OpenMode.ForRead);
                foreach (ObjectId objId in blocktableRecord)
                {
                    Entity ent = trans.GetObject(objId, OpenMode.ForRead, false) as Entity;
                    if (ent != null && ent.Layer == layerName)
                    {
                        // 对图层实体进行操作（预留）
                    }
                }
                return null;
            });
        }

        #endregion
    }
}
