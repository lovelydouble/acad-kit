using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace AcadKit.CadTools
{
    /// <summary>
    /// 实体操作：Add / Delete / Get / Move / Copy / Rotate / Mirror / Scale / Change*。
    /// 写方法采用两段式：私有 Core 只操作事务，公共入口分"自管锁与事务"与"外部事务"两种。
    /// </summary>
    public static partial class CadTools
    {
        #region 删除对象（对应老 BaseTool region「删除对象（DeleteEntity）」）

        /// <summary>
        /// 在现有事务内删除单个图形对象。不会新开事务，也不会处理文档锁，
        /// 适用于业务代码已开启事务的场景，避免事务嵌套。
        /// </summary>
        /// <param name="trans">当前活动事务（不能为 null）</param>
        /// <param name="objId">图形对象的 ObjectId</param>
        /// <returns>删除成功返回 true；objId 为 Null、无效、已删除或对象不是实体时返回 false</returns>
        /// <exception cref="ArgumentNullException">trans 为 null 时抛出</exception>
        /// <exception cref="Autodesk.AutoCAD.Runtime.Exception">
        /// 对象已被同一事务以写方式打开时抛出（WasOpenForWrite），此时请改用 <see cref="DeleteEntity(Entity)"/> 重载。
        /// </exception>
        public static bool DeleteEntity(Transaction trans, ObjectId objId)
        {
            if (trans == null)
                throw new ArgumentNullException(nameof(trans));

            if (objId == ObjectId.Null || !objId.IsValid || objId.IsErased)
                return false;

            Entity ent = trans.GetObject(objId, OpenMode.ForWrite) as Entity;
            if (ent == null || ent.IsErased)
                return false;

            ent.Erase();
            return true;
        }

        /// <summary>
        /// 在现有事务内批量删除图形对象。不会新开事务，也不会处理文档锁。
        /// </summary>
        /// <param name="trans">当前活动事务（不能为 null）</param>
        /// <param name="objIds">图形对象的 ObjectId 集合</param>
        /// <returns>实际删除成功的数量</returns>
        /// <exception cref="ArgumentNullException">trans 为 null 时抛出</exception>
        public static int DeleteEntities(Transaction trans, IEnumerable<ObjectId> objIds)
        {
            if (trans == null)
                throw new ArgumentNullException(nameof(trans));
            if (objIds == null)
                return 0;

            int count = 0;
            foreach (ObjectId id in objIds)
            {
                if (DeleteEntity(trans, id))
                    count++;
            }
            return count;
        }

        /// <summary>
        /// 删除已打开的实体对象。不重新打开对象，可避免 WasOpenForWrite 冲突，
        /// 适用于调用方已以写方式打开（如"先修改后删除"）的场景。
        /// </summary>
        /// <param name="ent">已打开的实体对象；为 null 或已删除时直接忽略</param>
        public static void DeleteEntity(Entity ent)
        {
            if (ent != null && !ent.IsErased)
                ent.Erase();
        }

        /// <summary>
        /// 删除单个图形对象（自动管理文档锁与事务）。
        /// 若文档已处于锁定状态（如命令执行期间 AutoCAD 已加锁），内部不会重复加锁。
        /// </summary>
        /// <param name="db">数据库（不能为 null）</param>
        /// <param name="objId">图形对象的 ObjectId</param>
        /// <returns>删除成功返回 true；db 为 null、objId 无效/已删除/非实体时返回 false</returns>
        public static bool DeleteEntity(Database db, ObjectId objId)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (objId == ObjectId.Null || !objId.IsValid || objId.IsErased)
                return false;

            return CadTransaction.Run(db, CadTransaction.DocumentOf(db),
                trans => DeleteEntity(trans, objId));
        }

        /// <summary>
        /// 批量删除图形对象（自动管理文档锁与事务）。
        /// </summary>
        /// <param name="db">数据库（不能为 null）</param>
        /// <param name="objIds">图形对象的 ObjectId 集合</param>
        /// <returns>实际删除成功的数量</returns>
        public static int DeleteEntities(Database db, IEnumerable<ObjectId> objIds)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (objIds == null)
                return 0;

            return CadTransaction.Run(db, CadTransaction.DocumentOf(db),
                trans => DeleteEntities(trans, objIds));
        }

        #endregion

        #region 添加对象（对应老 BaseTool region「单个/多个对象写入模型空间（AddEntityToModelSpace）」等）

        /// <summary>添加实体到模型空间的核心逻辑（trans 内执行）。</summary>
        private static ObjectId AddEntityToModelSpaceCore(Database db, Transaction trans, Entity ent)
        {
            BlockTable bt = (BlockTable)trans.GetObject(db.BlockTableId, OpenMode.ForRead);
            BlockTableRecord btr = (BlockTableRecord)trans.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
            ObjectId entId = btr.AppendEntity(ent);
            trans.AddNewlyCreatedDBObject(ent, true);
            return entId;
        }

        /// <summary>
        /// 向模型空间添加单个实体。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="ent">实体</param>
        /// <returns>实体 ObjectId；ent 为 null 时返回 ObjectId.Null</returns>
        public static ObjectId AddEntityToModelSpace(Database db, Entity ent)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (ent == null)
                return ObjectId.Null;

            return CadTransaction.Run(db, CadTransaction.DocumentOf(db),
                trans => AddEntityToModelSpaceCore(db, trans, ent));
        }

        /// <summary>
        /// 在现有事务内向模型空间添加单个实体（不新开事务）。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="trans">当前活动事务</param>
        /// <param name="ent">实体</param>
        /// <returns>实体 ObjectId</returns>
        public static ObjectId AddEntityToModelSpace(Database db, Transaction trans, Entity ent)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (trans == null)
                throw new ArgumentNullException(nameof(trans));
            if (ent == null)
                return ObjectId.Null;

            return AddEntityToModelSpaceCore(db, trans, ent);
        }

        /// <summary>
        /// 向模型空间批量添加实体。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="ents">实体集合</param>
        /// <returns>实体 ObjectId 集合</returns>
        public static List<ObjectId> AddEntityToModelSpace(Database db, IEnumerable<Entity> ents)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (ents == null)
                return new List<ObjectId>();

            return CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                List<ObjectId> ids = new List<ObjectId>();
                foreach (Entity e in ents)
                {
                    if (e != null)
                    {
                        ids.Add(AddEntityToModelSpaceCore(db, trans, e));
                    }
                }
                return ids;
            });
        }

        /// <summary>绘制直线（双点式）。</summary>
        /// <param name="db">数据库</param>
        /// <param name="startpoint">起点</param>
        /// <param name="endpoint">终点</param>
        /// <returns>直线 ObjectId</returns>
        public static ObjectId AddLineToModelSpace(Database db, Point3d startpoint, Point3d endpoint)
        {
            return AddEntityToModelSpace(db, new Line(startpoint, endpoint));
        }

        /// <summary>绘制直线（双点式，带线宽/颜色/图层）。</summary>
        /// <param name="db">数据库</param>
        /// <param name="startpoint">起点</param>
        /// <param name="endpoint">终点</param>
        /// <param name="lineWeight">线宽</param>
        /// <param name="colorIndex">颜色索引</param>
        /// <param name="layerName">图层</param>
        /// <returns>直线 ObjectId</returns>
        public static ObjectId AddLineToModelSpace(Database db, Point3d startpoint, Point3d endpoint, LineWeight lineWeight, int colorIndex, string layerName)
        {
            Line tempLine = new Line(startpoint, endpoint)
            {
                LineWeight = lineWeight,
                ColorIndex = colorIndex,
                Layer = layerName
            };
            return AddEntityToModelSpace(db, tempLine);
        }

        /// <summary>绘制直线（起点长度角度式）。</summary>
        /// <param name="db">数据库</param>
        /// <param name="startpoint">直线起点</param>
        /// <param name="length">直线长度</param>
        /// <param name="degree">与 X 轴正方向夹角（度）</param>
        /// <returns>直线 ObjectId</returns>
        public static ObjectId AddLineToModelSpace(Database db, Point3d startpoint, double length, double degree)
        {
            double x = startpoint.X + length * Math.Cos(degree.DegreeToRadius());
            double y = startpoint.Y + length * Math.Sin(degree.DegreeToRadius());
            Point3d endpoint = new Point3d(x, y, 0);
            return AddEntityToModelSpace(db, new Line(startpoint, endpoint));
        }

        /// <summary>批量添加多段线（自动建图层并设置颜色）。</summary>
        /// <param name="db">数据库</param>
        /// <param name="polylines">多段线集合</param>
        /// <param name="layer">图层</param>
        /// <param name="colorIndex">颜色索引</param>
        public static void AddPolylineListToModelSpace(Database db, List<Polyline> polylines, string layer = "0", int colorIndex = 5)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (polylines == null || polylines.Count == 0)
                return;
            AddLayer(db, layer);

            CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                foreach (Polyline poly in polylines)
                {
                    poly.Layer = layer;
                    poly.ColorIndex = colorIndex;
                    AddEntityToModelSpaceCore(db, trans, poly);
                }
            });
        }

        /// <summary>批量添加直线（自动建图层并设置颜色）。</summary>
        /// <param name="db">数据库</param>
        /// <param name="lines">直线集合</param>
        /// <param name="layer">图层</param>
        /// <param name="colorIndex">颜色索引</param>
        public static void AddLineListToModelSpace(Database db, List<Line> lines, string layer = "0", int colorIndex = 5)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (lines == null || lines.Count == 0)
                return;
            AddLayer(db, layer);

            CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                foreach (Line line in lines)
                {
                    line.Layer = layer;
                    line.ColorIndex = colorIndex;
                    AddEntityToModelSpaceCore(db, trans, line);
                }
            });
        }

        /// <summary>返回（起点长度角度式）的一条直线（仅构造，不写入数据库）。</summary>
        /// <param name="startpoint">直线起点</param>
        /// <param name="length">直线长度</param>
        /// <param name="degree">与 X 轴正方向夹角（度）</param>
        /// <returns>直线实体</returns>
        public static Entity LengthDegreeLine(Point3d startpoint, double length, double degree)
        {
            double x = startpoint.X + length * Math.Cos(degree.DegreeToRadius());
            double y = startpoint.Y + length * Math.Sin(degree.DegreeToRadius());
            Point3d endpoint = new Point3d(x, y, 0);
            return new Line(startpoint, endpoint);
        }

        /// <summary>判断两条直线是否平行（含反向平行）。</summary>
        /// <param name="line1">直线 1</param>
        /// <param name="line2">直线 2</param>
        /// <returns>方向向量是否平行</returns>
        public static bool Parallel(Line line1, Line line2)
        {
            if (line1 == null || line2 == null)
                return false;
            // ★ 原实现用 IsCoplanarWith 判断平行：相交但不平行的两条线也共面，会误报。
            // 平行应比较方向向量（IsParallelTo 兼容反向平行）。
            Vector3d d1 = line1.EndPoint - line1.StartPoint;
            Vector3d d2 = line2.EndPoint - line2.StartPoint;
            if (d1.IsZeroLength() || d2.IsZeroLength()) return false;
            return d1.IsParallelTo(d2);
        }

        /// <summary>绘制圆。</summary>
        /// <param name="db">数据库</param>
        /// <param name="center">圆心</param>
        /// <param name="radius">半径</param>
        /// <returns>圆 ObjectId</returns>
        public static ObjectId AddCircleToModelSpace(Database db, Point3d center, double radius)
        {
            return AddEntityToModelSpace(db, new Circle(center, new Vector3d(0, 0, 1), radius));
        }

        /// <summary>绘制带颜色的圆。</summary>
        /// <param name="db">数据库</param>
        /// <param name="center">圆心</param>
        /// <param name="radius">半径</param>
        /// <param name="colorIndex">颜色索引</param>
        /// <returns>圆 ObjectId</returns>
        public static ObjectId AddCircleToModelSpace(Database db, Point3d center, double radius, int colorIndex)
        {
            Circle circle = new Circle(center, new Vector3d(0, 0, 1), radius) { ColorIndex = colorIndex };
            return AddEntityToModelSpace(db, circle);
        }

        /// <summary>绘制多段线并加入模型空间（不带线型）。</summary>
        /// <param name="db">数据库</param>
        /// <param name="isclosed">是否闭合</param>
        /// <param name="constantWidth">线宽</param>
        /// <param name="colorIndex">颜色索引</param>
        /// <param name="vertices">顶点</param>
        /// <returns>多段线 ObjectId；顶点不足 2 个时返回 ObjectId.Null</returns>
        public static ObjectId AddPolyLineToModelSpace(Database db, bool isclosed, double constantWidth, int colorIndex, params Point2d[] vertices)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (vertices == null || vertices.Length < 2)
                return ObjectId.Null;

            Polyline pline = DefinePolyLine(isclosed, constantWidth, null, 0, colorIndex, vertices);
            return AddEntityToModelSpace(db, pline);
        }

        /// <summary>绘制多段线并加入模型空间（带线型）。</summary>
        /// <param name="db">数据库</param>
        /// <param name="isclosed">是否闭合</param>
        /// <param name="constantWidth">线宽</param>
        /// <param name="colorIndex">颜色索引</param>
        /// <param name="lineType">线型</param>
        /// <param name="lineTypeScale">线型比例</param>
        /// <param name="vertices">顶点</param>
        /// <returns>多段线 ObjectId</returns>
        public static ObjectId AddPolyLineToModelSpace(Database db, bool isclosed, double constantWidth, int colorIndex, string lineType, double lineTypeScale, params Point2d[] vertices)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (vertices == null || vertices.Length < 2)
                return ObjectId.Null;

            Polyline pline = DefinePolyLine(isclosed, constantWidth, lineType, lineTypeScale, colorIndex, vertices);
            return AddEntityToModelSpace(db, pline);
        }

        /// <summary>绘制多段线并加入模型空间（指定图层，可选颜色）。</summary>
        /// <param name="db">数据库</param>
        /// <param name="isclosed">是否闭合</param>
        /// <param name="constantWidth">线宽</param>
        /// <param name="layer">图层</param>
        /// <param name="vertices">顶点</param>
        /// <param name="colorIndex">颜色索引（0 表示不设置）</param>
        /// <returns>多段线 ObjectId</returns>
        public static ObjectId AddPolyLineToModelSpacePoint2d(Database db, bool isclosed, double constantWidth, string layer, Point2dCollection vertices, int colorIndex = 0)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (vertices == null || vertices.Count < 2)
                return ObjectId.Null;
            AddLayer(db, layer);

            Polyline pline = new Polyline();
            for (int i = 0; i < vertices.Count; i++)
            {
                pline.AddVertexAt(i, vertices[i], 0, 0, 0);
            }
            if (isclosed)
            {
                pline.Closed = true;
            }
            pline.ConstantWidth = constantWidth;
            pline.Layer = layer;
            if (colorIndex > 0)
            {
                pline.ColorIndex = colorIndex;
            }
            return AddEntityToModelSpace(db, pline);
        }

        /// <summary>构造多段线（不加入模型空间）。</summary>
        /// <param name="isclosed">是否闭合</param>
        /// <param name="constantWidth">线宽</param>
        /// <param name="linetype">线型</param>
        /// <param name="linetypeScale">线型比例</param>
        /// <param name="colorIndex">颜色索引</param>
        /// <param name="vertices">顶点</param>
        /// <returns>多段线</returns>
        public static Polyline DefinePolyLine(bool isclosed, double constantWidth, string linetype, double linetypeScale, int colorIndex, params Point2d[] vertices)
        {
            Polyline pline = new Polyline();
            if (vertices != null)
            {
                for (int i = 0; i < vertices.Length; i++)
                {
                    pline.AddVertexAt(i, vertices[i], 0, 0, 0);
                }
            }
            if (isclosed)
            {
                pline.Closed = true;
            }
            pline.ColorIndex = colorIndex;
            pline.ConstantWidth = constantWidth;
            if (!string.IsNullOrWhiteSpace(linetype))
            {
                pline.Linetype = linetype;
                pline.LinetypeScale = linetypeScale;
            }
            return pline;
        }

        /// <summary>根据最大、最小点绘制包围盒多段线（不加入模型空间）。</summary>
        /// <param name="maxPoint">最大点</param>
        /// <param name="minPoint">最小点</param>
        /// <param name="colorIndex">颜色索引</param>
        /// <param name="layerName">图层</param>
        /// <param name="lineWeight">线宽</param>
        /// <returns>包围盒多段线；无效点返回 null</returns>
        public static Polyline DrawEncircleLineWithPoint(Point3d maxPoint, Point3d minPoint, int colorIndex, string layerName, double lineWeight)
        {
            if (maxPoint == default(Point3d) || minPoint == default(Point3d))
            {
                return null;
            }

            double itemWidth = (maxPoint.X - minPoint.X) * 1.05;
            double itemHeight = (maxPoint.Y - minPoint.Y) * 1.05;
            Point3d centerPoint = new Point3d((maxPoint.X + minPoint.X) / 2, (maxPoint.Y + minPoint.Y) / 2, 0);

            Point2d[] points =
            {
                new Point2d(centerPoint.X - itemWidth / 2, centerPoint.Y - itemHeight / 2),
                new Point2d(centerPoint.X - itemWidth / 2, centerPoint.Y + itemHeight / 2),
                new Point2d(centerPoint.X + itemWidth / 2, centerPoint.Y + itemHeight / 2),
                new Point2d(centerPoint.X + itemWidth / 2, centerPoint.Y - itemHeight / 2),
                new Point2d(centerPoint.X - itemWidth / 2, centerPoint.Y - itemHeight / 2)
            };

            Polyline newLine = new Polyline
            {
                ColorIndex = colorIndex,
                Layer = layerName,
                ConstantWidth = lineWeight
            };
            for (int i = 0; i < points.Length; i++)
            {
                newLine.AddVertexAt(i, points[i], 0, 0, 0);
            }
            return newLine;
        }

        /// <summary>绘制矩形并加入模型空间（Point2d 对角点）。</summary>
        /// <param name="db">数据库</param>
        /// <param name="point1">角点 1</param>
        /// <param name="point2">对角点 2</param>
        /// <returns>矩形多段线 ObjectId</returns>
        public static ObjectId AddRectangleToModelSpace(Database db, Point2d point1, Point2d point2)
        {
            return AddEntityToModelSpace(db, CreateRectangle(point1, point2));
        }

        /// <summary>绘制矩形并加入模型空间（Point3d 对角点）。</summary>
        /// <param name="db">数据库</param>
        /// <param name="point1">角点 1</param>
        /// <param name="point2">对角点 2</param>
        /// <returns>矩形多段线 ObjectId</returns>
        public static ObjectId AddRectangleToModelSpace(Database db, Point3d point1, Point3d point2)
        {
            return AddEntityToModelSpace(db, CreateRectangle(point1, point2));
        }

        /// <summary>创建矩形多段线（不加入模型空间，Point2d 对角点）。</summary>
        /// <param name="lowerLeft">左下角</param>
        /// <param name="upperRight">右上角</param>
        /// <returns>矩形多段线</returns>
        public static Polyline CreateRectangle(Point2d lowerLeft, Point2d upperRight)
        {
            Polyline pline = new Polyline();
            Point2d p1 = new Point2d(Math.Min(lowerLeft.X, upperRight.X), Math.Min(lowerLeft.Y, upperRight.Y));
            Point2d p2 = new Point2d(Math.Max(lowerLeft.X, upperRight.X), Math.Min(lowerLeft.Y, upperRight.Y));
            Point2d p3 = new Point2d(Math.Max(lowerLeft.X, upperRight.X), Math.Max(lowerLeft.Y, upperRight.Y));
            Point2d p4 = new Point2d(Math.Min(lowerLeft.X, upperRight.X), Math.Max(lowerLeft.Y, upperRight.Y));
            pline.AddVertexAt(0, p1, 0, 0, 0);
            pline.AddVertexAt(1, p2, 0, 0, 0);
            pline.AddVertexAt(2, p3, 0, 0, 0);
            pline.AddVertexAt(3, p4, 0, 0, 0);
            pline.Closed = true;
            return pline;
        }

        /// <summary>创建矩形多段线（不加入模型空间，Point3d 对角点）。</summary>
        /// <param name="lowerLeft">左下角</param>
        /// <param name="upperRight">右上角</param>
        /// <returns>矩形多段线</returns>
        public static Polyline CreateRectangle(Point3d lowerLeft, Point3d upperRight)
        {
            return CreateRectangle(new Point2d(lowerLeft.X, lowerLeft.Y), new Point2d(upperRight.X, upperRight.Y));
        }

        /// <summary>构造正多边形多段线（不加入模型空间）。</summary>
        /// <param name="center">中心点</param>
        /// <param name="radius">半径（边长）</param>
        /// <param name="sidenum">边数（至少 3）</param>
        /// <param name="startdegree">起始角度（度）</param>
        /// <returns>正多边形多段线</returns>
        public static Polyline DefinePolyangle(Point2d center, double radius, int sidenum, double startdegree)
        {
            Polyline pline = new Polyline();
            if (sidenum < 3)
                return pline;

            double angle = startdegree * Math.PI / 180;
            for (int i = 0; i < sidenum; i++)
            {
                Point2d p = new Point2d(center.X + radius * Math.Cos(angle), center.Y + radius * Math.Sin(angle));
                pline.AddVertexAt(i, p, 0, 0, 0);
                angle += Math.PI * 2 / sidenum;
            }
            pline.Closed = true;
            return pline;
        }

        /// <summary>绘制正多边形并加入模型空间。</summary>
        /// <param name="db">数据库</param>
        /// <param name="center">中心点</param>
        /// <param name="radius">半径（边长）</param>
        /// <param name="sidenum">边数（至少 3）</param>
        /// <param name="startdegree">起始角度（度）</param>
        /// <returns>正多边形 ObjectId；边数不足时返回 ObjectId.Null</returns>
        public static ObjectId AddPolyangleToModelSpace(Database db, Point2d center, double radius, int sidenum, double startdegree)
        {
            if (sidenum < 3)
                return ObjectId.Null;
            return AddEntityToModelSpace(db, DefinePolyangle(center, radius, sidenum, startdegree));
        }

        #endregion

        #region 几何变换（ChangeColor / Move / Copy / Rotate / Mirror / Scale）

        /// <summary>修改实体的颜色（已加入数据库）。</summary>
        /// <param name="db">数据库</param>
        /// <param name="entityId">实体 ObjectId</param>
        /// <param name="colorIndex">颜色索引</param>
        public static void ChangeEntityColor(Database db, ObjectId entityId, short colorIndex)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                if (entityId == ObjectId.Null || !entityId.IsValid || entityId.IsErased)
                    return;
                Entity ent = trans.GetObject(entityId, OpenMode.ForWrite) as Entity;
                if (ent != null)
                {
                    ent.ColorIndex = colorIndex;
                }
            });
        }

        /// <summary>修改实体颜色（未加入数据库直接改；已加入则按 ObjectId 修改）。</summary>
        /// <param name="ent">实体</param>
        /// <param name="colorIndex">颜色索引</param>
        public static void ChangeEntityColor(Entity ent, short colorIndex)
        {
            if (ent == null)
                return;
            if (ent.IsNewObject)
            {
                ent.ColorIndex = colorIndex;
            }
            else
            {
                ChangeEntityColor(ent.Database, ent.ObjectId, colorIndex);
            }
        }

        /// <summary>移动实体（已加入数据库）。</summary>
        /// <param name="db">数据库</param>
        /// <param name="entId">实体 ObjectId</param>
        /// <param name="sourcePoint">参考原点</param>
        /// <param name="targetPoint">参考目标点</param>
        public static void MoveEntity(Database db, ObjectId entId, Point3d sourcePoint, Point3d targetPoint)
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
                Vector3d vector = sourcePoint.GetVectorTo(targetPoint);
                ent.TransformBy(Matrix3d.Displacement(vector));
            });
        }

        /// <summary>移动实体（未加入数据库直接变换；已加入则按 ObjectId 移动）。</summary>
        /// <param name="ent">实体</param>
        /// <param name="sourcePoint">参考原点</param>
        /// <param name="targetPoint">参考目标点</param>
        public static void MoveEntity(Entity ent, Point3d sourcePoint, Point3d targetPoint)
        {
            if (ent == null)
                return;
            if (ent.IsNewObject)
            {
                Vector3d vector = sourcePoint.GetVectorTo(targetPoint);
                ent.TransformBy(Matrix3d.Displacement(vector));
            }
            else
            {
                MoveEntity(ent.Database, ent.ObjectId, sourcePoint, targetPoint);
            }
        }

        /// <summary>将实体移动到绘制顺序顶层。</summary>
        /// <param name="db">数据库</param>
        /// <param name="ent">实体</param>
        public static void MoveToTop(Database db, Entity ent)
        {
            if (db == null || ent == null)
                return;
            CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                ObjectIdCollection idc = new ObjectIdCollection { ent.ObjectId };
                BlockTable bt = (BlockTable)trans.GetObject(db.BlockTableId, OpenMode.ForWrite, false);
                BlockTableRecord btr = (BlockTableRecord)trans.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite, false);
                DrawOrderTable orderTable = trans.GetObject(btr.DrawOrderTableId, OpenMode.ForWrite) as DrawOrderTable;
                if (orderTable != null)
                {
                    orderTable.MoveToTop(idc);
                }
            });
        }

        /// <summary>复制实体（已加入数据库，返回新副本，不写入模型空间）。</summary>
        /// <param name="db">数据库</param>
        /// <param name="entId">实体 ObjectId</param>
        /// <param name="sourcePoint">参考原点</param>
        /// <param name="targetPoint">参考目标点</param>
        /// <returns>复制出的实体</returns>
        public static Entity CopyEntity(Database db, ObjectId entId, Point3d sourcePoint, Point3d targetPoint)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            return CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                Entity ent = trans.GetObject(entId, OpenMode.ForWrite) as Entity;
                if (ent == null)
                    return null;
                Vector3d vector = sourcePoint.GetVectorTo(targetPoint);
                return ent.GetTransformedCopy(Matrix3d.Displacement(vector));
            });
        }

        /// <summary>复制实体（未加入数据库直接变换复制；已加入则按 ObjectId 复制）。</summary>
        /// <param name="ent">实体</param>
        /// <param name="sourcePoint">参考原点</param>
        /// <param name="targetPoint">参考目标点</param>
        /// <returns>复制出的实体</returns>
        public static Entity CopyEntity(Entity ent, Point3d sourcePoint, Point3d targetPoint)
        {
            if (ent == null)
                return null;
            if (ent.IsNewObject)
            {
                Vector3d vector = sourcePoint.GetVectorTo(targetPoint);
                return ent.GetTransformedCopy(Matrix3d.Displacement(vector));
            }
            return CopyEntity(ent.Database, ent.ObjectId, sourcePoint, targetPoint);
        }

        /// <summary>复制并粘贴实体到模型空间（扩展数据不同步复制）。</summary>
        /// <param name="db">数据库</param>
        /// <param name="entity">实体</param>
        /// <param name="sourcePoint">参考原点</param>
        /// <param name="targetPoint">参考目标点</param>
        /// <returns>新实体 ObjectId；失败返回 ObjectId.Null</returns>
        public static ObjectId CopyAndPasteEntity(Database db, Entity entity, Point3d sourcePoint, Point3d targetPoint)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (entity == null)
                return ObjectId.Null;

            try
            {
                return CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
                {
                    Vector3d vector = sourcePoint.GetVectorTo(targetPoint);
                    Entity copy = entity.GetTransformedCopy(Matrix3d.Displacement(vector));
                    return AddEntityToModelSpaceCore(db, trans, copy);
                });
            }
            catch (System.Exception)
            {
                return ObjectId.Null;
            }
        }

        /// <summary>复制并粘贴实体（兼容代理实体：代理实体炸开后再复制）。</summary>
        /// <param name="db">数据库</param>
        /// <param name="entity">实体</param>
        /// <param name="sourcePoint">参考原点</param>
        /// <param name="targetPoint">参考目标点</param>
        /// <returns>新实体 ObjectId 集合</returns>
        public static List<ObjectId> CopyAndPasteEntityIncludingProxy(Database db, Entity entity, Point3d sourcePoint, Point3d targetPoint)
        {
            List<ObjectId> result = new List<ObjectId>();
            if (db == null || entity == null)
                return result;

            List<ObjectId> sourceProxyObjIds = new List<ObjectId>();
            Vector3d vector = sourcePoint.GetVectorTo(targetPoint);
            Matrix3d mt = Matrix3d.Displacement(vector);

            try
            {
                CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
                {
                    result.Add(AddEntityToModelSpaceCore(db, trans, entity.GetTransformedCopy(mt)));
                });
            }
            catch (System.Exception)
            {
                if (entity is ProxyEntity)
                {
                    CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
                    {
                        List<Entity> entities = ExplodeEntity(entity);
                        foreach (Entity item in entities)
                        {
                            ObjectId id = AddEntityToModelSpaceCore(db, trans, item);
                            sourceProxyObjIds.Add(id);
                            result.Add(AddEntityToModelSpaceCore(db, trans, item.GetTransformedCopy(mt)));
                        }
                    });
                }
            }
            finally
            {
                if (sourceProxyObjIds.Count > 0)
                {
                    DeleteEntities(db, sourceProxyObjIds);
                }
            }

            return result;
        }

        /// <summary>复制并粘贴实体（按 ObjectId）。</summary>
        /// <param name="db">数据库</param>
        /// <param name="entId">实体 ObjectId</param>
        /// <param name="sourcePoint">参考原点</param>
        /// <param name="targetPoint">参考目标点</param>
        /// <returns>新实体 ObjectId</returns>
        public static ObjectId CopyAndPasteEntity(Database db, ObjectId entId, Point3d sourcePoint, Point3d targetPoint)
        {
            Entity entity = CopyEntity(db, entId, sourcePoint, targetPoint);
            if (entity == null)
                return ObjectId.Null;
            return AddEntityToModelSpace(db, entity);
        }

        /// <summary>旋转实体（已加入数据库，按度旋转）。</summary>
        /// <param name="db">数据库</param>
        /// <param name="entId">实体 ObjectId</param>
        /// <param name="center">旋转中心</param>
        /// <param name="degree">旋转角度（度）</param>
        public static void RotateEntity(Database db, ObjectId entId, Point3d center, double degree)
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
                ent.TransformBy(Matrix3d.Rotation(degree.DegreeToRadius(), Vector3d.ZAxis, center));
            });
        }

        /// <summary>旋转实体（未加入数据库直接变换；已加入则按 ObjectId 旋转）。</summary>
        /// <param name="ent">实体</param>
        /// <param name="center">旋转中心</param>
        /// <param name="degree">旋转角度（度）</param>
        public static void RotateEntity(Entity ent, Point3d center, double degree)
        {
            if (ent == null)
                return;
            if (ent.IsNewObject)
            {
                ent.TransformBy(Matrix3d.Rotation(degree.DegreeToRadius(), Vector3d.ZAxis, center));
            }
            else
            {
                RotateEntity(ent.Database, ent.ObjectId, center, degree);
            }
        }

        /// <summary>镜像实体（已加入数据库）。</summary>
        /// <param name="db">数据库</param>
        /// <param name="entId">实体 ObjectId</param>
        /// <param name="point1">镜像轴点 1</param>
        /// <param name="point2">镜像轴点 2</param>
        /// <param name="isEraseSource">是否删除原图</param>
        /// <returns>镜像后的新实体（未加入数据库）</returns>
        public static Entity MirrorEntity(Database db, ObjectId entId, Point3d point1, Point3d point2, bool isEraseSource)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            return CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                Entity ent = trans.GetObject(entId, OpenMode.ForWrite) as Entity;
                if (ent == null)
                    return null;
                Matrix3d mt = Matrix3d.Mirroring(new Line3d(point1, point2));
                Entity entR = ent.GetTransformedCopy(mt);
                if (isEraseSource)
                {
                    ent.Erase();
                }
                return entR;
            });
        }

        /// <summary>镜像实体（未加入数据库直接变换；已加入则按 ObjectId 镜像）。</summary>
        /// <param name="ent">实体</param>
        /// <param name="point1">镜像轴点 1</param>
        /// <param name="point2">镜像轴点 2</param>
        /// <param name="isEraseSource">是否删除原图</param>
        /// <returns>镜像后的新实体</returns>
        public static Entity MirrorEntity(Entity ent, Point3d point1, Point3d point2, bool isEraseSource)
        {
            if (ent == null)
                return null;
            if (ent.IsNewObject)
            {
                Matrix3d mt = Matrix3d.Mirroring(new Line3d(point1, point2));
                return ent.GetTransformedCopy(mt);
            }
            return MirrorEntity(ent.Database, ent.ObjectId, point1, point2, isEraseSource);
        }

        /// <summary>批量镜像实体（已加入数据库）。</summary>
        /// <param name="db">数据库</param>
        /// <param name="entIds">实体 ObjectId 集合</param>
        /// <param name="point1">镜像轴点 1</param>
        /// <param name="point2">镜像轴点 2</param>
        /// <param name="isEraseSource">是否删除原图</param>
        /// <returns>镜像后的新实体集合</returns>
        public static List<Entity> MirrorEntity(Database db, List<ObjectId> entIds, Point3d point1, Point3d point2, bool isEraseSource)
        {
            List<Entity> entities = new List<Entity>();
            if (db == null || entIds == null || entIds.Count == 0)
                return entities;

            return CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                Matrix3d mt = Matrix3d.Mirroring(new Line3d(point1, point2));
                foreach (ObjectId entId in entIds)
                {
                    if (entId == ObjectId.Null || entId.IsErased)
                        continue;
                    Entity ent = trans.GetObject(entId, OpenMode.ForWrite) as Entity;
                    if (ent == null)
                        continue;
                    Entity entR = ent.GetTransformedCopy(mt);
                    if (isEraseSource)
                    {
                        ent.Erase();
                    }
                    entities.Add(entR);
                }
                return entities;
            });
        }

        /// <summary>批量镜像实体（混合已/未加入数据库）。</summary>
        /// <param name="entities">实体集合</param>
        /// <param name="point1">镜像轴点 1</param>
        /// <param name="point2">镜像轴点 2</param>
        /// <param name="isEraseSource">是否删除原图</param>
        /// <returns>镜像后的新实体集合</returns>
        public static List<Entity> MirrorEntity(List<Entity> entities, Point3d point1, Point3d point2, bool isEraseSource)
        {
            List<Entity> result = new List<Entity>();
            List<ObjectId> entIds = new List<ObjectId>();
            if (entities == null)
                return result;

            // ★ 取第一个"已加入数据库"的实体所在库，而不是 entities[0]：
            //   entities[0] 可能为 null（循环会跳过）或尚未入库（Database 为空），
            //   原写法会让混合集合的已入库实体镜像被静默跳过。
            Database db = null;
            foreach (Entity ent in entities)
            {
                if (ent == null)
                    continue;
                if (ent.IsNewObject)
                {
                    Matrix3d mt = Matrix3d.Mirroring(new Line3d(point1, point2));
                    result.Add(ent.GetTransformedCopy(mt));
                }
                else
                {
                    entIds.Add(ent.ObjectId);
                    if (db == null)
                        db = ent.Database;
                }
            }

            if (entIds.Count > 0 && db != null)
            {
                result.AddRange(MirrorEntity(db, entIds, point1, point2, isEraseSource));
            }
            return result;
        }

        /// <summary>缩放实体（已加入数据库）。</summary>
        /// <param name="db">数据库</param>
        /// <param name="entId">实体 ObjectId</param>
        /// <param name="basepoint">缩放基点</param>
        /// <param name="scalefactor">缩放比例</param>
        public static void ScaleEntity(Database db, ObjectId entId, Point3d basepoint, double scalefactor)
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
                ent.TransformBy(Matrix3d.Scaling(scalefactor, basepoint));
            });
        }

        /// <summary>缩放实体（未加入数据库直接变换；已加入则按 ObjectId 缩放）。</summary>
        /// <param name="ent">实体</param>
        /// <param name="basepoint">缩放基点</param>
        /// <param name="scalefactor">缩放比例</param>
        public static void ScaleEntity(Entity ent, Point3d basepoint, double scalefactor)
        {
            if (ent == null)
                return;
            if (ent.IsNewObject)
            {
                ent.TransformBy(Matrix3d.Scaling(scalefactor, basepoint));
            }
            else
            {
                ScaleEntity(ent.Database, ent.ObjectId, basepoint, scalefactor);
            }
        }

        /// <summary>批量缩放一组实体（未加入数据库直接变换；已加入则按 ObjectId 缩放）。</summary>
        /// <param name="ents">实体集合</param>
        /// <param name="basepoint">缩放基点</param>
        /// <param name="scaleFactor">缩放比例</param>
        public static void ScaleEntity(List<Entity> ents, Point3d basepoint, double scaleFactor)
        {
            if (ents == null)
                return;
            foreach (Entity ent in ents)
            {
                if (ent == null)
                    continue;
                if (ent.IsNewObject)
                {
                    ent.TransformBy(Matrix3d.Scaling(scaleFactor, basepoint));
                }
                else
                {
                    ScaleEntity(ent.Database, ent.ObjectId, basepoint, scaleFactor);
                }
            }
        }

        #endregion

        #region 实体获取与边界（第⑤批移植）

        /// <summary>
        /// 根据 ObjectId 获取实体。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="objectId">对象 Id</param>
        /// <param name="openMode">打开模式</param>
        /// <returns>实体；无效或非实体时返回 null</returns>
        public static Entity GetEntityByObjectId(Database db, ObjectId objectId, OpenMode openMode = OpenMode.ForRead)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));

            return CadTransaction.Read(db, trans =>
            {
                if (objectId == ObjectId.Null || !objectId.IsValid || objectId.IsErased)
                    return null;
                return trans.GetObject(objectId, openMode, false) as Entity;
            });
        }

        /// <summary>
        /// 根据 ObjectId 集合批量获取实体。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="objectIds">对象 Id 集合</param>
        /// <returns>实体集合（跳过无效项）</returns>
        public static List<Entity> GetEntityByObjectIds(Database db, IEnumerable<ObjectId> objectIds)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (objectIds == null)
                return new List<Entity>();

            return CadTransaction.Read(db, trans =>
            {
                List<Entity> entities = new List<Entity>();
                foreach (ObjectId item in objectIds)
                {
                    if (item == ObjectId.Null || !item.IsValid || item.IsErased)
                        continue;
                    Entity entity = trans.GetObject(item, OpenMode.ForRead, false) as Entity;
                    if (entity != null)
                    {
                        entities.Add(entity);
                    }
                }
                return entities;
            });
        }

        /// <summary>
        /// 根据句柄获取实体。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="handle">实体的句柄值</param>
        /// <returns>实体；无效时返回 null</returns>
        public static Entity GetEntityByHandle(Database db, long handle)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));

            return CadTransaction.Read(db, trans =>
            {
                ObjectId objId = ToObjectId(db, handle);
                if (objId == ObjectId.Null || objId.IsErased)
                    return null;
                return trans.GetObject(objId, OpenMode.ForRead, false) as Entity;
            });
        }

        /// <summary>
        /// 判断句柄是否存在并返回实体（兼容旧实现：result=false 表示找到有效实体）。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="handle">实体的句柄值</param>
        /// <param name="result">旧语义：找到有效实体时为 false，未找到/异常时为 true</param>
        /// <returns>实体；未找到时返回 null</returns>
        public static Entity GetEntityOfHandle(Database db, long handle, out bool result)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            Entity entity = null;
            bool validOrError = false;

            CadTransaction.Read<object>(db, trans =>
            {
                try
                {
                    Handle hand = new Handle(handle);
                    ObjectId objectId = db.GetObjectId(false, hand, 0);
                    if (objectId != ObjectId.Null)
                    {
                        entity = trans.GetObject(objectId, OpenMode.ForRead, true) as Entity;
                        if (entity != null && !entity.IsErased)
                        {
                            validOrError = true;
                        }
                    }
                }
                catch (System.Exception)
                {
                    // ★ 异常=未成功：必须与成功分支取不同值。
                    // 旧代码在此也置 true，导致 result=false（按注释即"找到有效实体"），
                    // 但 entity 仍为 null，自相矛盾。
                    entity = null;
                    validOrError = false;
                }
                return null;
            });

            result = !validOrError;
            return entity;
        }

        /// <summary>
        /// 处理实体几何范围（兼容旧实现：仅对 Line 与 Hatch 取 XY 平面范围，其余返回空）。
        /// </summary>
        /// <param name="entity">实体</param>
        /// <returns>实体范围；异常时返回空范围</returns>
        public static Extents3d HandleGeometricExtents(Entity entity)
        {
            Extents3d extents3D = new Extents3d();
            if (entity == null)
                return extents3D;
            try
            {
                string type = entity.GetType().Name;
                switch (type)
                {
                    case "Line":
                        Point3d maxPointL = new Point3d(((Line)entity).GeometricExtents.MaxPoint.X, ((Line)entity).GeometricExtents.MaxPoint.Y, 0);
                        Point3d minPointL = new Point3d(((Line)entity).GeometricExtents.MinPoint.X, ((Line)entity).GeometricExtents.MinPoint.Y, 0);
                        extents3D = new Extents3d(minPointL, maxPointL);
                        break;
                    case "Hatch":
                        Point3d maxPointH = new Point3d(((Hatch)entity).GeometricExtents.MaxPoint.X, ((Hatch)entity).GeometricExtents.MaxPoint.Y, 0);
                        Point3d minPointH = new Point3d(((Hatch)entity).GeometricExtents.MinPoint.X, ((Hatch)entity).GeometricExtents.MinPoint.Y, 0);
                        extents3D = new Extents3d(minPointH, maxPointH);
                        break;
                    default:
                        break;
                }
            }
            catch (System.Exception)
            {
                extents3D = new Extents3d();
            }
            return extents3D;
        }

        /// <summary>
        /// 处理块参照的几何范围；获取失败时以插入点为基准外扩 borderLen 生成范围。
        /// </summary>
        /// <param name="entity">块参照</param>
        /// <param name="borderLen">获取失败时的外扩半宽</param>
        /// <returns>实体范围</returns>
        public static Extents3d HandleBlockReferenceGeometricExtents(Entity entity, double borderLen)
        {
            Extents3d extents3D = new Extents3d();
            if (!(entity is BlockReference))
                return extents3D;
            try
            {
                extents3D = ((BlockReference)entity).GeometricExtents;
            }
            catch (System.Exception)
            {
                Point3d position = ((BlockReference)entity).Position;
                Point3d maxPoint = new Point3d(position.X + borderLen, position.Y + borderLen, 0);
                Point3d minPoint = new Point3d(position.X - borderLen, position.Y - borderLen, 0);
                extents3D = new Extents3d(minPoint, maxPoint);
            }
            return extents3D;
        }

        /// <summary>
        /// 获取实体包围框四角点（按 Bounds 计算，Z 置 0）。
        /// </summary>
        /// <param name="ent">实体</param>
        /// <param name="flag">true 表示成功取得范围</param>
        /// <returns>四角点列表</returns>
        public static List<Point3d> GetEntityBoundBorderList(Entity ent, out bool flag)
        {
            flag = false;
            List<Point3d> returnValue = new List<Point3d>();
            if (ent == null)
                return returnValue;
            if (ent.Bounds != null)
            {
                Point3d ptMin = ent.Bounds.Value.MinPoint;
                Point3d ptMax = ent.Bounds.Value.MaxPoint;
                returnValue = new List<Point3d>
                {
                    new Point3d(ptMin.X, ptMax.Y, 0),
                    ptMin,
                    new Point3d(ptMax.X, ptMin.Y, 0),
                    ptMax
                };
                flag = true;
            }
            return returnValue;
        }

        /// <summary>
        /// 获取实体包围框四角点（Bounds 为空时用 GeometricExtents）。
        /// </summary>
        /// <param name="ent">实体</param>
        /// <returns>四角点列表</returns>
        public static List<Point3d> GetEntityBoundBorderList(Entity ent)
        {
            if (ent == null)
                return new List<Point3d>();
            Extents3d bounds = ent.Bounds ?? ent.GeometricExtents;
            Point3d ptMin = bounds.MinPoint;
            Point3d ptMax = bounds.MaxPoint;
            return new List<Point3d>
            {
                new Point3d(ptMin.X, ptMax.Y, 0),
                new Point3d(ptMin.X, ptMin.Y, 0),
                new Point3d(ptMax.X, ptMin.Y, 0),
                new Point3d(ptMax.X, ptMax.Y, 0)
            };
        }

        /// <summary>获取实体包围框四角点（兼容旧拼写 Boder，建议改用 <see cref="GetEntityBoundBorderList(Entity)"/>）。</summary>
        [Obsolete("Use GetEntityBoundBorderList instead.")]
        public static List<Point3d> GetEntityBoundBoderList(Entity ent) => GetEntityBoundBorderList(ent);

        /// <summary>获取实体包围框四角点（兼容旧拼写 Boder，建议改用 <see cref="GetEntityBoundBorderList(Entity, out bool)"/>）。</summary>
        [Obsolete("Use GetEntityBoundBorderList instead.")]
        public static List<Point3d> GetEntityBoundBoderList(Entity ent, out bool flag) => GetEntityBoundBorderList(ent, out flag);

        /// <summary>
        /// 获取实体包围框中心点。
        /// </summary>
        /// <param name="ent">实体</param>
        /// <param name="flag">true 表示成功取得范围</param>
        /// <returns>中心点；失败时返回 (0,0,0)</returns>
        public static Point3d GetEntityBoundCenter(Entity ent, out bool flag)
        {
            flag = false;
            Point3d returnValue = new Point3d();
            if (ent != null && ent.Bounds != null)
            {
                Point3d ptMin = ent.Bounds.Value.MinPoint;
                Point3d ptMax = ent.Bounds.Value.MaxPoint;
                List<Point3d> ptList = new List<Point3d>
                {
                    new Point3d(ptMin.X, ptMax.Y, 0),
                    ptMin,
                    new Point3d(ptMax.X, ptMin.Y, 0),
                    ptMax
                };
                flag = true;
                returnValue = GetPolyLinePointCenter(ptList);
            }
            return returnValue;
        }

        /// <summary>
        /// 获取直线起点坐标。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="lineId">直线 ObjectId</param>
        /// <returns>起点；无效时返回 (0,0,0)</returns>
        public static Point3d GetLineStartPoint(Database db, ObjectId lineId)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));

            return CadTransaction.Read(db, trans =>
            {
                if (lineId == ObjectId.Null || !lineId.IsValid || lineId.IsErased)
                    return new Point3d();
                Line line = trans.GetObject(lineId, OpenMode.ForRead, false) as Line;
                return line == null ? new Point3d() : line.StartPoint;
            });
        }

        /// <summary>
        /// 获取直线终点坐标。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="lineId">直线 ObjectId</param>
        /// <returns>终点；无效时返回 (0,0,0)</returns>
        public static Point3d GetLineEndPoint(Database db, ObjectId lineId)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));

            return CadTransaction.Read(db, trans =>
            {
                if (lineId == ObjectId.Null || !lineId.IsValid || lineId.IsErased)
                    return new Point3d();
                Line line = trans.GetObject(lineId, OpenMode.ForRead, false) as Line;
                return line == null ? new Point3d() : line.EndPoint;
            });
        }

        /// <summary>
        /// 获取实体交点集合。
        /// </summary>
        /// <param name="entity">实体</param>
        /// <param name="entityPointer">相交实体</param>
        /// <param name="intersectType">相交类型</param>
        /// <returns>交点集合</returns>
        public static List<Point3d> IntersectWith(Entity entity, Entity entityPointer, Intersect intersectType)
        {
            List<Point3d> result = new List<Point3d>();
            if (entity == null || entityPointer == null)
                return result;
            Point3dCollection point3Ds = new Point3dCollection();
            entity.IntersectWith(entityPointer, intersectType, point3Ds, IntPtr.Zero, IntPtr.Zero);
            for (int i = 0; i < point3Ds.Count; i++)
            {
                result.Add(point3Ds[i]);
            }
            return result;
        }

        /// <summary>
        /// 获取实体交点集合（指定图形系统标记）。
        /// </summary>
        /// <param name="entity">实体</param>
        /// <param name="entityPointer">相交实体</param>
        /// <param name="intersectType">相交类型</param>
        /// <param name="thisGraphicSystemMarker">实体图形系统标记</param>
        /// <param name="otherGraphicSystemMarker">相交实体图形系统标记</param>
        /// <returns>交点集合</returns>
        public static List<Point3d> IntersectWith(Entity entity, Entity entityPointer, Intersect intersectType, IntPtr thisGraphicSystemMarker, IntPtr otherGraphicSystemMarker)
        {
            List<Point3d> result = new List<Point3d>();
            if (entity == null || entityPointer == null)
                return result;
            Point3dCollection point3Ds = new Point3dCollection();
            entity.IntersectWith(entityPointer, intersectType, point3Ds, thisGraphicSystemMarker, otherGraphicSystemMarker);
            for (int i = 0; i < point3Ds.Count; i++)
            {
                result.Add(point3Ds[i]);
            }
            return result;
        }

        #endregion

        #region 多段线/矩形/圆绘制（第⑤批移植）

        /// <summary>
        /// 返回无特殊处理的多段线（不落库）。
        /// </summary>
        /// <param name="db">数据库（兼容旧签名保留）</param>
        /// <param name="points">多段线的点</param>
        /// <param name="color">颜色</param>
        /// <param name="typeId">线型句柄字符串</param>
        /// <param name="linetypeScale">线型比例</param>
        /// <returns>多段线</returns>
        public static Polyline ReturnPolylineToModelSpace(Database db, List<Point2d> points, short color = 7, string typeId = "", double linetypeScale = 6)
        {
            return ReturnPolylineToModelSpace(points, color, typeId, linetypeScale);
        }

        /// <summary>
        /// 返回无特殊处理的多段线（不落库）。
        /// </summary>
        /// <param name="points">多段线的点</param>
        /// <param name="color">颜色</param>
        /// <param name="typeId">线型句柄字符串</param>
        /// <param name="linetypeScale">线型比例</param>
        /// <returns>多段线</returns>
        public static Polyline ReturnPolylineToModelSpace(List<Point2d> points, short color = 7, string typeId = "", double linetypeScale = 6)
        {
            Polyline pyLine = new Polyline();
            if (points != null && points.Count > 0)
            {
                for (int i = 0; i < points.Count; i++)
                {
                    pyLine.AddVertexAt(i, points[i], 0, 0, 0);
                }
            }
            if (typeId != "")
            {
                ObjectId lineTypeId = StringToObjectId(typeId);
                if (lineTypeId != ObjectId.Null)
                {
                    pyLine.LinetypeId = lineTypeId;
                    pyLine.LinetypeScale = linetypeScale;
                }
            }
            pyLine.Color = Color.FromColorIndex(ColorMethod.ByAci, color);
            return pyLine;
        }

        /// <summary>
        /// 返回带宽度的多段线（不落库）。
        /// </summary>
        /// <param name="points">点位</param>
        /// <param name="color">颜色</param>
        /// <param name="startWidth">起始宽度</param>
        /// <param name="endWidht">结束宽度</param>
        /// <returns>多段线</returns>
        public static Polyline ReturnPolylineToModelSpace(List<Point2d> points, short color = 7, double startWidth = 0, double endWidht = 0)
        {
            Polyline pyLine = new Polyline();
            if (points != null && points.Count > 0)
            {
                for (int i = 0; i < points.Count; i++)
                {
                    pyLine.AddVertexAt(i, points[i], 0, startWidth, endWidht);
                }
            }
            pyLine.Color = Color.FromColorIndex(ColorMethod.ByAci, color);
            return pyLine;
        }

        /// <summary>
        /// 返回带宽度的多段线（不落库）。
        /// </summary>
        /// <param name="points">点位</param>
        /// <param name="isClose">是否关闭</param>
        /// <param name="color">颜色</param>
        /// <param name="startWidth">起始宽度</param>
        /// <param name="endWidht">结束宽度</param>
        /// <returns>多段线</returns>
        public static Polyline ReturnPolylineToModelSpace(List<Point3d> points, bool isClose = true, short color = 7,
            double startWidth = 0, double endWidht = 0)
        {
            Polyline pyLine = new Polyline();
            if (points != null && points.Count > 0)
            {
                for (int i = 0; i < points.Count; i++)
                {
                    pyLine.AddVertexAt(i, new Point2d(points[i].X, points[i].Y), 0, startWidth, endWidht);
                }
            }
            pyLine.Closed = isClose;
            pyLine.Color = Color.FromColorIndex(ColorMethod.ByAci, color);
            return pyLine;
        }

        /// <summary>
        /// 绘制矩形（不落库）。
        /// </summary>
        /// <param name="point1">角点 1</param>
        /// <param name="point2">角点 2</param>
        /// <param name="colorIndex">颜色</param>
        /// <returns>矩形多段线</returns>
        public static Polyline ReturnRectToModelSpace(Point2d point1, Point2d point2, short colorIndex = 7)
        {
            List<Point2d> points = new List<Point2d>
            {
                new Point2d(Math.Min(point1.X, point2.X), Math.Min(point1.Y, point2.Y)),
                new Point2d(Math.Max(point1.X, point2.X), Math.Min(point1.Y, point2.Y)),
                new Point2d(Math.Max(point1.X, point2.X), Math.Max(point1.Y, point2.Y)),
                new Point2d(Math.Min(point1.X, point2.X), Math.Max(point1.Y, point2.Y))
            };
            Polyline polyline = ReturnPolylineToModelSpace(points, colorIndex, "", 6.0);
            polyline.Closed = true;
            return polyline;
        }

        /// <summary>
        /// 按中心与宽高绘制矩形（不落库）。
        /// </summary>
        /// <param name="db">数据库（兼容旧签名保留）</param>
        /// <param name="height">高度</param>
        /// <param name="width">宽度</param>
        /// <param name="center">中心点</param>
        /// <param name="colorIndex">颜色</param>
        /// <returns>矩形多段线</returns>
        public static Polyline ReturnRectToModelSpace(Database db, double height, double width, Point3d center, short colorIndex = 7)
        {
            Point2d point2d = new Point2d(center.X - width / 2.0, center.Y - height / 2.0);
            Point2d point2d2 = new Point2d(center.X + width / 2.0, center.Y + height / 2.0);
            List<Point2d> points = new List<Point2d>
            {
                new Point2d(Math.Min(point2d.X, point2d2.X), Math.Min(point2d.Y, point2d2.Y)),
                new Point2d(Math.Max(point2d.X, point2d2.X), Math.Min(point2d.Y, point2d2.Y)),
                new Point2d(Math.Max(point2d.X, point2d2.X), Math.Max(point2d.Y, point2d2.Y)),
                new Point2d(Math.Min(point2d.X, point2d2.X), Math.Max(point2d.Y, point2d2.Y))
            };
            Polyline polyline = ReturnPolylineToModelSpace(points, colorIndex, "", 6.0);
            polyline.Closed = true;
            return polyline;
        }

        /// <summary>
        /// 添加圆（不落库）。
        /// </summary>
        /// <param name="center">圆心</param>
        /// <param name="radius">半径</param>
        /// <param name="color">颜色</param>
        /// <returns>圆</returns>
        public static Circle ReturnCircleModelSpace(Point3d center, double radius, short color = 7)
        {
            Circle circle = new Circle(center, new Vector3d(0.0, 0.0, 1.0), radius);
            if (color != 7)
            {
                circle.Color = Color.FromColorIndex(ColorMethod.ByAci, color);
            }
            return circle;
        }

        /// <summary>
        /// 在文字下方添加两条下划线（写入模型空间）。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="text">单行文字</param>
        public static void AddDBextUnderLine(Database db, DBText text)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (text == null)
                return;

            CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                const double defaultTextHeight = 3.5;
                double scale = text.Height / defaultTextHeight;
                Point3d textPosition = text.Position;
                Extents3d textBound = text.Bounds ?? text.GeometricExtents;
                Point3d lineStartPoint = new Point3d(textBound.MinPoint.X - 2 * scale, textPosition.Y - 1 * scale, 0);
                Point3d lineEndPoint = new Point3d(textBound.MaxPoint.X + 2 * scale, textPosition.Y - 1 * scale, 0);

                Line line1 = new Line(lineStartPoint, lineEndPoint) { Layer = text.Layer };
                Line line2 = new Line(
                    new Point3d(lineStartPoint.X, lineStartPoint.Y - 2 * scale, 0),
                    new Point3d(lineEndPoint.X, lineEndPoint.Y - 2 * scale, 0)) { Layer = text.Layer };

                BlockTable bt = (BlockTable)trans.GetObject(db.BlockTableId, OpenMode.ForRead);
                BlockTableRecord btr = (BlockTableRecord)trans.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
                btr.AppendEntity(line1);
                trans.AddNewlyCreatedDBObject(line1, true);
                btr.AppendEntity(line2);
                trans.AddNewlyCreatedDBObject(line2, true);
            });
        }

        /// <summary>
        /// 获取选中范围内指定图层的闭合多段线（可移除内嵌图框）。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="objIds">对象 Id 集合</param>
        /// <param name="layerName">图层名</param>
        /// <param name="rmInnerFrame">是否移除内嵌图框</param>
        /// <returns>图框多段线集合</returns>
        public static List<Polyline> GetFrameLineFromSet(Database db, IEnumerable<ObjectId> objIds, string layerName, bool rmInnerFrame = true)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (objIds == null)
                return new List<Polyline>();

            List<Polyline> ret = CadTransaction.Read(db, trans =>
            {
                List<Polyline> result = new List<Polyline>();
                foreach (ObjectId item in objIds)
                {
                    if (item == ObjectId.Null || item.IsErased)
                        continue;
                    DBObject dbObject = trans.GetObject(item, OpenMode.ForRead, false);
                    if (dbObject is Polyline line && line.Layer == layerName && line.Closed)
                    {
                        result.Add(line);
                    }
                }
                return result;
            });

            if (rmInnerFrame)
            {
                RemoveOutLine(ret);
            }
            return ret;
        }

        /// <summary>
        /// 移除内嵌图框（被其它图框包含的多段线被移除）。
        /// </summary>
        /// <param name="lines">楼层图实体集合</param>
        public static void RemoveOutLine(List<Polyline> lines)
        {
            if (lines == null)
                return;
            for (int i = lines.Count - 1; i >= 0; i--)
            {
                Polyline itemLine = lines[i];
                bool isInner = lines.Exists(o =>
                {
                    bool f = false;
                    if (o == null)
                        return false;
                    for (int k = 0; k < o.NumberOfVertices; k++)
                    {
                        if (IsPointInPolyline(o.GetPoint2dAt(k), itemLine))
                        {
                            f = true;
                            break;
                        }
                    }
                    return f;
                });
                if (isInner)
                {
                    lines.RemoveAt(i);
                }
            }
        }

        /// <summary>
        /// 移除内嵌的图框（包含其它所有图框的最大图框被移除）。
        /// </summary>
        /// <param name="lines">楼层图实体集合</param>
        public static void RemoveInneritLine(List<Polyline> lines)
        {
            if (lines == null)
                return;
            for (int i = lines.Count - 1; i >= 0; i--)
            {
                Polyline polyline = lines[i];
                bool isInner = lines.Exists(o =>
                {
                    bool f = true;
                    for (int k = 0; k < polyline.NumberOfVertices; k++)
                    {
                        if (!IsPointInPolyline(polyline.GetPoint2dAt(k), o))
                        {
                            f = false;
                            break;
                        }
                    }
                    return f;
                });
                if (isInner)
                {
                    lines.RemoveAt(i);
                }
            }
        }

        #endregion
    }
}
