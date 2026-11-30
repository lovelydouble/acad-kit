using System.Reflection;
using Autodesk.AutoCAD.Runtime;
using LiveVerify;
using SharedModel;

[assembly: CommandClass(typeof(LivePluginA.Commands))]

namespace LivePluginA
{
    public class Commands
    {
        private static Assembly[] OwnedAssemblies
        {
            get { return new[] { typeof(Commands).Assembly, typeof(Payload).Assembly }; }
        }

        [CommandMethod("AK_A_INIT")]
        public void Init()
        {
            VerifyBody.Init("A", "PLUGIN_A", "OLD_PLUGIN_A", OwnedAssemblies);
        }

        [CommandMethod("AK_A_WRITE")]
        public void Write()
        {
            VerifyBody.WriteNonGeneric("A", "LIVE_A_XREC");
            VerifyBody.WriteGeneric<Payload>("A", "LIVE_A_NOD");
            VerifyBody.LegacyRoundTrip("A", "LIVE_LEGACY");
        }

        [CommandMethod("AK_A_EVENTS")]
        public void Events() { VerifyBody.HookDocumentEvent("A"); }

        [CommandMethod("AK_A_TIMER")]
        public void Timer() { VerifyBody.RunTimer("A"); }

        [CommandMethod("AK_A_ASYNC")]
        public void Async() { VerifyBody.RunAsync("A"); }

        [CommandMethod("AK_A_STATE")]
        public void State() { VerifyBody.State("A"); }

        [CommandMethod("AK_A_DUMP")]
        public void Dump() { VerifyBody.DumpNodKeys(); }

        [CommandMethod("AK_A_TERM")]
        public void Term() { VerifyBody.Terminate("A"); }

        [CommandMethod("AK_A_REINIT")]
        public void ReInit()
        {
            VerifyBody.Init("A2", "PLUGIN_A_NEW", "OLD_PLUGIN_A_NEW", OwnedAssemblies);
        }
    }
}
