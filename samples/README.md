# AcadKit 示例代码（samples）

本目录是 AcadKit 框架的**配套用法示例**，演示如何基于框架搭建业务插件。
示例不打包、不发布（`IsPackable=false`），价值在源码而非二进制。

## 目录说明

| 项目 | 演示内容 |
|------|---------|
| `AcadKit.Samples.Model` | AutoMapper 集成：DTO（Handle 解耦）↔ 内存实体的双向映射、Handle→实体 TypeConverter；DemoModel/DemoDto 最小示例 |
| `AcadKit.Samples.Service` | 三级缓存编排门面 `RuntimeCacheService`：读三级瀑布、写"更新+同步 Flush"、泛型纪律 |
| `AcadKit.Samples.Modules` | 启动配置（`Startup` 的 IExtensionApplication 入口 + `InfrastructureInitializer`）；事件模块两范式（`ModuleEventBase` 约定式 vs `SimpleModuleEventBase` 声明式）；示例命令 `Commands.cs`（RuntimeCacheService 存取 NOD 数据） |

## 重要：外部业务依赖

示例代码引用了**不在本仓库内**的业务类型，直接编译会报缺失类型错误：

- `XX.CADPlugs.Common.CAD.Tools.BaseTool`、`EasyElasticLogger` 等历史业务组件
- `XX.CADPlugs.Interceptor.*` / `XX.CADPlugs.XXCADPlugsUI.*`（宿主工程类型）

这是**刻意为之**——示例展示的是真实项目的用法形态。两种使用方式：

1. **阅读参考**：看调用范式即可，不必编译 samples；
2. **改造复用**：把示例中的业务类型替换为你自己的模型，
   删除或替换宿主工程相关引用后即可编译。

发布用的 NuGet 包（AcadKit / AcadKit.Core / AcadKit.CadTools）在 `src/` 下，
与 samples 无任何依赖关系。
