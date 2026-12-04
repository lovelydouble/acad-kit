# AcadKit.CadTools

AcadKit 的 **CAD 辅助工具库**：实体 / 块 / 图层 / 文字 / 几何 / XRecord / 交互选择等静态工具集，扩展数据存取内置键前缀隔离（多插件共存不互相覆盖）。

**只依赖 `AcadKit.Primitives`，不依赖整个 `AcadKit.Core`**——不需要事件总线或缓存框架时，用它保持轻量。

## 安装

```powershell
Install-Package AcadKit.CadTools
```

> 若已装全量元包 `AcadKit`，本包已包含在内。若还需要框架核心能力，改装 `AcadKit` 或加装 `AcadKit.Core`。

## 初始化（前缀隔离）

本包的 XRecord 门面会用 `AcadKit.Primitives` 的键生成器给自定义键加插件前缀。只需设置一次前缀：

```csharp
using AcadKit.Primitives;
using Autodesk.AutoCAD.Runtime;

public class Startup : IExtensionApplication
{
    public const string Prefix = "MY_PLUGIN";

    public void Initialize()
    {
        InfrastructureConfiguration.CustomCacheKeyPrefix = Prefix;

        // 多插件共存时必须登记本插件程序集，避免键前缀被后加载插件覆盖；
        // 单插件场景可省略（未登记时回退到上面的静态前缀）。
        CacheKeyContext.Register(
            new[] { typeof(Startup).Assembly },   // 本插件程序集，可并入数据模型程序集
            typeof(Startup).Assembly,             // owner
            Prefix,                               // 快照前缀
            null);                                // 旧前缀（无迁移需求传 null）
    }

    public void Terminate() { }   // 不依赖 Core，无需清理
}
```

> 若插件同时引用了 `AcadKit.Core`（或全量元包 `AcadKit`），可省略上面的手动 `Register`：`InfrastructureBootstrapper.Init()` 在启动抓取前缀快照时，已把本插件程序集登记进 `CacheKeyContext`，而 CadTools 的 XRecord 键解析走的正是这份注册表；再手动登记只会覆盖同一批条目。

## 工具集概览

公开入口是两个静态类：`CadTools`（`partial`，跨多个领域文件）与 `CadTransaction`（事务 / 文档锁模板）。

| 领域 | 代表方法 |
|------|---------|
| 实体 | `AddEntityToModelSpace(db, ent)`、`DeleteEntity`、`MoveEntity`、`CopyEntity`、`GetEntityByObjectId` |
| 块 | `AddBlockTableRecord`、`InsertBlockReference`、`GetBlockIDByName`、`FindBlockAttrValue`、`UpdateBlockAttr`、`GetDynBlockValue` |
| 图层 | `AddLayer(db, name)`、`CreateLayer`、`GetEntityListFromLayer`、`ShowHideLayer`、`ChangeLayerName` |
| 文字 / 标注 | `AddText`、`AddTextStyle`、`AddDimStyle`、`RotatedDimension`、`StackText` |
| 几何计算 | `DegreeToRadius`、`GetDistanceBetweenTwoPoint`、`CheckPointInPolylineByRay`、`IsLinesOverlapped` |
| 转换 / 组 | `ToObjectId`、`ToHandle`、`StringToObjectId`、`SetGroup`、`RegisterAppName` |
| 交互 / 缩放 | `GetSelection<T>`、`SelectSsGet`、`ZoomEntity`、`FoucsDevices` |
| **XRecord** | `AddDataXRecord<T>` / `GetDataXRecord<T>`、`AddStringXRecord` / `GetStringXRecord`、`AddXRecordToEntity` / `GetXRecordFromId`、`RemoveDBDictionaryData`、`AddDataTableExtensionData` |
| 事务 | `CadTransaction.Run<T>(db, doc, tr => ...)`、`Read<T>`、`RunInteractive<T>`、`AutoLock` |

> `CadTools` 类名与命名空间 `AcadKit.CadTools` 同名，示例里建议用别名避免歧义：
> ```csharp
> using AkCadTools = global::AcadKit.CadTools.CadTools;
> using AkCadTransaction = global::AcadKit.CadTools.CadTransaction;
> ```

## 使用示例

### 事务内写入实体并回读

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

### XRecord 读写（文档级 / 实体级）

```csharp
// 实体扩展字典：字符串往返
AkCadTools.AddStringXRecord(db, circleId, "TAG", "hello");
string value = AkCadTools.GetStringXRecord(db, circleId, "TAG");

// 文档级 NOD：泛型 DTO 往返（自动 Json 序列化）
var sample = new XRecordSample { Name = "OK", Value = 42 };
AkCadTools.AddDataXRecord<XRecordSample>(db, "CFG", sample);
XRecordSample back = AkCadTools.GetDataXRecord<XRecordSample>(db, "CFG");

// 跨框架互操作：传 addPrefix: false 使用原始裸键
AkCadTools.AddDataXRecord(db, "RAW", "raw-value", false);
string raw = AkCadTools.GetDataXRecord(db, "RAW", false);
```

`addPrefix` 默认 `true`：写入永远写带前缀键（文档级 `{前缀}_XREC_NOD_`、实体级 `{前缀}_XREC_EXT_`）；读取时带前缀键优先，未命中回退裸键及旧前缀键（兼容存量图纸）。传 `false` 完全恢复旧裸键行为。

示例插件中 `CadTools.ToObjectId` / `CadTransaction.Run` 的真实调用见 EntityTypeConverter.cs（[GitHub](https://github.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Model/AutoMapper/TypeConverters/EntityTypeConverter.cs) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Model/AutoMapper/TypeConverters/EntityTypeConverter.cs)） / BlockTypeConverter.cs（[GitHub](https://github.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Model/AutoMapper/TypeConverters/BlockTypeConverter.cs) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Model/AutoMapper/TypeConverters/BlockTypeConverter.cs)） / Commands.cs（[GitHub](https://github.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Modules/Commands.cs) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/samples/AcadKit.Samples.Modules/Commands.cs)）。

## 本包不包含

- **不包含** `AcadKit.Core` 的任何能力：事件总线、中间件管线、缓存管理、`BusinessScope` / `MultipleStepsScope`、启动器与特性自动注册。
- 不提供内存缓存与失效机制——XRecord 是直接读写图纸的静态工具，不含 LRU / 世代号 / Undo 失效。
- 序列化底层由 `AcadKit.Primitives` 的 `JsonSerializer<T>` 提供。

## 兼容性

- **目标框架**：.NET Framework 4.8；**AutoCAD**：2021–2024
- 编译期引用 accoremgd / acdbmgd / acmgd / acdbmgdbrep（`Private=false`，不随包分发），保持 **Copy Local = False**
- 第三方依赖：Newtonsoft.Json（经 AcadKit.Primitives 带入）

## 2.0.0 破坏性变更

5 个共享类型迁到 `AcadKit.Primitives` 命名空间，旧的 `AcadKit.Core.*` / `AcadKit.Bootstrapper.InfrastructureConfiguration` 全名不再提供类型转发。详见 仓库 README（[GitHub](https://github.com/lovelydouble/acad-kit/blob/master/README.md) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/README.md#200-破坏性变更)）。

MIT（[GitHub](https://github.com/lovelydouble/acad-kit/blob/master/LICENSE) / [Gitee](https://gitee.com/lovelydouble/acad-kit/blob/master/LICENSE)） © 2026 luckychen
