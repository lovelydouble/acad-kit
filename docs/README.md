# AcadKit 架构分析

> 面向 AutoCAD .NET 插件的**基础设施运行时框架**——事件总线 + 中间件管道 + 多文档隔离缓存 + 撤销一致性原语。
>
> 完整图文版请打开同目录下的 [`index.html`](./index.html)（自包含，双击即可在浏览器打开）。
> 所有图表的独立 SVG 位于 [`diagrams/`](./diagrams/)，可直接用于 PPT / Wiki / 设计文档。
>
> **业务层分析**：当前仓库已从 `E:\Code\CADPlugs.Infrastructure` 迁移至 `E:\Code\AcadKit`，samples 下含 Model / Service / Modules 三个业务示例项目，见 [`business-layer-analysis.md`](./business-layer-analysis.md)（含 fig24 / fig25）。

---

## 1. 一句话定位

这个程序集**不实现任何业务功能**。它是一个被业务插件（NETLOAD 加载的 DLL）引用的"底座"，回答四个问题：

| 问题 | 组件 | 回答方式 |
| --- | --- | --- |
| ① 业务模块从哪里继承？ | `SimpleModuleEventBase` / `ModuleEventBase` | 抽象基类，声明式订阅宿主事件 |
| ② 哪些 CAD 操作会触发我的代码？ | `EventHub` | 统一订阅 AutoCAD 事件并合并缓冲，降低宿主抖动 |
| ③ 实体修改后缓存怎么办？ | `CacheManager<T>` + `CacheInvalidatorFacade` | 世代号 + IsDirty/IsStale 的按需失效与刷写 |
| ④ 怎么保证撤销跟业务一致？ | `OperationScope` / `BusinessScope` | 提供"实体改动 + 业务数据写入落在同一撤销步"的原语 |

一个类比：**"AutoCAD 版的 ASP.NET Core"** —— `EventHub` ≈ Kestrel 接收、`EventPipeline` ≈ 中间件管道、`ModuleEventBase` ≈ Controller、`CadTools` ≈ 数据访问层、`CacheManager` ≈ Repository + Unit of Work。

## 2. 技术形态与部署

- **目标框架**：.NET Framework 4.8（SDK 风格 csproj），面向 AutoCAD 2021–2024
- **类型**：class library（DLL，由 AutoCAD 的 NETLOAD 由插件工程引用）
- **CAD 专用引用**：Core 引用 `accoremgd` / `acdbmgd` / `acmgd`（csproj 中元素名为 `Acmgd`）；CadTools 再追加 `acdbmgdbrep`（B-Rep）。全部 `Private=false`，不随包分发；仓库中不存在 `AcMPolygonMGD` 引用
- **第三方依赖**：`Newtonsoft.Json 13.0.3`（由 AcadKit.Primitives 统一引用，Core / CadTools 经 Primitives 带入；示例另用 AutoMapper 10.1.1，不进包）
- **BCL 使用**：`System`、`System.Collections.Concurrent`、`System.Linq`、`System.Runtime.Serialization`、`System.Windows.Forms`（主线程调度）、`Microsoft.CSharp`（COM `dynamic`）
- **锁 行 为**：**单例 + 读写锁 + 文档隔离 + 世代号**，所有装配在启动时一次性完成，运行时只有查表与直投
- **宿主形态**：单进程单 AppDomain，框架以"寄生"方式与宿主及其他插件共存

## 3. 代码规模与目录结构

```
E:\Code\AcadKit\
├── src\
│   ├── AcadKit.Primitives\ 4 个 .cs（共享原语：缓存键 / 序列化 / 配置）
│   ├── AcadKit.Core\       41 个 .cs（框架运行时）
│   │   ├── Attributes\     2 个    模块 / 数据模型注册特性
│   │   ├── Bootstrapper\   1 个    InfrastructureBootstrapper
│   │   ├── Core\          20 个    Caching 8 / Context 6 / Registry 2 / Serialization 0
│   │   │                           / Session 2 / Diagnostics 1
│   │   ├── Events\         4 个    事件总线 + 类型 / 参数 / 订阅描述
│   │   ├── Middlewares\    4 个    操作域 / 性能 / 缓存失效 / 审计（后两者默认关）
│   │   └── Pipeline\      10 个    管道核心 7 + Matchers 3（另有根级 ModuleMatcherBuilder.cs）
│   ├── AcadKit.CadTools\   10 个 .cs（8 个领域分部 + CadTools.cs + CadTransaction.cs）
│   └── AcadKit\            无源码，仅作全量元包（Primitives + Core + CadTools 依赖）
└── samples\                12 个 .cs（Model / Service / Modules，IsPackable=false）
```

| 指标 | 数值（2026-11-26 实测，不含 bin/obj） |
| --- | --- |
| 框架源文件 | **55** 个（`src/`，不含 samples；其中 Primitives 4 + Core 41 + CadTools 10） |
| 框架代码行 | **17,916** 行 |
| 示例源文件 | **12** 个 / **2,357** 行 |
| CAD 工具箱 | **9,501** 行（占框架 53%） |
| 工具层公开静态声明 | **约 340** 处 / **247** 个方法名（含重载） |
| 单测工程 | **0** 个（全库无测试项目与 CI 配置） |

**体量分层 TOP 10**

| 行数 | 文件 | 职责摘要 |
| ---: | --- | --- |
| 2354 | `src/AcadKit.CadTools/CadTools.Block.cs` | 块表记录 / 块参照 / 属性 / 动态块 / 炸块 |
| 1640 | `src/AcadKit.CadTools/CadTools.Entity.cs` | 实体增删改查 / 变换 / 几何范围 |
| 1242 | `src/AcadKit.CadTools/CadTools.Layer.cs` | 图层 / 线型 / 按图层筛选与清理 |
| 1189 | `src/AcadKit.CadTools/CadTools.Geometry.cs` | 纯几何计算（UCS/WCS、包含、相交） |
| 901 | `src/AcadKit.CadTools/CadTools.XRecord.cs` | 扩展数据读写（含 `addPrefix` 兼容层） |
| 854 | `src/AcadKit.Core/Core/Caching/CacheManager.cs` | 多 Key 多文档缓存 + LRU + 刷写 |
| 806 | `src/AcadKit.Core/Events/EventHub.cs` | 事件接入 + 命令边界合并缓冲 |
| 726 | `src/AcadKit.CadTools/CadTools.Interaction.cs` | 选择集 / 交互提示 / 缩放定位 |
| 721 | `src/AcadKit.CadTools/CadTools.Utility.cs` | 句柄转换 / 有效性校验 / 组 |
| 550 | `src/AcadKit.CadTools/CadTools.Text.cs` | 文字样式 / 标注 / 堆叠 |

> 框架内核约 8,400 行，工具箱约 9,500 行——两者体量相当但性质不同：前者高内聚、强约束；后者扁平、便利优先。工具层约 247 个方法名（约 340 个重载声明）共享 `CadTools` 一个类型，是"业务开发者少写 using"优化的结果，也是后续最可能需要拆分的地方。历史文档中的 `CAD/CadTools.Draw.cs` 已不存在，绘图/标注分散在 `Entity.cs` 与 `Text.cs`。

## 4. 总体架构（七层同步事件驱动）

```
┌──────────────────────────────────────────────────────────────┐
│ L7 业务插件层        面板 / 统缴 / 图框 / DTD 数据模型          │ ← 消费方
├──────────────────────────────────────────────────────────────┤
│ L6 CAD 工具层        CadTools(partial·8 域) + CadTransaction   │ ← 纵向复用
├──────────────────────────────────────────────────────────────┤
│ L5 核心能力层        Caching / Context / Session / Registry    │ ← 横向支撑
├──────────────────────────────────────────────────────────────┤
│ L4 中间件层          OperationScope / Perf / CacheInv / Audit  │ ← 可插拔
├──────────────────────────────────────────────────────────────┤
│ L3 管道层            EventPipeline + ModuleEventBase + Matcher │ ← 分发契约
├──────────────────────────────────────────────────────────────┤
│ L2 事件接入层        EventHub + CadEventType + CadEventArgs    │ ← 翻译/合并
├──────────────────────────────────────────────────────────────┤
│ L1 启动装配层        Bootstrapper + Attributes                 │ ← 仅启动期
├──────────────────────────────────────────────────────────────┤
│ L0 宿主环层          Application / Document / Database / NOD   │ ← AutoCAD
└──────────────────────────────────────────────────────────────┘
```

- **上行（事件流）**：宿主事件 → L2 翻译/合并 → L3 匹配分发 → L4 横切 → L7 业务
- **下行（调用流）**：L7 业务 → L6 工具 → L5 能力 → L0 宿主 API
- **L1 仅在启动期参与装配**，运行时不参与
- L4 中间件只依赖 Core 内的静态服务门面（如 `CacheInvalidatorFacade`），不直接引用 L6 `CadTools`；这是无 DI 容器条件下的松耦合折中，代价是全局单例难以替换与测试

## 5. 核心组件（UML）

### 5.1 事件与管道

- **`EventHub`（单例，可 Reset）**：唯一订阅 AutoCAD 宿主事件，源头过滤 → `HasInterest` 预检 → `ObjectModified` 命令边界合并 → 主线程立即直投。`ConditionalWeakTable` 仅用于 Document/Database 辅助映射；订阅去重后每个事件类型只投递一次。10 个事件值 + `CadEventArgs` 基类 + `SubscriptionConfig`（`Priority` 已废弃）
- **`EventPipeline`（单例）**：`UseMiddleware` / `RegisterModule`，预计分发复杂度 O(1) 查表；`CanOptimizeObjectEvents`（高级项等）
- **`ModuleEventBase` → `SimpleModuleEventBase`**：Matcher（声明过滤）+ Handle（分派入口）+ Order（优先级）+ `SubscribedEvents`（及其自动识别）+ `IModuleMatcher`（Always / And / Or / 自定义）
- 关键设计：**宿主事件模型 → 框架事件 → 业务模块** 之间唯一约定是 `CadEventType` 与 `CadEventArgs`，业务永远不直接接触 `acmgd` 事件

### 5.2 缓存体系

- **`CacheManager<T>`**：多 Key 多文档隔离，LRU + 世代号 + 脏标记 + 刷写
- **`NodCache` / `RuntimeCache`**：共用 `CacheManager<T>` 的世代号校验 + `IsDirty/IsStale`；**`EntityCache` 例外**——它直接读写实体扩展字典 XRecord，不经过 `CacheManager`，也没有脏标记/失效队列
- **`CacheInvalidatorFacade`**：为绕开泛型而生的**门面**——中间件需要在"不知道有哪些业务类型"的前提下批量失效
- **`CacheEntry`**：`Valid → Dirty → Stale → (Reload) → Valid` 状态机
- **`CacheKeyHelper` / `EntityIdentity`**：键生成与实体身份判定

### 5.3 上下文与作用域（撤销一致性的实现路径）

| 原语 | 能力 | 约束 | 对应 AutoCAD 机制 |
| --- | --- | --- | --- |
| `OperationScope` | 包裹撤销步 | 单次操作 | `TransactionManager.StartUndoMark`（隐式） |
| `BusinessScope` | 实体改动 + 业务写入同撤销步 | 需配对 Dispose | 显式 UndoMark + Xrecord 写入 |
| `NonCommandScope` | 非命令上下文中安全写库 | 必须在主线程；仅在有脏数据时 Flush | 文档锁 + 可选 COM UndoMark（命令内自动中和） |
| `MultipleStepsScope` | 多步长事务 | `RunCycle` 交互/改动分命令周期；`Execute` 走 FIFO 队列 | 每条操作一个顶层命令撤销组（非嵌套 UndoMark） |

配套：`EventSuppressor`（命令期间抑制框架事件回流）、`MainThreadContext`（UI 线程调度）、`OperationSessionManager` / `OperationContext`（命令周期内的数据仓库）。

### 5.4 CAD 工具层

`CadTools` 是 **partial class · 8 个领域分部**：Entity · Block · Layer · Text · Geometry · Utility · XRecord · Interaction，外加独立静态类 `CadTransaction`（`Run<T>` / `Run` / **`Read<T>`** / `RunInteractive<T>` / `RunInteractive`；**没有 `RunReadOnly`**）。设计取舍：**全部 public static，为业务开发者少写 using 而牺牲命名空间与可测性**；默认不包裹 `EventSuppressor`、也不建立撤销标记，需要调用方主动配合 Scope API。

## 6. 数据流转（端到端）

以"用户在命令中 ERASE 三个实体"为例：

```
用户按键
  └─ AutoCAD 宿主触发 CommandWillStart("ERASE")
      └─ EventHub：HasInterest 预检 → 主线程 Process
          └─ EventPipeline：OpScope → Perf → CacheInv → Audit（洋葱顺序）
              ├─ OperationScopeMiddleware：根命令 Reset + Enter；嵌套命令直接 Enter
              └─ RouteToModule：Order 升序，按 Matcher 命中后 Handle
                  └─ SimpleModuleEventBase：StartSession + 按 TargetCommands / TargetEntities 采集
                      ctx.AddEntity(handle, typeName, businessData) —— 只采集，不写库

（命令执行中，宿主逐实体抛 ObjectErased / ObjectAppended / ObjectModified）
  └─ EventHub：非 Entity 源头过滤；ObjectModified 按 Handle 去重缓冲
      └─ 立即直投 → CacheInvalidationMiddleware 标记 pending + 模块采集（仍不写库）

（CommandEnded —— 约定中的唯一写库点）
  └─ FlushCoalescingBuffer（先于 CommandEnded 分发）
      └─ CacheInvalidationMiddleware：深度归零 → FlushPendingInvalidation（或 Idle 触发）
      └─ SimpleModuleEventBase.OnCommandEndedEvent(db, ctx)：业务计算
          ├─ NodCache.UpdateData<T> / EntityCache.SetData → 内存 IsDirty = true（不落盘）
          └─ finally：CacheInvalidatorFacade.Flush(db)
              └─ SaveToNod：StartTransaction → DBDictionary/Xrecord → JsonSerializer.Serialize
                  （<10KB 明文 JSON；≥10KB GZip + 127 字节分片）
      └─ finally：OperationScope.Exit；OperationContext.Dispose 清空实体集合
```

**撤销路径**：`CommandEnded` 收到 `UNDO / U / REDO / MREDO / OOPS` 时，`CacheInvalidationMiddleware` 不依赖嵌套深度，无条件执行三步：`DiscardPendingChanges(db)` 清掉 `IsDirty` 与重试计数（阻止旧值回写，但不回滚内存数据）→ `Invalidate(db)` 把 `CacheEntry.IsStale` 置 true（下次读取回源已回滚的 NOD）→ `RuntimeCacheManager.CleanupDocument(db)` 清掉持有 Entity 强引用的会话数据。

## 7. 关键机制

| 机制 | 要点 | 图 |
| --- | --- | --- |
| 中间件洋葱模型 | 构建期逆序包裹；执行/返回两段式；`middlewareEnabled` 总开关 | fig16 |
| 路由与快速路径 | 命令类事件走 O(1) 命令表；对象类事件走"兴趣位图 + 类型过滤"两级筛 | fig17 |
| 命令边界合并 | 命令执行中的高频 `ObjectModified` 在缓冲区合并，`CommandEnded` 一次性发布 | fig18 |
| 撤销一致性 | 业务写入与实体改动同一 UndoMark；UNDO 时先 Discard 再 Invalidate | fig19 |
| 多文档隔离与 ABA | 缓存键含 Document 指纹；世代号防"句柄复用"型 ABA | fig20 |
| 异常隔离与内存安全 | 中间件/模块异常逐层兜底；`ConditionalWeakTable` 辅助映射 + 文档销毁对称清理 + `using` 释放 | fig21 |

## 8. 设计思想总结

1. **单一第三方依赖**：仅 Newtonsoft.Json 13.0.3，降低 NETLOAD 部署冲突面
2. **约定优于配置**：特性标注即可注册（`AutoRegisterModule` / `AutoRegisterDataModel`），启动时反射装配一次
3. **单例 + 读写锁 + 文档隔离**：不用 DI 容器，装配期一次成型，运行期纯查表
4. **合并缓冲**：把宿主高频对象事件压成命令边界上的少量事件
5. **世代号 + 脏标记**：缓存失效不做主动刷新，读取时按 IsStale/IsDirty 决定是否回源
6. **门面绕泛型**：`CacheInvalidatorFacade` 让中间件在无泛型感知下批量失效
7. **partial 拆分**：`CadTools` 按领域分文件，兼顾"单类型便利"与"多文件可维护"
8. **撤销即事务**：`OperationScope` 系列把 UndoMark 抽象为可组合的作用域原语

## 9. 使用场景

| 场景 | 用到的能力 |
| --- | --- |
| 面板/选项卡业务（如统缴、面积计算） | `SimpleModuleEventBase` 声明订阅 + `CadTools` 绘制/读取 |
| 实体挂接业务数据 | `BusinessScope`（同撤销步）+ `NodCache`（随图纸持久化） |
| 批量刷写图框/标注属性 | `CadTransaction.Run` + `OperationScope` + `EventSuppressor` |
| 多图纸并发操作（MDI） | 文档隔离缓存 + `DocumentContextRegistry` + ABA 防护 |
| 插件崩溃不拖垮 CAD | 事件管线逐层 try/catch + 弱引用分发 |
| 性能敏感的实体遍历 | `RuntimeCache`（会话内）+ `EntityCache`（按句柄）+ LRU |

## 10. 风险与改进建议

| # | 风险 | 建议 |
| --- | --- | --- |
| 1 | `CadTools` 单类型约 340 处静态声明（247 个方法名），命名空间与可测性双差 | 按领域拆为独立静态类或引入接口层 |
| 2 | 强依赖单例 + 静态服务定位，单元测试需宿主环境 | 抽取 `ICadEnvironment` 抽象，测试注入假实现 |
| 3 | 写操作默认不进撤销/抑制体系，易漏调 Scope API | 在 `CadTools` 写路径内强制要求 Scope 上下文，否则抛异常 |
| 4 | `EventHub` 806 行职责偏重（接入+合并+分发） | 拆出 `ObjectModifiedCoalescer` 与事件分发器 |
| 5 | 无 CI / 无单测工程 | 为 Pipeline 匹配与 Cache 世代逻辑补齐单测与 CI |

## 11. 图表清单（diagrams/）

| 编号 | 名称 | 类型 | 文件 |
| --- | --- | --- | --- |
| 图 1 | 三大支柱与职责分工 | 概念图 | `fig01-pillars.svg` |
| 图 2 | 七层总体架构图 | 分层架构图 | `fig02-layers.svg` |
| 图 3 | 组件依赖关系图 | 依赖图 | `fig03-dependencies.svg` |
| 图 4 | 部署与运行形态图 | 部署图 | `fig04-deployment.svg` |
| 图 5 | 启动装配流程图 | 流程图 | `fig05-bootstrap.svg` |
| 图 6 | 事件与管道 UML 类图 | UML 类图 | `fig06-event-pipeline-class.svg` |
| 图 7 | 模块继承体系 UML 类图 | UML 类图 | `fig07-module-inheritance.svg` |
| 图 8 | 缓存体系 UML 类图 | UML 类图 | `fig08-cache-class.svg` |
| 图 9 | 上下文与作用域 UML 类图 | UML 类图 | `fig09-scope-class.svg` |
| 图 10 | CAD 工具层结构图 | 结构图 | `fig10-cadtools.svg` |
| 图 11 | 端到端数据流图 | DFD | `fig11-dfd.svg` |
| 图 12 | 命令生命周期时序图 | UML 时序图 | `fig12-command-lifecycle-seq.svg` |
| 图 13 | 缓存读写时序与状态图 | UML 时序图 | `fig13-cache-seq.svg` |
| 图 14 | CacheEntry 状态机 | UML 状态图 | `fig14-cacheentry-state.svg` |
| 图 15 | 持久化存储布局与编码决策 | 结构图 | `fig15-nod-layout.svg` |
| 图 16 | 中间件洋葱模型 | 概念图 | `fig16-middleware-onion.svg` |
| 图 17 | 路由与快速路径决策图 | 决策图 | `fig17-routing.svg` |
| 图 18 | 命令边界合并机制图 | 机制图 | `fig18-coalescing.svg` |
| 图 19 | 撤销一致性机制图 | 机制图 | `fig19-undo-consistency.svg` |
| 图 20 | 多文档隔离与 ABA 防护 | 机制图 | `fig20-mdi-aba.svg` |
| 图 21 | 异常隔离与内存安全 | 机制图 | `fig21-safety.svg` |
| 图 22 | 设计思想全景图 | 思维导图 | `fig22-principles.svg` |
| 图 23 | 五步接入指南 | 流程图 | `fig23-onboarding.svg` |
| 图 24 | 业务层架构图 | 架构图 | `fig24-business-layer-arch.svg` |
| 图 25 | RuntimeCacheService 三级缓存数据流 | 数据流图 | `fig25-rtcs-dataflow.svg` |

## 12. 三大设计初衷能力评估（详见 [`capability-assessment.md`](./capability-assessment.md)）

| 能力 | 判定 | 完整度 | 核心证据 |
| --- | --- | --- | --- |
| ① 多文档数据隔离 | ✅ 已具备 | ★★★★★ 4.5/5 | 全链路按 `IntPtr` 分桶 + 世代号防 ABA（`DatabaseRegistry`）+ 文档销毁对称清理 |
| ② 事件风暴治理 | ✅ 已具备 | ★★★★☆ 4/5 | 命令边界合并（Handle 去重缓冲 + CommandEnded 冲刷）+ 源头过滤 + 降级守护 + 取消对称递减（Cancelled/Failed）；命令外固定立即直投（契约） |
| ③ 撤销重做一致性 | ⚠️ 基本具备 | ★★★☆☆ 3.5/5 | `BusinessScope` 同撤销步写入 + UNDO/U/REDO/MREDO/OOPS 无条件三步失效；但为约定式实现（漏用 Scope 即不一致），REDO 不重建标记 |

**总评**：三大能力均已实现且深度高于"能用"水准；落差在强制力——前两项框架内建自动生效，第三项依赖业务方主动配合。改进优先级：CadTools 写路径强制要求 BusinessScope、评估 REDO 重建标记。

## 13. 变更记录

### 2026-09-24 键隔离体系补全（三处隐患修复）

| 修改 | 内容 |
| --- | --- |
| **XRecord 键前缀隔离** | `CacheKeyHelper` 新增 `BuildXRecordNodKey`（`{前缀}_XREC_NOD_{key}`，文档级 NOD）与 `BuildXRecordExtensionKey`（`{前缀}_XREC_EXT_{key}`，实体扩展字典），与缓存层 `_NOD_DATA_` / `_EXTENSION_DATA_` 域正交。`CadTools.XRecord` 全部 24 个方法新增 `bool addPrefix = true` 尾参：写入永远带前缀、读取先查前缀键未命中回退裸键（老图纸兼容）、删除先删前缀键再清裸键。`addPrefix: false` 完全恢复旧裸键行为 |
| **RemoveDBDictionaryData 写权限缺陷** | 实体级删除原来用 ForRead 打开字典后调 `Remove`（命中即抛异常），新增 `GetExtensionDictionaryForWrite` 助手修正（不创建扩展字典，删除零副作用） |
| **ClearAllData 误删他插件数据** | 新增 `bool allKeys = false` 参数：默认只删以 `{前缀}_` 开头的键（覆盖 `_EXTENSION_DATA_` 与 `_XREC_EXT_` 全部域），其他插件数据原样保留；`allKeys: true` 才恢复"删全部"语义。顺带移除 ForWrite 打开后多余的 `UpgradeOpen()` |

**兼容性说明**：所有新参数均为尾参默认值，现有业务代码零改动可编译；老图纸的裸键存量数据通过读取回退机制保持可读（"读旧写新"渐进迁移）。

### 2026-11-26 文档与代码一致性复核

| 项目 | 修正 |
| --- | --- |
| 体量数据 | 按当前 `src/` 重算：55 文件 / 17,916 行；工具箱 9,501 行；示例 12 文件 / 2,357 行。移除已不存在的 `CAD/CadTools.Draw.cs` 与 1000+ 方法表述 |
| API 名称 | `CadTransaction` 读方法为 `Read<T>`（非 `RunReadOnly`）；`SubscriptionConfig.Priority` 与双参 `Subscribe` 已废弃且不参与调度 |
| 行为描述 | 澄清 `EntityCache` 不走 `CacheManager`、`NonCommandScope` 不依赖 `Application.Idle`、`MultipleStepsScope` 用命令队列而非嵌套 UndoMark；撤销三步的精确语义 |
| 目录结构 | 结构树改为实际 `src/`（Core / CadTools / 元包）+ `samples/` 布局，文件数按目录实测 |
