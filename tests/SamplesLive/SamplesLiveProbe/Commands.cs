using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;

namespace SamplesLiveProbe
{
    /// <summary>
    /// samples 六条 AKDEMO_* 命令的实机回归探针（AutoCAD 2022 / acad.exe /b）。
    /// 职责：① 订阅命令生命周期事件，确认每条命令 WillStart→Ended（无 Failed/Cancelled）；
    ///      ② 提供状态采样命令，统计模型空间圆数量 + NOD 键，验证撤销/重做与数据一致性；
    ///      ③ 提供建块/喂点辅助命令，让 SAVE（选块）与 CYCLE（选点）可脚本驱动。
    /// 所有结果写入 samples-live.log，由脚本外的解析核对。
    /// </summary>
    public static class Commands
    {
        private const string LogPath = @"E:\Code\AcadKit\tests\SamplesLive\samples-live.log";
        private const string Prefix = "XX_CADPlugs_";
        private static readonly object _sync = new object();
        private static readonly HashSet<Document> _attached = new HashSet<Document>();

        [CommandMethod("AKP_MONITOR")]
        public static void Monitor()
        {
            lock (_sync) { File.WriteAllText(LogPath, ""); }
            var dm = Application.DocumentManager;
            foreach (Document doc in dm) Attach(doc);
            dm.DocumentCreated += (s, e) => Attach(e.Document);
            Log("=== MONITOR attached ===");
        }

        private static void Attach(Document doc)
        {
            if (doc == null) return;
            lock (_sync) { if (!_attached.Add(doc)) return; }
            doc.CommandWillStart += (s, e) => LogEvent("WillStart", e.GlobalCommandName);
            doc.CommandEnded += (s, e) => LogEvent("Ended", e.GlobalCommandName);
            doc.CommandCancelled += (s, e) => LogEvent("Cancelled", e.GlobalCommandName);
            doc.CommandFailed += (s, e) => LogEvent("Failed", e.GlobalCommandName);
        }

        private static void LogEvent(string evt, string cmd)
        {
            string name = cmd ?? "?";
            if (!name.StartsWith("AKDEMO", StringComparison.OrdinalIgnoreCase)) return;
            Log(evt.PadRight(10) + " " + name);
        }

        /// <summary>在原点创建一个块定义并插入块参照，供 AKDEMO_SAVE 拾取。</summary>
        [CommandMethod("AKP_MKBLOCK")]
        public static void MakeBlock()
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            int handle = 0;
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                ObjectId btrId;
                if (!bt.Has("AKP_TEST_BLOCK"))
                {
                    tr.GetObject(db.BlockTableId, OpenMode.ForWrite);
                    BlockTableRecord btr = new BlockTableRecord();
                    btr.Name = "AKP_TEST_BLOCK";
                    btrId = bt.Add(btr);
                    tr.AddNewlyCreatedDBObject(btr, true);
                    // 块内放一条线，保证有可见几何
                    Line ln = new Line(new Point3d(-10, -10, 0), new Point3d(10, 10, 0));
                    btr.AppendEntity(ln);
                    tr.AddNewlyCreatedDBObject(ln, true);
                }
                else btrId = bt["AKP_TEST_BLOCK"];

                BlockTableRecord ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite);
                BlockReference br = new BlockReference(new Point3d(0, 0, 0), btrId);
                ObjectId id = ms.AppendEntity(br);
                tr.AddNewlyCreatedDBObject(br, true);
                handle = (int)id.Handle.Value;
                tr.Commit();
            }
            Log("AKP_MKBLOCK inserted blockref handle=" + handle);
        }

        /// <summary>采样当前图纸状态：圆数量 + 块参照数量 + 演示 NOD 键。</summary>
        [CommandMethod("AKP_STATE")]
        public static void State()
        {
            StateImpl("STATE");
        }

        /// <summary>带序号的采样命令组（脚本用不同命令名区分采样点）。</summary>
        [CommandMethod("AKP_S1")] public static void S1() { StateImpl("S1"); }
        [CommandMethod("AKP_S2")] public static void S2() { StateImpl("S2"); }
        [CommandMethod("AKP_S3")] public static void S3() { StateImpl("S3"); }
        [CommandMethod("AKP_S4")] public static void S4() { StateImpl("S4"); }
        [CommandMethod("AKP_S5")] public static void S5() { StateImpl("S5"); }
        [CommandMethod("AKP_S6")] public static void S6() { StateImpl("S6"); }
        [CommandMethod("AKP_FINAL")] public static void FINAL() { StateImpl("FINAL"); }

        private static void StateImpl(string tag)
        {
            Document doc = Application.DocumentManager.MdiActiveDocument;
            Database db = doc.Database;
            int circles = 0, blocks = 0, lines = 0, total = 0;
            var nodKeys = new List<string>();
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTable bt = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                BlockTableRecord ms = (BlockTableRecord)tr.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                foreach (ObjectId id in ms)
                {
                    Entity ent = tr.GetObject(id, OpenMode.ForRead) as Entity;
                    if (ent == null) continue;
                    total++;
                    if (ent is Circle) circles++;
                    if (ent is BlockReference) blocks++;
                    if (ent is Line) lines++;
                }
                DBDictionary nod = tr.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForRead) as DBDictionary;
                if (nod != null)
                {
                    foreach (DBDictionaryEntry e in nod)
                        if (e.Key.IndexOf("NOD_DATA", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            e.Key.IndexOf("CADPLUG", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            e.Key.IndexOf("ACADKIT", StringComparison.OrdinalIgnoreCase) >= 0)
                            nodKeys.Add(e.Key);
                }
                tr.Commit();
            }
            nodKeys.Sort();
            Log(string.Format("{0,-26} total={1} circles={2} blocks={3} lines={4} nodKeys=[{5}]",
                tag, total, circles, blocks, lines, string.Join(",", nodKeys)));
        }

        private static void Log(string message)
        {
            try
            {
                lock (_sync)
                {
                    File.AppendAllText(LogPath,
                        DateTime.Now.ToString("HH:mm:ss.fff") + " | " + message + Environment.NewLine);
                }
            }
            catch { }
        }
    }
}
