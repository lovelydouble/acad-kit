using Autodesk.AutoCAD.DatabaseServices;
using System;
using AcadKit.Primitives;

namespace AcadKit.Core
{
    /// <summary>
    /// 数据访问助手，为初级程序员提供极简的静态 API。
    /// 
    /// <para><b>核心职责</b></para>
    /// 封装 <see cref="CacheManager{T}"/> 的调用，提供统一、简洁的静态方法。
    /// 
    /// <para><b>设计原则</b></para>
    /// <list type="bullet">
    ///   <item>隐藏泛型复杂性，初级程序员无需理解缓存机制即可使用</item>
    ///   <item>所有方法均直接委托给 <see cref="CacheManager{T}"/> 的单例实例</item>
    ///   <item>异常由底层 <see cref="CacheManager{T}"/> 处理并记录日志</item>
    /// </list>
    /// 
    /// <para><b>NOD Key 说明</b></para>
    /// <list type="bullet">
    ///   <item><b>不传 Key</b>：使用默认 Key，规则为 {缓存前缀}_NOD_DATA_DEFAULT（前缀见 <see cref="CacheKeyHelper.GetCacheKeyPrefix()"/>）</item>
    ///   <item><b>传 Key</b>：使用自定义 Key，规则为 {缓存前缀}_NOD_DATA_{自定义Key}</item>
    ///   <item>同一类型可在不同 Key 下存储完全独立的数据</item>
    /// </list>
    /// 
    /// <para><b>使用示例</b></para>
    /// <code>
    /// // 使用默认 Key 读取
    /// var data = NodCache.GetData&lt;MyData&gt;(db);
    /// 
    /// // 使用自定义 Key 读取
    /// var data = NodCache.GetData&lt;List&lt;LayoutDesignDto&gt;&gt;(db, "DBLayoutDesign");
    /// 
    /// // 更新数据
    /// NodCache.UpdateData(db, data);
    /// 
    /// // 使用自定义 Key 更新
    /// NodCache.UpdateData(db, data, "DBLayoutDesign");
    /// </code>
    /// 
    /// <para><b>注意事项</b></para>
    /// <list type="bullet">
    ///   <item>泛型参数 T 必须是具有公共无参构造函数的非抽象类</item>
    ///   <item>T 可以是任意可序列化类型（单个对象、List、Dictionary 等）</item>
    ///   <item>所有数据模型类可标记 <see cref="Attributes.AutoRegisterDataModelAttribute"/> 实现自动注册</item>
    /// </list>
    /// </summary>
    public static class NodCache
    {
        // ----- 无自定义 Key（使用默认 Key） -----

        /// <summary>
        /// 获取当前图纸的业务数据（使用默认 Key）
        /// </summary>
        public static T GetData<T>(Database db) where T : class, new()
            => CacheManager<T>.Instance.GetData(db);

        /// <summary>
        /// 更新当前图纸的业务数据（使用默认 Key）
        /// </summary>
        public static void UpdateData<T>(Database db, T data) where T : class, new()
            => CacheManager<T>.Instance.UpdateData(db, data);

        /// <summary>
        /// 使当前图纸的缓存失效（使用默认 Key）
        /// </summary>
        public static void Invalidate<T>(Database db) where T : class, new()
            => CacheManager<T>.Instance.Invalidate(db);

        /// <summary>
        /// 立即将当前图纸的脏数据写入 NOD（使用默认 Key）
        /// </summary>
        public static void Flush<T>(Database db) where T : class, new()
            => CacheManager<T>.Instance.Flush(db);

        // ----- 带自定义 NOD Key（所有方法增加可选参数） -----

        /// <summary>
        /// 获取当前图纸的业务数据（使用自定义 Key）
        /// </summary>
        public static T GetData<T>(Database db, string nodKey) where T : class, new()
            => CacheManager<T>.Instance.GetData(db, nodKey);

        /// <summary>
        /// 更新当前图纸的业务数据（使用自定义 Key）
        /// </summary>
        public static void UpdateData<T>(Database db, T data, string nodKey) where T : class, new()
            => CacheManager<T>.Instance.UpdateData(db, data, nodKey);

        /// <summary>
        /// 使当前图纸的缓存失效（使用自定义 Key）
        /// </summary>
        public static void Invalidate<T>(Database db, string nodKey) where T : class, new()
            => CacheManager<T>.Instance.Invalidate(db, nodKey);

        /// <summary>
        /// 立即将当前图纸的脏数据写入 NOD（使用自定义 Key）
        /// </summary>
        public static void Flush<T>(Database db, string nodKey) where T : class, new()
            => CacheManager<T>.Instance.Flush(db, nodKey);
    }
}