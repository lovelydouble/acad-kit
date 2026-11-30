# AcadKit 示例代码（samples）

本目录是 AcadKit 框架的**配套用法示例**，演示如何基于框架搭建业务插件。
三个工程均为 `net48`、`IsPackable=false`，已纳入 `AcadKit.sln`，可随解决方案一起编译；
代码使用 `XX.CADPlugs.*` 命名空间（业务域示例命名空间，框架本体统一在 `AcadKit.*`）。

## 目录说明

| 项目 | 演示内容 |
|------|---------|
| `AcadKit.Samples.Model` | AutoMapper 10.1.1 集成：DemoDto（仅存 `BlockRefHandle`）↔ DemoModel（持有 `BlockReference`）；`AutoMapperHelper` 静态单例配置 + `EntityTypeConverter<long,T>` 事务内解析 Handle |
| `AcadKit.Samples.Service` | 泛型缓存编排门面 `RuntimeCacheService<TDto,TModel>`：RuntimeCache → NodCache/EntityCache → 图纸存储；写路径"更新内存 + 同步 Flush"；泛型类型必须一致 |
| `AcadKit.Samples.Modules` | 启动配置（`Startup` 入口 + `InfrastructureInitializer` 配置前缀/程序集）；两种事件模块范式（`ModuleEventBase` 约定式 / `SimpleModuleEventBase` 声明式）；6 个 `AKDEMO_*` 命令演示单步/多步/循环/命令外撤销与 NOD 存取 |

## 依赖与启动

- 示例只引用本仓库的 `AcadKit.Core`、`AcadKit.CadTools` 项目以及 AutoCAD `accoremgd/acdbmgd/acmgd/AdWindows`（均 `Private=false`）和 AutoMapper 10.1.1；**不再依赖** `BaseTool`、`EasyElasticLogger`、Interceptor 或宿主 UI 工程。
- 启动顺序见 `AcadKit.Samples.Modules/InfrastructureInitializer.cs`：先设置 `EnableDiagnosticLogging`、`CustomCacheKeyPrefix`，再用 `typeof(DemoDto).Assembly` / `typeof(InfrastructureInitializer).Assembly` 传入 `InfrastructureBootstrapper.Init(assemblies)`；不要把程序集名写成字符串（改名后会 `FileNotFoundException`）。
- 发布用的四个 NuGet 包（`AcadKit` / `AcadKit.Core` / `AcadKit.CadTools` / `AcadKit.Primitives`）位于 `src/`，包本身不依赖 samples；反过来 samples 通过 `ProjectReference` 引用 `src`。

## 可用命令

| 命令 | 演示点 |
|------|--------|
| `AKDEMO_SAVE` / `AKDEMO_LOAD` | NOD 存取，事务内取 `Handle.Value`，避免悬空对象 |
| `AKDEMO_UNDO_SINGLE` | `BusinessScope` 同撤销步写入 |
| `AKDEMO_UNDO_MULTI` | `MultipleStepsScope.Execute` 排队多条顶层撤销组 |
| `AKDEMO_UNDO_CYCLE` | `MultipleStepsScope.RunCycle` 多轮交互 |
| `AKDEMO_UNDO_NONCMD` | `NonCommandScope.Execute` 命令外安全写库 |

> 两个示例事件类 `DemoEvent` / `SimpleDemoEvent` 的 `[AutoRegisterModule]` 特性目前被注释掉，
> 因此它们不会由启动器自动注册；需要演示自动注册时，请自行取消注释。
