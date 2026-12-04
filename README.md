# AcadKit

面向 AutoCAD .NET 插件开发的事件驱动基础设施框架，解决插件开发的三大核心难题：

| 难题 | AcadKit 方案 |
|------|-------------|
| **多文档数据隔离** | DatabaseRegistry 指针→世代号映射（防 ABA 复用），全链路按文档分桶 |
| **事件风暴治理** | EventHub 命令边界合并缓冲 + 源头噪音过滤 + 降级守护，中间件管线统一调度 |
| **撤销重做数据一致性** | BusinessScope 同撤销步写入 + Undo/Redo 无条件三步失效 |

## 包组成

| 包 | 内容 | 适用场景 |
|----|------|---------|
| **AcadKit** | 全量元包 = AcadKit.Primitives + AcadKit.Core + AcadKit.CadTools | 常规插件开发（推荐） |
| **AcadKit.Core** | 轻量核心：事件总线、中间件管线、多级缓存、生命周期管理 | 只要框架能力，不需要 CadTools 工具集 |
| **AcadKit.CadTools** | CAD 辅助工具库：实体/块/图层/文字/几何/XRecord/交互，扩展数据存取内置键前缀隔离 | 按需单独引用（自动带入 AcadKit.Primitives，不依赖整个 Core） |
| **AcadKit.Primitives** | 共享原语：缓存键生成、XRecord 序列化契约、全局配置 | Core 与 CadTools 的共同基础；一般无需直接引用 |

## 安装

```powershell
# 全量（推荐）
Install-Package AcadKit

# 只要核心框架（轻量）
Install-Package AcadKit.Core

# 只要 CAD 工具集（不带整个框架核心）
Install-Package AcadKit.CadTools
```

## 快速上手

三个包的初始化方式不同，按你实际引用的包选择对应小节。

### ① AcadKit（全量元包，推荐）

在插件入口（`IExtensionApplication`）中完成初始化，最少两行：先设置唯一前缀，再调用 `Init`：

```csharp
using Autodesk.AutoCAD.Runtime;
using AcadKit.Bootstrapper;
using AcadKit.Primitives;

public class Startup : IExtensionApplication
{
    public void Initialize()
    {
        // ① 设置本插件唯一前缀（多插件隔离必填）
        InfrastructureConfiguration.CustomCacheKeyPrefix = "MY_PLUGIN";

        // ② 自动扫描本程序集：注册 [AutoRegisterModule] 模块与 [AutoRegisterDataModel] 数据模型
        InfrastructureBootstrapper.Init();
    }

    public void Terminate()
    {
        InfrastructureBootstrapper.Terminate();
    }
}
```

多程序集 / 分层架构：

```csharp
InfrastructureBootstrapper.Init(new[]
{
    typeof(MyDto).Assembly,      // 数据模型层
    typeof(MyModule).Assembly    // 业务模块层
});
```

`Init()` 内部已把当前前缀快照绑定到本插件程序集并自动登记键前缀上下文，**无需**手动调用 `CacheKeyContext.Register`。

### ② AcadKit.Core（只要框架核心）

初始化方式与全量包**完全相同**：同样设置前缀并调用 `InfrastructureBootstrapper.Init()`，上面两段代码可直接照抄。区别只是包里不含 CadTools 工具集；三大核心能力与多插件隔离行为一致。

### ③ AcadKit.CadTools（只要工具集，不依赖 Core）

CadTools 只带入 `AcadKit.Primitives`，**不包含 Core，因此没有 `InfrastructureBootstrapper.Init()` 可调用**。改为在首次使用 XRecord 等带前缀的 API 之前，手动登记本插件的前缀快照：

```csharp
using AcadKit.Primitives;
using Autodesk.AutoCAD.Runtime;

public class Startup : IExtensionApplication
{
    public const string Prefix = "MY_PLUGIN";

    public void Initialize()
    {
        // ① 设置本插件唯一前缀
        InfrastructureConfiguration.CustomCacheKeyPrefix = Prefix;

        // ② 手动登记前缀快照，替代 Init 内部的自动登记
        CacheKeyContext.Register(
            new[] { typeof(Startup).Assembly },  // 本插件程序集，可并入数据模型程序集
            typeof(Startup).Assembly,            // owner：同组程序集共享这份前缀
            Prefix,                              // 快照前缀
            null);                               // 旧前缀，无迁移需求传 null
    }

    public void Terminate() { }   // 不依赖 Core，无需清理
}
```

- **单插件**：只设 `CustomCacheKeyPrefix` 也能工作（未登记时回退到该静态值），但建议按上面登记，行为与其他插件一致。
- **多插件共存**：必须调用 `Register`，否则后加载插件改写静态前缀，会把先加载插件的 XRecord 键算到别人的前缀下。
- 若某个纯 CadTools 插件是最后卸载的客户端，可在 `Terminate()` 调 `CacheKeyContext.Clear()` 彻底清空注册表；通常进程退出时无需处理。

### 多插件共存

无论全量包还是 Core，每个插件各自设置唯一前缀并调用 `Init()` 即可——进程级组件只装配一次，
各插件程序集的模块与数据模型会**增量注册**，互不影响；纯 CadTools 插件按上文 ③ 手动 `Register`。

## 三大核心功能

### ① 多文档数据隔离

数据模型打 `[AutoRegisterDataModel]`，框架自动按 `Database` 分桶管理、Undo/Redo 自动失效：

```csharp
using AcadKit.Attributes;
using AcadKit.Core;
using Autodesk.AutoCAD.DatabaseServices;

[AutoRegisterDataModel]                  // Init 时自动纳入缓存失效管理
public class ProjectConfig { public string Name { get; set; } }
public class Tag { public string Text { get; set; } }

// 图纸级数据：读写都带 db，天然按文档隔离
var cfg = NodCache.GetData<ProjectConfig>(db, "CFG");   // 未命中自动从 NOD 加载
NodCache.UpdateData(db, new ProjectConfig { Name = "A" }, "CFG");
NodCache.Flush<ProjectConfig>(db, "CFG");               // 同步落盘（见③撤销一致性）

// 实体级数据：挂在实体扩展字典上
EntityCache.SetData(entity, new Tag { Text = "A" }, "TAG");
var tag = EntityCache.GetData<Tag>(entity, "TAG");
```

底层用「指针 → 世代号」映射防 ABA 复用，图纸关闭再打开、句柄被重用也不会读到脏数据；缓存容量由 `InfrastructureConfiguration.GlobalCacheSize` 控制（默认每个管理器 5 张图纸）。
完整 DTO ↔ Model 映射与泛型 `RuntimeCacheService<TDto,TModel>` 编排见 [DemoDto.cs](samples/AcadKit.Samples.Model/Dtos/DemoDto.cs) / [RuntimeCacheService.cs](samples/AcadKit.Samples.Service/Cache/RuntimeCacheService.cs) / [Commands.cs](samples/AcadKit.Samples.Modules/Commands.cs) 的 `AKDEMO_SAVE` / `AKDEMO_LOAD` 命令。

### ② 事件风暴治理

模块只需继承 `ModuleEventBase` 并打 `[AutoRegisterModule]`，事件按文档隔离、命令边界合并后统一投递：

```csharp
using AcadKit.Attributes;
using AcadKit.Core;
using AcadKit.Events;
using AcadKit.Pipeline;
using Autodesk.AutoCAD.DatabaseServices;

[AutoRegisterModule]
public class MyModule : ModuleEventBase
{
    public override string Name => "我的模块";   // 抽象成员，必须实现
    public override int Order => 10;

    // 中间事件：只采集，不写库（高频事件已由框架合并）
    protected override void OnObjectModified(Database db, ObjectModifiedArgs args) { /* 采集 */ }

    // 唯一写库点：命令结束，基类在撤销步内同步 Flush
    protected override void OnCommandEnded(Database db, CommandEndedArgs args) { /* 落盘 */ }
}
```

声明式过滤（按命令名、实体类型精确订阅）可改继承 `SimpleModuleEventBase`，实现 `TargetCommands` / `OnCommandEndedEvent`。`EventHub` 把 AutoCAD 原生事件适配成 `CadEventArgs`，经 `EventPipeline` 中间件管线统一投递；高频 Object 事件可用 `InfrastructureConfiguration.EnableObjectEventOptimizations` 优化。两种范式见 [DemoEvent.cs](samples/AcadKit.Samples.Modules/Events/Demo/DemoEvent.cs) / [SimpleDemoEvent.cs](samples/AcadKit.Samples.Modules/Events/Demo/SimpleDemoEvent.cs)，6 个演示命令见 [samples/AcadKit.Samples.Modules](samples/AcadKit.Samples.Modules/)。

### ③ 撤销重做一致性

把「实体改动 + NOD 写入」包进同一个 `BusinessScope`，按一次 U 全部回滚；Undo/Redo 时缓存自动失效，不会脏读：

```csharp
using AcadKit.Core;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;

[CommandMethod("MY_UNDO_DEMO")]
public void SaveWithUndo()
{
    Database db = Application.DocumentManager.MdiActiveDocument.Database;
    using (var scope = BusinessScope.Start(db))   // 命令外自动加文档锁
    {
        // 1. 实体改动（画圆等）
        // 2. 写业务数据
        NodCache.UpdateData(db, new ProjectConfig { Name = "A" }, "CFG");
        scope.Flush();                             // 同一撤销步内同步落盘
    }                                              // Dispose 关闭撤销标记
}
```

`MultipleStepsScope.Execute(db, ...)` 把多步操作排成各自独立的撤销组，`MultipleStepsScope.RunCycle(db, interact, modify)` 用于多轮交互，`NonCommandScope.Execute` 用于命令外回调（如非模态窗体）。Undo/Redo 时所有缓存无条件三步失效，不会脏读。完整演示见 [Commands.cs](samples/AcadKit.Samples.Modules/Commands.cs) 的四个 `AKDEMO_UNDO_*` 命令。

## CAD 工具集（CadTools）

全量包还包含 `AcadKit.CadTools`：实体/块/图层/文字/几何/XRecord/交互选择的静态辅助方法，扩展数据存取同样带插件前缀隔离，多插件共存不会互相覆盖数据。两个入口静态类：`CadTools`（`partial`，跨领域文件）与 `CadTransaction`（事务/文档锁模板）。类名与命名空间同名，示例建议用别名：

```csharp
using AkCadTools = global::AcadKit.CadTools.CadTools;
using AkCadTransaction = global::AcadKit.CadTools.CadTransaction;
```

| 领域 | 代表方法 |
|------|---------|
| 实体 | `AddEntityToModelSpace`、`DeleteEntity`、`MoveEntity`、`CopyEntity`、`GetEntityByObjectId` |
| 块 | `AddBlockTableRecord`、`InsertBlockReference`、`GetBlockIDByName`、`FindBlockAttrValue`、`UpdateBlockAttr` |
| 图层 | `AddLayer`、`CreateLayer`、`GetEntityListFromLayer`、`ShowHideLayer`、`ChangeLayerName` |
| 文字/标注 | `AddText`、`AddTextStyle`、`AddDimStyle`、`RotatedDimension`、`StackText` |
| 几何 | `DegreeToRadius`、`GetDistanceBetweenTwoPoint`、`CheckPointInPolylineByRay`、`IsLinesOverlapped` |
| 转换/编组 | `ToObjectId`、`ToHandle`、`StringToObjectId`、`SetGroup`、`RegisterAppName` |
| 选择/缩放 | `GetSelection<T>`、`SelectSsGet`、`ZoomEntity`、`FoucsDevices` |
| XRecord | `AddDataXRecord<T>` / `GetDataXRecord<T>`、`AddStringXRecord` / `GetStringXRecord`、`AddXRecordToEntity` / `GetXRecordFromId` |
| 事务 | `CadTransaction.Run<T>`、`Read<T>`、`RunInteractive<T>`、`AutoLock` |

在事务中写入并读回：

```csharp
ObjectId circleId = AkCadTransaction.Run(db, doc, tr =>
    AkCadTools.AddEntityToModelSpace(db, tr,
        new Circle(new Point3d(9000, 0, 0), Vector3d.ZAxis, 25)));

double radius = AkCadTransaction.Read(db, tr =>
{
    var circle = tr.GetObject(circleId, OpenMode.ForRead) as Circle;
    return circle == null ? -1 : circle.Radius;
});
```

XRecord 往返（实体级字符串、文档级泛型 DTO）：

```csharp
AkCadTools.AddStringXRecord(db, circleId, "TAG", "hello");
string value = AkCadTools.GetStringXRecord(db, circleId, "TAG");

var sample = new XRecordSample { Name = "OK", Value = 42 };
AkCadTools.AddDataXRecord<XRecordSample>(db, "CFG", sample);
XRecordSample back = AkCadTools.GetDataXRecord<XRecordSample>(db, "CFG");
```

`addPrefix` 默认 `true`：写入永远写带前缀键（文档级 `{前缀}_XREC_NOD_`、实体级 `{前缀}_XREC_EXT_`）；读取时带前缀键优先，未命中回退裸键及旧前缀键（兼容存量图纸）。传 `false` 完全恢复旧裸键行为。装了全量包时 `Init()` 已为 CadTools 登记前缀，无需手动调用 `CacheKeyContext.Register`。

真实调用见 [EntityTypeConverter.cs](samples/AcadKit.Samples.Model/AutoMapper/TypeConverters/EntityTypeConverter.cs) / [BlockTypeConverter.cs](samples/AcadKit.Samples.Model/AutoMapper/TypeConverters/BlockTypeConverter.cs) 的 `CadTools.ToObjectId`，以及 [Commands.cs](samples/AcadKit.Samples.Modules/Commands.cs) 中 `AppendCircle` 助手的 `CadTransaction.Run`。

## 兼容性

- **目标框架**：.NET Framework 4.8
- **AutoCAD 版本**：2021–2024（ac*.dll 需本机安装 AutoCAD，引用不随包分发）
- 引用 AutoCAD 程序集时请保持 **Copy Local = False**
- 第三方依赖：仅 Newtonsoft.Json（经 AcadKit.Primitives 带入，各包一致）

## 2.0.0 破坏性变更

2.0.0 是主版本，以下 5 个类型从旧命名空间迁到 `AcadKit.Primitives`，旧插件必须重新编译：

| 旧全名 | 新全名 |
| --- | --- |
| `AcadKit.Bootstrapper.InfrastructureConfiguration` | `AcadKit.Primitives.InfrastructureConfiguration` |
| `AcadKit.Core.CacheKeyHelper` | `AcadKit.Primitives.CacheKeyHelper` |
| `AcadKit.Core.CacheKeyContext` | `AcadKit.Primitives.CacheKeyContext` |
| `AcadKit.Core.IDataSerializer<T>` | `AcadKit.Primitives.IDataSerializer<T>` |
| `AcadKit.Core.JsonSerializer<T>` | `AcadKit.Primitives.JsonSerializer<T>` |

2.0 起不再提供类型转发，旧插件必须按新命名空间重编译。迁移时：原 `AcadKit.Core.CacheKeyHelper/CacheKeyContext/JsonSerializer/IDataSerializer` 与 `AcadKit.Bootstrapper.InfrastructureConfiguration` 改为 `using AcadKit.Primitives;`；`InfrastructureBootstrapper` 仍在 `AcadKit.Bootstrapper`，`BusinessScope` / `NodCache` / `EntityCache` 等仍在 `AcadKit.Core`，对应的 `using` 必须保留。

## 扩展数据键前缀隔离

框架所有写入图纸的自定义键（NOD / 实体扩展字典 / XRecord）自动携带插件前缀，
用于隔离多插件数据。**请务必在初始化之前设置唯一前缀**（用插件名或公司缩写）：

```csharp
// ★ 所有配置项必须在初始化之前设置
InfrastructureConfiguration.CustomCacheKeyPrefix = "MY_PLUGIN";

// 全量包 / Core：
InfrastructureBootstrapper.Init(new[] { typeof(Startup).Assembly });
// 纯 CadTools 插件：改为 CacheKeyContext.Register(...)，见「快速上手 ③」
```

`Init()`（或 CadTools 的 `CacheKeyContext.Register()`）会把这一刻的前缀**快照**绑定到当前插件的程序集，
因此后加载插件改写 `CustomCacheKeyPrefix` **不会影响**先加载插件的读写。

若两个插件共用同一数据模型程序集且未显式设置前缀，该共享程序集按第一个登记它的插件前缀归属。
未配置前缀时使用后备值 `ACADKIT`；多插件均不配置时按各自程序集名自动隔离。

## 文档

- [架构分析报告（25 图，在线预览）](docs/architecture-report.md)（[下载 PDF](docs/acadkit-architecture-report.pdf)）
- [三大能力评估](docs/capability-assessment.md)
- [发版清单与 Trusted Publishing 发布流程](docs/nuget-release-plan.md)
- [示例代码](samples/)

## License

[MIT](LICENSE) © 2026 luckychen
