using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using AcadKit.Bootstrapper;
using AcadKit.Core;

namespace KeyIsolationTests
{
    internal static class Program
    {
        private static int _passed;
        private static int _failed;

        private static void Main()
        {
            Console.WriteLine("=== CacheKeyContext / CacheKeyHelper 隔离测试 ===");

            // 注意：测试程序集名不以 System/AcadKit/Autodesk 开头，可被栈探测识别为插件身份。
            var pluginA = typeof(Program).Assembly;
            var pluginB = EmitAssembly("PluginB");
            var sharedDto = EmitAssembly("SharedModel");

            Test_EmptyRegistry_FallsBackToStatic();
            Test_SingleClient_FastPath();
            Test_TwoClients_ExplicitAssemblyIdentity();
            Test_TwoClients_StackProbe();
            Test_SharedDtoAssembly_FallsBackToStack();
            Test_LegacyPrefix_IsPerClient();
            Test_ClearRestoresFallback();

            Console.WriteLine($"\n通过 {_passed}，失败 {_failed}");
            Environment.ExitCode = _failed == 0 ? 0 : 1;
        }

        private static void Test_EmptyRegistry_FallsBackToStatic()
        {
            CacheKeyContext.Clear();
            InfrastructureConfiguration.CustomCacheKeyPrefix = null;
            Check("空注册表 → 默认 ACADKIT", CacheKeyHelper.GetCacheKeyPrefix() == "ACADKIT");

            InfrastructureConfiguration.CustomCacheKeyPrefix = "STATIC_PFX";
            Check("空注册表 → static 配置", CacheKeyHelper.GetCacheKeyPrefix() == "STATIC_PFX");
        }

        private static void Test_SingleClient_FastPath()
        {
            var owner = typeof(Program).Assembly;
            InfrastructureConfiguration.CustomCacheKeyPrefix = "SINGLE";
            CacheKeyContext.Clear();
            CacheKeyContext.Register(new[] { owner, EmitAssembly("SingleDto") }, owner, "SINGLE", null);

            // 后续 static 被改写不应影响已登记客户端（快照语义）
            InfrastructureConfiguration.CustomCacheKeyPrefix = "OVERWRITTEN";
            Check("单插件快路径 → 快照前缀", CacheKeyHelper.GetCacheKeyPrefix() == "SINGLE");
            Check("单插件显式身份 → 快照前缀", CacheKeyHelper.GetCacheKeyPrefix(typeof(Program).Assembly) == "SINGLE");
            Check("单插件 BuildNodKey", CacheKeyHelper.BuildNodKey("K") == "SINGLE_NOD_DATA_K");
        }

        private static void Test_TwoClients_ExplicitAssemblyIdentity()
        {
            var a = typeof(Program).Assembly;
            var b = EmitAssembly("PluginB");
            CacheKeyContext.Clear();
            CacheKeyContext.Register(new[] { a }, a, "PLUGIN_A", "OLD_A");
            CacheKeyContext.Register(new[] { b }, b, "PLUGIN_B", "OLD_B");

            InfrastructureConfiguration.CustomCacheKeyPrefix = "LATEST_GLOBAL";

            Check("A 显式身份 → A 前缀", CacheKeyHelper.GetCacheKeyPrefix(a) == "PLUGIN_A");
            Check("B 显式身份 → B 前缀", CacheKeyHelper.GetCacheKeyPrefix(b) == "PLUGIN_B");
            Check("A BuildNodKey", CacheKeyHelper.BuildNodKey("K", a) == "PLUGIN_A_NOD_DATA_K");
            Check("B BuildExtensionKey", CacheKeyHelper.BuildExtensionKey("K", b) == "PLUGIN_B_EXTENSION_DATA_K");
            Check("双客户端计数", CacheKeyContext.RegisteredClientCount == 2);
        }

        private static void Test_TwoClients_StackProbe()
        {
            var a = typeof(Program).Assembly;
            var b = EmitAssembly("PluginB");
            CacheKeyContext.Clear();
            CacheKeyContext.Register(new[] { a }, a, "STACK_A", null);
            CacheKeyContext.Register(new[] { b }, b, "STACK_B", null);
            InfrastructureConfiguration.CustomCacheKeyPrefix = "GLOBAL";

            // 调用发生在测试程序集（= 已登记的插件 A）中，栈探测应命中 A
            string viaStack = CallFromPluginA();
            Check("栈探测命中调用方程序集", viaStack == "STACK_A");
            Check("栈探测 BuildXRecordNodKey", CacheKeyHelper.BuildXRecordNodKey("K") == "STACK_A_XREC_NOD_K");
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static string CallFromPluginA()
        {
            return CacheKeyHelper.GetCacheKeyPrefix();
        }

        private static void Test_SharedDtoAssembly_FallsBackToStack()
        {
            var a = typeof(Program).Assembly;
            var shared = EmitAssembly("SharedModel");
            CacheKeyContext.Clear();
            // A 的 Init 登记了 a + shared；shared 不属于 B，应共享 A 的前缀
            CacheKeyContext.Register(new[] { a, shared }, a, "SHARED_A", null);
            Check("同组 DTO 程序集共享前缀", CacheKeyHelper.GetCacheKeyPrefix(shared) == "SHARED_A");
        }

        private static void Test_LegacyPrefix_IsPerClient()
        {
            var a = typeof(Program).Assembly;
            var b = EmitAssembly("PluginB");
            CacheKeyContext.Clear();
            CacheKeyContext.Register(new[] { a }, a, "NEW_A", "OLD_A");
            CacheKeyContext.Register(new[] { b }, b, "NEW_B", "OLD_B");

            Check("A 旧前缀", CacheKeyHelper.BuildLegacyXRecordNodKey("K", a) == "OLD_A_XREC_NOD_K");
            Check("B 旧前缀", CacheKeyHelper.BuildLegacyXRecordExtensionKey("K", b) == "OLD_B_XREC_EXT_K");
        }

        private static void Test_ClearRestoresFallback()
        {
            CacheKeyContext.Clear();
            InfrastructureConfiguration.CustomCacheKeyPrefix = "AFTER_CLEAR";
            Check("Clear 后回到 static", CacheKeyHelper.GetCacheKeyPrefix(typeof(Program).Assembly) == "AFTER_CLEAR");
            Check("Clear 后客户端数归零", CacheKeyContext.RegisteredClientCount == 0);
        }

        private static Assembly EmitAssembly(string name)
        {
            var ab = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName(name), AssemblyBuilderAccess.Run);
            ab.DefineDynamicModule(name + ".dll");
            return ab;
        }

        private static void Check(string name, bool condition)
        {
            if (condition)
            {
                _passed++;
                Console.WriteLine("  [OK] " + name);
            }
            else
            {
                _failed++;
                Console.WriteLine("  [FAIL] " + name);
            }
        }
    }
}
