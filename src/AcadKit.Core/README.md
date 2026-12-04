# AcadKit.Core

The **lightweight core package** of AcadKit: an event-driven framework for AutoCAD .NET plugins. It solves the three hard problems — multi-document data isolation, event storm governance, and undo/redo data consistency. Includes an event bus, middleware pipeline, multi-level caching, and lifecycle management. **Does not include the CadTools utility set.**

| Problem | Solution |
|---------|----------|
| **Multi-document data isolation** | Pointer → generation mapping (prevents ABA handle reuse), with all keys bucketed by `Database` |
| **Event storm governance** | Event bus coalesces events at command boundaries + source-level noise filtering + degradation guards, all dispatched through a unified middleware pipeline |
| **Undo/redo data consistency** | `BusinessScope` writes in a single undo step + unconditional three-step invalidation on Undo/Redo |

## Installation

```powershell
Install-Package AcadKit.Core
```

> If you also need entity / block / layer / XRecord utilities, use the full meta package `AcadKit` instead. If you need only the utilities without the framework core, use `AcadKit.CadTools`.

## Quick start

In your plugin entry point (`IExtensionApplication`), set a unique prefix first, then call `Init`:

```csharp
using Autodesk.AutoCAD.Runtime;
using AcadKit.Bootstrapper;
using AcadKit.Primitives;

public class Startup : IExtensionApplication
{
    public void Initialize()
    {
        InfrastructureConfiguration.CustomCacheKeyPrefix = "MY_PLUGIN";
        InfrastructureBootstrapper.Init();   // auto-scans [AutoRegisterModule] / [AutoRegisterDataModel]
    }

    public void Terminate()
    {
        InfrastructureBootstrapper.Terminate();
    }
}
```

`Init()` snapshots the current prefix and binds it to this plugin's assembly (internally calling `CacheKeyContext.Register`), so side-by-side plugins in one process do not overwrite one another. Process-wide components are assembled once, while each plugin's modules and data models are registered **incrementally**. For multiple assemblies, pass the assembly list: `Init(new[] { typeof(MyDto).Assembly, typeof(MyModule).Assembly })`. See InfrastructureInitializer.cs ([GitHub](https://github.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Modules/InfrastructureInitializer.cs) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Modules/InfrastructureInitializer.cs)) for the real startup configuration.

## ① Multi-document data isolation

Mark data models with `[AutoRegisterDataModel]`; the framework buckets them by `Database` and invalidates them on Undo/Redo:

```csharp
using AcadKit.Attributes;
using AcadKit.Core;
using Autodesk.AutoCAD.DatabaseServices;

[AutoRegisterDataModel]                  // enrolled in cache invalidation at Init time
public class ProjectConfig { public string Name { get; set; } }
public class Tag { public string Text { get; set; } }

// Drawing-level data: every read/write carries db, so it is isolated per document
var cfg = NodCache.GetData<ProjectConfig>(db, "CFG");   // loads from NOD on a cache miss
NodCache.UpdateData(db, new ProjectConfig { Name = "A" }, "CFG");
NodCache.Flush<ProjectConfig>(db, "CFG");               // flush to the drawing (see ③)

// Entity-level data: stored in the entity's extension dictionary
EntityCache.SetData(entity, new Tag { Text = "A" }, "TAG");
var tag = EntityCache.GetData<Tag>(entity, "TAG");
```

Under the hood, a "pointer → generation" mapping prevents ABA handle reuse: reopening a drawing or reusing a handle will not read stale data. Cache capacity is controlled by `InfrastructureConfiguration.GlobalCacheSize` (5 drawings per manager by default).

For the full DTO ↔ Model mapping with AutoMapper and the generic `RuntimeCacheService<TDto, TModel>` orchestration (RuntimeCache → NodCache/EntityCache → drawing storage), see DemoDto.cs ([GitHub](https://github.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Model/Dtos/DemoDto.cs) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Model/Dtos/DemoDto.cs)), RuntimeCacheService.cs ([GitHub](https://github.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Service/Cache/RuntimeCacheService.cs) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Service/Cache/RuntimeCacheService.cs)), and the `AKDEMO_SAVE` / `AKDEMO_LOAD` commands in Commands.cs ([GitHub](https://github.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Modules/Commands.cs) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Modules/Commands.cs)).

## ② Event storm governance

Derive modules from `ModuleEventBase` and mark them `[AutoRegisterModule]`; events are isolated per document and coalesced at command boundaries before dispatch:

```csharp
using AcadKit.Attributes;
using AcadKit.Core;
using AcadKit.Events;
using AcadKit.Pipeline;
using Autodesk.AutoCAD.DatabaseServices;

[AutoRegisterModule]
public class MyModule : ModuleEventBase
{
    public override string Name => "My Module";   // abstract member, must be implemented
    public override int Order => 10;

    // Intermediate event: collect only, do not write to the drawing (high-frequency events are coalesced)
    protected override void OnObjectModified(Database db, ObjectModifiedArgs args) { /* collect */ }

    // Only write point: the base class flushes inside the command's undo step
    protected override void OnCommandEnded(Database db, CommandEndedArgs args) { /* flush */ }
}
```

For declarative filtering (subscribe by command name or entity type), derive from `SimpleModuleEventBase` and implement `TargetCommands` and `OnCommandEndedEvent`. The event bus adapts native AutoCAD events into `CadEventArgs` and routes them through the `EventPipeline` middleware chain; high-frequency Object events can be optimized via `EnableObjectEventOptimizations`. Both module styles are demonstrated in DemoEvent.cs ([GitHub](https://github.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Modules/Events/Demo/DemoEvent.cs) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Modules/Events/Demo/DemoEvent.cs)) and SimpleDemoEvent.cs ([GitHub](https://github.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Modules/Events/Demo/SimpleDemoEvent.cs) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Modules/Events/Demo/SimpleDemoEvent.cs)).

## ③ Undo/redo consistency

Wrap "entity changes + NOD writes" in one `BusinessScope` so a single Undo rolls everything back:

```csharp
using AcadKit.Core;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;

[CommandMethod("MY_UNDO_DEMO")]
public void SaveWithUndo()
{
    Database db = Application.DocumentManager.MdiActiveDocument.Database;
    using (var scope = BusinessScope.Start(db))   // automatically locks the document outside commands
    {
        // 1. entity changes (draw a circle, etc.)
        // 2. write business data
        NodCache.UpdateData(db, new ProjectConfig { Name = "A" }, "CFG");
        scope.Flush();                             // flush within the same undo step
    }                                              // Dispose closes the undo marker
}
```

Use `MultipleStepsScope.Execute(db, ...)` to queue multiple operations with independent undo groups, or `MultipleStepsScope.RunCycle(db, interact, modify)` for iterative multi-round interactions. For callbacks outside a command (e.g. non-modal dialogs), use `NonCommandScope.Execute`. Caches are unconditionally invalidated in three steps on Undo/Redo, so no stale reads occur. The four `AKDEMO_UNDO_*` commands in Commands.cs ([GitHub](https://github.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Modules/Commands.cs) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Modules/Commands.cs)) demonstrate all four scope styles.

## Main public types

| Namespace | Type | Responsibility |
|-----------|------|----------------|
| `AcadKit.Bootstrapper` | `InfrastructureBootstrapper` | One-call assembly / teardown |
| `AcadKit.Core` | `CacheManager<T>` / `NodCache` / `EntityCache` / `RuntimeCache<T>` | Multi-level caching and invalidation |
| `AcadKit.Core` | `BusinessScope` / `MultipleStepsScope` / `NonCommandScope` | Undo consistency and scopes |
| `AcadKit.Events` | `EventHub` / `CadEventType` / `CadEventArgs` | Native event adaptation and dispatch |
| `AcadKit.Pipeline` | `EventPipeline` / `ModuleEventBase` / `SimpleModuleEventBase` | Middleware pipeline and module routing |
| `AcadKit.Attributes` | `AutoRegisterModule` / `AutoRegisterDataModel` | Attribute-based auto-registration |

## Dependencies and boundaries

- Depends on `AcadKit.Primitives` (cache keys, serialization, configuration), installed automatically with this package.
- **Does not include** entity / block / layer / text / geometry / direct XRecord / interactive selection utilities — those are in `AcadKit.CadTools`.
- Since 2.0.0, five shared types live in the `AcadKit.Primitives` namespace with no type forwarding; `InfrastructureBootstrapper`, `BusinessScope`, `NodCache`, etc. remain in their original namespaces. See the repository README (Chinese) ([GitHub](https://github.com/lovelydouble/acad-kit/blob/master/README.md) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/README.md#200-破坏性变更)) for details.

## Compatibility

- **Target framework**: .NET Framework 4.8; **AutoCAD**: 2021–2024 (the `ac*.dll` assemblies must be installed locally; they are not shipped with the package)
- Keep **Copy Local = False** when referencing AutoCAD assemblies; the only third-party dependency is Newtonsoft.Json

## Documentation and license

- Architecture report (Chinese) ([GitHub](https://github.com/lovelydouble/acad-kit/blob/master/docs/architecture-report.md) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/docs/architecture-report.md)) / Capability assessment (Chinese) ([GitHub](https://github.com/lovelydouble/acad-kit/blob/master/docs/capability-assessment.md) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/docs/capability-assessment.md)) / Samples ([GitHub](https://github.com/lovelydouble/acad-kit/tree/master/samples) / [Gitee](https://gitee.com/lovelydouble/acad-kit/tree/master/samples))

MIT ([GitHub](https://github.com/lovelydouble/acad-kit/blob/master/LICENSE) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/LICENSE)) © 2026 luckychen
