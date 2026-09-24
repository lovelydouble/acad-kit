using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace TSY.XX.CADPlugs.Infrastructure.Attributes
{
    /// <summary>
    /// 标记一个类为自动注册的数据模型。
    /// 
    /// <para>核心职责：</para>
    /// 框架启动时扫描程序集，自动调用 CacheInvalidatorFacade.Register&lt;T&gt;()，
    /// 使该类型纳入缓存失效中间件的统一管理。
    /// 
    /// <para>设计原则：</para>
    /// 零配置接入：业务程序员只需在数据类上添加此特性，无需编写任何注册代码。
    /// 
    /// <para>使用示例：</para>
    /// <code>
    /// [Serializable]
    /// [AutoRegisterDataModel]
    /// public class MyData { public int Value { get; set; } }
    /// </code>
    /// </summary>
    [AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = false)]
    public sealed class AutoRegisterDataModelAttribute : Attribute
    {
        /// <summary>
        /// 是否在注册时立即预热缓存（预加载数据）。
        /// 默认为 false，仅在第一次调用 GetData 时加载（惰性加载）。
        /// 若设为 true，启动时所有打开图纸会立即加载数据，可能影响启动速度。
        /// </summary>
        public bool Prewarm { get; set; } = false;
    }
}