# AcadKit

An **event-driven infrastructure framework** for AutoCAD .NET plugin development. One install gives you the full stack.

> This is the **meta package**: it contains no assembly of its own and only aggregates three packages — `AcadKit.Primitives`, `AcadKit.Core`, and `AcadKit.CadTools`. It solves three hard problems:

| Problem | Solution |
|---------|----------|
| **Multi-document data isolation** | Pointer → generation mapping (prevents ABA handle reuse), with all keys bucketed by `Database` |
| **Event storm governance** | Event bus coalesces events at command boundaries + source-level noise filtering + degradation guards, all dispatched through a unified middleware pipeline |
| **Undo/redo data consistency** | `BusinessScope` writes in a single undo step + unconditional three-step invalidation on Undo/Redo |

## Installation

```powershell
Install-Package AcadKit
```

## What's included

| Package | Contents | When to use instead |
|---------|----------|---------------------|
| **AcadKit** (this package) | Meta package = Primitives + Core + CadTools | Regular plugin development (recommended) |
| `AcadKit.Core` | Event bus, middleware pipeline, multi-level caching, lifecycle management | You only need the framework, not the CAD utility set |
| `AcadKit.CadTools` | Entity / block / layer / text / geometry / XRecord / selection utilities | You only need the utilities, without the framework core |
| `AcadKit.Primitives` | Cache key generation, serialization contract, global configuration | Rarely referenced directly (pulled in automatically by the packages above) |

## Quick start

Initialize in your plugin entry point (`IExtensionApplication`). Two lines at minimum: **set a unique prefix first, then call `Init`**:

```csharp
using Autodesk.AutoCAD.Runtime;
using AcadKit.Bootstrapper;
using AcadKit.Primitives;

public class Startup : IExtensionApplication
{
    public void Initialize()
    {
        // ① Set this plugin's unique prefix (required when multiple plugins coexist)
        InfrastructureConfiguration.CustomCacheKeyPrefix = "MY_PLUGIN";

        // ② Scan this assembly: [AutoRegisterModule] modules + [AutoRegisterDataModel] data models
        InfrastructureBootstrapper.Init();
    }

    public void Terminate()
    {
        InfrastructureBootstrapper.Terminate();
    }
}
```

Multiple assemblies / layered architecture:

```csharp
InfrastructureBootstrapper.Init(new[]
{
    typeof(MyDto).Assembly,      // data model layer
    typeof(MyModule).Assembly    // business module layer
});
```

**Side-by-side plugins**: each plugin sets its own unique prefix and calls `Init()`. Process-wide components are assembled once, while each plugin's modules and data models are registered **incrementally** without interfering with one another. `Init()` snapshots the current prefix and binds it to that plugin's assembly, so a later plugin changing the static prefix does not affect earlier ones. Real startup configuration: InfrastructureInitializer.cs ([GitHub](https://github.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Modules/InfrastructureInitializer.cs) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Modules/InfrastructureInitializer.cs)).

## Three core capabilities

### ① Multi-document data isolation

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

Full DTO ↔ Model mapping and the generic `RuntimeCacheService<TDto, TModel>` orchestration: DemoDto.cs ([GitHub](https://github.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Model/Dtos/DemoDto.cs) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Model/Dtos/DemoDto.cs)) / RuntimeCacheService.cs ([GitHub](https://github.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Service/Cache/RuntimeCacheService.cs) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Service/Cache/RuntimeCacheService.cs)) / Commands.cs ([GitHub](https://github.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Modules/Commands.cs) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Modules/Commands.cs)) (`AKDEMO_SAVE` / `AKDEMO_LOAD`). Samples directory ([GitHub](https://github.com/lovelydouble/acad-kit/tree/master/samples) / [Gitee](https://gitee.com/lovelydouble/acad-kit/tree/master/samples)).

Under the hood a "pointer → generation" mapping prevents ABA handle reuse: reopening a drawing or reusing a handle will never read stale data. Cache capacity is bounded by `InfrastructureConfiguration.GlobalCacheSize` (default: 5 drawings per manager).

### ② Event storm governance

Derive modules from `ModuleEventBase` and mark them `[AutoRegisterModule]`; events are isolated per document and coalesced at command boundaries:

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

    // Intermediate event: collect only, do not write to the drawing
    protected override void OnObjectModified(Database db, ObjectModifiedArgs args) { /* collect */ }

    // Only write point: the base class flushes inside the command's undo step
    protected override void OnCommandEnded(Database db, CommandEndedArgs args) { /* flush */ }
}
```

For declarative filtering, derive from `SimpleModuleEventBase`. Both styles: DemoEvent.cs ([GitHub](https://github.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Modules/Events/Demo/DemoEvent.cs) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Modules/Events/Demo/DemoEvent.cs)) / SimpleDemoEvent.cs ([GitHub](https://github.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Modules/Events/Demo/SimpleDemoEvent.cs) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Modules/Events/Demo/SimpleDemoEvent.cs)). Events/Demo directory ([GitHub](https://github.com/lovelydouble/acad-kit/tree/master/samples/AcadKit.Samples.Modules/Events/Demo) / [Gitee](https://gitee.com/lovelydouble/acad-kit/tree/master/samples/AcadKit.Samples.Modules/Events/Demo)).

For declarative filtering (subscribe by command name or entity type), derive from `SimpleModuleEventBase` and implement `TargetCommands` / `OnCommandEndedEvent`. `EventHub` adapts native AutoCAD events into `CadEventArgs` and dispatches them through the `EventPipeline` middleware chain; high-frequency Object events can be optimized with `InfrastructureConfiguration.EnableObjectEventOptimizations`.

### ③ Undo/redo consistency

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

Use `MultipleStepsScope.Execute(db, ...)` to queue operations with independent undo groups, `MultipleStepsScope.RunCycle(db, interact, modify)` for iterative multi-round interactions, and `NonCommandScope.Execute` for callbacks outside a command (e.g. non-modal dialogs). On Undo/Redo, all caches are unconditionally invalidated in three steps, so no stale reads occur. The four `AKDEMO_UNDO_*` commands in Commands.cs ([GitHub](https://github.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Modules/Commands.cs) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Modules/Commands.cs)) demonstrate all four scope styles.

## CAD utility toolkit (CadTools)

The full meta package also includes `AcadKit.CadTools` — static helpers for entity / block / layer / text / geometry / XRecord / interactive selection. Its extension-data access carries the same plugin prefix isolation, so side-by-side plugins never overwrite each other's data. Two static classes are the entry points: `CadTools` (`partial`, spanning domain files) and `CadTransaction` (transaction / document-lock templates). Because the class name matches the namespace, aliases are recommended:

```csharp
using AkCadTools = global::AcadKit.CadTools.CadTools;
using AkCadTransaction = global::AcadKit.CadTools.CadTransaction;
```

| Domain | Representative methods |
|--------|------------------------|
| Entity | `AddEntityToModelSpace`, `DeleteEntity`, `MoveEntity`, `CopyEntity`, `GetEntityByObjectId` |
| Block | `AddBlockTableRecord`, `InsertBlockReference`, `GetBlockIDByName`, `FindBlockAttrValue`, `UpdateBlockAttr` |
| Layer | `AddLayer`, `CreateLayer`, `GetEntityListFromLayer`, `ShowHideLayer`, `ChangeLayerName` |
| Text / dimension | `AddText`, `AddTextStyle`, `AddDimStyle`, `RotatedDimension`, `StackText` |
| Geometry | `DegreeToRadius`, `GetDistanceBetweenTwoPoint`, `CheckPointInPolylineByRay`, `IsLinesOverlapped` |
| Conversion / group | `ToObjectId`, `ToHandle`, `StringToObjectId`, `SetGroup`, `RegisterAppName` |
| Selection / zoom | `GetSelection<T>`, `SelectSsGet`, `ZoomEntity`, `FoucsDevices` |
| XRecord | `AddDataXRecord<T>` / `GetDataXRecord<T>`, `AddStringXRecord` / `GetStringXRecord`, `AddXRecordToEntity` / `GetXRecordFromId` |
| Transactions | `CadTransaction.Run<T>`, `Read<T>`, `RunInteractive<T>`, `AutoLock` |

Writing in a transaction and reading back:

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

XRecord round-trip (entity-level string and document-level generic DTO):

```csharp
AkCadTools.AddStringXRecord(db, circleId, "TAG", "hello");
string value = AkCadTools.GetStringXRecord(db, circleId, "TAG");

var sample = new XRecordSample { Name = "OK", Value = 42 };
AkCadTools.AddDataXRecord<XRecordSample>(db, "CFG", sample);
XRecordSample back = AkCadTools.GetDataXRecord<XRecordSample>(db, "CFG");
```

`addPrefix` defaults to `true`: writes always use the prefixed key (`{prefix}_XREC_NOD_` for document-level, `{prefix}_XREC_EXT_` for entity-level); reads try the prefixed key first, then fall back to the raw key and legacy prefixes for compatibility with existing drawings. Pass `false` to restore the legacy raw-key behavior. With the full meta package, `Init()` already registers the prefix for CadTools, so no manual `CacheKeyContext.Register` is needed.

Real `CadTools.ToObjectId` / `CadTransaction.Run` calls: EntityTypeConverter.cs ([GitHub](https://github.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Model/AutoMapper/TypeConverters/EntityTypeConverter.cs) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Model/AutoMapper/TypeConverters/EntityTypeConverter.cs)) / BlockTypeConverter.cs ([GitHub](https://github.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Model/AutoMapper/TypeConverters/BlockTypeConverter.cs) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Model/AutoMapper/TypeConverters/BlockTypeConverter.cs)) / Commands.cs ([GitHub](https://github.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Modules/Commands.cs) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Modules/Commands.cs)).

## Breaking changes in 2.0.0

Five public types moved to the `AcadKit.Primitives` namespace, so plugins built against 1.x must be recompiled. (`InfrastructureBootstrapper` remains in `AcadKit.Bootstrapper`; `BusinessScope`, `NodCache`, etc. remain in `AcadKit.Core`.) See the repository README (Chinese) ([GitHub](https://github.com/lovelydouble/acad-kit/blob/master/README.md) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/README.md#200-破坏性变更)) for details.

## Compatibility

- **Target framework**: .NET Framework 4.8; **AutoCAD**: 2021–2024 (the `ac*.dll` assemblies must be installed locally; they are not shipped with the package)
- Keep **Copy Local = False** when referencing AutoCAD assemblies
- Third-party dependency: Newtonsoft.Json only (brought in via AcadKit.Primitives)

## Documentation and license

- Architecture report (Chinese) ([GitHub](https://github.com/lovelydouble/acad-kit/blob/master/docs/architecture-report.md) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/docs/architecture-report.md)) / Capability assessment (Chinese) ([GitHub](https://github.com/lovelydouble/acad-kit/blob/master/docs/capability-assessment.md) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/docs/capability-assessment.md)) / Samples ([GitHub](https://github.com/lovelydouble/acad-kit/tree/master/samples) / [Gitee](https://gitee.com/lovelydouble/acad-kit/tree/master/samples))

MIT ([GitHub](https://github.com/lovelydouble/acad-kit/blob/master/LICENSE) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/LICENSE)) © 2026 luckychen
