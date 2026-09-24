# 业务层代码综合分析（Model / Service / UI）

> 本文分析 `E:\Code\CADPlugs.Infrastructure` 下三个新增业务目录（共 13 个文件 / 2,675 行），
> 以及它们与框架（`TSY.XX.CADPlugs.Infrastructure`，55 文件 / 约 19,100 行，含 2026-09-24 键隔离改造）的整合关系。
> 框架本体详见 [`index.html`](./index.html) / [`README.md`](./README.md)；本文聚焦业务层。

---

## 1. 仓库新形态：框架 + 业务标准层

```
E:\Code\CADPlugs.Infrastructure\
├── TSY.XX.CADPlugs.Infrastructure\   框架（L0–L6，前述七层架构，已含键隔离体系）
├── Model\AutoMapper\                 映射层：DTO ↔ Model（13 文件 / 838 行）
│   ├── AutoMapperHelper.cs           MapTo / MapToList 扩展方法 + Profile 注册
│   ├── Profiles\ (9)                9 个业务映射剖面
│   └── TypeConverters\ (2)          Handle(long) → Entity 解析器
├── Service\Cache\
│   └── RuntimeCacheService.cs        缓存编排服务（1,349 行，业务层核心）
└── UI\Events\Demo\                   事件模块范例（2 文件 / 448 行）
    ├── DemoEvent.cs                  ModuleEventBase（约定式）全事件示例
    └── SimpleDemoEvent.cs            SimpleModuleEventBase（强制式）声明式示例
```

**关键事实：这三个目录当前不在任何 csproj 的编译清单里**（`TSY.XX.CADPlugs.Infrastructure.csproj` 只含框架 55 个文件；AutoMapper 也不在 packages.config）。它们是从 `Crfsdi.Cabling` 业务解决方案提取出来的**参考实现 / 待合并代码**，还依赖四类本仓库之外的东西：

| 外部依赖 | 用途 |
| --- | --- |
| `AutoMapper`（版本未记录） | Profile / ITypeConverter / MapperConfiguration |
| `Crfsdi.Cabling.Model.Dto / Models` | DTO 与 Model 类型定义本身（不在本仓库） |
| `Crfsdi.Cabling.Common.CAD.Tools.BaseTool` | ToObjectId / GetEntityByObjectId / GetEntityHandle |
| `EasyElasticLogger.NETFramework` | ElasticSearch 日志（仅 MapToList 异常路径用） |

命名空间全部是 `Crfsdi.Cabling.*`（桥架布线业务：楼层洞口、钢槽、短线、配线架、平台绘制）。

## 2. 三个目录的架构定位

这三个目录恰好补齐了七层架构中 **L7 业务插件层内部的标准分层**：

```
L7 业务插件（Crfsdi.Cabling.*）
 ├── UI\Events\        业务事件模块（继承框架 ModuleEventBase / SimpleModuleEventBase）
 ├── Service\Cache\    RuntimeCacheService<TDto,TModel> —— 缓存编排门面
 ├── Model\AutoMapper\ DTO ↔ Model 映射（Handle 解耦层）
 └── Model\Dto\Models  （外部）DTO=可序列化句柄形态 / Model=业务强引用形态
        ↓ 全部落在框架之上
 L6 CadTools · L5 NodCache/EntityCache/RuntimeCache · L4 中间件 · L3 管道 · L2 EventHub
```

## 3. 核心分析一：RuntimeCacheService（缓存编排门面）

`RuntimeCacheService<TDto, TModel>` 是**泛型双形态缓存服务**——把框架的三个缓存原语（RuntimeCache / NodCache / EntityCache）与 AutoMapper 编排成"业务一句话可用"的门面。

### 3.1 双形态模型（最重要的设计决策）

| 形态 | 内容 | 生命周期 | 存储 |
| --- | --- | --- | --- |
| **TModel**（业务形态） | 持有 Entity **强引用**（事务内解析） | 命令/会话内有效 | RuntimeCache（内存） |
| **TDto**（持久形态） | 只存 **Handle(long)** + 值类型字段 | 跨会话/跨存档 | NodCache（图纸级）/ EntityCache（实体级） |

**Handle 解耦**是整个业务层的地基：数据库实体不能序列化进 NOD，所以落盘前全部 Handle 化（`FloorDrawingProfile` 等 9 个 Profile 干的就是这件事），读回时用 `EntityTypeConverter<long, T>` 在**事务内**把 Handle 解析回实体。

### 3.2 数据流

**读路径（Get\*）—— 三级瀑布：**

```
RuntimeCache<TModel>.Get(db, key)          命中 → 返回 Model（快）
   ↓ miss
NodCache.GetData<TDto>(db, key)            命中 → 事务内 MapTo → Model → 回填 RuntimeCache
   ↓ miss                                    （EntityCache 路径同理，键 = {key}_{Handle}）
从 NOD / 扩展字典加载 DTO → 事务内 MapTo → Model → 回填 RuntimeCache
```

**写路径（Save\*）—— 更新 + 同步刷写：**

```
RuntimeCache.Set(更新内存 Model)
   → 事务内 MapTo / MapToList 转 DTO
   → NodCache.UpdateData / EntityCache.SetData
   → ★ NodCache.Flush<List<TDto>>(db, key)   同步落盘（在命令撤销步内，
                                               保证撤销一致性，无后台延迟写）
```

### 3.3 实现质量亮点（踩坑后沉淀的纪律）

1. **泛型一致性纪律**（注释自述踩坑）：`SaveList` 用 `List<TDto>` 存储，`Flush` 必须 `Flush<List<TDto>>`——`CacheManager<TDto>` 与 `CacheManager<List<TDto>>` 是**不同单例**，泛型不匹配则刷写落空
2. **ClearNodCache 修正历史遗留**：写入空 `List<TDto>` 而非 `default(TDto)`（原实现操作错单例，清不掉数据），并与 `RefreshNodCache`（仅失效不落盘）职责分离
3. **RemoveNodKey 彻底删除**：`RuntimeCache` 清理 → `CacheManager.RemoveDataContainer`（框架为此开的口子，已核证存在）→ 事务内删 NOD 节点
4. **事务包裹 MapTo**：`ConvertInTransaction` / `StartOpenCloseTransaction` 包裹所有转换（Handle 解析必须在事务内），且只读事务也 `Commit()`（防阻塞其他写）
5. **GetOrCreate\*** 系列把判空收敛进服务，业务层零判空样板
6. **Entity 级双参数形态**（Entity / ObjectId）统一转发到 `*Internal(db, id, ...)`，RuntimeCache 键 `{key}_{Handle.Value}` 实现实体维度隔离

### 3.4 方法全景

| 类别 | 方法 | 备注 |
| --- | --- | --- |
| NodCache 单个 | GetSingle / GetOrCreateSingle / SaveSingle | SaveSingle 同步 Flush\<TDto\> |
| NodCache 列表 | GetList / GetOrCreateList / SaveList | 无 db 重载存在隐患（见 §6） |
| NodCache 辅助 | ClearNodCache / RefreshNodCache / HasNodCacheData / RemoveNodKey | Clear 写空列表，Refresh 只失效 |
| EntityCache 全套 | 同上四组 × (Entity/ObjectId 双形态) | RuntimeCache 键含 Handle |
| EntityCache 辅助 | ClearEntityCache / RefreshEntityCache / HasEntityCacheData / RemoveEntityKey | |

## 4. 核心分析二：AutoMapper 映射层

### 4.1 结构

- **`AutoMapperHelper.MapTo<TSource,TDestination>` / `MapToList`**：扩展方法入口。每次调用 `new MapperConfiguration(cfg => { AddProfiles(9个); CreateMaps(5个); CreateMap<TSource,TDestination>(); })` → `CreateMapper()` → Map
- **`EntityTypeConverter<T> : ITypeConverter<long, T>`**（T : Entity）：Handle → ObjectId（`BaseTool.ToObjectId`）→ `GetObject(ForRead)` 解析实体；另有 List\<long\> → List\<T\> 批量版
- **9 个 Profile**：FloorDrawing（最复杂）、PlatformDrawSetting、Groove、ShortRoute、ShortRouteBR、FloorHole、FloorHoleShortRoute、DistributionFrame、LayoutDesign

### 4.2 两类映射模式

| 模式 | 典型 | 说明 |
| --- | --- | --- |
| **Handle 化** | `src.FloorHoleBR.Handle.Value` + `Condition(!IsErased)` | 数据库实体 → long；Condition 防 Erased/Null 实体抛异常 |
| **几何坐标化** | `ConvertLinesToPoints / ConvertPointsToLines` | **内存计算实体**（无 Handle 的 new Line()）→ 序列化 double[6] 起点+终点 → 重载时重建。这是"非数据库实体不可 Handle 化"的标准解法（FloorDrawingProfile 中心线） |

特殊处理：`GrooveProfile.GetGrooveLineList` 会把 Polyline **炸开成 Line**（`pl.Explode`，过滤长度>1）——但此逻辑存在被覆盖风险（见 §6 问题 2）。

## 5. 核心分析三：Demo 事件模块（框架能力的标准用法示范）

| | `DemoEvent : ModuleEventBase`（约定式） | `SimpleDemoEvent : SimpleModuleEventBase`（强制式） |
| --- | --- | --- |
| 订阅范围 | 全部事件（文档/命令/数据库级 9 个） | 声明式：TargetCommands + TargetEntitiesOnObjectXxx |
| 会话管理 | 手写 `StartSession` / `PopSession` / 根命令判定 / `IsUndoRedo` 过滤 | 基类 sealed 接管，自动保证 |
| 采集 | 手动 `ctx.AddEntity(handle, typeName, businessData)` | 基类按声明类型过滤采集，扩展点只附加 BusinessData |
| 写库点 | `OnCommandEnded`（唯一）+ `BusinessScope.Start` 兜底非命令路径 | `OnCommandEndedEvent`（唯一） |
| 适用 | 完全自定义流程 | 90% 常规场景（推荐） |

两个 Demo 都严格遵守框架纪律：**中间事件只采集（Handle/类型/BusinessData），CommandEnded 唯一写库点，`EventSuppressor.IsSuppressed` 过滤程序化写入，`IsUndoRedo` 防脏数据覆写 NOD**。它们是"三大难题"在业务侧兑现的活样板。

## 6. 问题清单（按严重度排序）

### P1（应尽快处理）

| # | 问题 | 位置 | 影响 |
| --- | --- | --- | --- |
| 1 | **每次 MapTo/MapToList 重建 MapperConfiguration**：9 个 Profile + 5 个 CreateMap 的配置构建（反射扫描）在**每次调用**时执行；ERASE 结束处理 N 个实体、循环内逐个 MapTo 时开销放大 N 倍 | `AutoMapperHelper.cs` L43-48/73-78 | 性能（AutoMapper 官方明确要求配置单例复用）。**改法：静态缓存 `MapperConfiguration`（按 TSource,TDestination 对加 ConcurrentDictionary，或启动时一次性构建全局 Mapper）** |
| 2 | **同一类型对的映射在两个 Profile 重复定义**：`GrooveDto → GrooveModel` 在 GrooveProfile（带 Explode 炸开 Polyline 逻辑）和 FloorDrawingProfile（不炸开）各注册一次，AddProfiles 注册顺序 Groove 在前、FloorDrawing 在后，**后注册的 ForMember 覆盖先注册的——Groove 的炸开逻辑被静默丢失** | `GrooveProfile.cs` / `FloorDrawingProfile.cs` L40-64 | 正确性（静默行为变化）。**改法：删除 FloorDrawingProfile 中 Groove 的重复映射（或反之），保持单一出处** |
| 3 | **调试残留**：`if (source==4229) {}` 空断点块 | `EntityTypeConverter.cs` L28-31 | 代码卫生，直接删除 |

### P2（结构性风险）

| # | 问题 | 说明 |
| --- | --- | --- |
| 4 | **三个目录不在任何 csproj 中**：无法编译验证；AutoMapper 版本未记录（从 `ITypeConverter<TSource,TDestination>` 三参签名看为 8.0+）。DTO/Model 定义、BaseTool、EasyElasticLogger 均在 Crfsdi.Cabling 解决方案 | 若定位是"待合并"，建议建独立 csproj 或并入业务解决方案后统一管理；AutoMapper 补进 packages.config |
| 5 | **GetList 与 SaveList 的无 db 重载默认库来源不一致**：GetList 用 `HostApplicationServices.WorkingDatabase`，SaveList 用 `MdiActiveDocument.Database`——后台线程/非激活文档上下文中二者可能指向不同库 | `RuntimeCacheService.cs` L410-413 / L525-530。建议统一为同一来源（推荐都走显式 db 重载） |
| 6 | **Save\*Internal 的事务语义与注释不符**：注释称"转换和写入在同一事务内完成"，实际 `EntityCache.SetData` 内部自管事务并先行提交——若外层事务随后失败/不提交，扩展字典写入已落盘（部分提交） | `RuntimeCacheService.cs` L993-1032。低概率但真实；长期应让 EntityCache 提供"事务内 Core"入口（框架已有 SetDataCore 私有化，可开公开重载） |
| 7 | **单/列表形态共用同一 NOD 键的混用歧义**：同一 key 下 `TDto`（SaveSingle）与 `List<TDto>`（SaveList）先后写会互相覆盖（同一 fullNodKey）。`ClearNodCache` 清两种形态、`HasNodCacheData` 查两种形态是防御，但使用纪律上应"一个 key 一种形态" | 建议在 XML 注释中明示该纪律，或运行时检测冲突告警 |
| 8 | **MapTo 与 MapToList 校验不对称**：MapToList 用 `ValidateMemberList(MemberList.Destination)`（未映射目标成员会抛），MapTo 没有；且 `CreateMap<TSource,TDestination>()` 兜底映射允许任意类型对（绕过 Profile 校验，错字段名静默丢数据） | 统一校验策略；兜底映射至少在 DEBUG 下 Assert |

### P3（代码卫生）

| # | 问题 | 位置 |
| --- | --- | --- |
| 9 | 无关 using 垃圾：`Org.BouncyCastle.Asn1.Esf`、`System.Net.Sockets`、`Autodesk.AutoCAD.GraphicsInterface`、`static RenderGlobal` 等（拷贝残留/IDE 误补） | GrooveProfile / PlatformDrawSettingProfile / AutoMapperHelper |
| 10 | 拼写不一致：`GetMaintianHodles` / `InnerFrameHanlde`（DTO 字段名）/ `Maintian` | PlatformDrawSettingProfile |
| 11 | 注释掉的旧映射代码块（ShortRouteProfile/FloorHoleProfile/DistributionFrameProfile/ShortRouteBRProfile 内大量 `//CreateMap...`）与未使用的 `GetMaintianHoleDtos` | 各 Profile |
| 12 | `catch (Exception ex) { throw; }` 无意义重抛（ex 未用） | EntityTypeConverter |

## 7. 与框架"三大难题"的兑现关系

| 设计初衷 | 业务层兑现方式 |
| --- | --- |
| **多文档数据隔离** | RuntimeCacheService 全链路显式传 `db`；EntityCache 键含 Handle；RuntimeCache 按文档清理（框架 Registry 兜底） |
| **事件风暴治理** | SimpleDemoEvent 声明 TargetCommands + TargetEntitiesOnObjectXxx → 空声明自动不订阅、管道快速路径生效 |
| **撤销重做一致性** | Save\* 内置同步 Flush（落盘在命令撤销步内）；CommandEnded 唯一写库点；IsUndoRedo 过滤防脏写 |

**结论**：这三个目录是框架设计初衷的直接兑现层，整体质量高于典型业务代码（多处踩坑修正注释、防御性双形态清理），但存在 **2 个应尽快修复的正确性/性能问题**（映射配置重建、Groove 重复映射覆盖）和 **1 个调试残留**，且当前处于"未接入编译体系"的悬空状态。

## 8. 建议行动清单

1. **立即**：删 `EntityTypeConverter` 的 4229 调试残留；删除 FloorDrawingProfile 或 GrooveProfile 中 Groove 的重复映射（保留带 Explode 逻辑的那个）
2. **短期**：`AutoMapperHelper` 改静态缓存配置；统一无 db 重载的默认库来源；清理垃圾 using / 拼写
3. **中期**：将三目录并入 Crfsdi.Cabling 解决方案或建独立 csproj，AutoMapper 进 packages.config；推动 `Save*Internal` 与 EntityCache 的事务一体化（框架开放事务内写入入口）
