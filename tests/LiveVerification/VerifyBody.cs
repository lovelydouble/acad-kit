using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using AcadKit.Bootstrapper;
using AcadKit.CadTools;
using AcadKit.Core;
using AcadKit.Primitives;
using Autodesk.AutoCAD.ApplicationServices.Core;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace LiveVerify
{
    /// <summary>
    /// 链接进 LivePluginA / LivePluginB 各自的程序集，因此调用栈中的身份就是对应插件。
    /// </summary>
    public static class VerifyBody
    {
        public const string LogPath = @"E:\Code\AcadKit\tests\LiveVerification\live.log";
        private static readonly object _logSync = new object();

        public static void Log(string line)
        {
            lock (_logSync) File.AppendAllText(LogPath, line + "\r\n");
        }

        private static void Sep(string tag) { Log("---- " + tag + " ----"); }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void Init(string tag, string prefix, string legacyPrefix, Assembly[] assemblies)
        {
            Sep(tag + " INIT");
            InfrastructureConfiguration.CustomCacheKeyPrefix = prefix;
            InfrastructureConfiguration.LegacyCacheKeyPrefix = legacyPrefix;
            InfrastructureBootstrapper.Init(assemblies);
            State(tag + " after-init");
        }

        public static void State(string tag)
        {
            Sep(tag + " STATE");
            Log(tag + " static.Custom = " + InfrastructureConfiguration.CustomCacheKeyPrefix);
            Log(tag + " static.Legacy = " + InfrastructureConfiguration.LegacyCacheKeyPrefix);
            Log(tag + " clients = " + CacheKeyContext.RegisteredClientCount);
            Log(tag + " assemblies = " + CacheKeyContext.RegisteredAssemblyCount);
            Log(tag + " prefixes = " + string.Join(",", CacheKeyContext.GetAllPrefixes()));
            Log(tag + " ResolvePrefix(no identity) = " + CacheKeyHelper.GetCacheKeyPrefix());
            Log(tag + " BuildXRecordNodKey(no identity) = " + CacheKeyHelper.BuildXRecordNodKey(tag + "_S"));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void WriteGeneric<T>(string tag, string userKey) where T : class, new()
        {
            Sep(tag + " WRITE GENERIC");
            Log(tag + " typeof(T).Assembly = " + typeof(T).Assembly.GetName().Name);
            Log(tag + " resolve by T = " + CacheKeyHelper.GetCacheKeyPrefix(typeof(T).Assembly));
            Log(tag + " BuildNodKey(T) = " + CacheKeyHelper.BuildNodKey(userKey, typeof(T).Assembly));
            Log(tag + " BuildExtensionKey(T) = " + CacheKeyHelper.BuildExtensionKey(userKey, typeof(T).Assembly));
            Log(tag + " BuildLegacyXRecordNodKey(T) = " +
                CacheKeyHelper.BuildLegacyXRecordNodKey(userKey, typeof(T).Assembly));

            var db = HostApplicationServices.WorkingDatabase;
            var data = new T();
            NodCache.UpdateData<T>(db, data, userKey);
            Log(tag + " NodCache.UpdateData<T> done");

            using (var trans = db.TransactionManager.StartTransaction())
            {
                var bt = trans.GetObject(db.BlockTableId, OpenMode.ForRead) as BlockTable;
                var ms = trans.GetObject(bt[BlockTableRecord.ModelSpace], OpenMode.ForWrite) as BlockTableRecord;
                var point = new DBPoint(Point3d.Origin);
                ms.AppendEntity(point);
                trans.AddNewlyCreatedDBObject(point, true);
                EntityCache.SetData<T>(point, data, userKey);
                Log(tag + " EntityCache.SetData<T> done");
                trans.Commit();
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void WriteNonGeneric(string tag, string userKey)
        {
            Sep(tag + " WRITE NON-GENERIC");
            Log(tag + " ResolvePrefix(no identity) = " + CacheKeyHelper.GetCacheKeyPrefix());
            Log(tag + " BuildXRecordNodKey(no identity) = " + CacheKeyHelper.BuildXRecordNodKey(userKey));
            var db = HostApplicationServices.WorkingDatabase;
            CadTools.AddDataXRecord(db, userKey, tag + "_XREC_VALUE");
            Log(tag + " CadTools.AddDataXRecord done");
        }

        public static void LegacyRoundTrip(string tag, string rawKey)
        {
            Sep(tag + " LEGACY ROUNDTRIP");
            var db = HostApplicationServices.WorkingDatabase;
            string legacyKey = CacheKeyHelper.BuildLegacyXRecordNodKey(rawKey);
            string newKey = CacheKeyHelper.BuildXRecordNodKey(rawKey);
            Log(tag + " legacy key (stack probe) = " + legacyKey);
            Log(tag + " new key (stack probe) = " + newKey);
            CadTools.AddDataXRecord(db, legacyKey, tag + "_LEGACY_VALUE", false);
            Log(tag + " wrote legacy key with addPrefix=false");
            string read = CadTools.GetDataXRecord(db, rawKey, true);
            Log(tag + " GetDataXRecord(addPrefix=true) = " + read);
        }

        public static void DumpNodKeys()
        {
            Sep("NOD KEYS");
            var db = HostApplicationServices.WorkingDatabase;
            using (var trans = db.TransactionManager.StartTransaction())
            {
                var nod = trans.GetObject(db.NamedObjectsDictionaryId, OpenMode.ForRead) as DBDictionary;
                foreach (DBDictionaryEntry entry in nod)
                {
                    var k = entry.Key;
                    if (k.Contains("PLUGIN_") || k.Contains("OLD_") || k.Contains("LIVE_"))
                        Log("NOD KEY: " + k);
                }
                trans.Commit();
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void HookDocumentEvent(string tag)
        {
            Sep(tag + " DOCUMENT EVENT");
            var docs = Autodesk.AutoCAD.ApplicationServices.Application.DocumentManager;
            docs.DocumentCreated += (s, e) => DocumentCreatedBody(tag);
            // 事件已挂到真实的 DocumentManager；此处同步调用同一处理器逻辑以验证事件处理器内的身份解析。
            DocumentCreatedBody(tag);
            Log(tag + " DocumentCreated handler invoked (also registered on real event)");
        }

        private static void DocumentCreatedBody(string tag)
        {
            Log(tag + " DocumentCreated handler ResolvePrefix = " + CacheKeyHelper.GetCacheKeyPrefix());
            Log(tag + " DocumentCreated handler key = " + CacheKeyHelper.BuildXRecordNodKey(tag + "_EVENT"));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void RunTimer(string tag)
        {
            Sep(tag + " TIMER");
            using (var timer = new Timer(_ =>
            {
                Log(tag + " Timer ResolvePrefix = " + CacheKeyHelper.GetCacheKeyPrefix());
                Log(tag + " Timer key = " + CacheKeyHelper.BuildXRecordNodKey(tag + "_TIMER"));
            }, null, 0, Timeout.Infinite))
            {
                Thread.Sleep(800);
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void RunAsync(string tag)
        {
            Sep(tag + " ASYNC");
            AsyncBody(tag).GetAwaiter().GetResult();
            Thread.Sleep(200);
        }

        private static async Task AsyncBody(string tag)
        {
            await Task.Delay(80).ConfigureAwait(false);
            Log(tag + " async continuation ResolvePrefix = " + CacheKeyHelper.GetCacheKeyPrefix());
            Log(tag + " async continuation key = " + CacheKeyHelper.BuildXRecordNodKey(tag + "_ASYNC"));
        }

        public static void Terminate(string tag)
        {
            Sep(tag + " TERMINATE");
            InfrastructureBootstrapper.Terminate();
            State(tag + " after-terminate");
        }
    }
}
