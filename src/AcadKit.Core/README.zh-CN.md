# AcadKit.Core

AcadKit 的**轻量核心包**：面向 AutoCAD .NET 插件的事件驱动框架。解决三大核心难题——多文档数据隔离、事件风暴治理、撤销重做数据一致性。包含事件总线、中间件管线、多级缓存、生命周期管理，**不含 CadTools 的 CAD 工具集**。

| 难题 | 方案 |
|------|------|
| **多文档数据隔离** | 指针 → 世代号映射（防 ABA 复用），全链路按 `Database` 分桶 |
| **事件风暴治理** | 事件总线命令边界合并缓冲 + 源头噪音过滤 + 降级守护，中间件管线统一调度 |
| **撤销重做数据一致性** | `BusinessScope` 同撤销步写入 + Undo/Redo 无条件三步失效 |

## 安装

```powershell
Install-Package AcadKit.Core
```

> 若还需要实体/块/图层/XRecord 等工具，改装全量元包 `AcadKit`；若只要工具集、不要框架核心，用 `AcadKit.CadTools`。

## 快速上手

在插件入口（`IExtensionApplication`）中，先设置唯一前缀，再调用 `Init`：

```csharp
using Autodesk.AutoCAD.Runtime;
using AcadKit.Bootstrapper;
using AcadKit.Primitives;

public class Startup : IExtensionApplication
{
    public void Initialize()
    {
        InfrastructureConfiguration.CustomCacheKeyPrefix = "MY_PLUGIN";
        InfrastructureBootstrapper.Init();   // 自动扫描 [AutoRegisterModule] / [AutoRegisterDataModel]
    }

    public void Terminate()
    {
        InfrastructureBootstrapper.Terminate();
    }
}
```

`Init()` 会把当前前缀**快照**绑定到本插件程序集（内部调用 `CacheKeyContext.Register`），因此多插件 NETLOAD 共存时互不覆盖；进程级组件只装配一次，各插件的模块与数据模型**增量注册**。多程序集可传入程序集清单：`Init(new[] { typeof(MyDto).Assembly, typeof(MyModule).Assembly })`。真实启动配置见 InfrastructureInitializer.cs（[GitHub](https://github.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Modules/InfrastructureInitializer.cs) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Modules/InfrastructureInitializer.cs)）。

## ① 多文档数据隔离

数据模型打 `[AutoRegisterDataModel]`，框架按 `Database` 分桶、Undo/Redo 自动失效：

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

底层用「指针 → 世代号」映射防 ABA 复用：图纸关闭再打开、句柄被重用也不会读到脏数据。缓存容量由 `InfrastructureConfiguration.GlobalCacheSize` 控制（默认每管理器 5 张图）。

完整 DTO ↔ Model 映射（AutoMapper）与泛型 `RuntimeCacheService<TDto,TModel>` 编排门面（RuntimeCache → NodCache/EntityCache → 图纸存储）见 DemoDto.cs（[GitHub](https://github.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Model/Dtos/DemoDto.cs) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Model/Dtos/DemoDto.cs)）、RuntimeCacheService.cs（[GitHub](https://github.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Service/Cache/RuntimeCacheService.cs) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Service/Cache/RuntimeCacheService.cs)） 及 Commands.cs（[GitHub](https://github.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Modules/Commands.cs) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Modules/Commands.cs)） 的 `AKDEMO_SAVE` / `AKDEMO_LOAD` 命令。

## ② 事件风暴治理

模块继承 `ModuleEventBase` 并打 `[AutoRegisterModule]`，事件按文档隔离、命令边界合并后统一投递：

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

想用声明式过滤（按命令名、实体类型精确订阅）可改继承 `SimpleModuleEventBase`，实现 `TargetCommands` 与 `OnCommandEndedEvent`。事件总线会把 AutoCAD 原生事件适配为 `CadEventArgs`，经 `EventPipeline` 的中间件链路由；高频 Object 事件可由 `EnableObjectEventOptimizations` 开关优化。两种范式分别见 DemoEvent.cs（[GitHub](https://github.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Modules/Events/Demo/DemoEvent.cs) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Modules/Events/Demo/DemoEvent.cs)） 与 SimpleDemoEvent.cs（[GitHub](https://github.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Modules/Events/Demo/SimpleDemoEvent.cs) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Modules/Events/Demo/SimpleDemoEvent.cs)）。

## ③ 撤销重做一致性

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

多条操作需要逐条撤销/重做时用 `MultipleStepsScope.Execute(db, ...)`（每条独立顶层撤销组），多轮交互用 `MultipleStepsScope.RunCycle(db, interact, modify)`；命令外回调（非模态窗体等）用 `NonCommandScope.Execute`。Undo/Redo 时缓存无条件三步失效，不会脏读。Commands.cs（[GitHub](https://github.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Modules/Commands.cs) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Modules/Commands.cs)） 的四个 `AKDEMO_UNDO_*` 命令演示了全部四种作用域用法。

## 主要公开类型

| 命名空间 | 类型 | 职责 |
|---------|------|------|
| `AcadKit.Bootstrapper` | `InfrastructureBootstrapper` | 一键装配 / 卸载 |
| `AcadKit.Core` | `CacheManager<T>` / `NodCache` / `EntityCache` / `RuntimeCache<T>` | 多级缓存与失效 |
| `AcadKit.Core` | `BusinessScope` / `MultipleStepsScope` / `NonCommandScope` | 撤销一致性与作用域 |
| `AcadKit.Events` | `EventHub` / `CadEventType` / `CadEventArgs` | 原生事件适配与分发 |
| `AcadKit.Pipeline` | `EventPipeline` / `ModuleEventBase` / `SimpleModuleEventBase` | 中间件管线与模块路由 |
| `AcadKit.Attributes` | `AutoRegisterModule` / `AutoRegisterDataModel` | 特性标注自动注册 |

## 依赖与边界

- 依赖 `AcadKit.Primitives`（缓存键、序列化、配置），会随本包自动安装。
- **不包含**实体/块/图层/文字/几何/XRecord 直存/交互选择工具——那些在 `AcadKit.CadTools`。
- 2.0.0 起 5 个共享类型迁到 `AcadKit.Primitives` 命名空间且不再提供类型转发，`InfrastructureBootstrapper` / `BusinessScope` / `NodCache` 等仍留在原命名空间。详见 仓库 README（[GitHub](https://github.com/lovelydouble/acad-kit/blob/master/README.md) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/README.md#200-破坏性变更)）。

## 兼容性

- **目标框架**：.NET Framework 4.8；**AutoCAD**：2021–2024（ac*.dll 需本机安装，不随包分发）
- 引用 AutoCAD 程序集时保持 **Copy Local = False**；第三方依赖仅 Newtonsoft.Json

## 文档与许可

- 架构分析报告（[GitHub](https://github.com/lovelydouble/acad-kit/blob/master/docs/architecture-report.md) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/docs/architecture-report.md)） / 三大能力评估（[GitHub](https://github.com/lovelydouble/acad-kit/blob/master/docs/capability-assessment.md) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/docs/capability-assessment.md)） / 示例代码（[GitHub](https://github.com/lovelydouble/acad-kit/tree/master/samples) / [Gitee](https://gitee.com/lovelydouble/acad-kit/tree/master/samples)）

MIT（[GitHub](https://github.com/lovelydouble/acad-kit/blob/master/LICENSE) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/LICENSE)） © 2026 luckychen
