# TSY.XX.CADPlugs.Infrastructure 架构分析

> 面向 AutoCAD .NET 插件的**基础设施运行时框架**——事件总线 + 中间件管道 + 多文档隔离缓存 + 撤销一致性原语。
>
> 完整图文版请打开同目录下的 [`index.html`](./index.html)（自包含，双击即可在浏览器打开）。
> 所有图表的独立 SVG 位于 [`diagrams/`](./diagrams/)，可直接用于 PPT / Wiki / 设计文档。
>
> **业务层分析**：仓库已迁移至 `E:\Code\CADPlugs.Infrastructure` 并新增 Model / Service / UI 三个业务目录，见 [`business-layer-analysis.md`](./business-layer-analysis.md)（含 fig24 / fig25）。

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

- **目标框架**：.NET Framework 4.8（`McMaster.CoreMvcVersion 3.0`，可配置），面向 AutoCAD 2011–2025
- **类型**：class library（DLL，由 AutoCAD 的 NETLOAD 由插件工程引用）
- **CAD 专用引用**：`acmgd`（托管封装）、`acdbmgd`（数据库）、`accoremgd`（核心）、`acdbmgdapp`（8 拷/项结构）
- **第三方依赖**：**0**（`Newtonsoft.Json 13.0.3`，非必需，用于 NOD / 非数据库内序列化）
- **BCL 使用**：`System、System.Collections（Concurrent 前代）、System.Linq、System.Runtime（序列化）、System.Xml.Linq（XML）`
- **锁 行 为**：**单例 + 读写锁 + 文档隔离 + 世代号**，所有装配在启动时一次性完成，运行时只有查表与直投
- **宿主形态**：单进程单 AppDomain，框架以"寄生"方式与宿主及其他插件共存

## 3. 代码规模与目录结构

```
E:\Code\TSY.XX.CADPlugs.Infrastructure\
├── Attributes\            2 个    特性注册标记（模块 / 数据模型）
├── Bootstrapper\          2 个    InfrastructureBootstrapper + InfrastructureConfiguration
├── CAD\                   8 个    AutoCAD 工具门面（partial class CadTools + 事务封装）
├── Core\
│   ├── Caching\           7 个    CacheManager<T>、门面 / NOD / 实体 / 运行时缓存 + 基础设施
│   ├── Context\           5 个    作用域原语 + 事件抑制器 / 主线程上下文
│   ├── Session\           2 个    运行时会话管理器（操作会话 / 运行数据）
│   ├── Registry\          2 个    数据库登记表（DatabaseRegistry + DocumentContextRegistry）
│   ├── Serialization\     2 个    JsonSerializer（统一入口）
│   └── Diagnostics\       1 个    FrameworkLogger（统一日志出口）
├── Events\                4 个    事件总线 + 类型/参数/订阅描述
├── Middlewares\           4 个    操作域 / 性能 / 缓存失效 / 审计（默认关）
├── Pipeline\             10 个    管道核心 + 模块基类 / 匹配器
├── ModuleMatcherBuilder.cs 1 个   定制匹配器（和 / 或 / 否）
└── TSY.XX.CADPlugs.Infrastructure.csproj
```

| 指标 | 数值 |
| --- | --- |
| 源文件 | **55** 个 |
| 代码行 | **≈ 19,100** 行 |
| CAD 工具箱 | **8,160** 行（43%） |
| 单测工程 | **1** 个 |

**体量分层 TOP 10**

| 行数 | 文件 | 职责摘要 |
| ---: | --- | --- |
| 861 | `Events/EventHub.cs` | 框架最核心组件：事件接入 + 合并缓冲 |
| 784 | `Core/Caching/CacheManager.cs` | 多 Key 多文档缓存 + LRU + 刷写 |
| 453 | `CAD/CadTools.Draw.cs` | 绘图/标注（含批量/淡化/事务内对象） |
| … | … | 其余为 Bootstrapper / Pipeline / Cache 等 |

> 框架内核约 11,000 行，另一半是 CAD 便利工具。程序集实际承担**两种不同性质的职责**：框架运行时（高内聚、强约束）与 CAD 工具箱（扁平、便利优先）。后者 1000+ 个 `public static` 方法都共享 `CadTools` 一个类型，是"业务开发者少写 using"优化的结果，也是后续最可能需要拆分的地方。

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
- 注意：L4 中间件与 L5/L6 **不存在强依赖**，刻意在运行时通过 Core 的静态服务存根达成"脆弱依赖"性而非 DI 容器条件下的松耦合实现（依赖单例时服务总装）

## 5. 核心组件（UML）

### 5.1 事件与管道

- **`EventHub`（单例，可 Reset）**：唯一订阅全部 AutoCAD 宿主事件，滤镜 → 直取直读 → 合并缓冲 → 弱引用分发。约 10 个事件值 + `CadEventArgs` 基类 + `SubscriptionConfig`
- **`EventPipeline`（单例）**：`UseMiddleware` / `RegisterModule`，预计分发复杂度 O(1) 查表；`CanOptimizeObjectEvents`（高级项等）
- **`ModuleEventBase` → `SimpleModuleEventBase`**：Matcher（声明过滤）+ Handle（分派入口）+ Order（优先级）+ `SubscribedEvents`（及其自动识别）+ `IModuleMatcher`（Always / And / Or / 自定义）
- 关键设计：**宿主事件模型 → 框架事件 → 业务模块** 之间唯一约定是 `CadEventType` 与 `CadEventArgs`，业务永远不直接接触 `acmgd` 事件

### 5.2 缓存体系

- **`CacheManager<T>`**：多 Key 多文档隔离，LRU + 世代号 + 脏标记 + 刷写
- **`NodCache` / `EntityCache` / `RuntimeCache`**：三个数据域共用同一套"世代号 + IsDirty/IsStale"基础设施
- **`CacheInvalidatorFacade`**：为绕开泛型而生的**门面**——中间件需要在"不知道有哪些业务类型"的前提下批量失效
- **`CacheEntry`**：`Valid → Dirty → Stale → (Reload) → Valid` 状态机
- **`CacheKeyHelper` / `EntityIdentity`**：键生成与实体身份判定

### 5.3 上下文与作用域（撤销一致性的实现路径）

| 原语 | 能力 | 约束 | 对应 AutoCAD 机制 |
| --- | --- | --- | --- |
| `OperationScope` | 包裹撤销步 | 单次操作 | `TransactionManager.StartUndoMark`（隐式） |
| `BusinessScope` | 实体改动 + 业务写入同撤销步 | 需配对 Dispose | 显式 UndoMark + Xrecord 写入 |
| `NonCommandScope` | 非命令上下文中安全写库 | 只读为主 | `Application.Idle` 派发 |
| `MultipleStepsScope` | 多步长事务 | 逐段提交 | 多次 UndoMark 嵌套 |

配套：`EventSuppressor`（命令期间抑制框架事件回流）、`MainThreadContext`（UI 线程调度）、`OperationSessionManager` / `OperationContext`（命令周期内的数据仓库）。

### 5.4 CAD 工具层

`CadTools` 是 **partial class · 8 个领域分部**：Entity · Block · Layer · Text · Geometry · Utility · XRecord · Interaction，外加 `CadTransaction`（Run / RunReadOnly / RunInteractive）。设计取舍：**全部 public static，为业务开发者少写 using 而牺牲命名空间与可测性**；默认不包裹 `EventSuppressor`、也不建立撤销标记，需要调用方主动配合 Scope API。

## 6. 数据流转（端到端）

以"用户在命令中 ERASE 三个实体"为例：

```
用户按键
  └─> AutoCAD 宿主：触发 CommandWillStart("ERASE")
        └─> EventHub：HasInterest 预检 → ExecuteInMainThread(Process)
              └─> EventPipeline：中间件链 OpScope→Perf→CacheInv→Audit
                    ├─ OperationScopeMiddleware：OpScope.Reset + Enter（命令被监听且开启自愈）
                    └─> RouteToModule：查分发表 → Order 排序多路匹配模块
                          └─> module.IsMatch + module.Handle(ctx)
                                └─> ctx（添加实体句柄重命名完毕）→ ctx.AddEntity(handle, "BlockReference") + O(1) 查表
  （命令执行中，宿主逐实体抛 ObjectErased / ObjectModified）
        └─> EventHub：源头过滤（本体体验过）→ Publish（立即直投，不缓冲）
              └─> 中间件：Is Entity 门控 → context.Items["CacheInvalidationPending"]=true
                    └─> 派发 → module.IsMatch + module.Handle
  （CommandEnded —— 唯一一定写库的时点）
        └─> FlushCoalescingBuffer（把缓冲的 ObjectModified 合并成一条后发布）
              └─> OpScope 包裹 next(ctx).finally 中 Exit（作用域被监听必处理）
                    ├─ PopSession → IsUndoReady → HasSession（前者）
                    │     └─ OperationContext using 退出 → 自动 Dispose
                    ├─ 退化计算 + NodCache.UpdateStats(db, list, "DBLayoutDesign")
                    ├─ 仅更新内存缓存并置 IsDirty = true（不落盘）
                    └─ finally 中调用 CacheInvalidatorFacade.Flush(db)
                          ├─ 遍历所有 NOD key 容器 → SaveToNod（去 1.5KB 逻辑库）
                          ├─ Xrecord.Data → JsonSerializer.Serializ…
                          └─ CacheInvalidationMiddleware：按命令 → FlushPendingInvalidation
                                └─ Invalidate: IsStale = true
```

**撤销路径**：用户按 `Ctrl+Z`（CommandEnded 收到 "UNDO"）→ `CacheInvalidationMiddleware` 不再依赖命令名称深度，无条件执行三步 → `CacheInvalidatorFacade.DiscardPendingChanges(db)` 至少全部拒绝写入数据（关键：防止旧值被回写）→ `Invalidate(db)` 置所有 `CacheEntry.IsStale = true`（下次读取须已回退的 NOD 数据）→ `RuntimeCacheManager.CleanupDocument(db)` 清空运行时 `Model`（内存含 Entity 强引用）。

## 7. 关键机制

| 机制 | 要点 | 图 |
| --- | --- | --- |
| 中间件洋葱模型 | 构建期逆序包裹；执行/返回两段式；`middlewareEnabled` 总开关 | fig16 |
| 路由与快速路径 | 命令类事件走 O(1) 命令表；对象类事件走"兴趣位图 + 类型过滤"两级筛 | fig17 |
| 命令边界合并 | 命令执行中的高频 `ObjectModified` 在缓冲区合并，`CommandEnded` 一次性发布 | fig18 |
| 撤销一致性 | 业务写入与实体改动同一 UndoMark；UNDO 时先 Discard 再 Invalidate | fig19 |
| 多文档隔离与 ABA | 缓存键含 Document 指纹；世代号防"句柄复用"型 ABA | fig20 |
| 异常隔离与内存安全 | 中间件/模块异常逐层兜底；弱引用 + using 释放，防插件崩溃拖垮宿主 | fig21 |

## 8. 设计思想总结

1. **零依赖**：除可选的 Newtonsoft.Json 外零第三方，降低 NETLOAD 部署冲突面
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
| 1 | `CadTools` 单类型 1000+ 静态方法，命名空间与可测性双差 | 按领域拆为独立静态类或引入接口层 |
| 2 | 强依赖单例 + 静态服务定位，单元测试需宿主环境 | 抽取 `ICadEnvironment` 抽象，测试注入假实现 |
| 3 | 写操作默认不进撤销/抑制体系，易漏调 Scope API | 在 `CadTools` 写路径内强制要求 Scope 上下文，否则抛异常 |
| 4 | `EventHub` 861 行职责偏重（接入+合并+分发） | 拆出 `EventCoalescer` 与 `EventDispatcher` |
| 5 | 无 CI / 单测工程为 1 但覆盖未知 | 为 Pipeline 匹配与 Cache 世代逻辑补齐单测 |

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

## 12. 三大设计初衷能力评估（详见 [`capability-assessment.md`](./capability-assessment.md)）

| 能力 | 判定 | 完整度 | 核心证据 |
| --- | --- | --- | --- |
| ① 多文档数据隔离 | ✅ 已具备 | ★★★★★ 4.5/5 | 全链路按 `IntPtr` 分桶 + 世代号防 ABA（`DatabaseRegistry`）+ 文档销毁对称清理 |
| ② 事件风暴治理 | ✅ 已具备 | ★★★★☆ 4/5 | 命令边界合并（Handle 去重缓冲 + CommandEnded 冲刷）+ 源头过滤 + 降级守护 + 孤儿自愈；命令外固定立即直投（契约） |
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
