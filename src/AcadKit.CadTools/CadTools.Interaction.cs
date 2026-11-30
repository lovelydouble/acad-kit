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
    /// 交互操作：选择 / 聚焦 / 缩放 / 发送命令。交互依赖 Editor，统一经 CadTransaction.RunInteractive 强制加锁。
    /// 对应老 BaseTool region：用户交互、聚焦、选择/缩放相关方法。
    /// </summary>
    /// <remarks>
    /// 相对老实现的隐患修复：
    /// 1) ZoomEntitySynchronously 原依赖 COM GetAcadDocument() + 模块耦合 ElasticLogger，改为 Editor.SetCurrentView 实现同步缩放；
    /// 2) HighlightEntity 原依赖模块扩展 UsingTransactionLock，改为 CadTransaction.RunInteractive；
    /// 3) GetSelectionByUCS 原内部嵌套事务且隐式 GetObject，改为单事务内处理；
    /// 4) SendEsc 移除模块耦合 ElasticLogger；
    /// 5) 增加 doc / editor / 集合 等有效性守卫。
    /// </remarks>
    public static partial class CadTools
    {
        #region 选择（GetSelection / GetEntities 系列）

        /// <summary>
        /// 获取用户选择的实体（只读打开）。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <returns>用户选择的实体</returns>
        public static List<Entity> GetSelection(this Database db)
        {
            return GetSelection(db, OpenMode.ForRead, false);
        }

        /// <summary>
        /// 获取用户选择的实体。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="mode">实体打开方式</param>
        /// <param name="openErased">是否打开已删除的实体</param>
        /// <param name="msg">框选提示信息</param>
        /// <returns>用户选择的实体</returns>
        public static List<Entity> GetSelection(this Database db, OpenMode mode, bool openErased, string msg = "选择对象")
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            Document doc = CadTransaction.DocumentOf(db);
            if (doc == null)
                return new List<Entity>();

            return CadTransaction.RunInteractive(doc, trans =>
            {
                List<Entity> ents = new List<Entity>();
                Editor ed = doc.Editor;

                PromptSelectionOptions options = new PromptSelectionOptions { MessageForAdding = msg };
                PromptSelectionResult entSelected = ed.GetSelection(options);
                if (entSelected.Status == PromptStatus.OK)
                {
                    foreach (ObjectId id in entSelected.Value.GetObjectIds())
                    {
                        Entity ent = (Entity)trans.GetObject(id, mode, openErased);
                        ents.Add(ent);
                    }
                }
                return ents;
            });
        }

        /// <summary>
        /// 获取用户选择的实体（基于活动文档）。
        /// </summary>
        /// <param name="mode">实体打开方式</param>
        /// <param name="openErased">是否打开已删除的实体</param>
        /// <param name="msg">框选提示信息</param>
        /// <returns>用户选择的实体</returns>
        public static List<Entity> GetSelection(OpenMode mode, bool openErased, string msg = "选择对象")
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null)
                return new List<Entity>();
            return GetSelection(doc.Database, mode, openErased, msg);
        }

        /// <summary>
        /// 获取用户选择的实体（写模式，基于活动文档）。
        /// </summary>
        /// <param name="msg">框选提示信息</param>
        /// <returns>用户选择的实体</returns>
        public static List<Entity> GetSelection(string msg = "选择对象")
        {
            return GetSelection(OpenMode.ForWrite, false, msg);
        }

        /// <summary>
        /// 获取用户选择的实体并转换为 UCS 坐标（写模式）。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <returns>用户选择的实体（已转 UCS）</returns>
        public static List<Entity> GetSelectionByUCS(this Database db)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            Document doc = CadTransaction.DocumentOf(db);
            if (doc == null)
                return new List<Entity>();

            return CadTransaction.RunInteractive(doc, trans =>
            {
                List<Entity> entityList = GetSelectionCore(doc, trans, OpenMode.ForWrite, false);
                foreach (Entity ents in entityList)
                {
                    if (ents != null && !ents.IsErased)
                    {
                        ents.TransformBy(doc.Editor.CurrentUserCoordinateSystem.Inverse());
                    }
                }
                return entityList;
            });
        }

        /// <summary>
        /// 获取用户选择的实体（基于活动文档）。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="msg">框选提示信息</param>
        /// <returns>用户选择的实体</returns>
        public static List<Entity> GetSelectionByWCS(this Database db, string msg = "选择对象")
        {
            return GetSelection(db, OpenMode.ForWrite, false, msg);
        }

        /// <summary>选择核心逻辑（交互，单事务内）。</summary>
        private static List<Entity> GetSelectionCore(Document doc, Transaction trans, OpenMode mode, bool openErased)
        {
            List<Entity> ents = new List<Entity>();
            Editor ed = doc.Editor;
            PromptSelectionOptions options = new PromptSelectionOptions { MessageForAdding = "选择对象" };
            PromptSelectionResult entSelected = ed.GetSelection(options);
            if (entSelected.Status == PromptStatus.OK)
            {
                foreach (ObjectId id in entSelected.Value.GetObjectIds())
                {
                    Entity ent = (Entity)trans.GetObject(id, mode, openErased);
                    ents.Add(ent);
                }
            }
            return ents;
        }

        /// <summary>
        /// 获取点。
        /// </summary>
        /// <param name="ed">命令行</param>
        /// <param name="promptStr">提示信息</param>
        /// <returns>点选择结果</returns>
        public static PromptPointResult GetPoint2(this Editor ed, string promptStr)
        {
            if (ed == null)
                return null;
            PromptPointOptions ppo = new PromptPointOptions(promptStr) { AllowNone = true };
            return ed.GetPoint(ppo);
        }

        /// <summary>
        /// 获取点或关键字。
        /// </summary>
        /// <param name="ed">命令行</param>
        /// <param name="promptStr">提示显示</param>
        /// <param name="pointBase">基准点</param>
        /// <param name="keyWord">关键字</param>
        /// <returns>点选择结果</returns>
        public static PromptPointResult GetPoint(this Editor ed, string promptStr, Point3d pointBase, params string[] keyWord)
        {
            if (ed == null)
                return null;
            PromptPointOptions ppo = new PromptPointOptions(promptStr) { AllowNone = true };
            if (keyWord != null)
            {
                for (int i = 0; i < keyWord.Length; i++)
                {
                    ppo.Keywords.Add(keyWord[i]);
                }
            }
            ppo.AppendKeywordsToMessage = false;
            ppo.BasePoint = pointBase;
            ppo.UseBasePoint = true;
            ppo.UseDashedLine = false;
            return ed.GetPoint(ppo);
        }

        /// <summary>
        /// 从选择结果中提取实体列表。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="selResult">选择结果</param>
        /// <returns>实体列表</returns>
        public static List<Entity> GetEntityByPromptSelectionResult(this Database db, PromptSelectionResult selResult)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (selResult == null || selResult.Status != PromptStatus.OK)
                return new List<Entity>();

            return CadTransaction.Read(db, trans =>
            {
                List<Entity> ents = new List<Entity>();
                foreach (ObjectId id in selResult.Value.GetObjectIds())
                {
                    Entity ent = trans.GetObject(id, OpenMode.ForRead, false) as Entity;
                    if (ent != null)
                    {
                        ents.Add(ent);
                    }
                }
                return ents;
            });
        }

        /// <summary>
        /// 获取选择集（支持 GetSelection / SelectAll / CrossingPolygon / Fence / WindowPolygon / Window）。
        /// </summary>
        /// <param name="ed">编辑器</param>
        /// <param name="selectStr">选择方式关键字</param>
        /// <param name="point3dCollection">选择点集合</param>
        /// <param name="typedValue">过滤参数</param>
        /// <returns>选择集；无效时返回 null</returns>
        public static SelectionSet SelectSsGet(this Editor ed, string selectStr, Point3dCollection point3dCollection, TypedValue[] typedValue)
        {
            if (ed == null)
                return null;
            if (point3dCollection == null || point3dCollection.Count == 0)
                return null;

            SelectionFilter selfilter = null;
            if (typedValue != null)
            {
                selfilter = new SelectionFilter(typedValue);
            }

            PromptSelectionResult psr;
            switch (selectStr)
            {
                case "GetSelection":
                    psr = ed.GetSelection(selfilter);
                    break;
                case "SelectAll":
                    psr = ed.SelectAll(selfilter);
                    break;
                case "SelectCrossingPolygon":
                    psr = ed.SelectCrossingPolygon(point3dCollection, selfilter);
                    break;
                case "SelectFence":
                    psr = ed.SelectFence(point3dCollection, selfilter);
                    break;
                case "SelectWindowPolygon":
                    psr = ed.SelectWindowPolygon(point3dCollection, selfilter);
                    break;
                case "SelectCrossingWindow":
                case "SelectWindow":
                    // 窗选必须恰好提供两个对角点；只有 1 个点时原实现索引越界。
                    if (point3dCollection.Count < 2)
                        return null;
                    psr = ed.SelectCrossingWindow(point3dCollection[0], point3dCollection[1], selfilter);
                    break;
                default:
                    return null;
            }

            if (psr.Status == PromptStatus.OK)
            {
                ed.WriteMessage("Number of objects selected: " + psr.Value.Count.ToString() + "\n");
                return psr.Value;
            }
            ed.WriteMessage("Number of objects selected 0 \n");
            return null;
        }

        /// <summary>
        /// 获取选择集内的所有实体。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="sSet">选择集</param>
        /// <param name="openModel">打开方式</param>
        /// <returns>实体列表</returns>
        public static List<Entity> GetEntities(this Database db, SelectionSet sSet, OpenMode openModel = OpenMode.ForRead)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (sSet == null)
                return new List<Entity>();

            return CadTransaction.Read(db, trans =>
            {
                List<Entity> retList = new List<Entity>();
                foreach (SelectedObject selObj in sSet)
                {
                    if (selObj != null)
                    {
                        Entity entity = trans.GetObject(selObj.ObjectId, openModel) as Entity;
                        if (entity != null)
                        {
                            retList.Add(entity);
                        }
                    }
                }
                return retList;
            });
        }

        #endregion

        #region 聚焦与缩放（对应老 BaseTool「聚焦」）

        /// <summary>聚焦缩放的默认比例系数（两个 ZoomEntity 重载共用，避免默认值不一致）</summary>
        private const decimal DefaultZoomScaleFactor = 30000;

        /// <summary>
        /// 聚焦指定位置（异步发送 zoom 命令）。
        /// </summary>
        /// <param name="zoomCenter">聚焦中心点</param>
        /// <param name="scaleFactor">比例系数</param>
        public static void ZoomEntity(Point3d zoomCenter, decimal scaleFactor = DefaultZoomScaleFactor)
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null)
                return;
            string zoomCenterStr = zoomCenter.X + "," + zoomCenter.Y;
            CadTransaction.RunInteractive(doc, trans =>
            {
                doc.SendStringToExecute("zoom\nc\n" + zoomCenterStr + "\n" + scaleFactor.ToString("####") + "\n", true, false, true);
            });
        }

        /// <summary>
        /// 聚焦指定位置（坐标字符串形式）。
        /// </summary>
        /// <param name="zoomCenterStr">聚焦中心点坐标字符串</param>
        /// <param name="scaleFactor">比例系数</param>
        public static void ZoomEntity(string zoomCenterStr, decimal scaleFactor = DefaultZoomScaleFactor)
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null)
                return;
            CadTransaction.RunInteractive(doc, trans =>
            {
                doc.SendStringToExecute("zoom\nc\n" + zoomCenterStr + "\n" + scaleFactor.ToString("####") + "\n", true, false, true);
            });
        }

        /// <summary>
        /// 同步聚焦指定位置（直接设置当前视图，不依赖 COM）。
        /// </summary>
        /// <param name="zoomCenter">聚焦中心点</param>
        /// <param name="scaleFactor">视图高度/宽度（约为缩放比例）</param>
        public static void ZoomEntitySynchronously(Point3d zoomCenter, decimal scaleFactor = 30000)
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null)
                return;
            Editor ed = doc.Editor;
            ViewTableRecord view = ed.GetCurrentView();
            view.CenterPoint = new Point2d(zoomCenter.X, zoomCenter.Y);
            view.Height = (double)scaleFactor;
            view.Width = (double)scaleFactor;
            ed.SetCurrentView(view);
        }

        /// <summary>
        /// 根据实体 ObjectId 定位并高亮（聚焦到实体范围并设置隐含选择）。
        /// </summary>
        /// <param name="entId">实体 ObjectId</param>
        /// <param name="zoomFactor">缩放系数</param>
        public static void HighlightEntity(ObjectId entId, double zoomFactor)
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null)
                return;

            CadTransaction.RunInteractive(doc, trans =>
            {
                Entity ent = trans.GetObject(entId, OpenMode.ForRead) as Entity;
                if (ent == null)
                    return;

                doc.Window.Focus();
                Extents3d ext = ent.GeometricExtents;
                ext.TransformBy(doc.Editor.CurrentUserCoordinateSystem.Inverse());
                Point3d center = new Point3d((ext.MaxPoint.X + ext.MinPoint.X) / 2, (ext.MaxPoint.Y + ext.MinPoint.Y) / 2, 0);
                double maxX = ext.MaxPoint.X - ext.MinPoint.X;
                double maxY = ext.MaxPoint.Y - ext.MinPoint.Y;
                double maxValue = maxX > maxY ? maxX : maxY;
                ZoomEntitySynchronously(center, (decimal)(maxValue * zoomFactor));

                if (entId != ObjectId.Null)
                {
                    doc.Editor.SetImpliedSelection(new ObjectId[] { entId });
                }
            });
        }

        /// <summary>
        /// 窗口缩放视图（发送命令方式）。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="center">视图中心</param>
        /// <param name="pt1">窗口点1</param>
        /// <param name="pt2">窗口点2</param>
        public static void ZoomWindow(this Database db, Point3d center, Point3d pt1, Point3d pt2)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            Document doc = CadTransaction.DocumentOf(db);
            if (doc == null)
                return;

            using (Line line = new Line(pt1, pt2))
            {
                Extents3d extents = new Extents3d(line.GeometricExtents.MinPoint, line.GeometricExtents.MaxPoint);
                Point2d minPt = new Point2d(extents.MinPoint.X, extents.MinPoint.Y);
                Point2d maxPt = new Point2d(extents.MaxPoint.X, extents.MaxPoint.Y);
                int height = (int)Math.Round(maxPt.Y - minPt.Y) * 2;
                string sCmd = "._zoom _c " + center.X + "," + center.Y + " " + height / 2;
                SendStringToExecute(sCmd + "\n");
                // ★ sCmd 末尾是数字，必须补空格分隔 "_e"，否则被解析为单一 token。
                SendStringToExecute(sCmd + " _e\n", false);
            }
        }

        /// <summary>
        /// 窗口缩放视图（直接设置当前视图）。
        /// </summary>
        /// <param name="ed">编辑器</param>
        /// <param name="pt1">窗口点1</param>
        /// <param name="pt2">窗口点2</param>
        public static void ZoomWindow(this Editor ed, Point3d pt1, Point3d pt2)
        {
            if (ed == null)
                return;
            using (Line line = new Line(pt1, pt2))
            {
                Extents3d extents = new Extents3d(line.GeometricExtents.MinPoint, line.GeometricExtents.MaxPoint);
                Point2d minPt = new Point2d(extents.MinPoint.X, extents.MinPoint.Y);
                Point2d maxPt = new Point2d(extents.MaxPoint.X, extents.MaxPoint.Y);
                ViewTableRecord view = ed.GetCurrentView();
                view.CenterPoint = minPt + (maxPt - minPt) / 2;
                view.Height = maxPt.Y - minPt.Y;
                view.Width = maxPt.X - minPt.X;
                ed.SetCurrentView(view);
            }
        }

        /// <summary>
        /// 发送执行 CAD 命令。
        /// </summary>
        /// <param name="cmdExecute">命令内容</param>
        /// <param name="active">是否激活</param>
        public static void SendStringToExecute(string cmdExecute, bool active = true)
        {
            Document currDoc = Application.DocumentManager.MdiActiveDocument;
            if (currDoc == null)
                return;
            CadTransaction.RunInteractive(currDoc, trans =>
            {
                currDoc.SendStringToExecute(cmdExecute + "\n", true, false, true);
            });
        }

        /// <summary>
        /// 发送 ESC 命令取消当前命令。
        /// </summary>
        public static void SendEsc()
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null)
                return;
            Editor ed = doc.Editor;
            try
            {
                ed.Command("ESC");
            }
            catch (System.Exception)
            {
                // 忽略取消命令的异常
            }
        }

        /// <summary>
        /// 选中指定对象。
        /// </summary>
        /// <param name="ids">对象 ObjectId 数组</param>
        public static void SelectObjectsById(ObjectId[] ids)
        {
            if (ids == null || ids.Length == 0)
                return;
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null)
                return;

            CadTransaction.RunInteractive(doc, trans =>
            {
                doc.Editor.SetImpliedSelection(ids);
                doc.Editor.Regen();
            });
        }

        #endregion

        #region 交互补充（第⑤批移植）

        /// <summary>交互式点击获取插入点。</summary>
        /// <param name="ed">编辑器</param>
        /// <returns>点击位置；取消时返回 (0,0,0)</returns>
        public static Point3d Propmpt(Editor ed)
        {
            if (ed == null)
                return new Point3d();
            PromptPointResult ppr = ed.GetPoint("\n请选择插入点:");
            return ppr.Value;
        }

        /// <summary>获取用户点击的位置坐标点。</summary>
        /// <param name="ed">编辑器</param>
        /// <param name="message">提示信息</param>
        /// <returns>选中位置坐标点；取消时返回 (0,0,0)</returns>
        public static Point3d GetPromptPoint(Editor ed, string message = "\n请选取插入点")
        {
            if (ed == null)
                return new Point3d();
            PromptPointResult pt = ed.GetPoint(message);
            return pt.Status == PromptStatus.OK ? pt.Value : new Point3d();
        }

        /// <summary>换行输出。</summary>
        /// <param name="ed">编辑器</param>
        public static void NextLine(Editor ed)
        {
            if (ed != null)
            {
                ed.WriteMessage("\r\n");
            }
        }

        /// <summary>获取用户选择的类型为 T 的实体。</summary>
        /// <typeparam name="T">实体类型</typeparam>
        /// <param name="db">数据库</param>
        /// <returns>实体集合</returns>
        public static List<T> GetSelection<T>(Database db) where T : Entity
        {
            return GetSelection<T>(db, OpenMode.ForRead, false);
        }

        /// <summary>获取用户选择的类型为 T 的实体。</summary>
        /// <typeparam name="T">实体类型</typeparam>
        /// <param name="db">数据库</param>
        /// <param name="mode">实体打开方式</param>
        /// <param name="openErased">是否打开已删除的实体</param>
        /// <returns>实体集合</returns>
        public static List<T> GetSelection<T>(Database db, OpenMode mode, bool openErased) where T : Entity
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            Document doc = CadTransaction.DocumentOf(db);
            if (doc == null)
                return new List<T>();
            Editor ed = doc.Editor;
            string dxfname = Autodesk.AutoCAD.Runtime.RXClass.GetClass(typeof(T)).DxfName;
            List<T> ents = new List<T>();
            TypedValue[] values = { new TypedValue((int)DxfCode.Start, dxfname) };
            SelectionFilter filter = new SelectionFilter(values);
            PromptSelectionResult entSelected = ed.GetSelection(filter);
            if (entSelected.Status == PromptStatus.OK)
            {
                foreach (ObjectId id in entSelected.Value.GetObjectIds())
                {
                    T t = CadTransaction.Read(db, trans => (T)(object)trans.GetObject(id, mode, openErased));
                    if (t != null)
                    {
                        ents.Add(t);
                    }
                }
            }
            return ents;
        }

        /// <summary>获取数据库中类型为 T 的所有实体（选择集全选方式）。</summary>
        /// <typeparam name="T">实体类型</typeparam>
        /// <param name="db">数据库</param>
        /// <param name="mode">实体打开方式</param>
        /// <param name="openErased">是否打开已删除的实体</param>
        /// <returns>实体集合</returns>
        public static List<T> GetEntsInDatabase<T>(Database db, OpenMode mode, bool openErased) where T : Entity
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            Document doc = CadTransaction.DocumentOf(db);
            if (doc == null)
                return new List<T>();
            Editor ed = doc.Editor;
            List<T> ents = new List<T>();
            string dxfname = Autodesk.AutoCAD.Runtime.RXClass.GetClass(typeof(T)).DxfName;
            TypedValue[] values = { new TypedValue((int)DxfCode.Start, dxfname) };
            SelectionFilter filter = new SelectionFilter(values);
            PromptSelectionResult entSelected = ed.SelectAll(filter);
            if (entSelected.Status == PromptStatus.OK)
            {
                foreach (ObjectId id in entSelected.Value.GetObjectIds())
                {
                    T t = CadTransaction.Read(db, trans => (T)(object)trans.GetObject(id, mode, openErased));
                    if (t != null)
                    {
                        ents.Add(t);
                    }
                }
            }
            return ents;
        }

        /// <summary>根据范围获取范围内所有元素（接触元素全选，先缩放定位）。</summary>
        /// <param name="db">数据库</param>
        /// <param name="ptMix">最小值</param>
        /// <param name="ptMax">最大值</param>
        /// <param name="tvs">规则定义</param>
        /// <returns>元素集合</returns>
        public static List<Entity> GetSelectCrossingWindowByPoint(Database db, Point3d ptMix, Point3d ptMax, TypedValue[] tvs = null)
        {
            Document doc = GetSelectDocument(db);
            if (doc == null)
                return new List<Entity>();
            Editor ed = doc.Editor;
            if (tvs == null)
            {
                tvs = new TypedValue[] { };
            }
            ZoomWindow(ed, ptMix, ptMax);
            return GetEntityByPromptSelectionResult(db, ed.SelectCrossingWindow(ptMix, ptMax, new SelectionFilter(tvs)));
        }

        /// <summary>根据范围获取范围内所有元素（接触元素全选，不缩放定位）。</summary>
        /// <param name="db">数据库</param>
        /// <param name="ptMix">最小值</param>
        /// <param name="ptMax">最大值</param>
        /// <param name="tvs">规则定义</param>
        /// <returns>元素集合</returns>
        public static List<Entity> GetSelectCrossingWindowByPointNoZoom(Database db, Point3d ptMix, Point3d ptMax, TypedValue[] tvs = null)
        {
            Document doc = GetSelectDocument(db);
            if (doc == null)
                return new List<Entity>();
            Editor ed = doc.Editor;
            if (tvs == null)
            {
                tvs = new TypedValue[] { };
            }
            return GetEntityByPromptSelectionResult(db, ed.SelectCrossingWindow(ptMix, ptMax, new SelectionFilter(tvs)));
        }

        /// <summary>根据范围获取范围内所有元素（先缩放定位）。</summary>
        /// <param name="db">数据库</param>
        /// <param name="ptMix">最小值</param>
        /// <param name="ptMax">最大值</param>
        /// <param name="tvs">规则定义</param>
        /// <returns>元素集合</returns>
        public static List<Entity> GetSelectWindowByPoint(Database db, Point3d ptMix, Point3d ptMax, TypedValue[] tvs = null)
        {
            Document doc = GetSelectDocument(db);
            if (doc == null)
                return new List<Entity>();
            Editor ed = doc.Editor;
            if (tvs == null)
            {
                tvs = new TypedValue[] { };
            }
            ZoomWindow(ed, ptMix, ptMax);
            return GetEntityByPromptSelectionResult(db, ed.SelectWindow(ptMix, ptMax, new SelectionFilter(tvs)));
        }

        private static Document GetSelectDocument(Database db)
        {
            return CadTransaction.DocumentOf(db) ?? Application.DocumentManager.MdiActiveDocument;
        }

        /// <summary>聚焦并选中块（按句柄集合）。</summary>
        /// <param name="db">数据库</param>
        /// <param name="blockHanldes">块句柄集合</param>
        /// <param name="scaleFactor">缩放比例</param>
        public static void FoucsDevices(Database db, List<long> blockHanldes, decimal scaleFactor)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (blockHanldes == null || blockHanldes.Count == 0)
            {
                return;
            }
            List<ObjectId> objectIds = blockHanldes.Select(x => ToObjectId(db, x)).ToList();
            List<BlockReference> blocks = GetBlockReferencesByIds(db, objectIds);
            FoucsDevices(db, blocks, scaleFactor);
        }

        /// <summary>聚焦并选中块参照。</summary>
        /// <param name="db">数据库</param>
        /// <param name="blocks">块参照集合</param>
        /// <param name="scaleFactor">缩放比例</param>
        public static void FoucsDevices(Database db, List<BlockReference> blocks, decimal scaleFactor = 30000)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (blocks == null || blocks.Count == 0)
            {
                return;
            }
            List<Point3d> allBlockPoints = blocks.Where(x => x != null && !x.ObjectId.IsErased).Select(x => x.Position).ToList();
            List<Point3d> sortPoints = GetSortPoints(allBlockPoints);
            if (sortPoints.Count == 0)
            {
                return;
            }
            Point3d centerPoint = sortPoints[sortPoints.Count / 2];
            ZoomEntitySynchronously(centerPoint, scaleFactor);

            ObjectId[] allObjectIds = blocks.Where(x => x != null).Select(x => x.ObjectId).ToArray();
            SelectObjectsById(allObjectIds);
        }

        #endregion
    }
}
