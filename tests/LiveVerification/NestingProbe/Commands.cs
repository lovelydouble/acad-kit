using System;
using System.Collections.Generic;
using System.IO;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using AcadKit.Bootstrapper;
using AcadKit.Primitives;
using AcadKit.Core;

namespace NestingProbe
{
    /// <summary>
    /// 命令深度修复实机探针：观察 OperationScope 在嵌套/透明命令及 Esc 取消时的状态。
    /// 断言点在日志中（nesting.log），由脚本人工/自动核对。
    /// </summary>
    public static class Commands
    {
        private const string LogPath = @"E:\Code\AcadKit\tests\LiveVerification\nesting.log";
        private static readonly HashSet<Document> _attached = new HashSet<Document>();
        private static readonly object _sync = new object();

        [CommandMethod("AK_N_INIT")]
        public static void Init()
        {
            InfrastructureConfiguration.CustomCacheKeyPrefix = "NEST_PROBE";
            InfrastructureBootstrapper.Init(new[] { typeof(Commands).Assembly });

            var dm = Application.DocumentManager;
            foreach (Document doc in dm) Attach(doc);
            dm.DocumentCreated += (s, e) => Attach(e.Document);
            Log("=== INIT: framework bootstrapped, probe handlers attached after framework handlers ===");
        }

        private static void Attach(Document doc)
        {
            if (doc == null) return;
            lock (_sync)
            {
                if (!_attached.Add(doc)) return;
            }
            // 在框架之后挂载，因此 Record 看到的是框架处理完的状态
            doc.CommandWillStart += (s, e) => Record(s as Document, "WillStart", e.GlobalCommandName, s);
            doc.CommandEnded += (s, e) => Record(s as Document, "Ended", e.GlobalCommandName, s);
            doc.CommandCancelled += (s, e) => Record(s as Document, "Cancelled", e.GlobalCommandName, s);
            doc.CommandFailed += (s, e) => Record(s as Document, "Failed", e.GlobalCommandName, s);
        }

        private static void Record(Document doc, string evt, string cmd, object sender)
        {
            Database db = doc != null ? doc.Database : Application.DocumentManager.MdiActiveDocument?.Database;
            bool nested = OperationContext.IsNestedCommandStart();
            bool active = OperationScope.IsActive(db);
            Log(evt.PadRight(10) + " cmd=" + (cmd ?? "?").PadRight(20) +
                " nested=" + (nested ? "Y" : "N") +
                " scopeActive=" + (active ? "Y" : "N") +
                " sender=" + (sender == null ? "null" : sender.GetType().FullName));
        }

        [CommandMethod("AK_N_SIMPLE")]
        public static void Simple()
        {
            Log(">>> AK_N_SIMPLE enter");
        }

        [CommandMethod("AK_N_NEST")]
        public static void Nest()
        {
            Log(">>> AK_N_NEST enter（即将 ed.Command LINE）");
            var ed = Application.DocumentManager.MdiActiveDocument.Editor;
            ed.Command(new object[] { "_.LINE", new Point3d(0, 0, 0), new Point3d(10, 0, 0), "" });
            Log("<<< AK_N_NEST after nested LINE");
        }

        [CommandMethod("AK_N_TRANSPARENT")]
        public static void Transparent()
        {
            Log(">>> AK_N_TRANSPARENT enter（即将透明 ZOOM）");
            var ed = Application.DocumentManager.MdiActiveDocument.Editor;
            ed.Command(new object[] { "'.ZOOM", "_E" });
            Log("<<< AK_N_TRANSPARENT after transparent ZOOM");
        }

        private static void Log(string message)
        {
            try
            {
                File.AppendAllText(LogPath,
                    DateTime.Now.ToString("HH:mm:ss.fff") + " | " + message + Environment.NewLine);
            }
            catch
            {
                // 日志失败不影响命令执行
            }
        }
    }
}
