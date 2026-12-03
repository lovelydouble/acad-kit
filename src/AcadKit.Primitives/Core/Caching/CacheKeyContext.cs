using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;

namespace AcadKit.Primitives
{
    /// <summary>
    /// 缓存键前缀上下文：按"插件程序集"隔离键前缀，替代进程级单一 static 配置。
    ///
    /// <para><b>为什么需要它</b></para>
    /// 在 AutoCAD NETLOAD 环境中，多个插件共享同一个 AcadKit 进程。<see cref="InfrastructureConfiguration.CustomCacheKeyPrefix"/>
    /// 是单一 static，后加载插件的设置会覆盖先加载插件，导致先加载插件后续读写都被算到别人的前缀下。
    /// 本类在 <c>InfrastructureBootstrapper.Init</c> 时把当时配置的前缀<b>快照</b>绑定到该插件的程序集，
    /// 后续所有键生成均按"调用方程序集 / 数据模型类型所在程序集"查表解析，互不覆盖。
    ///
    /// <para><b>解析优先级</b></para>
    /// <list type="number">
    ///   <item>显式 <see cref="Assembly"/> 身份命中注册表 → 返回该插件快照前缀（泛型 API 走此路，零栈扫描）</item>
    ///   <item>注册表只有一个客户端 → 直接返回该前缀（单插件快路径，零栈扫描）</item>
    ///   <item>身份未命中且多插件共存 → 扫描调用栈，取第一个已注册的插件程序集（非泛型 API 走此路）</item>
    ///   <item>注册表为空 / 探测失败 → 回退到 <see cref="InfrastructureConfiguration.CustomCacheKeyPrefix"/>，保持旧版本行为</item>
    /// </list>
    ///
    /// <para><b>插件侧零改动</b></para>
    /// 插件仍按原写法"先设 <see cref="InfrastructureConfiguration.CustomCacheKeyPrefix"/>，再 Init"，
    /// 不需要在命令、事件、定时器、异步 continuation 里包任何 scope。
    /// </summary>
    public static class CacheKeyContext
    {
        /// <summary>未配置自定义前缀时的后备值（与 CacheKeyHelper 原行为一致）。</summary>
        private const string FallbackPrefix = "ACADKIT";

        /// <summary>一个插件的前缀快照。Owner 为调用 Init 的客户端程序集，用于同组程序集共享前缀。</summary>
        private sealed class KeyProfile
        {
            internal Assembly Owner;
            internal string Prefix;
            internal string LegacyPrefix;
        }

        private static readonly object _sync = new object();
        private static readonly Dictionary<Assembly, KeyProfile> _profiles =
            new Dictionary<Assembly, KeyProfile>();

        /// <summary>
        /// 把一批程序集绑定到同一份前缀快照。由 <c>InfrastructureBootstrapper.Init</c> 调用。
        /// 同一程序集重复注册时以最后一次快照为准（支持热重载后前缀变更）。
        /// </summary>
        /// <param name="assemblies">该客户端的程序集清单（调用方程序集 + 显式传入的数据模型/模块程序集）</param>
        /// <param name="owner">调用 Init 的客户端程序集</param>
        /// <param name="prefix">快照时刻的 CustomCacheKeyPrefix</param>
        /// <param name="legacyPrefix">快照时刻的 LegacyCacheKeyPrefix</param>
        public static void Register(IEnumerable<Assembly> assemblies, Assembly owner,
            string prefix, string legacyPrefix)
        {
            if (assemblies == null || owner == null) return;
            lock (_sync)
            {
                foreach (var asm in assemblies.Distinct())
                {
                    if (asm == null) continue;
                    _profiles[asm] = new KeyProfile
                    {
                        Owner = owner,
                        Prefix = prefix,
                        LegacyPrefix = legacyPrefix
                    };
                }
            }
        }

        /// <summary>清空注册表。仅在最后一个客户端 Terminate 时调用。</summary>
        public static void Clear()
        {
            lock (_sync) _profiles.Clear();
        }

        /// <summary>已登记的客户端（Owner）数量。</summary>
        public static int RegisteredClientCount
        {
            get { lock (_sync) return _profiles.Values.Select(p => p.Owner).Distinct().Count(); }
        }

        /// <summary>已登记的插件程序集数量（诊断用）。</summary>
        public static int RegisteredAssemblyCount
        {
            get { lock (_sync) return _profiles.Count; }
        }

        /// <summary>
        /// 解析当前调用应使用的键前缀。
        /// </summary>
        /// <param name="identity">显式身份（通常是数据模型类型所在程序集）；为 null 时走栈探测</param>
        public static string ResolvePrefix(Assembly identity)
        {
            lock (_sync)
            {
                if (_profiles.Count == 0)
                    return InfrastructureConfiguration.CustomCacheKeyPrefix ?? FallbackPrefix;

                // 1. 显式身份命中
                if (identity != null && _profiles.ContainsKey(identity))
                    return EffectivePrefix(identity);

                // 2. 单插件快路径：只有一个客户端，不需要任何栈扫描
                if (RegisteredClientCountLocked() == 1)
                {
                    // 取任意一条记录的有效前缀（同组共享）
                    var first = _profiles.Values.First();
                    return EffectivePrefix(first.Owner);
                }

                // 3. 多插件且身份未命中：调用栈探测
                var caller = FindRegisteredCallerLocked();
                if (caller != null)
                    return EffectivePrefix(caller);

                // 4. 探测失败：回退 static（旧行为）
                return InfrastructureConfiguration.CustomCacheKeyPrefix ?? FallbackPrefix;
            }
        }

        /// <summary>
        /// 解析当前调用应使用的旧前缀（前缀迁移读取回退），未配置时返回 null。
        /// </summary>
        /// <param name="identity">显式身份；为 null 时走栈探测</param>
        public static string ResolveLegacyPrefix(Assembly identity)
        {
            lock (_sync)
            {
                if (_profiles.Count == 0)
                    return InfrastructureConfiguration.LegacyCacheKeyPrefix;

                if (identity != null && _profiles.TryGetValue(identity, out var profile))
                    return profile.LegacyPrefix;

                if (RegisteredClientCountLocked() == 1)
                    return _profiles.Values.First().LegacyPrefix;

                var caller = FindRegisteredCallerLocked();
                if (caller != null && _profiles.TryGetValue(caller, out var callerProfile))
                    return callerProfile.LegacyPrefix;

                return InfrastructureConfiguration.LegacyCacheKeyPrefix;
            }
        }

        /// <summary>诊断：列出所有已登记的有效前缀（去重）。</summary>
        public static IReadOnlyList<string> GetAllPrefixes()
        {
            lock (_sync)
                return _profiles.Keys.Select(EffectivePrefix).Distinct().ToList();
        }

        /// <summary>
        /// 扫描调用栈，返回第一个已登记的插件程序集。
        /// 跳过框架/系统/Autodesk/第三方库程序集，避免把 helper 程序集误认成插件身份。
        /// </summary>
        private static Assembly FindRegisteredCallerLocked()
        {
            var stack = new StackTrace(false);
            foreach (var frame in stack.GetFrames())
            {
                if (frame == null) continue;
                var method = frame.GetMethod();
                if (method == null) continue;

                var asm = method.DeclaringType?.Assembly ?? method.Module?.Assembly;
                if (asm == null || IsFrameworkAssembly(asm)) continue;
                if (_profiles.ContainsKey(asm)) return asm;
            }
            return null;
        }

        /// <summary>框架/宿主程序集不携带插件身份，必须跳过。</summary>
        private static bool IsFrameworkAssembly(Assembly asm)
        {
            string name;
            try { name = asm.GetName().Name; }
            catch { return true; }

            return string.Equals(name, "mscorlib", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(name, "Newtonsoft.Json", StringComparison.OrdinalIgnoreCase) ||
                   name.StartsWith("System", StringComparison.OrdinalIgnoreCase) ||
                   name.StartsWith("Microsoft", StringComparison.OrdinalIgnoreCase) ||
                   name.StartsWith("Autodesk", StringComparison.OrdinalIgnoreCase) ||
                   name.StartsWith("AcadKit", StringComparison.OrdinalIgnoreCase) ||
                   name.StartsWith("Presentation", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(name, "WindowsBase", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// 计算程序集的有效前缀：优先用快照值；同组程序集共享；
        /// 未配置且多客户端共存时用程序集名自动隔离，否则回退 "ACADKIT"。
        /// </summary>
        private static string EffectivePrefix(Assembly asm)
        {
            if (!_profiles.TryGetValue(asm, out var profile))
                return InfrastructureConfiguration.CustomCacheKeyPrefix ?? FallbackPrefix;

            if (!string.IsNullOrEmpty(profile.Prefix)) return profile.Prefix;

            // 同组其他程序集配置了前缀时共享它
            var groupPrefix = _profiles
                .Where(kv => kv.Value.Owner == profile.Owner)
                .Select(kv => kv.Value.Prefix)
                .FirstOrDefault(s => !string.IsNullOrEmpty(s));
            if (groupPrefix != null) return groupPrefix;

            // 完全未配置：单客户端保持旧行为，多客户端按程序集名自动隔离
            if (RegisteredClientCountLocked() > 1)
            {
                var name = profile.Owner.GetName().Name;
                return SanitizePrefix(name);
            }
            return FallbackPrefix;
        }

        /// <summary>程序集名不一定适合做 NOD 键，去掉常见非法/干扰字符。</summary>
        private static string SanitizePrefix(string name)
        {
            if (string.IsNullOrEmpty(name)) return FallbackPrefix;
            var chars = name.ToCharArray();
            for (int i = 0; i < chars.Length; i++)
            {
                char c = chars[i];
                if (!char.IsLetterOrDigit(c) && c != '_')
                    chars[i] = '_';
            }
            return new string(chars);
        }

        private static int RegisteredClientCountLocked()
        {
            return _profiles.Values.Select(p => p.Owner).Distinct().Count();
        }
    }
}
