# AcadKit

面向 AutoCAD .NET 插件开发的**事件驱动基础设施框架**，一次安装即得全部能力。

> 本包是**全量元包**，自身不含程序集，仅聚合 `AcadKit.Primitives`、`AcadKit.Core`、`AcadKit.CadTools` 三个包。它解决的三大难题：

| 难题 | 方案 |
|------|------|
| **多文档数据隔离** | 指针 → 世代号映射（防 ABA 复用），全链路按 `Database` 分桶 |
| **事件风暴治理** | 事件总线命令边界合并缓冲 + 源头噪音过滤 + 降级守护，中间件管线统一调度 |
| **撤销重做数据一致性** | `BusinessScope` 同撤销步写入 + Undo/Redo 无条件三步失效 |

## 安装

```powershell
Install-Package AcadKit
```

## 包组成

| 包 | 内容 | 何时改用它 |
|----|------|-----------|
| **AcadKit**（本包） | 全量元包 = Primitives + Core + CadTools | 常规插件开发（推荐） |
| `AcadKit.Core` | 事件总线、中间件管线、多级缓存、生命周期管理 | 只要框架能力，不需要 CAD 工具集 |
| `AcadKit.CadTools` | 实体/块/图层/文字/几何/XRecord/交互工具 | 只要工具集，不引入框架核心 |
| `AcadKit.Primitives` | 缓存键生成、序列化契约、全局配置 | 一般无需直接引用（由上面各包自动带入） |

## 快速上手

在插件入口（`IExtensionApplication`）中初始化，最少两行：**先设置唯一前缀，再调用 `Init`**：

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

        // ② 自动扫描本程序集：[AutoRegisterModule] 模块 + [AutoRegisterDataModel] 数据模型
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

**多插件共存**：每个插件各自设置唯一前缀并调用 `Init()` 即可——进程级组件只装配一次，各插件程序集的模块与数据模型会**增量注册**，互不影响。`Init()` 会把当前前缀快照绑定到该插件程序集，后加载插件改写静态前缀不会影响先加载插件。真实启动配置见 InfrastructureInitializer.cs（[GitHub](https://github.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Modules/InfrastructureInitializer.cs) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Modules/InfrastructureInitializer.cs)）。

## 三大核心功能

### ① 多文档数据隔离

数据模型打 `[AutoRegisterDataModel]`，框架按 `Database` 分桶管理、Undo/Redo 自动失效：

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

完整 DTO ↔ Model 映射与泛型 `RuntimeCacheService<TDto,TModel>` 编排门面见 DemoDto.cs（[GitHub](https://github.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Model/Dtos/DemoDto.cs) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Model/Dtos/DemoDto.cs)） / RuntimeCacheService.cs（[GitHub](https://github.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Service/Cache/RuntimeCacheService.cs) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Service/Cache/RuntimeCacheService.cs)） / Commands.cs（[GitHub](https://github.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Modules/Commands.cs) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Modules/Commands.cs)） 的 `AKDEMO_SAVE` / `AKDEMO_LOAD` 命令。示例目录（[GitHub](https://github.com/lovelydouble/acad-kit/tree/master/samples) / [Gitee](https://gitee.com/lovelydouble/acad-kit/tree/master/samples)）。

底层用「指针 → 世代号」映射防 ABA 复用，图纸关闭再打开、句柄被重用也不会读到脏数据；缓存容量由 `InfrastructureConfiguration.GlobalCacheSize` 控制（默认每个管理器 5 张图纸）。

### ② 事件风暴治理

模块继承 `ModuleEventBase` 并打 `[AutoRegisterModule]`，事件按文档隔离、命令边界合并后投递：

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

声明式过滤可改继承 `SimpleModuleEventBase`。两种范式见 DemoEvent.cs（[GitHub](https://github.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Modules/Events/Demo/DemoEvent.cs) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Modules/Events/Demo/DemoEvent.cs)） / SimpleDemoEvent.cs（[GitHub](https://github.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Modules/Events/Demo/SimpleDemoEvent.cs) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Modules/Events/Demo/SimpleDemoEvent.cs)）。Events/Demo 目录（[GitHub](https://github.com/lovelydouble/acad-kit/tree/master/samples/AcadKit.Samples.Modules/Events/Demo) / [Gitee](https://gitee.com/lovelydouble/acad-kit/tree/master/samples/AcadKit.Samples.Modules/Events/Demo)）。

声明式过滤（按命令名、实体类型精确订阅）可改继承 `SimpleModuleEventBase`，实现 `TargetCommands` / `OnCommandEndedEvent`。`EventHub` 把 AutoCAD 原生事件适配成 `CadEventArgs`，经 `EventPipeline` 中间件管线统一投递；高频 Object 事件可用 `InfrastructureConfiguration.EnableObjectEventOptimizations` 优化。

### ③ 撤销重做一致性

把「实体改动 + NOD 写入」包进同一个 `BusinessScope`，一次 U 全部回滚：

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

`MultipleStepsScope.Execute` 把多步操作排成各自独立的撤销组，`MultipleStepsScope.RunCycle` 用于多轮交互，`NonCommandScope.Execute` 用于命令外回调（如非模态窗体）。Undo/Redo 时所有缓存无条件三步失效，不会脏读。Commands.cs（[GitHub](https://github.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Modules/Commands.cs) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Modules/Commands.cs)）的四个 `AKDEMO_UNDO_*` 命令演示了全部四种作用域用法。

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

真实 `CadTools.ToObjectId` / `CadTransaction.Run` 调用见 EntityTypeConverter.cs（[GitHub](https://github.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Model/AutoMapper/TypeConverters/EntityTypeConverter.cs) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Model/AutoMapper/TypeConverters/EntityTypeConverter.cs)） / BlockTypeConverter.cs（[GitHub](https://github.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Model/AutoMapper/TypeConverters/BlockTypeConverter.cs) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Model/AutoMapper/TypeConverters/BlockTypeConverter.cs)） / Commands.cs（[GitHub](https://github.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Modules/Commands.cs) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Modules/Commands.cs)）。

## 2.0.0 破坏性变更

5 个公开类型迁到 `AcadKit.Primitives` 命名空间，旧插件必须重编译（`InfrastructureBootstrapper` 仍在 `AcadKit.Bootstrapper`，`BusinessScope` / `NodCache` 等仍在 `AcadKit.Core`）。详见 仓库 README（[GitHub](https://github.com/lovelydouble/acad-kit/blob/master/README.md) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/README.md#200-破坏性变更)）。

## 兼容性

- **目标框架**：.NET Framework 4.8；**AutoCAD**：2021–2024（ac*.dll 需本机安装，不随包分发）
- 引用 AutoCAD 程序集时保持 **Copy Local = False**
- 第三方依赖：仅 Newtonsoft.Json（经 AcadKit.Primitives 带入）

## 文档与许可

- 架构分析报告（[GitHub](https://github.com/lovelydouble/acad-kit/blob/master/docs/architecture-report.md) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/docs/architecture-report.md)） / 三大能力评估（[GitHub](https://github.com/lovelydouble/acad-kit/blob/master/docs/capability-assessment.md) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/docs/capability-assessment.md)） / 示例代码（[GitHub](https://github.com/lovelydouble/acad-kit/tree/master/samples) / [Gitee](https://gitee.com/lovelydouble/acad-kit/tree/master/samples)）

MIT（[GitHub](https://github.com/lovelydouble/acad-kit/blob/master/LICENSE) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/LICENSE)）© 2026 luckychen
