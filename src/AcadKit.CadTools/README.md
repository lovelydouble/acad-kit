# AcadKit.CadTools

The **CAD utility library** of AcadKit: static helpers for entities / blocks / layers / text / geometry / XRecords / interactive selection. Extension-data access has built-in key-prefix isolation, so side-by-side plugins never overwrite each other's data.

**Depends only on `AcadKit.Primitives`, not on `AcadKit.Core`** — use it to stay lightweight when you do not need an event bus or cache framework.

## Installation

```powershell
Install-Package AcadKit.CadTools
```

> If you installed the full meta package `AcadKit`, this package is already included. If you also need the framework core, use `AcadKit` or add `AcadKit.Core`.

## Initialization (prefix isolation)

This package's XRecord facades use the key generators from `AcadKit.Primitives` to add your plugin prefix to custom keys. Set the prefix once:

```csharp
using AcadKit.Primitives;
using Autodesk.AutoCAD.Runtime;

public class Startup : IExtensionApplication
{
    public const string Prefix = "MY_PLUGIN";

    public void Initialize()
    {
        InfrastructureConfiguration.CustomCacheKeyPrefix = Prefix;

        // When multiple plugins coexist, register this plugin's assembly so the
        // prefix cannot be overwritten by a later-loaded plugin.
        // In single-plugin scenarios this can be omitted (falls back to the static prefix above).
        CacheKeyContext.Register(
            new[] { typeof(Startup).Assembly },   // this plugin's assemblies; can include data-model assemblies
            typeof(Startup).Assembly,             // owner
            Prefix,                               // snapshot prefix
            null);                                // legacy prefix (pass null if no migration is needed)
    }

    public void Terminate() { }   // no Core dependency, nothing to clean up
}
```

> If your plugin also references `AcadKit.Core` (or the full `AcadKit` meta package), skip the manual `Register` call above: `InfrastructureBootstrapper.Init()` already binds your plugin assemblies to the current prefix snapshot in `CacheKeyContext` at startup, and CadTools resolves its XRecord keys through that same registry. Registering again only overwrites the same entries.

## Utility overview

The public entry points are two static classes: `CadTools` (`partial`, spans several domain files) and `CadTransaction` (transaction / document-lock templates).

| Domain | Representative methods |
|--------|------------------------|
| Entity | `AddEntityToModelSpace(db, ent)`, `DeleteEntity`, `MoveEntity`, `CopyEntity`, `GetEntityByObjectId` |
| Block | `AddBlockTableRecord`, `InsertBlockReference`, `GetBlockIDByName`, `FindBlockAttrValue`, `UpdateBlockAttr`, `GetDynBlockValue` |
| Layer | `AddLayer(db, name)`, `CreateLayer`, `GetEntityListFromLayer`, `ShowHideLayer`, `ChangeLayerName` |
| Text / dimension | `AddText`, `AddTextStyle`, `AddDimStyle`, `RotatedDimension`, `StackText` |
| Geometry | `DegreeToRadius`, `GetDistanceBetweenTwoPoint`, `CheckPointInPolylineByRay`, `IsLinesOverlapped` |
| Conversion / group | `ToObjectId`, `ToHandle`, `StringToObjectId`, `SetGroup`, `RegisterAppName` |
| Selection / zoom | `GetSelection<T>`, `SelectSsGet`, `ZoomEntity`, `FoucsDevices` |
| **XRecord** | `AddDataXRecord<T>` / `GetDataXRecord<T>`, `AddStringXRecord` / `GetStringXRecord`, `AddXRecordToEntity` / `GetXRecordFromId`, `RemoveDBDictionaryData`, `AddDataTableExtensionData` |
| Transactions | `CadTransaction.Run<T>(db, doc, tr => ...)`, `Read<T>`, `RunInteractive<T>`, `AutoLock` |

> The class `CadTools` shares its name with the namespace `AcadKit.CadTools`; aliases are recommended in examples to avoid ambiguity:
> ```csharp
> using AkCadTools = global::AcadKit.CadTools.CadTools;
> using AkCadTransaction = global::AcadKit.CadTools.CadTransaction;
> ```

## Usage

### Write an entity in a transaction and read it back

```csharp
using AkCadTools = global::AcadKit.CadTools.CadTools;
using AkCadTransaction = global::AcadKit.CadTools.CadTransaction;

ObjectId circleId = AkCadTransaction.Run(db, doc, tr =>
    AkCadTools.AddEntityToModelSpace(db, tr,
        new Circle(new Point3d(9000, 0, 0), Vector3d.ZAxis, 25)));

double radius = AkCadTransaction.Read(db, tr =>
{
    var circle = tr.GetObject(circleId, OpenMode.ForRead) as Circle;
    return circle == null ? -1 : circle.Radius;
});
```

### XRecord round-trip (document-level / entity-level)

```csharp
// Entity extension dictionary: string round-trip
AkCadTools.AddStringXRecord(db, circleId, "TAG", "hello");
string value = AkCadTools.GetStringXRecord(db, circleId, "TAG");

// Document-level NOD: generic DTO round-trip (automatic JSON serialization)
var sample = new XRecordSample { Name = "OK", Value = 42 };
AkCadTools.AddDataXRecord<XRecordSample>(db, "CFG", sample);
XRecordSample back = AkCadTools.GetDataXRecord<XRecordSample>(db, "CFG");

// Cross-framework interoperability: pass addPrefix: false to use raw keys
AkCadTools.AddDataXRecord(db, "RAW", "raw-value", false);
string raw = AkCadTools.GetDataXRecord(db, "RAW", false);
```

`addPrefix` defaults to `true`: writes always use the prefixed key (document-level `{prefix}_XREC_NOD_`, entity-level `{prefix}_XREC_EXT_`); reads try the prefixed key first, then fall back to the raw key and legacy prefix keys (for compatibility with existing drawings). Passing `false` fully restores the legacy raw-key behavior.

Real `CadTools.ToObjectId` / `CadTransaction.Run` calls in the sample plugin: EntityTypeConverter.cs ([GitHub](https://github.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Model/AutoMapper/TypeConverters/EntityTypeConverter.cs) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Model/AutoMapper/TypeConverters/EntityTypeConverter.cs)) / BlockTypeConverter.cs ([GitHub](https://github.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Model/AutoMapper/TypeConverters/BlockTypeConverter.cs) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Model/AutoMapper/TypeConverters/BlockTypeConverter.cs)) / Commands.cs ([GitHub](https://github.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Modules/Commands.cs) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Modules/Commands.cs)).

## What this package does not include

- **None** of `AcadKit.Core`'s capabilities: event bus, middleware pipeline, cache management, `BusinessScope` / `MultipleStepsScope`, bootstrapper, and attribute auto-registration.
- No in-memory caching or invalidation — XRecords are direct static drawing I/O, without LRU / generation / Undo invalidation.
- Serialization is provided underneath by `AcadKit.Primitives`' `JsonSerializer<T>`.

## Compatibility

- **Target framework**: .NET Framework 4.8; **AutoCAD**: 2021–2024
- Compile-time references to accoremgd / acdbmgd / acmgd / acdbmgdbrep (`Private=false`, not shipped with the package); keep **Copy Local = False**
- Third-party dependency: Newtonsoft.Json (brought in via AcadKit.Primitives)

## Breaking changes in 2.0.0

Five shared types moved to the `AcadKit.Primitives` namespace; the old `AcadKit.Core.*` / `AcadKit.Bootstrapper.InfrastructureConfiguration` full names no longer have type forwarding. See the repository README (Chinese) ([GitHub](https://github.com/lovelydouble/acad-kit/blob/master/README.md) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/README.md#200-破坏性变更)) for details.

MIT ([GitHub](https://github.com/lovelydouble/acad-kit/blob/master/LICENSE) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/LICENSE)) © 2026 luckychen
