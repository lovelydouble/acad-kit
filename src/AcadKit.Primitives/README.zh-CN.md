# AcadKit.Primitives

AcadKit 的**共享原语包**：缓存键生成、XRecord 序列化契约、全局基础设施配置。`AcadKit.Core` 与 `AcadKit.CadTools` 都依赖本包——拆出它是为了消除 CadTools → Core 的直接依赖。

## 安装

```powershell
Install-Package AcadKit.Primitives
```

> 通常不需要单独安装：装 `AcadKit`（全量）或 `AcadKit.Core` / `AcadKit.CadTools` 都会自动带入本包。仅在你只需要键生成 / 序列化工具、不想要框架其余部分时才直接引用。

## 五个公开类型

全部位于命名空间 `AcadKit.Primitives`：

| 类型 | 职责 |
|------|------|
| `InfrastructureConfiguration` | 全局静态配置：插件唯一前缀 `CustomCacheKeyPrefix`、缓存容量、诊断/审计/性能开关等 |
| `CacheKeyHelper` | 统一生成带前缀的键：`BuildNodKey` / `BuildExtensionKey` / `BuildXRecordNodKey` / `BuildXRecordExtensionKey` 等 |
| `CacheKeyContext` | 按**插件程序集**隔离键前缀：`Register` / `ResolvePrefix` / `Clear`，解决多插件 NETLOAD 共存时静态前缀互相覆盖 |
| `IDataSerializer<T>` | 业务数据 T ↔ AutoCAD `ResultBuffer` 的序列化契约 |
| `JsonSerializer<T>` | 基于 Newtonsoft.Json 的实现：< 10 KB 直接存文本，否则 GZip 压缩并按 127 字节分片，兼容旧 Base64+GZip 格式 |

## 使用示例

### 键生成（纯托管，无需 AutoCAD 运行时）

```csharp
using AcadKit.Primitives;

InfrastructureConfiguration.CustomCacheKeyPrefix = "MY_PLUGIN";

string nodKey = CacheKeyHelper.BuildNodKey("CFG");           // MY_PLUGIN_NOD_DATA_CFG
string extKey = CacheKeyHelper.BuildExtensionKey("TAG");     // MY_PLUGIN_EXTENSION_DATA_TAG
string xKey  = CacheKeyHelper.BuildXRecordNodKey("DATA");    // MY_PLUGIN_XREC_NOD_DATA
```

未设置前缀时回退到 `"ACADKIT"`，不抛异常。这里不需要调用 `InfrastructureBootstrapper.Init()`（那是 Core 的类）。

### 序列化（需要 AutoCAD 环境）

`JsonSerializer<T>` 的签名直接使用 `ResultBuffer`，需要引用 `acdbmgd.dll`：

```csharp
using AcadKit.Primitives;
using Autodesk.AutoCAD.DatabaseServices;

var serializer = new JsonSerializer<MyData>();
ResultBuffer buffer = serializer.Serialize(myData);   // 供 Xrecord.Data 使用
MyData restored = serializer.Deserialize(buffer);
```

### 初始化：多插件共存时登记前缀

若直接引用本包（不装 `AcadKit.Core`），需在启动时设置唯一前缀并绑定到本插件程序集一次。`CacheKeyContext.Register` 把前缀**快照**绑定到插件程序集，避免后加载插件覆盖先加载插件的前缀：

```csharp
CacheKeyContext.Register(
    new[] { typeof(Startup).Assembly },   // 本插件程序集，可并入数据模型程序集
    typeof(Startup).Assembly,             // owner
    "MY_PLUGIN",                          // 快照前缀
    null);                                // 旧前缀（无迁移需求传 null）
```

使用 `AcadKit.Core` 时这段由 `InfrastructureBootstrapper.Init()` 自动完成，无需手动调用；只用 CadTools 或本包时才需要自己登记。`ResolvePrefix` 的解析顺序：显式 Assembly 命中 → 单客户端快路径 → 调用栈探测 → 回退静态配置。

真实前缀配置与 `CacheKeyHelper.BuildNodKey` 用法见 InfrastructureInitializer.cs（[GitHub](https://github.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Modules/InfrastructureInitializer.cs) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Modules/InfrastructureInitializer.cs)） / RuntimeCacheService.cs（[GitHub](https://github.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Service/Cache/RuntimeCacheService.cs) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Service/Cache/RuntimeCacheService.cs)）。

## 本包不包含

- 事件总线、事件类型、中间件（`AcadKit.Events` / `AcadKit.Pipeline` / `AcadKit.Middlewares` 在 `AcadKit.Core`）
- 缓存管理、失效门面（`CacheManager<T>` / `NodCache` / `EntityCache` 在 `AcadKit.Core`）
- 业务/撤销作用域（`BusinessScope` / `MultipleStepsScope` 在 `AcadKit.Core`）
- 实体/块/图层/几何工具（在 `AcadKit.CadTools`）
- 任何 `IExtensionApplication` 启动入口

## 兼容性

- **目标框架**：.NET Framework 4.8；**AutoCAD**：2021–2024
- 依赖 `Newtonsoft.Json` 13.0.3；编译期引用 accoremgd/acdbmgd/acmgd（`Private=false`，不随包分发）
- 引用 AutoCAD 程序集时保持 **Copy Local = False**

## 2.0.0 破坏性变更

从 2.0.0 起这 5 个类型统一在 `AcadKit.Primitives` 命名空间，旧的 `AcadKit.Core.*` / `AcadKit.Bootstrapper.InfrastructureConfiguration` 全名已不再提供类型转发，旧插件必须重编译。详见 仓库 README（[GitHub](https://github.com/lovelydouble/acad-kit/blob/master/README.md) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/README.md#200-破坏性变更)）。

MIT（[GitHub](https://github.com/lovelydouble/acad-kit/blob/master/LICENSE) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/LICENSE)） © 2026 luckychen
