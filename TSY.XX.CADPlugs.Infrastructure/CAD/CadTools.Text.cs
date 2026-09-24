using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.GraphicsInterface;

namespace TSY.XX.CADPlugs.Infrastructure.CAD
{
    /// <summary>
    /// 文字样式 / 标注 / 堆叠。对应老 BaseTool region：文字样式、标注、添加注释（AddDimStyle）、文字堆叠。
    /// </summary>
    /// <remarks>
    /// 相对老实现的隐患修复：
    /// 1) AddTextStyle / SetTextStyleProp 原为隐式 GetObject（依赖活动事务），统一改为显式 trans.GetObject + Run 模板；
    /// 2) 原 AddTextStyle 误用 db.TransactionManager.AddNewlyCreatedDBObject，改为 trans.AddNewlyCreatedDBObject 并统一 Commit；
    /// 3) AddTextStyle(string,...) 移除模块耦合的 ElasticLogger 依赖，字体创建失败时静默回退宋体（行为等价）；
    /// 4) SetTextStyleProp 增加 styleId 有效性校验，避免无效 Id 抛异常；
    /// 5) StackText 增加 stackType 数组索引越界保护。
    /// </remarks>
    public static partial class CadTools
    {
        #region 注释样式（对应老 BaseTool「添加注释（AddDimStyle）」）

        /// <summary>
        /// 添加注释（标注）样式；已存在则直接返回其 Id。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="dimStyleName">注释样式名</param>
        /// <returns>样式 Id；无效样式名返回 ObjectId.Null</returns>
        public static ObjectId AddDimStyle(Database db, string dimStyleName)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (string.IsNullOrWhiteSpace(dimStyleName))
                return ObjectId.Null;

            return CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                DimStyleTable dst = (DimStyleTable)trans.GetObject(db.DimStyleTableId, OpenMode.ForRead);
                if (!dst.Has(dimStyleName))
                {
                    DimStyleTableRecord dstr = new DimStyleTableRecord { Name = dimStyleName };
                    dst.UpgradeOpen();
                    ObjectId id = dst.Add(dstr);
                    trans.AddNewlyCreatedDBObject(dstr, true);
                    return id;
                }
                return dst[dimStyleName];
            });
        }

        /// <summary>
        /// 添加注释（标注）样式（基于活动文档）。
        /// </summary>
        /// <param name="dimStyleName">注释样式名</param>
        /// <returns>样式 Id</returns>
        public static ObjectId AddDimStyle(string dimStyleName)
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null)
                return ObjectId.Null;
            return AddDimStyle(doc.Database, dimStyleName);
        }

        #endregion

        #region 文字样式（对应老 BaseTool「文字样式」）

        /// <summary>
        /// 创建新的文字样式（指定字体文件与大字体文件）；已存在则直接返回其 Id。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="styleName">文字样式名</param>
        /// <param name="fontFilename">字体文件名</param>
        /// <param name="bigFontFilename">大字体文件名</param>
        /// <returns>文字样式 Id</returns>
        public static ObjectId AddTextStyle(Database db, string styleName, string fontFilename, string bigFontFilename)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (string.IsNullOrWhiteSpace(styleName))
                return ObjectId.Null;

            return CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                TextStyleTable st = (TextStyleTable)trans.GetObject(db.TextStyleTableId, OpenMode.ForRead);
                if (!st.Has(styleName))
                {
                    TextStyleTableRecord str = new TextStyleTableRecord
                    {
                        Name = styleName,
                        FileName = fontFilename,
                        BigFontFileName = bigFontFilename
                    };
                    st.UpgradeOpen();
                    st.Add(str);
                    trans.AddNewlyCreatedDBObject(str, true);
                    st.DowngradeOpen();
                }
                return st[styleName];
            });
        }

        /// <summary>
        /// 创建新的文字样式（无需大字体）；已存在则直接返回其 Id。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="styleName">文字样式名</param>
        /// <param name="fontFilename">字体文件名</param>
        /// <returns>文字样式 Id</returns>
        public static ObjectId AddTextStyle(Database db, string styleName, string fontFilename)
        {
            return AddTextStyle(db, styleName, fontFilename, "");
        }

        /// <summary>
        /// 添加字体样式（按字体名 + 粗体/斜体/宽度因子/字符集）；已存在则直接返回其 Id。
        /// 字体创建失败时回退为宋体（与原实现一致，但不依赖日志组件）。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="styleName">文字样式名</param>
        /// <param name="fontName">字体名</param>
        /// <param name="bold">是否加粗</param>
        /// <param name="italic">是否斜体</param>
        /// <param name="widthFactor">宽度因子</param>
        /// <param name="charset">字符集</param>
        /// <returns>文字样式 Id</returns>
        public static ObjectId AddTextStyle(Database db, string styleName, string fontName, bool bold = false, bool italic = false, double widthFactor = 0.7, int charset = 134)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (string.IsNullOrWhiteSpace(styleName))
                return ObjectId.Null;

            return CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                TextStyleTable st = (TextStyleTable)trans.GetObject(db.TextStyleTableId, OpenMode.ForRead);
                if (st.Has(styleName))
                    return st[styleName];

                TextStyleTableRecord str = new TextStyleTableRecord { Name = styleName };
                try
                {
                    str.Font = new FontDescriptor(fontName, bold, italic, charset, 0);
                }
                catch (System.Exception)
                {
                    str.Font = new FontDescriptor("宋体", bold, italic, charset, 0);
                }
                str.XScale = widthFactor;
                st.UpgradeOpen();
                st.Add(str);
                trans.AddNewlyCreatedDBObject(str, true);
                st.DowngradeOpen();
                return st[styleName];
            });
        }

        /// <summary>
        /// 设置文字样式属性。
        /// </summary>
        /// <param name="db">数据库</param>
        /// <param name="styleId">文字样式 Id（无效时忽略）</param>
        /// <param name="textSize">文字高度</param>
        /// <param name="xscale">宽度因子</param>
        /// <param name="obliquingAngle">倾斜角度</param>
        /// <param name="isVertical">是否垂直</param>
        /// <param name="upSideDown">是否上下颠倒</param>
        /// <param name="backwards">是否反向</param>
        /// <param name="annotative">是否有注释性</param>
        /// <param name="paperOrientation">文字方向与布局是否匹配</param>
        public static void SetTextStyleProp(Database db, ObjectId styleId, double textSize, double xscale, double obliquingAngle, bool isVertical, bool upSideDown, bool backwards, AnnotativeStates annotative, bool paperOrientation)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));

            CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                if (styleId == ObjectId.Null || !styleId.IsValid)
                    return;

                TextStyleTableRecord str = trans.GetObject(styleId, OpenMode.ForWrite) as TextStyleTableRecord;
                if (str == null)
                    return;

                str.TextSize = textSize;
                str.XScale = xscale;
                str.ObliquingAngle = obliquingAngle;
                str.IsVertical = isVertical;
                str.FlagBits = (byte)0;
                str.FlagBits += upSideDown ? (byte)2 : (byte)0;
                str.FlagBits += backwards ? (byte)4 : (byte)0;
                str.Annotative = annotative;
                str.SetPaperOrientation(paperOrientation);
            });
        }

        /// <summary>
        /// 获取指定文档的首选文字样式（按 preferredStyleNames 顺序查找，未命中时返回当前默认样式）。
        /// </summary>
        /// <param name="doc">CAD 文档</param>
        /// <param name="preferredStyleNames">首选样式名列表；null 时使用默认 {"XXZT", "-宋体"}</param>
        /// <returns>文字样式 Id</returns>
        public static ObjectId GetXXTextStyle(Document doc, string[] preferredStyleNames = null)
        {
            if (doc == null)
                return ObjectId.Null;
            Database db = doc.Database;
            string[] preferred = preferredStyleNames ?? new[] { "XXZT", "-宋体" };

            return CadTransaction.Read(db, trans =>
            {
                ObjectId textStyleId = db.Textstyle;
                TextStyleTable tst = (TextStyleTable)trans.GetObject(db.TextStyleTableId, OpenMode.ForRead);
                foreach (string name in preferred)
                {
                    if (tst.Has(name))
                    {
                        textStyleId = tst[name];
                        break;
                    }
                }
                return textStyleId;
            });
        }

        /// <summary>
        /// 获取活动文档的首选文字样式（按默认首选样式名查找，未命中时返回当前默认样式）。
        /// </summary>
        /// <returns>文字样式 Id</returns>
        public static ObjectId GetXXTextStyle()
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            if (doc == null)
                return ObjectId.Null;
            return GetXXTextStyle(doc);
        }

        #endregion

        #region 标注（对应老 BaseTool「标注」）

        /// <summary>
        /// 以默认样式由两条尺寸界线原点和尺寸文本位置创建转角标注实体（仅构造，不写入数据库）。
        /// </summary>
        /// <param name="pt1">标注点1</param>
        /// <param name="pt2">标注点2</param>
        /// <param name="ptText">标注文本定位点</param>
        /// <returns>转角标注实体；无工作数据库时返回 null</returns>
        public static RotatedDimension RotatedDimension(Point3d pt1, Point3d pt2, Point3d ptText)
        {
            Database db = HostApplicationServices.WorkingDatabase;
            if (db == null)
                return null;
            double angle = new Line(pt1, pt2).Angle;
            ObjectId style = db.Dimstyle;
            return new RotatedDimension(angle, pt1, pt2, ptText, "", style);
        }

        /// <summary>
        /// 由尺寸线旋转角度、两条尺寸界线原点、尺寸文本位置、尺寸文本和标注样式创建转角标注实体（仅构造，不写入数据库）。
        /// </summary>
        /// <param name="pt1">标注点1</param>
        /// <param name="pt2">标注点2</param>
        /// <param name="ptText">标注文本定位点</param>
        /// <param name="text">标注替换文本</param>
        /// <returns>转角标注实体；无工作数据库时返回 null</returns>
        public static RotatedDimension RotatedDimension(Point3d pt1, Point3d pt2, Point3d ptText, string text)
        {
            Database db = HostApplicationServices.WorkingDatabase;
            if (db == null)
                return null;
            double angle = new Line(pt1, pt2).Angle;
            ObjectId style = db.Dimstyle;
            return new RotatedDimension(angle, pt1, pt2, ptText, text, style);
        }

        #endregion

        #region 文字堆叠（对应老 BaseTool「文字堆叠、上标、下标」）

        /// <summary>
        /// 文本堆叠类型。数值与老 BaseTool 所用的 DotNetARX.StackType 一致：
        /// HorizontalFraction=0（/）、ItalicFraction=1（#）、Tolerance=2（^）。
        /// </summary>
        public enum StackType
        {
            /// <summary>水平分数，分隔符 "/"</summary>
            HorizontalFraction = 0,
            /// <summary>斜分数，分隔符 "#"</summary>
            ItalicFraction = 1,
            /// <summary>公差（上标/下标），分隔符 "^"</summary>
            Tolerance = 2
        }

        /// <summary>
        /// 生成 MText 堆叠格式字符串（上标 / 下标 / 分数等）。
        /// </summary>
        /// <param name="text">文本</param>
        /// <param name="supText">上标/上部文本</param>
        /// <param name="subText">下标/下部文本</param>
        /// <param name="stackType">堆叠类型</param>
        /// <param name="scale">高度比例</param>
        /// <returns>堆叠格式字符串</returns>
        public static string StackText(string text, string supText, string subText, StackType stackType, double scale)
        {
            string[] array = new string[3] { "/", "#", "^" };
            int idx = (int)stackType;
            if (idx < 0 || idx >= array.Length)
                idx = 2;
            return string.Format("\\A1;{0}{1}\\H{2:0.#}x;\\S{3}{4}{5};{6}", text, "{", scale, supText, array[idx], subText, "}");
        }

        #endregion

        #region 文字补充（第⑤批移植）

        /// <summary>获取文字样式的宽度因子。</summary>
        /// <param name="db">数据库</param>
        /// <param name="textStyleId">文字样式 ObjectId</param>
        /// <returns>宽度因子；无效时返回 0</returns>
        public static double GetTextStyleWidthFactor(Database db, ObjectId textStyleId)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (textStyleId == ObjectId.Null || !textStyleId.IsValid || textStyleId.IsErased)
                return 0;

            return CadTransaction.Read(db, trans =>
            {
                TextStyleTableRecord str = trans.GetObject(textStyleId, OpenMode.ForRead, false) as TextStyleTableRecord;
                return str == null ? 0 : str.XScale;
            });
        }

        /// <summary>添加单行文字（不落库）。</summary>
        /// <param name="db">数据库</param>
        /// <param name="txtValue">需要显示的文字</param>
        /// <param name="position">定位</param>
        /// <param name="height">高度</param>
        /// <param name="widthFactor">宽度因子</param>
        /// <param name="horizontalMode">文字方向</param>
        /// <param name="color">颜色</param>
        /// <param name="Rotation">旋转角度</param>
        /// <returns>单行文字</returns>
        public static DBText AddDbTxT(Database db, string txtValue, Point3d position, double height = 2.5, double widthFactor = 0.65,
            TextHorizontalMode horizontalMode = TextHorizontalMode.TextCenter, short color = 7, double Rotation = 0)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            Document doc = CadTransaction.DocumentOf(db);
            ObjectId textStyleId = doc != null ? GetXXTextStyle(doc) : ObjectId.Null;
            DBText txtDb = new DBText
            {
                TextString = txtValue ?? "",
                Position = position,
                Height = height,
                WidthFactor = widthFactor,
                HorizontalMode = horizontalMode,
                VerticalMode = TextVerticalMode.TextVerticalMid,
                AlignmentPoint = position,
                Color = Color.FromColorIndex(ColorMethod.ByAci, color),
                Rotation = Rotation,
                TextStyleId = textStyleId
            };
            return txtDb;
        }

        /// <summary>添加多行文字（不落库）。</summary>
        /// <param name="db">数据库</param>
        /// <param name="txtValue">内容</param>
        /// <param name="position">位置</param>
        /// <param name="textHeight">文字高度</param>
        /// <param name="width">限制宽度</param>
        /// <param name="height">限制高度</param>
        /// <param name="attachment">对齐方式</param>
        /// <returns>多行文字</returns>
        public static MText AddMtTxt(Database db, string txtValue, Point3d position, double textHeight = 3.5, double width = 0,
            double height = 0, AttachmentPoint attachment = AttachmentPoint.TopLeft)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            Document doc = CadTransaction.DocumentOf(db);
            ObjectId textStyleId = doc != null ? GetXXTextStyle(doc) : ObjectId.Null;
            MText txtMt = new MText
            {
                Contents = txtValue,
                Location = position,
                Width = width,
                TextHeight = textHeight,
                Height = height,
                Attachment = attachment,
                TextStyleId = textStyleId
            };
            return txtMt;
        }

        /// <summary>根据图框计算文字高度缩放比例。</summary>
        /// <param name="polylines">图框多段线集合</param>
        /// <returns>缩放比例</returns>
        public static double GetTextHeightScaleByFrames(List<Autodesk.AutoCAD.DatabaseServices.Polyline> polylines)
        {
            if (polylines == null)
                return 0;
            List<Autodesk.AutoCAD.DatabaseServices.Polyline> closed = polylines.Where(x => x != null && x.Closed).ToList();
            if (closed.Count == 0)
                return 0;
            double maxHeight = GetFrameMaxHeight(closed);
            return maxHeight / 420;
        }

        /// <summary>根据图框获取最大高度。</summary>
        /// <param name="polylines">图框多段线集合</param>
        /// <returns>最大高度</returns>
        public static double GetFrameMaxHeight(List<Autodesk.AutoCAD.DatabaseServices.Polyline> polylines)
        {
            if (polylines == null)
                return 0;
            List<Autodesk.AutoCAD.DatabaseServices.Polyline> closed = polylines.Where(x => x != null && x.Closed).ToList();
            if (closed.Count == 0)
                return 0;
            double maxHeigjht = 0;
            foreach (Autodesk.AutoCAD.DatabaseServices.Polyline item in closed)
            {
                Extents3d bounds = item.Bounds ?? item.GeometricExtents;
                double polyLineHeight = bounds.MaxPoint.Y - bounds.MinPoint.Y;
                if (polyLineHeight > maxHeigjht)
                {
                    maxHeigjht = polyLineHeight;
                }
            }
            return maxHeigjht;
        }

        #endregion

        #region 文字补充（SAG 批次移植）

        /// <summary>获取文字样式（按 XXZT → 宋体 → Standard 优先级查找，未命中时返回当前默认样式）。</summary>
        /// <param name="db">数据库</param>
        /// <returns>文字样式 ObjectId</returns>
        public static ObjectId GetTextStyle(Database db)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));

            return CadTransaction.Read(db, trans =>
            {
                TextStyleTable textStyleTable = trans.GetObject(db.TextStyleTableId, OpenMode.ForRead) as TextStyleTable;
                ObjectId textStyleId = db.Textstyle;
                if (textStyleTable == null)
                    return textStyleId;
                if (textStyleTable.Has("XXZT"))
                    return textStyleTable["XXZT"];
                if (textStyleTable.Has("宋体"))
                    return textStyleTable["宋体"];
                if (textStyleTable.Has("Standard"))
                    return textStyleTable["Standard"];
                return textStyleId;
            });
        }

        /// <summary>计算单行文字宽度（字符数 × 高度 × 宽度因子）。</summary>
        /// <param name="db">数据库</param>
        /// <param name="textId">单行文字 ObjectId</param>
        /// <returns>文字长度；无效或非单行文字时返回 0</returns>
        public static double GetTextLength(Database db, ObjectId textId)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));

            return CadTransaction.Read(db, trans =>
            {
                if (textId == ObjectId.Null || !textId.IsValid || textId.IsErased)
                    return 0d;
                DBText text = trans.GetObject(textId, OpenMode.ForRead, false) as DBText;
                if (text == null)
                    return 0d;
                TextStyleTableRecord style = trans.GetObject(text.TextStyleId, OpenMode.ForRead, false) as TextStyleTableRecord;
                if (style == null)
                    return 0d;
                string content = text.TextString ?? "";
                return (double)content.Length * text.Height * style.XScale;
            });
        }

        /// <summary>向模型空间添加多行文字（3.5 高度、XXZT/宋体 样式、ByLayer 颜色）。</summary>
        /// <param name="db">数据库</param>
        /// <param name="point">位置</param>
        /// <param name="txt">文字内容</param>
        /// <returns>新添加的多行文字 ObjectId</returns>
        public static ObjectId AddText(Database db, Point3d point, string txt)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));

            return CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                MText pText = new MText
                {
                    TextHeight = 3.5,
                    Contents = txt ?? "",
                    Location = point,
                    TextStyleId = GetTextStyle(db),
                    Color = Color.FromColorIndex(ColorMethod.ByLayer, 256)
                };
                BlockTable bt = (BlockTable)trans.GetObject(db.BlockTableId, OpenMode.ForRead);
                BlockTableRecord btr = (BlockTableRecord)trans.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
                ObjectId id = btr.AppendEntity(pText);
                trans.AddNewlyCreatedDBObject(pText, true);
                return id;
            });
        }

        /// <summary>添加表格样式（设置所有网格线颜色，文字样式为 XXZT）；已存在则直接返回其 Id。</summary>
        /// <param name="db">数据库</param>
        /// <param name="styleName">表格样式名</param>
        /// <param name="gridColor">表格边框颜色</param>
        /// <returns>表格样式 ObjectId；无效样式名返回 ObjectId.Null</returns>
        public static ObjectId AddTableStyle(Database db, string styleName, Color gridColor)
        {
            if (db == null)
                throw new ArgumentNullException(nameof(db));
            if (string.IsNullOrWhiteSpace(styleName))
                return ObjectId.Null;

            return CadTransaction.Run(db, CadTransaction.DocumentOf(db), trans =>
            {
                DBDictionary dict = (DBDictionary)trans.GetObject(db.TableStyleDictionaryId, OpenMode.ForRead);
                if (dict.Contains(styleName))
                    return dict.GetAt(styleName);

                TableStyle ts = new TableStyle();
                ts.SetGridColor(gridColor, (int)GridLineType.AllGridLines, (int)RowType.TitleRow);
                ts.SetGridColor(gridColor, (int)GridLineType.AllGridLines, (int)RowType.HeaderRow);
                ts.SetGridColor(gridColor, (int)GridLineType.AllGridLines, (int)RowType.DataRow);
                ts.TextStyle("XXZT");
                dict.UpgradeOpen();
                ObjectId id = dict.SetAt(styleName, ts);
                trans.AddNewlyCreatedDBObject(ts, true);
                return id;
            });
        }

        #endregion
    }
}
