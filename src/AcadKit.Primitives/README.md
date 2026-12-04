# AcadKit.Primitives

The **shared primitives package** of AcadKit: cache key generation, the XRecord serialization contract, and global infrastructure configuration. Both `AcadKit.Core` and `AcadKit.CadTools` depend on it — it was split out to remove the direct CadTools → Core dependency.

## Installation

```powershell
Install-Package AcadKit.Primitives
```

> You normally do not need to install this package directly: installing `AcadKit` (full), `AcadKit.Core`, or `AcadKit.CadTools` pulls it in automatically. Reference it directly only if you need just the key-generation / serialization helpers without the rest of the framework.

## Five public types

All are in the `AcadKit.Primitives` namespace:

| Type | Responsibility |
|------|----------------|
| `InfrastructureConfiguration` | Global static configuration: the plugin prefix `CustomCacheKeyPrefix`, cache capacity, diagnostics / audit / profiling switches, etc. |
| `CacheKeyHelper` | Generates prefixed keys: `BuildNodKey` / `BuildExtensionKey` / `BuildXRecordNodKey` / `BuildXRecordExtensionKey`, etc. |
| `CacheKeyContext` | Isolates key prefixes by **plugin assembly**: `Register` / `ResolvePrefix` / `Clear`; prevents later-loaded plugins from overwriting earlier ones' static prefix |
| `IDataSerializer<T>` | Serialization contract between business data `T` and AutoCAD `ResultBuffer` |
| `JsonSerializer<T>` | Newtonsoft.Json-based implementation: stores text directly when < 10 KB, otherwise GZip-compresses and splits into 127-byte chunks; backward compatible with the legacy Base64+GZip format |

## Usage

### Key generation (pure managed — no AutoCAD runtime needed)

```csharp
using AcadKit.Primitives;

InfrastructureConfiguration.CustomCacheKeyPrefix = "MY_PLUGIN";

string nodKey = CacheKeyHelper.BuildNodKey("CFG");           // MY_PLUGIN_NOD_DATA_CFG
string extKey = CacheKeyHelper.BuildExtensionKey("TAG");     // MY_PLUGIN_EXTENSION_DATA_TAG
string xKey  = CacheKeyHelper.BuildXRecordNodKey("DATA");    // MY_PLUGIN_XREC_NOD_DATA
```

When no prefix is set it falls back to `"ACADKIT"` without throwing. You do **not** need `InfrastructureBootstrapper.Init()` here (that is a Core type).

### Serialization (requires an AutoCAD environment)

`JsonSerializer<T>` uses `ResultBuffer` in its signatures, so you need a reference to `acdbmgd.dll`:

```csharp
using AcadKit.Primitives;
using Autodesk.AutoCAD.DatabaseServices;

var serializer = new JsonSerializer<MyData>();
ResultBuffer buffer = serializer.Serialize(myData);   // for Xrecord.Data
MyData restored = serializer.Deserialize(buffer);
```

### Initialization: registering a prefix when multiple plugins coexist

If you install this package directly (without `AcadKit.Core`), set a unique prefix and bind it to your plugin assembly once at startup. `CacheKeyContext.Register` binds a prefix **snapshot** to a plugin assembly, so a later-loaded plugin cannot overwrite an earlier one's prefix:

```csharp
CacheKeyContext.Register(
    new[] { typeof(Startup).Assembly },   // this plugin's assemblies; can include data-model assemblies
    typeof(Startup).Assembly,             // owner
    "MY_PLUGIN",                          // snapshot prefix
    null);                                // legacy prefix (pass null if no migration is needed)
```

When using `AcadKit.Core`, `InfrastructureBootstrapper.Init()` does this automatically — no manual call needed. Call it yourself only when using CadTools or this package alone. `ResolvePrefix` resolution order: explicit assembly hit → single-client fast path → call-stack probing → fallback to the static configuration.

Real prefix configuration and `CacheKeyHelper.BuildNodKey` usage: InfrastructureInitializer.cs ([GitHub](https://github.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Modules/InfrastructureInitializer.cs) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Modules/InfrastructureInitializer.cs)) / RuntimeCacheService.cs ([GitHub](https://github.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Service/Cache/RuntimeCacheService.cs) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Service/Cache/RuntimeCacheService.cs)).

## What this package does not include

- Event bus, event types, middleware (`AcadKit.Events` / `AcadKit.Pipeline` / `AcadKit.Middlewares` are in `AcadKit.Core`)
- Cache management and invalidation facades (`CacheManager<T>` / `NodCache` / `EntityCache` are in `AcadKit.Core`)
- Business / undo scopes (`BusinessScope` / `MultipleStepsScope` are in `AcadKit.Core`)
- Entity / block / layer / geometry utilities (in `AcadKit.CadTools`)
- Any `IExtensionApplication` startup entry point

## Compatibility

- **Target framework**: .NET Framework 4.8; **AutoCAD**: 2021–2024
- Depends on `Newtonsoft.Json` 13.0.3; compile-time references to accoremgd / acdbmgd / acmgd (`Private=false`, not shipped with the package)
- Keep **Copy Local = False** when referencing AutoCAD assemblies

## Breaking changes in 2.0.0

Starting with 2.0.0 these five types live in the `AcadKit.Primitives` namespace. The old `AcadKit.Core.*` / `AcadKit.Bootstrapper.InfrastructureConfiguration` full names no longer have type forwarding, so plugins built against 1.x must be recompiled. See the repository README (Chinese) ([GitHub](https://github.com/lovelydouble/acad-kit/blob/master/README.md) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/README.md#200-破坏性变更)) for details.

MIT ([GitHub](https://github.com/lovelydouble/acad-kit/blob/master/LICENSE) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/LICENSE)) © 2026 luckychen
