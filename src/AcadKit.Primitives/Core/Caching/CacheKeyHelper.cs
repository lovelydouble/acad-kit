using System;
using AcadKit.Bootstrapper;

namespace AcadKit.Core
{
    /// <summary>
    /// 缓存 Key 生成辅助类。
    /// 统一为 <c>NodCache</c>、<c>EntityCache</c>（位于 AcadKit.Core）与 <c>CadTools.XRecord</c> 生成完整的缓存 Key。
    ///
    /// <para><b>设计原则</b></para>
    /// <list type="bullet">
    ///   <item>Key 由三部分组成：{前缀}_{类型标识}_{用户标识}</item>
    ///   <item>前缀优先采用用户配置 <see cref="InfrastructureConfiguration.CustomCacheKeyPrefix"/>，否则使用后备值。</item>
    ///   <item>类型标识固定为 "_NOD_DATA_"、"_EXTENSION_DATA_"、"_XREC_NOD_" 或 "_XREC_EXT_"，便于调试识别。</item>
    ///   <item>用户标识由调用方传入，若未传则使用 "DEFAULT"。</item>
    /// </list>
    /// 
    /// <para><b>使用示例</b></para>
    /// <code>
    /// // 生成 NodCache Key
    /// string nodKey = CacheKeyHelper.BuildNodKey("DBLayoutDesign");
    /// // 结果："MyPlugin_NOD_DATA_DBLayoutDesign"
    ///
    /// // 生成 EntityCache Key
    /// string extKey = CacheKeyHelper.BuildExtensionKey("BeamConfig");
    /// // 结果："MyPlugin_EXTENSION_DATA_BeamConfig"
    ///
    /// // 生成 CadTools.XRecord 直存 Key（文档级 NOD 存储）
    /// string xrecNodKey = CacheKeyHelper.BuildXRecordNodKey("DrawingConfig");
    /// // 结果："MyPlugin_XREC_NOD_DrawingConfig"
    ///
    /// // 生成 CadTools.XRecord 直存 Key（实体扩展字典存储）
    /// string xrecExtKey = CacheKeyHelper.BuildXRecordExtensionKey("BeamTag");
    /// // 结果："MyPlugin_XREC_EXT_BeamTag"
    /// </code>
    /// </summary>
    public static class CacheKeyHelper
    {
        /// <summary>
        /// NodCache 后缀标识（表示存储到图纸的 NOD 中）
        /// </summary>
        private const string NOD_SUFFIX = "_NOD_DATA_";

        /// <summary>
        /// EntityCache 后缀标识（表示存储到实体的扩展字典中）
        /// </summary>
        private const string EXTENSION_SUFFIX = "_EXTENSION_DATA_";

        /// <summary>
        /// CadTools.XRecord 直存（文档级 NOD）后缀标识。
        /// <para>刻意与 <see cref="NOD_SUFFIX"/> / <see cref="EXTENSION_SUFFIX"/> 正交：
        /// XRecord 直存键不得与缓存层（NodCache / EntityCache）的键重叠，
        /// 否则绕过 CacheManager 的失效机制会造成脏读。</para>
        /// </summary>
        private const string XRECORD_NOD_SUFFIX = "_XREC_NOD_";

        /// <summary>
        /// CadTools.XRecord 直存（实体扩展字典）后缀标识。
        /// <para>与 <see cref="XRECORD_NOD_SUFFIX"/> 按存储位置二分：
        /// 从键名即可辨别数据位于文档 NOD 还是实体扩展字典，便于调试与排查。</para>
        /// </summary>
        private const string XRECORD_EXT_SUFFIX = "_XREC_EXT_";

        /// <summary>
        /// 默认用户标识（当用户未传入 Key 时使用）
        /// </summary>
        private const string DEFAULT_IDENTIFIER = "DEFAULT";

        /// <summary>
        /// 获取缓存 Key 前缀。
        /// 
        /// <para><b>优先级</b></para>
        /// <list type="number">
        ///   <item><b>用户自定义</b>：<see cref="InfrastructureConfiguration.CustomCacheKeyPrefix"/>（推荐）</item>
        ///   <item><b>后备值</b>："ACADKIT"（仅用于防止空值，不推荐依赖）</item>
        /// </list>
        /// 
        /// <para><b>为什么自动获取程序集名称不可行？</b></para>
        /// 在 AutoCAD NETLOAD 环境中，Assembly.GetEntryAssembly() 始终返回 null，
        /// GetCallingAssembly() 会返回 Infrastructure 程序集本身，因此无法自动获取插件名称。
        /// 这就是为什么必须由用户显式配置前缀。
        /// </summary>
        public static string GetCacheKeyPrefix()
        {
            // 1. 优先使用用户自定义前缀（唯一可靠的方式）
            if (!string.IsNullOrEmpty(InfrastructureConfiguration.CustomCacheKeyPrefix))
                return InfrastructureConfiguration.CustomCacheKeyPrefix;

            // 2. 后备值（避免空 Key，但强烈建议用户配置自定义前缀）
            return "ACADKIT";
        }

        /// <summary>
        /// 获取有效的用户标识。
        /// </summary>
        /// <param name="userKey">用户传入的 Key，可为 null</param>
        /// <returns>非空字符串，若 userKey 为空则返回 "DEFAULT"</returns>
        private static string GetIdentifier(string userKey)
        {
            return string.IsNullOrEmpty(userKey) ? DEFAULT_IDENTIFIER : userKey;
        }

        /// <summary>
        /// 构建 NodCache 的完整 Key。
        /// </summary>
        /// <param name="userKey">用户传入的 Key（可为 null）</param>
        /// <returns>完整的 NOD Key，格式为 {前缀}_NOD_DATA_{用户标识}</returns>
        public static string BuildNodKey(string userKey)
        {
            string prefix = GetCacheKeyPrefix();
            string identifier = GetIdentifier(userKey);
            return $"{prefix}{NOD_SUFFIX}{identifier}";
        }

        /// <summary>
        /// 构建 EntityCache 的完整 Key。
        /// </summary>
        /// <param name="userKey">用户传入的 Key（可为 null）</param>
        /// <returns>完整的 Extension Key，格式为 {前缀}_EXTENSION_DATA_{用户标识}</returns>
        public static string BuildExtensionKey(string userKey)
        {
            string prefix = GetCacheKeyPrefix();
            string identifier = GetIdentifier(userKey);
            return $"{prefix}{EXTENSION_SUFFIX}{identifier}";
        }

        /// <summary>
        /// 构建 CadTools.XRecord 直存（文档级 NOD 存储）的完整 Key。
        ///
        /// <para><b>用途</b></para>
        /// 为 <c>CadTools.XRecord</c> 的文档级方法（AddDataXRecord(db, dictName, ...) /
        /// GetDataXRecord(db, ...) / AddDictionary / GetStringXRecordInDictionary 等）
        /// 生成带隔离前缀的存储键，防止多个插件在同一文档 NOD 中因键名相同而静默覆盖彼此的数据。
        ///
        /// <para><b>格式</b>：{前缀}_XREC_NOD_{用户标识}</para>
        ///
        /// <para><b>为什么不用 _NOD_DATA_ 后缀？</b></para>
        /// 缓存层（NodCache）的键带专属后缀；若 XRecord 直存复用该后缀，
        /// 业务通过 CadTools 裸写会命中缓存层的键但绕过 CacheManager 的世代号/失效机制，
        /// 造成内存缓存脏读。因此 XRecord 直存使用独立的 _XREC_NOD_ 域。
        /// </summary>
        /// <param name="key">调用方传入的键（可为 null，此时使用 "DEFAULT"）</param>
        /// <returns>完整的 XRecord NOD Key，格式为 {前缀}_XREC_NOD_{用户标识}</returns>
        public static string BuildXRecordNodKey(string key)
        {
            string prefix = GetCacheKeyPrefix();
            string identifier = GetIdentifier(key);
            return $"{prefix}{XRECORD_NOD_SUFFIX}{identifier}";
        }

        /// <summary>
        /// 构建 CadTools.XRecord 直存（实体扩展字典存储）的完整 Key。
        ///
        /// <para><b>用途</b></para>
        /// 为 <c>CadTools.XRecord</c> 的实体级方法（AddDataXRecord(db, objectId, ...) /
        /// GetStringXRecord(db, objectId, ...) / AddXRecordToEntity / GetDataTableXRecord 等）
        /// 生成带隔离前缀的存储键，防止多个插件在同一实体的扩展字典中因键名相同而静默覆盖彼此的数据。
        ///
        /// <para><b>格式</b>：{前缀}_XREC_EXT_{用户标识}</para>
        ///
        /// <para><b>为什么不用 _EXTENSION_DATA_ 后缀？</b></para>
        /// 缓存层（EntityCache）的键带专属后缀；若 XRecord 直存复用该后缀，
        /// 业务通过 CadTools 裸写会命中缓存层的键但绕过 CacheManager 的世代号/失效机制，
        /// 造成内存缓存脏读。因此 XRecord 直存使用独立的 _XREC_EXT_ 域。
        /// </summary>
        /// <param name="key">调用方传入的键（可为 null，此时使用 "DEFAULT"）</param>
        /// <returns>完整的 XRecord Extension Key，格式为 {前缀}_XREC_EXT_{用户标识}</returns>
        public static string BuildXRecordExtensionKey(string key)
        {
            string prefix = GetCacheKeyPrefix();
            string identifier = GetIdentifier(key);
            return $"{prefix}{XRECORD_EXT_SUFFIX}{identifier}";
        }

        /// <summary>
        /// 用旧前缀构建 XRecord NOD 键（仅供前缀迁移时的读取回退使用，不用于写入）。
        /// </summary>
        /// <param name="key">调用方传入的原始键</param>
        /// <returns>旧前缀键；未配置旧前缀时返回 null</returns>
        public static string BuildLegacyXRecordNodKey(string key)
        {
            string legacy = InfrastructureConfiguration.LegacyCacheKeyPrefix;
            if (string.IsNullOrEmpty(legacy)) return null;
            return $"{legacy}{XRECORD_NOD_SUFFIX}{GetIdentifier(key)}";
        }

        /// <summary>
        /// 用旧前缀构建 XRecord 扩展字典键（仅供前缀迁移时的读取回退使用，不用于写入）。
        /// </summary>
        /// <param name="key">调用方传入的原始键</param>
        /// <returns>旧前缀键；未配置旧前缀时返回 null</returns>
        public static string BuildLegacyXRecordExtensionKey(string key)
        {
            string legacy = InfrastructureConfiguration.LegacyCacheKeyPrefix;
            if (string.IsNullOrEmpty(legacy)) return null;
            return $"{legacy}{XRECORD_EXT_SUFFIX}{GetIdentifier(key)}";
        }
    }
}