using System.Reflection;
using Autodesk.AutoCAD.Runtime;
using LiveVerify;

[assembly: CommandClass(typeof(LivePluginB.Commands))]

namespace LivePluginB
{
    public class BPayload
    {
        public string Text { get; set; }
        public int Number { get; set; }
    }

    public class Commands
    {
        private static Assembly[] OwnedAssemblies
        {
            get { return new[] { typeof(Commands).Assembly }; }
        }

        [CommandMethod("AK_B_INIT")]
        public void Init()
        {
            VerifyBody.Init("B", "PLUGIN_B", "OLD_PLUGIN_B", OwnedAssemblies);
        }

        [CommandMethod("AK_B_WRITE")]
        public void Write()
        {
            VerifyBody.WriteNonGeneric("B", "LIVE_B_XREC");
            VerifyBody.WriteGeneric<BPayload>("B", "LIVE_B_NOD");
            VerifyBody.LegacyRoundTrip("B", "LIVE_LEGACY");
        }

        [CommandMethod("AK_B_STATE")]
        public void State() { VerifyBody.State("B"); }

        [CommandMethod("AK_B_DUMP")]
        public void Dump() { VerifyBody.DumpNodKeys(); }

        [CommandMethod("AK_B_TERM")]
        public void Term() { VerifyBody.Terminate("B"); }
    }
}
