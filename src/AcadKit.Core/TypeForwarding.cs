using System.Runtime.CompilerServices;

// 类型转发（Primitives 拆分兼容层）
// ------------------------------------------------------------------
// 本次重构把以下 4 个 public 类型从 AcadKit.Core.dll 迁移到新程序集
// AcadKit.Primitives.dll，但刻意保留其原命名空间（AcadKit.Core /
// AcadKit.Bootstrapper）不变，因此源码引用方无需修改。
//
// 然而 CLR 的程序集限定名包含程序集本身：拆分前编译的插件，其元数据中
// 记录的是「AcadKit.Core 程序集里的 IDataSerializer<T>」等类型标识。
// 若仅移动类型而不声明转发，加载此类旧插件时会因找不到类型而抛出
// TypeLoadException / MissingMethodException（典型触发点：
// CacheManager<T>.SetSerializer(IDataSerializer<T>) 的签名绑定）。
//
// 下面的 TypeForwardedTo 让 CLR 在解析旧的程序集限定名时自动重定向到
// Primitives，从而保持二进制兼容。该特性只影响程序集元数据解析，
// 不改变本程序集内部的类型绑定，也不影响运行时行为。
[assembly: TypeForwardedTo(typeof(AcadKit.Bootstrapper.InfrastructureConfiguration))]
[assembly: TypeForwardedTo(typeof(AcadKit.Core.CacheKeyHelper))]
[assembly: TypeForwardedTo(typeof(AcadKit.Core.IDataSerializer<>))]
[assembly: TypeForwardedTo(typeof(AcadKit.Core.JsonSerializer<>))]
