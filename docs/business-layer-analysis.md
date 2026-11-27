# 业务层代码综合分析（samples / Model · Service · Modules）

> 本文分析 `E:\Code\AcadKit\samples` 下的三个示例工程（**12 个手写 .cs / 2,357 行**，2026-11-26 实测），
> 以及它们与框架（`src/` 下 **55 个 .cs / 17,916 行**）的整合关系。
> 框架本体详见 [`index.html`](./index.html) / [`README.md`](./README.md)；架构图见 [`fig24`](./diagrams/fig24-business-layer-arch.svg) / [`fig25`](./diagrams/fig25-rtcs-dataflow.svg)。

> 历史背景：这些代码早期位于 `E:\Code\CADPlugs.Infrastructure` 的 Model / Service / UI 目录（旧文档称 13 文件 / 2,675 行、9 个 Profile、RuntimeCacheService 1,349 行）。现已迁移、精简并纳入 `AcadKit.sln`；本文只描述**当前仓库状态**。

---

## 1. 当前形态：框架 + 可编译示例

```
E:\Code\AcadKit\
├── src\                              框架（L0–L6：Core / CadTools / 全量元包）
└── samples\
    ├── AcadKit.Samples.Model\        DTO ↔ Model 映射（83 + 34 + 26 + 71 + 25 行）
    │   ├── AutoMapper\AutoMapperHelper.cs      静态 MapperConfiguration + MapTo/MapToList
    │   ├── AutoMapper\Profiles\AutoMapperProfile.cs   DemoModel ↔ DemoDto（唯一 Profile）
    │   ├── AutoMapper\TypeConverters\          EntityTypeConverter + BlockTypeConverter
    │   ├── Dtos\DemoDto.cs                     [Serializable, AutoRegisterDataModel]
    │   └── Models\DemoModel.cs                 持有 BlockReference 强引用
    ├── AcadKit.Samples.Service\
    │   └── Cache\RuntimeCacheService.cs        缓存编排门面（1,292 行）
    └── AcadKit.Samples.Modules\
        ├── Startup.cs / InfrastructureInitializer.cs   启动入口与配置（36 + 50 行）
        ├── Commands.cs                          6 个 AKDEMO_* 命令（259 行）
        └── Events\Demo\                         DemoEvent / SimpleDemoEvent（265 + 183 行）
```

三个示例工程均为 `net48`、`IsPackable=false`，通过 `ProjectReference` 引用 `src`；
依赖 `AutoMapper 10.1.1`（仅 Model 工程）、AutoCAD `accoremgd/acdbmgd/acmgd/AdWindows`（`Private=false`）。
命名空间为 `XX.CADPlugs.*`（示例业务域），**不是**旧文档中的 `Crfsdi.Cabling.*`；
代码里已无 `BaseTool`、`EasyElasticLogger`、Interceptor、宿主 UI 工程等外部业务类型依赖。

## 2. L7 内部的分层定位

```
L7 业务插件
 ├── Modules\Events\      事件模块（ModuleEventBase / SimpleModuleEventBase）
 ├── Modules\Commands.cs  命令入口（撤销形态演示）
 ├── Service\Cache\       RuntimeCacheService<TDto,TModel> —— 缓存编排门面
 ├── Model\AutoMapper\    DTO（Handle）↔ Model（实体强引用）
 └── Model\Dtos\Models    最小 DTO / Model 定义
        ↓
 L6 CadTools · L5 NodCache/EntityCache/RuntimeCache · L4 中间件 · L3 管道 · L2 EventHub
```

## 3. RuntimeCacheService：缓存编排门面

`RuntimeCacheService<TDto, TModel>`（`where TDto/TModel : class, new()`）把框架的三个缓存原语与 AutoMapper 编排成"业务一句话可用"的门面，共 32 个公开方法（NodCache 8 + EntityCache 的 Entity/ObjectId 双形态各 8 + 转换辅助）。

### 3.1 双形态模型

| 形态 | 内容 | 生命周期 | 存储 |
| --- | --- | --- | --- |
| **TModel** | 持有 Entity 强引用（事务内解析） | 命令/会话内 | `RuntimeCache<TModel>`（纯内存） |
| **TDto** | 只存 Handle(long) + 值类型字段 | 跨会话/跨存档 | `NodCache`（图纸 NOD）/ `EntityCache`（扩展字典） |

### 3.2 读写路径

```
读：RuntimeCache.Get(db, key) 命中即返回
      ↓ miss
    NodCache.GetData<TDto>(db, key) / EntityCache.GetData<TDto>(id, key)
      ↓ miss
    事务内 MapTo → Model（Handle → ObjectId → Entity）→ 回填 RuntimeCache

写：RuntimeCache.Set(Model)
      → ConvertInTransaction（StartTransaction + Commit）转 DTO
      → NodCache.UpdateData / EntityCache.SetData
      → 同步 Flush<TDto> / Flush<List<TDto>>（落在当前命令撤销步内）
```

**泛型纪律**：`SaveList` 用 `List<TDto>` 存储，必须 `Flush<List<TDto>>`；
`CacheManager<TDto>` 与 `CacheManager<List<TDto>>` 是不同单例，泛型不匹配会导致刷写落空。
`ClearNodCache` 写空列表 + Flush + `Invalidate<TDto>`；`RefreshNodCache` 只失效不落盘。

### 3.3 当前仍需注意的行为

1. `GetList` / `SaveList` 的**无 db 重载**分别取 `HostApplicationServices.WorkingDatabase` 与 `MdiActiveDocument.Database`；后台线程或非激活文档下二者可能不同，建议统一走显式 `db` 重载。
2. 同一 key 下 `SaveSingle`（`TDto`）与 `SaveList`（`List<TDto>`）共用完整 NOD 键，会互相覆盖；约定"一个 key 一种形态"。
3. `EntityTypeConverter<T>` 存在 `catch (Exception ex) { throw; }` 的无意义重抛（低优先级代码卫生）。
4. `BlockTypeConverter` 已定义但**未注册/未使用**；实际的 `long → BlockReference` 由 `AutoMapperHelper.CreateMaps` 中的 `ConvertUsing<EntityTypeConverter<BlockReference>>` 承担。

## 4. AutoMapper 映射层（已现代化）

- `AutoMapperHelper` 使用 **静态 `MapperConfiguration` + 静态 `IMapper`**，不再每次调用 `new MapperConfiguration`。
- `AutoMapperProfile` 只有 2 条映射：`DemoModel ↔ DemoDto`（`BlockRef` ⇄ `BlockRefHandle`，null → 0）。
- `CreateMaps` 另外注册 6 条：`Entity → long`（事务内取 `Handle.Value`）以及 `long → BlockReference/Polyline/Line/DBText/MText`。
- Handle 解析通过 `CadTools.ToObjectId` + `GetObject(ForRead)`，**必须在事务内**完成；示例中 `ConvertInTransaction` / `StartOpenCloseTransaction` 保证了这一点。
- 旧文档提到的 9 个业务 Profile、`ConvertLinesToPoints` 几何坐标序列化、`GrooveProfile` 重复映射覆盖、`source==4229` 调试残留，均已不存在。

## 5. Demo 事件模块与命令

| | `DemoEvent : ModuleEventBase`（约定式） | `SimpleDemoEvent : SimpleModuleEventBase`（声明式） |
| --- | --- | --- |
| 订阅范围 | 覆写 10 个事件（3 文档 + 2 命令 + 5 数据库级） | `TargetCommands = { ERASE, PASTECLIP }` + `TargetEntitiesOnObjectErased/Appended` |
| 会话管理 | 手写 StartSession / PopSession / 根命令判定 / `IsUndoRedo` 过滤 | 基类 sealed 接管，扩展点只附加 BusinessData |
| 采集 | 手动 `ctx.AddEntity(handle, typeName, businessData)` | 基类按声明类型过滤采集 |
| 写库点 | `OnCommandEnded` + `BusinessScope` 示例 | `OnCommandEndedEvent`；基类 finally 强制 Flush |

`Commands.cs` 提供 6 条命令：`AKDEMO_SAVE`、`AKDEMO_LOAD`（NOD 存取），
`AKDEMO_UNDO_SINGLE`（BusinessScope）、`AKDEMO_UNDO_MULTI`（队列）、
`AKDEMO_UNDO_CYCLE`（循环交互）、`AKDEMO_UNDO_NONCMD`（命令外）。
注意：两个 Demo 类的 `[AutoRegisterModule]` 当前被注释掉，启动器不会自动注册它们；
演示自动注册时需自行取消注释。

## 6. 结论与建议

| 项 | 判断 |
| --- | --- |
| 与框架三大能力的兑现 | 显式传 `db` + Handle 解耦 + 同步 Flush + CommandEnded 唯一写库点，范式正确 |
| 已修复 | MapperConfiguration 静态化、重复注册移除、4229 残留删除、外部业务依赖清空、三工程纳入 sln 并可编译 |
| 残留 | 无 db 重载的默认库来源不一致；单/列表共用 NOD key；`BlockTypeConverter` 未使用；示例模块未启用自动注册 |
| 工程缺口 | 无单元测试工程；未做 AutoCAD 实机回归（命令/撤销/热重载需在装有 AutoCAD 的机器验证） |

建议顺序：① 为无 db 重载补 `[Obsolete]` 或统一显式 db；② 在 key 约定上增加注释/文档约束；
③ 实机跑通 6 条 `AKDEMO_*` 命令后再考虑发布 NuGet 包。
