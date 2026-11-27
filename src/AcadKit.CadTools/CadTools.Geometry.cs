using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.BoundaryRepresentation;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Application = Autodesk.AutoCAD.ApplicationServices.Application;

namespace AcadKit.CadTools
{
    /// <summary>
    /// 纯计算与坐标系：角度 / 坐标 / 包含 / 重叠。无数据库写操作，
    /// 坐标转换仅依赖 Editor。对应老 BaseTool region：
    /// 弧度/角度变换、坐标系转换、检测点是否在多段线内、线是否重叠。
    /// </summary>
    public static partial class CadTools
    {
        #region 弧度 / 角度变换（对应老 BaseTool「弧度/角度变换」）

        /// <summary>角度变弧度。</summary>
        /// <param name="degree">角度</param>
        /// <returns>弧度</returns>
        public static double DegreeToRadius(this double degree)
        {
            return degree * Math.PI / 180;
        }

        /// <summary>弧度变角度。</summary>
        /// <param name="angle">弧度</param>
        /// <returns>角度</returns>
        public static double RadiusToDegree(this double angle)
        {
            return angle * 180 / Math.PI;
        }

        /// <summary>角度转弧度（与 <see cref="DegreeToRadius(double)"/> 等价，保留别名）。</summary>
        /// <param name="degree">角度</param>
        /// <returns>弧度</returns>
        public static double DegreeToAngle(double degree)
        {
            return degree * Math.PI / 180;
        }

        /// <summary>弧度转角度（与 <see cref="RadiusToDegree(double)"/> 等价，保留别名）。</summary>
        /// <param name="angle">弧度</param>
        /// <returns>角度</returns>
        public static double AngleToDegree(double angle)
        {
            return angle * 180 / Math.PI;
        }

        /// <summary>计算两点之间的三维距离。</summary>
        /// <param name="point1">第一个点</param>
        /// <param name="point2">第二个点</param>
        /// <returns>两点距离</returns>
        public static double GetDistanceBetweenTwoPoint(Point3d point1, Point3d point2)
        {
            return Math.Sqrt((point1.X - point2.X) * (point1.X - point2.X)
                + (point1.Y - point2.Y) * (point1.Y - point2.Y)
                + (point1.Z - point2.Z) * (point1.Z - point2.Z));
        }

        /// <summary>获取起点到终点连线与 X 轴正方向的夹角（有符号，单位弧度）。</summary>
        /// <param name="startPoint">起点</param>
        /// <param name="endPoint">终点</param>
        /// <returns>与 X 轴的夹角；终点位于 Y 轴负半平面时返回负值</returns>
        public static double GetAngleToXAxis(Point3d startPoint, Point3d endPoint)
        {
            Vector3d temp = new Vector3d(1, 0, 0);
            Vector3d vsToe = startPoint.GetVectorTo(endPoint);
            return vsToe.Y > 0 ? temp.GetAngleTo(vsToe) : -temp.GetAngleTo(vsToe);
        }

        #endregion

        #region 多段线几何辅助（对应老 BaseTool「绘制直线」等 region 中的几何方法）

        /// <summary>
        /// 获取多段线的所有边（线段）；闭合时包含首尾闭合边。
        /// </summary>
        /// <param name="polyline">多段线</param>
        /// <returns>边的线段集合</returns>
        public static List<Line> GetPolylineEdges(this Polyline polyline)
        {
            List<Line> edges = new List<Line>();
            for (int i = 0; i < polyline.NumberOfVertices - 1; i++)
            {
                Point3d startPoint = polyline.GetPoint3dAt(i);
                Point3d endPoint = polyline.GetPoint3dAt(i + 1);
                Line edge = new Line(startPoint, endPoint);
                edges.Add(edge);
            }

            if (polyline.Closed)
            {
                Point3d startPoint = polyline.GetPoint3dAt(polyline.NumberOfVertices - 1);
                Point3d endPoint = polyline.GetPoint3dAt(0);
                Line edge = new Line(startPoint, endPoint);
                edges.Add(edge);
            }

            return edges;
        }

        /// <summary>
        /// 判断三个点是否在同一直线上。
        /// </summary>
        public static bool IsOnOneLine(this Point3d firstPoint, Point3d secondPoint, Point3d thirdPoint)
        {
            Vector3d v21 = secondPoint.GetVectorTo(firstPoint);
            Vector3d v23 = secondPoint.GetVectorTo(thirdPoint);
            // ★ 原实现用 double 精确比较 ==0 / ==π，浮点误差下近乎共线的点被误判；
            // 同时避免重复调用 GetAngleTo。
            double angle = v21.GetAngleTo(v23);
            return angle <= 1e-9 || angle >= Math.PI - 1e-9;
        }

        /// <summary>
        /// 判断某个点是否在两点连线之间（向量夹角方式）。
        /// </summary>
        /// <param name="startPoint">起点</param>
        /// <param name="middlePoint">中间点</param>
        /// <param name="endPoint">终点</param>
        /// <param name="allowance">容差</param>
        /// <returns>是否在两点连线之间</returns>
        public static bool IsBetweenTwoPoints(this Point3d startPoint, Point3d middlePoint, Point3d endPoint, double allowance = 0.15)
        {
            Vector3d v21 = middlePoint.GetVectorTo(startPoint);
            Vector3d v23 = middlePoint.GetVectorTo(endPoint);
            if (Math.Abs(v21.GetAngleTo(v23) - Math.PI) <= allowance)
            {
                return true;
            }
            return false;
        }

        /// <summary>
        /// 判断某个点是否在两点连线之间（距离方式）。
        /// </summary>
        /// <param name="startPoint">起点</param>
        /// <param name="middlePoint">中间点</param>
        /// <param name="endPoint">终点</param>
        /// <param name="allowance">容差</param>
        /// <returns>是否在两点连线之间</returns>
        public static bool IsBetweenTwoPointsAndOnOneLine(this Point3d startPoint, Point3d middlePoint, Point3d endPoint, double allowance = 50)
        {
            Line line = new Line(startPoint, endPoint);
            if (line.GetClosestPointTo(middlePoint, false).DistanceTo(middlePoint) <= allowance)
            {
                return true;
            }
            return false;
        }

        #endregion

        #region 坐标系转换（对应老 BaseTool「坐标系转换」）

        /// <summary>
        /// 将实体变换到 WCS 坐标。
        /// </summary>
        /// <param name="entity">实体（需已打开或为新创建的实体对象）</param>
        /// <returns>变换后的实体</returns>
        public static Entity ToWCSEntity(Entity entity)
        {
            if (entity == null)
                return null;
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null)
                return entity;
            Editor ed = doc.Editor;
            entity.TransformBy(ed.CurrentUserCoordinateSystem);
            return entity;
        }

        /// <summary>转坐标为 WCS 坐标。</summary>
        /// <param name="value">实体</param>
        public static void ToWCS(this Entity value)
        {
            if (value == null)
                return;
            Document acDoc = Application.DocumentManager.MdiActiveDocument;
            if (acDoc == null)
                return;
            Editor ed = acDoc.Editor;
            value.TransformBy(ed.CurrentUserCoordinateSystem);
        }

        /// <summary>转坐标为 UCS 坐标。</summary>
        /// <param name="value">实体</param>
        public static void ToUCS(this Entity value)
        {
            if (value == null)
                return;
            Document acDoc = Application.DocumentManager.MdiActiveDocument;
            if (acDoc == null)
                return;
            Editor ed = acDoc.Editor;
            value.TransformBy(ed.CurrentUserCoordinateSystem.Inverse());
        }

        /// <summary>将三维点转换到 WCS 坐标。</summary>
        public static Point3d PointToWCS(this Point3d point)
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null)
                return point;
            Editor ed = doc.Editor;
            Matrix3d ucsMatrix = ed.CurrentUserCoordinateSystem;
            return point.TransformBy(ucsMatrix);
        }

        /// <summary>将二维点转换到 WCS 坐标。</summary>
        public static Point2d PointToWCS(this Point2d point)
        {
            Point3d point3D = new Point3d(point.X, point.Y, 0);
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null)
                return point;
            Editor ed = doc.Editor;
            Matrix3d ucsMatrix = ed.CurrentUserCoordinateSystem;
            Point3d point3DT = point3D.TransformBy(ucsMatrix);
            return new Point2d(point3DT.X, point3DT.Y);
        }

        /// <summary>将三维点转换到 UCS 坐标。</summary>
        public static Point3d PointToUCS(this Point3d point)
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null)
                return point;
            Editor ed = doc.Editor;
            Matrix3d ucsMatrix = ed.CurrentUserCoordinateSystem.Inverse();
            return point.TransformBy(ucsMatrix);
        }

        /// <summary>将二维点转换到 UCS 坐标。</summary>
        public static Point2d PointToUCS(this Point2d point)
        {
            Point3d point3D = new Point3d(point.X, point.Y, 0);
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null)
                return point;
            Editor ed = doc.Editor;
            Matrix3d ucsMatrix = ed.CurrentUserCoordinateSystem.Inverse();
            Point3d point3DT = point3D.TransformBy(ucsMatrix);
            return new Point2d(point3DT.X, point3DT.Y);
        }

        /// <summary>
        /// 设置世界坐标（向 AutoCAD 发送 UCS 命令）。
        /// </summary>
        public static void SetWCS()
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null)
                return;

            CadTransaction.RunInteractive(doc, trans =>
            {
                string command = "UCS\nw\n";
                doc.SendStringToExecute(command, true, false, true);
            });
        }

        /// <summary>
        /// 获取 UCS→WCS 的变换矩阵（即 <see cref="Editor.CurrentUserCoordinateSystem"/>）。
        /// <para>方法名沿用历史遗留（实际返回 UCS→WCS，非 WCS→UCS）；新代码请使用
        /// <see cref="GetUcsToWcsMatrix"/>，需要反向变换时对其结果取 .Inverse()。</para>
        /// </summary>
        /// <param name="editor">编辑器</param>
        /// <returns>UCS→WCS 变换矩阵</returns>
        [Obsolete("方法名与实现不符：实际返回 UCS→WCS 矩阵。请使用 GetUcsToWcsMatrix（），或对其结果取 Inverse（）得到 WCS→UCS。")]
        public static Matrix3d GetWcsToUcsAngle(this Editor editor) => GetUcsToWcsMatrix(editor);

        /// <summary>
        /// 获取 UCS→WCS 的变换矩阵（Editor.CurrentUserCoordinateSystem 的本义）。
        /// </summary>
        /// <param name="editor">编辑器</param>
        /// <returns>UCS→WCS 变换矩阵；editor 为 null 时返回单位矩阵</returns>
        public static Matrix3d GetUcsToWcsMatrix(this Editor editor)
        {
            if (editor == null)
                return Matrix3d.Identity;
            // CurrentUserCoordinateSystem 即 UCS→WCS；Identity.Inverse() 是空操作，直接返回即可。
            return editor.CurrentUserCoordinateSystem;
        }

        /// <summary>
        /// 获取当前 UCS 相对于 WCS 的旋转角度（绕 Z 轴）。
        /// </summary>
        /// <param name="editor">编辑器</param>
        /// <returns>旋转角度（弧度），范围 0 到 2π</returns>
        public static double GetUCSRotationAngle(this Editor editor)
        {
            if (editor == null)
                return 0;
            Matrix3d ucsMatrix = editor.CurrentUserCoordinateSystem;
            CoordinateSystem3d ucsCoordSys = ucsMatrix.CoordinateSystem3d;
            Vector3d ucsXAxis = ucsCoordSys.Xaxis;

            double angle = Math.Atan2(ucsXAxis.Y, ucsXAxis.X);
            if (angle < 0)
                angle += 2 * Math.PI;
            return angle;
        }

        /// <summary>
        /// 判断当前 UCS 是否为 WCS（基于活动文档）。
        /// </summary>
        /// <returns>true 表示是 WCS</returns>
        public static bool IsCurrentUCSEqualToWCS()
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return false;

            Editor ed = doc.Editor;
            Matrix3d ucsMatrix = ed.CurrentUserCoordinateSystem;
            Tolerance tolerance = new Tolerance(1e-9, 1e-9);
            return ucsMatrix.IsEqualTo(Matrix3d.Identity, tolerance);
        }

        /// <summary>
        /// 判断当前 UCS 是否为 WCS。
        /// </summary>
        /// <param name="editor">编辑器</param>
        /// <returns>true 表示是 WCS</returns>
        public static bool IsCurrentUCSEqualToWCS(this Editor editor)
        {
            if (editor == null)
                return false;
            Matrix3d ucsMatrix = editor.CurrentUserCoordinateSystem;
            Tolerance tolerance = new Tolerance(1e-9, 1e-9);
            return ucsMatrix.IsEqualTo(Matrix3d.Identity, tolerance);
        }

        /// <summary>
        /// 获取当前坐标系详细信息。
        /// </summary>
        /// <returns>坐标系信息字符串</returns>
        public static string GetCurrentCoordinateSystemInfo()
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null) return "无法获取文档";

            Editor ed = doc.Editor;
            Matrix3d ucsMatrix = ed.CurrentUserCoordinateSystem;
            CoordinateSystem3d ucs = ucsMatrix.CoordinateSystem3d;

            bool isWcs = IsCurrentUCSEqualToWCS();

            string info = isWcs ? "当前坐标系: WCS\n" : "当前坐标系: UCS\n";
            info += $"原点: {ucs.Origin}\n";
            info += $"X轴: {ucs.Xaxis}\n";
            info += $"Y轴: {ucs.Yaxis}\n";
            info += $"Z轴: {ucs.Zaxis}\n";

            if (!isWcs)
            {
                Vector3d ucsX = ucs.Xaxis;
                double rotationAngle = Math.Atan2(ucsX.Y, ucsX.X);
                if (rotationAngle < 0) rotationAngle += 2 * Math.PI;

                info += $"XY平面旋转角度: {rotationAngle * 180 / Math.PI:F2}°\n";

                if (!ucs.Origin.IsEqualTo(Point3d.Origin, new Tolerance(0.001, 0.001)))
                {
                    double distance = ucs.Origin.DistanceTo(Point3d.Origin);
                    info += $"原点平移距离: {distance:F4}\n";
                }
            }

            return info;
        }

        #endregion

        #region 检测指定点是否在多段线区域内部（对应老 BaseTool「检测指定点是否在多段线区域内部」）

        /// <summary>
        /// 判断点相对面域的位置。
        /// </summary>
        private static PointContainment GetPointContainment(Region region, Point3d point)
        {
            PointContainment result = PointContainment.Outside;
            using (Brep brep = new Brep(region))
            {
                if (brep != null)
                {
                    using (BrepEntity brepEntity = brep.GetPointContainment(point, out result))
                    {
                        if (brepEntity is Autodesk.AutoCAD.BoundaryRepresentation.Face)
                        {
                            result = PointContainment.Inside;
                        }
                    }
                }
            }
            return result;
        }

        /// <summary>
        /// 通过面域方式判断指定点是否在多段线区域内部。
        /// </summary>
        /// <param name="polyline">多段线</param>
        /// <param name="point">指定点</param>
        /// <returns>指定点是否在多段线区域内部；异常时返回 false</returns>
        public static bool CheckPointInPolylineByRegion(Polyline polyline, Point3d point)
        {
            if (polyline == null)
                return false;
            bool result = false;

            DBObjectCollection curves = new DBObjectCollection
            {
                polyline
            };
            try
            {
                using (DBObjectCollection regions = Region.CreateFromCurves(curves))
                {
                    using (Region region = (Region)regions[0])
                    {
                        PointContainment pc = GetPointContainment(region, point);
                        result = pc == PointContainment.Inside;
                    }
                }
            }
            catch (System.Exception)
            {
                // 与老实现一致：异常时返回 false（原实现此处记录 ES 日志，共享层不依赖日志组件）
            }

            return result;
        }

        /// <summary>
        /// 通过射线方式判断指定点是否在多段线区域内部。
        /// </summary>
        /// <param name="polyline">多段线</param>
        /// <param name="point">指定点</param>
        /// <param name="onEdgeAsInside">点在多段线顶点或边上时是否视为内部（默认 false）</param>
        /// <returns>指定点是否在多段线区域内部</returns>
        public static bool CheckPointInPolylineByRay(Polyline polyline, Point3d point, bool onEdgeAsInside = false)
        {
            if (polyline == null)
                return false;
            bool result = false;

            List<Line> edges = GetPolylineEdges(polyline);
            try
            {
                foreach (Line edge in edges)
                {
                    if (IsBetweenTwoPointsAndOnOneLine(edge.StartPoint, point, edge.EndPoint, 0.1))
                    {
                        return onEdgeAsInside;
                    }
                }
            }
            finally
            {
                // ★ GetPolylineEdges 创建的 Line 持有非托管句柄，调用方必须释放。
                foreach (Line edge in edges) edge.Dispose();
            }

            double degree = 0;
            while (degree < 360)
            {
                double X = point.X + 1 * Math.Cos(DegreeToRadius(degree));
                double Y = point.Y + 1 * Math.Sin(DegreeToRadius(degree));
                Point3d endpoint = new Point3d(X, Y, 0);

                // ★ Ray 是 DBObject，每轮 new 都必须释放，否则句柄泄漏。
                using (Ray ray = new Ray
                {
                    BasePoint = point,
                    SecondPoint = endpoint
                })
                {

                Point3dCollection point3Ds = new Point3dCollection();
                polyline.IntersectWith(ray, Intersect.OnBothOperands, point3Ds, IntPtr.Zero, IntPtr.Zero);
                if (point3Ds.Count > 0)
                {
                    bool hasVertice = false;
                    foreach (Point3d intersectPoint in point3Ds)
                    {
                        for (int i = 0; i < polyline.NumberOfVertices; i++)
                        {
                            if (polyline.GetPoint3dAt(i).DistanceTo(intersectPoint) < 0.1)
                            {
                                hasVertice = true;
                                break;
                            }
                        }
                        if (hasVertice)
                        {
                            break;
                        }
                    }

                    if (hasVertice)
                    {
                        degree += 2;
                        continue;
                    }
                    else
                    {
                        return point3Ds.Count % 2 != 0;
                    }
                }
                else
                {
                    return false;
                }
                } // using (Ray)
            }

            return result;
        }

        #endregion

        #region 线是否重叠（对应老 BaseTool「线是否重叠」）

        /// <summary>
        /// 判断两条 CAD 直线是否存在重叠（完全或部分重叠）。
        /// </summary>
        /// <param name="line1">第一条直线</param>
        /// <param name="line2">第二条直线</param>
        /// <param name="tolerance">容差</param>
        /// <returns>true 表示存在重叠</returns>
        public static bool IsLinesOverlapped(Line line1, Line line2, double tolerance = 1e-9)
        {
            if (line1 == null || line2 == null)
                return false;

            if (IsZeroLengthLine(line1, tolerance) || IsZeroLengthLine(line2, tolerance))
            {
                return false;
            }

            bool isCollinear = IsLinesCollinear(line1, line2, tolerance);
            if (!isCollinear)
            {
                return false;
            }

            return IsCollinearLineRangeOverlapped(line1, line2, tolerance);
        }

        /// <summary>判断直线是否为零长度直线。</summary>
        private static bool IsZeroLengthLine(Line line, double tolerance)
        {
            return line.StartPoint.DistanceTo(line.EndPoint) < tolerance;
        }

        /// <summary>判断两条直线是否共线（向量叉乘）。</summary>
        private static bool IsLinesCollinear(Line line1, Line line2, double tolerance)
        {
            Point3d p1 = line1.StartPoint;
            Point3d p2 = line1.EndPoint;
            Point3d p3 = line2.StartPoint;
            Point3d p4 = line2.EndPoint;

            Vector3d v1 = p2 - p1;
            Vector3d v2 = p3 - p1;
            Vector3d v3 = p4 - p1;

            // ★ 叉乘模长 = |v1||v2|sinθ，量纲是长度平方：长线段会被放大、短线段被缩小，
            // 固定阈值 1e-9 对尺度敏感。除以模长归一化后比较 sinθ，与线段长度无关。
            double len1 = v1.Length;
            if (len1 <= tolerance) return false;
            double len2 = v2.Length;
            double len3 = v3.Length;
            double cross1 = len2 <= tolerance ? 0 : v1.CrossProduct(v2).Length / (len1 * len2);
            double cross2 = len3 <= tolerance ? 0 : v1.CrossProduct(v3).Length / (len1 * len3);

            return cross1 < tolerance && cross2 < tolerance;
        }

        /// <summary>判断两条共线直线的线段区间是否有交集。</summary>
        private static bool IsCollinearLineRangeOverlapped(Line line1, Line line2, double tolerance)
        {
            Point3d origin = line1.StartPoint;
            Vector3d projectionAxis = (line1.EndPoint - origin).GetNormal();

            double t1_start = ProjectPointToAxis(origin, projectionAxis, line1.StartPoint);
            double t1_end = ProjectPointToAxis(origin, projectionAxis, line1.EndPoint);
            double t2_start = ProjectPointToAxis(origin, projectionAxis, line2.StartPoint);
            double t2_end = ProjectPointToAxis(origin, projectionAxis, line2.EndPoint);

            (double min1, double max1) = NormalizeRange(t1_start, t1_end);
            (double min2, double max2) = NormalizeRange(t2_start, t2_end);

            bool hasBasicOverlap = (min1 - tolerance) <= max2 && (min2 - tolerance) <= max1;
            if (!hasBasicOverlap)
            {
                return false;
            }

            bool isOnlyEndpointTouch =
                (Math.Abs(max1 - min2) < tolerance) ||
                (Math.Abs(max2 - min1) < tolerance) ||
                (Math.Abs(min1 - max2) < tolerance) ||
                (Math.Abs(min2 - max1) < tolerance);

            return hasBasicOverlap && !isOnlyEndpointTouch;
        }

        /// <summary>将点投影到指定轴上，返回一维投影值。</summary>
        private static double ProjectPointToAxis(Point3d origin, Vector3d axis, Point3d point)
        {
            Vector3d pointToOrigin = point - origin;
            return pointToOrigin.DotProduct(axis);
        }

        /// <summary>标准化区间，确保 min &lt;= max。</summary>
        private static (double min, double max) NormalizeRange(double a, double b)
        {
            return a < b ? (a, b) : (b, a);
        }

        #endregion

        #region 几何纯计算补充（对应老 BaseTool 几何判断/绘制辅助 剩余方法）

        /// <summary>判断两条直线是否垂直。</summary>
        /// <param name="line1">直线 1</param>
        /// <param name="line2">直线 2</param>
        /// <param name="allowance">容差</param>
        /// <returns>是否垂直</returns>
        public static bool Perpendicular(Line line1, Line line2, double allowance)
        {
            if (line1 == null || line2 == null)
                return false;
            LineSegment3d l1 = new LineSegment3d(line1.StartPoint, line1.EndPoint);
            LineSegment3d l2 = new LineSegment3d(line2.StartPoint, line2.EndPoint);
            Tolerance tol = new Tolerance(allowance, allowance);
            return l1.IsPerpendicularTo(l2, tol);
        }

        /// <summary>获取两条线段端点间的最短距离。</summary>
        /// <param name="line">源线段</param>
        /// <param name="targetLine">目标线段</param>
        /// <returns>两条线段的最短距离</returns>
        public static double GetClosestDistanceBetweenTwoLines(Line line, Line targetLine)
        {
            if (line == null || targetLine == null)
                return double.MaxValue;
            // ★ 原实现用 GetClosestPointTo(point, extend:true)：把目标线无限延长取最近点，
            // 平行错位线段会返回到延长线的垂距（偏小，如 9 单位间隔返回 1）。
            // 改为两条线段双向取端点最近点（extend:false）的最小值，得到真实线段间距。
            double d1 = targetLine.GetClosestPointTo(line.StartPoint, false).DistanceTo(line.StartPoint);
            double d2 = targetLine.GetClosestPointTo(line.EndPoint, false).DistanceTo(line.EndPoint);
            double d3 = line.GetClosestPointTo(targetLine.StartPoint, false).DistanceTo(targetLine.StartPoint);
            double d4 = line.GetClosestPointTo(targetLine.EndPoint, false).DistanceTo(targetLine.EndPoint);
            return Math.Min(Math.Min(d1, d2), Math.Min(d3, d4));
        }

        /// <summary>判断两条平行线是否同向（仅适用于平行线）。</summary>
        /// <param name="line1">直线 1</param>
        /// <param name="line2">直线 2</param>
        /// <returns>同向返回 true，反向返回 false</returns>
        public static bool CheckParallelLinesInSameDirection(Line line1, Line line2)
        {
            if (line1 == null || line2 == null)
                return false;
            Vector2d direction1 = new Vector2d(line1.EndPoint.X - line1.StartPoint.X, line1.EndPoint.Y - line1.StartPoint.Y);
            Vector2d direction2 = new Vector2d(line2.EndPoint.X - line2.StartPoint.X, line2.EndPoint.Y - line2.StartPoint.Y);
            // ★ 原实现要求 X/Y 分量同时同号：水平线（Y=0）或竖直线（X=0）恒返回 false。
            // 点积对任意方向的同向平行线均正确。
            return direction1.X * direction2.X + direction1.Y * direction2.Y > 0;
        }

        /// <summary>判断二维点是否在多段线顶点包围盒内部（严格小于边界）。</summary>
        /// <param name="point">点</param>
        /// <param name="line">多段线</param>
        /// <returns>是否在包围盒内部</returns>
        public static bool IsPointInPolyline(Point2d point, Polyline line)
        {
            if (line == null)
                return false;
            List<Point2d> linePoint = new List<Point2d>();
            for (int i = 0; i < line.NumberOfVertices; i++)
            {
                linePoint.Add(line.GetPoint2dAt(i));
            }
            if (linePoint.Count == 0)
                return false;

            double minX = linePoint.Min(x => x.X);
            double maxX = linePoint.Max(x => x.X);
            double minY = linePoint.Min(x => x.Y);
            double maxY = linePoint.Max(x => x.Y);
            return maxX > point.X && minX < point.X && maxY > point.Y && minY < point.Y;
        }

        /// <summary>获取多段线的范围（最小点/最大点，坐标取整）。</summary>
        /// <param name="pyLine">多段线</param>
        /// <param name="ptMin">最小点</param>
        /// <param name="ptMax">最大点</param>
        public static void GetPolyLineMixMax(Polyline pyLine, out Point3d ptMin, out Point3d ptMax)
        {
            ptMin = Point3d.Origin;
            ptMax = Point3d.Origin;
            if (pyLine == null)
                return;

            List<Point3d> borderList = new List<Point3d>();
            for (int i = 0; i < pyLine.NumberOfVertices; i++)
            {
                Point3d p = pyLine.GetPoint3dAt(i);
                borderList.Add(new Point3d(Math.Round(p.X), Math.Round(p.Y), Math.Round(p.Z)));
            }
            if (borderList.Count > 0)
            {
                ptMin = new Point3d(borderList.Min(x => x.X), borderList.Min(x => x.Y), 0);
                ptMax = new Point3d(borderList.Max(x => x.X), borderList.Max(x => x.Y), 0);
            }
        }

        /// <summary>射线法判断点是否在多段线范围内。</summary>
        /// <param name="pyLine">多段线</param>
        /// <param name="pt">点</param>
        /// <param name="lineGap">射线长度</param>
        /// <returns>是否在范围内</returns>
        public static bool CheckPointInPolyLine(Polyline pyLine, Point3d pt, double lineGap)
        {
            if (pyLine == null)
                return false;

            bool flag = true;
            using (Line line = new Line(pt, pt.Add(new Vector3d(1.0, 0.0, 0.0) * lineGap)))
            {
                Point3dCollection pts = new Point3dCollection();
                pyLine.IntersectWith(line, Intersect.OnBothOperands, pts, IntPtr.Zero, IntPtr.Zero);
                List<Point3d> list = pts.Cast<Point3d>().Distinct().ToList();
                if (list.Count == 0 || list.Count % 2 != 1)
                {
                    flag = false;
                }
            }

            bool flag2 = true;
            using (Line line2 = new Line(pt, pt.Add(new Vector3d(0.0, 1.0, 0.0) * lineGap)))
            {
                Point3dCollection pts2 = new Point3dCollection();
                pyLine.IntersectWith(line2, Intersect.OnBothOperands, pts2, IntPtr.Zero, IntPtr.Zero);
                List<Point3d> list2 = pts2.Cast<Point3d>().Distinct().ToList();
                if (list2.Count == 0 || list2.Count % 2 != 1)
                {
                    flag2 = false;
                }
            }

            return flag || flag2;
        }

        /// <summary>判断点是否在区域（点集）内：点数≥4 用射线法，否则用包围盒判断。</summary>
        /// <param name="p">点</param>
        /// <param name="points">区域点集</param>
        /// <param name="tolerance">允许误差</param>
        /// <returns>是否在区域内</returns>
        public static bool IsInside(Point3d p, List<Point3d> points, double tolerance = 0.1)
        {
            if (points == null || points.Count == 0)
                return false;

            double leftX = points.Min(x => x.X);
            double rightX = points.Max(x => x.X);
            double topY = points.Max(x => x.Y);
            double bottomY = points.Min(x => x.Y);

            if (points.Count >= 4)
            {
                Polyline pyLine = new Polyline();
                for (int i = 0; i < points.Count; i++)
                {
                    pyLine.AddVertexAt(i, new Point2d(points[i].X, points[i].Y), 0, 0, 0);
                }
                pyLine.Closed = true;
                double gapLength = Math.Max(Math.Abs(leftX - rightX), Math.Abs(topY - bottomY)) * 9000;
                return CheckPointInPolyLine(pyLine, p, gapLength);
            }

            if (p.X < leftX - tolerance || p.X > rightX + tolerance)
                return false;
            if (p.Y > topY + tolerance || p.Y < bottomY - tolerance)
                return false;
            return true;
        }

        /// <summary>判断点是否与点集中某个点重合（距离小于容差）。</summary>
        /// <param name="p">点</param>
        /// <param name="points">点集</param>
        /// <param name="tolerance">容差</param>
        /// <returns>是否重合</returns>
        public static bool IsIntersect(Point3d p, List<Point3d> points, double tolerance = 0.1)
        {
            if (points == null)
                return false;
            return points.Any(x => Math.Abs(x.DistanceTo(p)) < tolerance);
        }

        /// <summary>获取两点方向向量的角度（相对 X 轴正方向，度）。</summary>
        /// <param name="pt">起点</param>
        /// <param name="nextPt">终点</param>
        /// <returns>角度（度）</returns>
        public static double GetRotationAngle(Point3d pt, Point3d nextPt)
        {
            Vector3d vector3d = pt - nextPt;
            Vector3d vector = new Vector3d(1.0, 0.0, 0.0);
            double angleTo = vector3d.GetAngleTo(vector);
            return angleTo * 180.0 / Math.PI;
        }

        /// <summary>判断两点距离是否在指定范围内。</summary>
        /// <param name="gapLength">最大距离</param>
        /// <param name="pt1">点 1</param>
        /// <param name="pt2">点 2</param>
        /// <returns>是否在范围内</returns>
        public static bool IsDistanceGap(double gapLength, Point3d pt1, Point3d pt2)
        {
            double gapS = pt1.DistanceTo(pt2);
            return gapS <= gapLength;
        }

        /// <summary>判断两条多段线是否相交（考虑子线段，支持闭合多段线）。</summary>
        /// <param name="pline1">多段线 1</param>
        /// <param name="pline2">多段线 2</param>
        /// <returns>是否相交</returns>
        public static bool ArePolylinesIntersecting(Polyline pline1, Polyline pline2)
        {
            if (pline1 == null || pline2 == null)
                return false;

            Point3dCollection intersections = new Point3dCollection();
            pline1.IntersectWith(pline2, Intersect.OnBothOperands, intersections, IntPtr.Zero, IntPtr.Zero);
            if (intersections.Count > 0)
                return true;

            int count1 = pline1.NumberOfVertices - 1 + (pline1.Closed ? 1 : 0);
            int count2 = pline2.NumberOfVertices - 1 + (pline2.Closed ? 1 : 0);
            for (int i = 0; i < count1; i++)
            {
                Point3d p1 = pline1.GetPoint3dAt(i);
                Point3d p2 = pline1.GetPoint3dAt((i + 1) % pline1.NumberOfVertices);
                using (Line seg1 = new Line(p1, p2))
                {
                    for (int j = 0; j < count2; j++)
                    {
                        Point3d q1 = pline2.GetPoint3dAt(j);
                        Point3d q2 = pline2.GetPoint3dAt((j + 1) % pline2.NumberOfVertices);
                        using (Line seg2 = new Line(q1, q2))
                        {
                            Point3dCollection segIntersections = new Point3dCollection();
                            seg1.IntersectWith(seg2, Intersect.OnBothOperands, segIntersections, IntPtr.Zero, IntPtr.Zero);
                            if (segIntersections.Count > 0)
                                return true;
                        }
                    }
                }
            }
            return false;
        }

        /// <summary>判断直线是否与围合点集（多边形）相交。</summary>
        /// <param name="line">直线（不修改原实体）</param>
        /// <param name="enclosePoints">围合点集</param>
        /// <returns>是否相交</returns>
        public static bool IsLineIntersectWithEnclosePoints(Line line, List<Point3d> enclosePoints)
        {
            if (line == null || enclosePoints == null || enclosePoints.Count < 2)
                return false;

            List<Point3d> pts = new List<Point3d>(enclosePoints);
            if (pts[0].DistanceTo(pts[pts.Count - 1]) > 1)
            {
                pts.Add(pts[0]);
            }

            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc != null)
            {
                using (Line lineUcs = (Line)line.Clone())
                {
                    lineUcs.TransformBy(doc.Editor.CurrentUserCoordinateSystem.Inverse());
                    for (int i = 1; i < pts.Count; i++)
                    {
                        Point3d prePoint = pts[i - 1].PointToUCS();
                        Point3d currentPoint = pts[i].PointToUCS();
                        using (Line newLine = new Line(prePoint, currentPoint))
                        {
                            Point3dCollection intersections = new Point3dCollection();
                            lineUcs.IntersectWith(newLine, Intersect.OnBothOperands, intersections, IntPtr.Zero, IntPtr.Zero);
                            if (intersections.Count > 0)
                                return true;
                        }
                    }
                }
            }
            else
            {
                for (int i = 1; i < pts.Count; i++)
                {
                    using (Line newLine = new Line(pts[i - 1], pts[i]))
                    {
                        Point3dCollection intersections = new Point3dCollection();
                        line.IntersectWith(newLine, Intersect.OnBothOperands, intersections, IntPtr.Zero, IntPtr.Zero);
                        if (intersections.Count > 0)
                            return true;
                    }
                }
            }
            return false;
        }

        /// <summary>
        /// 校验多段线集合的连通性，返回与第一条所在连通分量不相连的多段线。
        /// </summary>
        /// <param name="lines">多段线集合</param>
        /// <returns>不连通的多段线（副本）</returns>
        public static List<Polyline> VallidatePolylineConsistency(List<Polyline> lines)
        {
            if (lines == null || lines.Count == 0)
                return new List<Polyline>();

            List<Polyline> copyLines = lines.Where(x => x != null && x.Length > 0).ToList();
            if (copyLines.Count == 0)
                return new List<Polyline>();

            List<Polyline> consistencyList = new List<Polyline> { copyLines[0] };
            copyLines.RemoveAt(0);

            while (copyLines.Count > 0)
            {
                List<int> indexs = new List<int>();
                foreach (Polyline consist in consistencyList)
                {
                    for (int i = 0; i < copyLines.Count; i++)
                    {
                        if (ArePolylinesIntersecting(copyLines[i], consist))
                        {
                            indexs.Add(i);
                        }
                    }
                }
                if (indexs.Count == 0)
                    break;

                indexs = indexs.Distinct().OrderBy(x => x).ToList();
                foreach (int index in indexs)
                {
                    consistencyList.Add(copyLines[index]);
                }
                for (int i = indexs.Count - 1; i >= 0; i--)
                {
                    copyLines.RemoveAt(indexs[i]);
                }
            }
            return copyLines;
        }

        /// <summary>将多段线转换为直线集合。</summary>
        /// <param name="polyline">多段线</param>
        /// <returns>直线集合</returns>
        public static List<Line> PolylineToLine(Polyline polyline)
        {
            List<Line> retLines = new List<Line>();
            if (polyline == null)
                return retLines;
            for (int i = 1; i < polyline.NumberOfVertices; i++)
            {
                Point3d point1 = polyline.GetPoint3dAt(i - 1);
                Point3d point2 = polyline.GetPoint3dAt(i);
                retLines.Add(new Line(point1, point2));
            }
            return retLines;
        }

        #endregion

        #region 点/多段线/方差（第⑤批移植）

        /// <summary>获取多段线的所有顶点。</summary>
        /// <param name="line">多段线</param>
        /// <returns>顶点集合</returns>
        public static List<Point3d> GetPolylinePoints(Polyline line)
        {
            List<Point3d> retPoints = new List<Point3d>();
            if (line == null)
                return retPoints;
            for (int i = 0; i < line.NumberOfVertices; i++)
            {
                retPoints.Add(line.GetPoint3dAt(i));
            }
            return retPoints;
        }

        /// <summary>获取多段线的所有顶点。</summary>
        /// <param name="pyLine">多段线</param>
        /// <returns>顶点集合</returns>
        public static List<Point3d> GetPolyLinePoint(Polyline pyLine)
        {
            List<Point3d> returnValue = new List<Point3d>();
            if (pyLine != null)
            {
                for (int i = 0; i < pyLine.NumberOfVertices; i++)
                {
                    returnValue.Add(pyLine.GetPoint3dAt(i));
                }
            }
            return returnValue;
        }

        /// <summary>获取多段线的中心点（按全部顶点均值计算）。</summary>
        /// <param name="pyLine">多段线</param>
        /// <returns>中心点</returns>
        public static Point3d GetPolyLinePointCenter(Polyline pyLine)
        {
            Point3d returnPoint = new Point3d();
            if (pyLine != null)
            {
                List<Point3d> pyList = new List<Point3d>();
                for (int i = 0; i < pyLine.NumberOfVertices; i++)
                {
                    pyList.Add(pyLine.GetPoint3dAt(i));
                }
                returnPoint = GetPolyLineCenter(pyList);
            }
            return returnPoint;
        }

        /// <summary>获取点列表的中心点（按全部顶点均值计算）。</summary>
        /// <param name="pyList">点位列表</param>
        /// <returns>中心点；列表为 null 或空时返回 (0,0,0)</returns>
        public static Point3d GetPolyLinePointCenter(List<Point3d> pyList)
        {
            Point3d returnPoint = new Point3d();
            // ★ 原判断 Count == 4 会让 5 点及以上的多段线返回原点，与"全部顶点均值"注释不符。
            if (pyList != null && pyList.Count > 0)
            {
                returnPoint = GetPolyLineCenter(pyList);
            }
            return returnPoint;
        }

        /// <summary>根据 ObjectId 获取多段线的中心点。</summary>
        /// <param name="db">数据库</param>
        /// <param name="entId">多段线 ObjectId</param>
        /// <returns>中心点</returns>
        public static Point3d GetPolyLinePointCenter(Database db, ObjectId entId)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));

            return CadTransaction.Read(db, trans =>
            {
                if (entId == ObjectId.Null || !entId.IsValid || entId.IsErased)
                    return new Point3d();
                Polyline pyLine = trans.GetObject(entId, OpenMode.ForRead, false) as Polyline;
                if (pyLine == null)
                    return new Point3d();
                return GetPolyLineCenter(GetPolyLinePoint(pyLine));
            });
        }

        /// <summary>按全部顶点计算中心点坐标（保留 Z 均值）。</summary>
        private static Point3d GetPolyLineCenter(List<Point3d> pyList)
        {
            // ★ 原实现固定取前 4 点且 Z 归零：<4 抛 IndexOutOfRange，>4 忽略其余顶点。
            if (pyList == null || pyList.Count == 0) return new Point3d();
            double centerX = pyList.Average(p => p.X);
            double centerY = pyList.Average(p => p.Y);
            double centerZ = pyList.Average(p => p.Z);
            return new Point3d(centerX, centerY, centerZ);
        }

        /// <summary>获取点集中距离指定点最近的点。</summary>
        /// <param name="point">基准点</param>
        /// <param name="point3Ds">点集</param>
        /// <returns>最近点；点集为空时返回基准点</returns>
        public static Point3d GetClosestPoint(Point3d point, List<Point3d> point3Ds)
        {
            if (point3Ds == null || point3Ds.Count == 0)
                return point;
            Point3d closestPoint = point;
            double minDis = double.MaxValue;
            foreach (Point3d p in point3Ds)
            {
                double dis = point.DistanceTo(p);
                if (dis < minDis)
                {
                    closestPoint = p;
                    minDis = dis;
                }
            }
            return closestPoint;
        }

        /// <summary>点相加（点1 + 点2 × 比例）。</summary>
        /// <param name="point1">点1</param>
        /// <param name="point2">点2</param>
        /// <param name="scale">放大比例</param>
        /// <returns>相加后的点</returns>
        public static Point3d PointAdd(Point3d point1, Point3d point2, double scale = 1)
        {
            return new Point3d(point1.X + point2.X * scale, point1.Y + point2.Y * scale, point1.Z + point2.Z * scale);
        }

        /// <summary>点相加（点1 + 坐标分量 × 比例）。</summary>
        /// <param name="point1">点1</param>
        /// <param name="x">X 分量</param>
        /// <param name="y">Y 分量</param>
        /// <param name="z">Z 分量</param>
        /// <param name="scale">放大比例</param>
        /// <returns>相加后的点</returns>
        public static Point3d Add(Point3d point1, double x, double y, double z = 0, double scale = 1)
        {
            return PointAdd(point1, new Point3d(x, y, z), scale);
        }

        /// <summary>获取两点连线的中点。</summary>
        /// <param name="point1">点1</param>
        /// <param name="point2">点2</param>
        /// <returns>中点</returns>
        public static Point3d GetCenterPointBetweenTwoPoint(Point3d point1, Point3d point2)
        {
            return new Point3d((point1.X + point2.X) / 2.0, (point1.Y + point2.Y) / 2.0, (point1.Z + point2.Z) / 2.0);
        }

        /// <summary>按分布方式排序点（X 轴分布按 X 升序，Y 轴分布按 Y 升序）。</summary>
        /// <param name="points">点集</param>
        /// <returns>排序后的点集</returns>
        public static List<Point3d> GetSortPoints(List<Point3d> points)
        {
            if (points == null)
                return new List<Point3d>();
            (double xVariance, double yVariance) = GetPointVariance(points);
            int layoutType = GetLayoutType(xVariance, yVariance);
            if (layoutType == 0)
            {
                return points.OrderBy(x => x.X).ToList();
            }
            return points.OrderBy(x => x.Y).ToList();
        }

        /// <summary>获取点集 X 轴与 Y 轴的方差（总体方差）。</summary>
        /// <param name="points">点集</param>
        /// <returns>item1：X 轴方差；item2：Y 轴方差</returns>
        public static (double, double) GetPointVariance(List<Point3d> points)
        {
            if (points == null || points.Count == 0)
                return (0, 0);
            List<double> xdata = points.Select(x => x.X).ToList();
            List<double> ydata = points.Select(x => x.Y).ToList();
            return (Variance(xdata), Variance(ydata));
        }

        /// <summary>根据方差判断分布方式。</summary>
        /// <param name="xvariance">X 轴方差</param>
        /// <param name="yvariance">Y 轴方差</param>
        /// <returns>0：X 轴分布；1：Y 轴分布</returns>
        public static int GetLayoutType(double xvariance, double yvariance)
        {
            return xvariance > yvariance ? 0 : 1;
        }

        /// <summary>计算总体方差。</summary>
        private static double Variance(List<double> data)
        {
            if (data == null || data.Count == 0)
                return 0;
            double avg = data.Average();
            double variance = 0;
            foreach (double item in data)
            {
                variance += Math.Pow(item - avg, 2);
            }
            return variance / data.Count;
        }

        #endregion
    }
}
