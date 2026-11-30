using System;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Threading;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;

[assembly: CommandClass(typeof(CmdActiveProbe.Commands))]
[assembly: ExtensionApplication(typeof(CmdActiveProbe.PluginInit))]

namespace CmdActiveProbe
{
    public class PluginInit : IExtensionApplication
    {
        public void Initialize()
        {
            // 框架订阅的是每个 Document 上的命令事件（见 EventHub.AttachDocument）
            foreach (Document doc in Application.DocumentManager)
                Attach(doc);
            Application.DocumentManager.DocumentCreated += (s, e) => Attach(e.Document);
            Commands.Log("=== hook installed on existing documents ===");
        }

        private static void Attach(Document doc)
        {
            doc.CommandWillStart += (s, e) => Commands.Record("WillStart", e);
            doc.CommandEnded += (s, e) => Commands.Record("Ended", e);
            doc.CommandCancelled += (s, e) => Commands.Record("Cancelled", e);
            doc.CommandFailed += (s, e) => Commands.Record("Failed", e);
        }

        public void Terminate() { }
    }

    public class Commands
    {
        private const string LogPath = @"E:\Code\AcadKit\tests\LiveVerification\cmdactive.log";
        private static readonly object _sync = new object();
        private static int _depth; // 模拟当前框架的 NestingDepth：命令开始无条件清零再 ++

        public static void Log(string s)
        {
            lock (_sync)
            {
                File.AppendAllText(LogPath,
                    DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) +
                    " T" + Thread.CurrentThread.ManagedThreadId + " | " + s + "\r\n");
            }
        }

        private static string CmdName(object args)
        {
            var t = args.GetType();
            var p = t.GetProperty("GlobalCommandName") ?? t.GetProperty("CommandName");
            return p != null ? (p.GetValue(args) as string ?? "?") : "?";
        }

        private static string SysVar(string name)
        {
            try { return Convert.ToString(Application.GetSystemVariable(name), CultureInfo.InvariantCulture); }
            catch (System.Exception ex) { return "ERR:" + ex.Message; }
        }

        public static void Record(string evt, object args)
        {
            string cmd = CmdName(args);
            string active = SysVar("CMDACTIVE");
            string names = SysVar("CMDNAMES");
            string sim;

            if (evt == "WillStart")
            {
                int before = _depth;
                if (_depth > 0) _depth = 0; // 与当前框架一致：开始即无条件清零
                _depth++;
                sim = "depth " + before + " -> " + _depth + " (cleared=" + (before > 0) + ")";
            }
            else if (evt == "Ended" || evt == "Cancelled" || evt == "Failed")
            {
                int before = _depth;
                _depth--;
                bool isRoot = _depth <= 0;
                if (isRoot) _depth = 0;
                sim = "depth " + before + " -> " + _depth + " isRoot=" + isRoot;
            }
            else sim = "";

            Log(evt.PadRight(10) + " cmd=" + cmd.PadRight(20) +
                " CMDACTIVE=" + active.PadRight(4) +
                " CMDNAMES=" + names.PadRight(30) +
                " " + sim);
        }

        [CommandMethod("AK_P_SIMPLE")]
        public void Simple()
        {
            Log(">>> AK_P_SIMPLE enter CMDACTIVE=" + SysVar("CMDACTIVE") + " CMDNAMES=" + SysVar("CMDNAMES"));
            Log("<<< AK_P_SIMPLE exit");
        }

        [CommandMethod("AK_P_NEST")]
        public void Nest()
        {
            Log(">>> AK_P_NEST enter CMDACTIVE=" + SysVar("CMDACTIVE") + " CMDNAMES=" + SysVar("CMDNAMES"));
            var ed = Application.DocumentManager.MdiActiveDocument.Editor;
            // 真正的同步嵌套：在 AK_P_NEST 执行期间运行 LINE
            ed.Command(new object[] { "_.LINE", new Point3d(0, 0, 0), new Point3d(10, 0, 0), "" });
            Log("<<< AK_P_NEST exit (after nested LINE) CMDACTIVE=" + SysVar("CMDACTIVE"));
        }

        [CommandMethod("AK_P_TRANSPARENT")]
        public void Transparent()
        {
            Log(">>> AK_P_TRANSPARENT enter CMDACTIVE=" + SysVar("CMDACTIVE") + " CMDNAMES=" + SysVar("CMDNAMES"));
            var ed = Application.DocumentManager.MdiActiveDocument.Editor;
            ed.Command(new object[] { "'.ZOOM", "_E" }); // 透明 ZOOM
            Log("<<< AK_P_TRANSPARENT exit CMDACTIVE=" + SysVar("CMDACTIVE"));
        }

        [CommandMethod("AK_P_FAIL")]
        public void Fail()
        {
            Log(">>> AK_P_FAIL enter（即将抛异常）CMDACTIVE=" + SysVar("CMDACTIVE"));
            throw new InvalidOperationException("CMDACTIVE probe intentional failure");
        }

        [CommandMethod("AK_P_RESET")]
        public void Reset()
        {
            _depth = 0;
            Log(">>> depth manually reset to 0");
        }
    }
}
