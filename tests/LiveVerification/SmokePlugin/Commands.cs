using System;
using System.IO;
using Autodesk.AutoCAD.Runtime;

[assembly: CommandClass(typeof(SmokePlugin.Commands))]
[assembly: ExtensionApplication(typeof(SmokePlugin.PluginInit))]

namespace SmokePlugin
{
    public class PluginInit : IExtensionApplication
    {
        public void Initialize()
        {
            File.AppendAllText(Commands.LogPath,
                "INIT | asm=" + typeof(PluginInit).Assembly.GetName().Name +
                Environment.NewLine);
        }

        public void Terminate() { }
    }

    public class Commands
    {
        internal const string LogPath = @"E:\Code\AcadKit\tests\LiveVerification\smoke.log";

        [CommandMethod("AKSMOKE")]
        public void Smoke()
        {
            File.AppendAllText(LogPath,
                "SMOKE OK | asm=" + typeof(Commands).Assembly.GetName().Name + Environment.NewLine);
        }
    }
}
