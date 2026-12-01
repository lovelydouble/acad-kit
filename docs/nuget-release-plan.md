# AcadKit 四包发版落地清单

> 版本：v1.2 ｜ 2026-11-26
> 范围：`E:\Code\AcadKit` 全仓库
> 目标产物：`AcadKit.Primitives`（共享原语）、`AcadKit.Core`（轻量核心）、`AcadKit.CadTools`（工具集）、`AcadKit`（全量元包）

## 1. 当前状态总览

| 阶段 | 内容 | 状态 |
| --- | --- | --- |
| 一 | 版本 / License / 前缀后备值 / Authors 等决策 | ✅ `Version 1.0.0`、MIT、`luckychen`、前缀 `ACADKIT` |
| 二 | 仓库重组：`src` 4 项目 + `samples` 3 项目 + `tests` 2 类验证 + `docs` + `build` | ✅ 已按目标布局落地（Primitives 已拆分） |
| 三 | csproj SDK 化（net48）、AcadKit 元包、统一 `Directory.Build.props` | ✅ 已实现 |
| 四 | 命名空间统一为 `AcadKit.*` | ✅ 框架 `src` 使用 `AcadKit.*`；示例业务命名空间为 `XX.CADPlugs.*` |
| 五 | 发版前必修项 | ✅ 增量 Init、引用 `Private=false`、Newtonsoft.Json 13.0.3、Debug/Release 编译 0 错误；✅ AutoCAD 2022 实机回归（多插件键隔离 + 命令深度）已通过 |
| 六 | samples 工程化 | ✅ 三工程纳入 `AcadKit.sln`，`AutoMapper 10.1.1` 已记录，外部业务依赖已清空 |
| 七 | `dotnet pack` / 本地安装验证 / `nuget push` | ✅ `dotnet pack` 已产出 4 个 nupkg；⬜ 本地安装验证与 `nuget push` 尚未执行 |
| 八 | docs 同步（含本次文档与图表一致性复核） | ✅ 已同步 |

## 2. 目标布局与实际目录

```
E:\Code\AcadKit\
├── AcadKit.sln                       7 个项目：src ×4 + samples ×3
├── Directory.Build.props             Version=1.0.0 / Authors=luckychen / MIT / PackageReadmeFile
├── README.md                         NuGet 页面首页（安装 + 快速上手 + 前缀配置）
├── LICENSE                           MIT
├── build\pack.ps1                    一键打四包到 artifacts\
├── build\rename_namespaces.py        历史一次性迁移脚本（硬编码旧路径，勿再执行）
├── src\
│   ├── AcadKit.Primitives\          5 个 .cs；引用 Newtonsoft.Json 13.0.3（共享原语）
│   ├── AcadKit.Core\                 42 个 .cs；经 Primitives 引用 Newtonsoft.Json
│   ├── AcadKit.CadTools\             10 个 .cs（8 领域分部 + CadTools.cs + CadTransaction.cs）
│   └── AcadKit\                      无源码，IncludeBuildOutput=false 的全量元包（Primitives + Core + CadTools）
├── samples\
│   ├── AcadKit.Samples.Model\        AutoMapper 10.1.1 + DemoDto / DemoModel
│   ├── AcadKit.Samples.Service\      RuntimeCacheService<TDto,TModel>
│   └── AcadKit.Samples.Modules\      Startup / InfrastructureInitializer / Commands / Demo 事件模块
├── tests\                            KeyIsolationTests（17 断言）+ LiveVerification（键隔离/命令深度）+ SamplesLive（6 命令回归）
└── docs\                             架构报告、能力评估、业务层分析、发版清单、25 张 SVG
```

包依赖链：

```
AcadKit（元包，无 DLL）
 ├──→ AcadKit.CadTools（AcadKit.CadTools.dll）──→ AcadKit.Primitives
 ├──→ AcadKit.Core（AcadKit.Core.dll）──→ AcadKit.Primitives
 └──→ AcadKit.Primitives（AcadKit.Primitives.dll）──→ Newtonsoft.Json 13.0.3
```

## 3. 工程事实（与代码一致）

- 四个 `src` 工程均 `net48`、`GenerateDocumentationFile=true`、`LangVersion=latest`、`Deterministic=true`，`NoWarn` 追加 1591。
- `Directory.Build.props`：`AcadInstallDir` 优先取环境变量 `ACAD_INSTALL_DIR`，否则 `thirdparty\AutoCAD`；AutoCAD `ac*.dll` 引用一律 `Private=false`，不进包。
- Core 引用 `accoremgd` / `acdbmgd` / `Acmgd`（`acmgd.dll`）/ `Microsoft.CSharp` / `System.Windows.Forms`；CadTools 另加 `acdbmgdbrep`。因此 **Core 不支持 accoreconsole**（`BusinessScope` 使用 `Application.DocumentManager` / `GetAcadDocument()`）。
- 示例工程均 `IsPackable=false`；命名空间为 `XX.CADPlugs.*`，启动相关代码在 `AcadKit.Samples.Modules`。
- 缓存键前缀：`InfrastructureConfiguration.CustomCacheKeyPrefix` 默认空 → `CacheKeyHelper` 使用 `ACADKIT`。旧数据回退：`CadTools.XRecord` 读取支持"裸键 + `LegacyCacheKeyPrefix` 旧前缀"，**仅此路径**；`NodCache` / `EntityCache` / `RuntimeCache` 不回退。插件应始终在 `Init` 前设置自己的前缀。

## 4. 本地验证记录

| 检查 | 结果 |
| --- | --- |
| `dotnet build AcadKit.sln -c Debug` | ✅ 0 错误 0 警告（2026-12-01 完整重建） |
| `dotnet build AcadKit.sln -c Release` | ✅ 0 错误 0 警告（2026-12-01 完整重建） |
| `dotnet pack` | ✅ 2026-12-01 重新产出 4 个 nupkg（`AcadKit` / `Primitives` / `Core` / `CadTools` 1.0.0），含修复后全部源码 |
| nupkg 内容与依赖链检查 | ✅ 2026-12-01 已验：`lib/net48` 仅 `AcadKit*.dll` + XML 文档，README 已入包，**无 `ac*.dll` 混入**；元包依赖 3 个子包，Core/CadTools → Primitives → Newtonsoft.Json 13.0.3 |
| 本地 NuGet source 安装测试 | ✅ 2026-12-01 已验：全新缓存下从 `artifacts\` 安装 `AcadKit` 元包，传递依赖完整解析，Core / CadTools API 均可编译（0 错误）；单装 `AcadKit.Core` 可独立编译 |
| nuget.org 包 ID 占用 | ✅ 2026-12-01 检查 4 个 ID 均未占用，可注册 |
| AutoCAD 2022 实机 NETLOAD / 6 条 `AKDEMO_*` 命令 | ✅ 2026-12-01 已验证（`tests/SamplesLive/samples-live-final.log`）：6 条命令均 WillStart→Ended，数据写入正确；撤销语义的交互式复核列为发布后跟进 |
| 同进程双插件 Init 增量注册 + 键前缀隔离 | ✅ 2026-11-30 已验证（`tests/LiveVerification/live.log`） |
| 命令嵌套深度 / Esc 取消对称递减 | ✅ 2026-11-30 已验证（`tests/LiveVerification/nesting.log`） |
| AutoCAD 2021 / 2023 / 2024 版本回归 | ⬜ 未执行（本机仅 2022） |

> 编译通过不等于运行通过。事务、句柄、几何算法、撤销一致性等改动必须在装有 AutoCAD 的机器上回归后再发版。

## 5. 发布前剩余步骤

1. ~~**打包**~~ ✅ 已完成（2026-12-01 用修复后源码重新 pack）。
2. ~~**验包**~~ ✅ 已完成（无 `ac*.dll`、依赖链正确、README 已入包）。
3. ~~**本地安装验证**~~ ✅ 已完成（元包与 Core 单装均可编译，边界正确）。
4. ~~**实机回归**~~ ✅ 已完成：`tests/LiveVerification` 覆盖键隔离与命令深度；`tests/SamplesLive` 覆盖 6 条 `AKDEMO_*` 命令（均 WillStart→Ended、数据写入正确）。剩余交互式 UNDO/REDO、文档关闭/重开属发布后跟进（脚本驱动下 COM 撤销标记不进撤销栈，见 `tests/SamplesLive/README.md`）。
5. **⬜ 发布凭据**：nuget.org API Key 未配置（本机 NuGet.Config 无 apiKey 条目、无环境变量）；`nuget` CLI 未安装，可用 `dotnet nuget push`。
6. **⬜ 发布**：先 push `AcadKit.Primitives`，再 `AcadKit.Core`、`AcadKit.CadTools`，最后 `AcadKit`；随后打 `v1.0.0` tag 与 Release（附 nupkg）。

## 6. 风险与缓解

| 风险 | 缓解 |
| --- | --- |
| 老图纸缓存键兼容 | 仅 XRecord 直存路径支持裸键 / `LegacyCacheKeyPrefix` 回退；其余缓存域无回退，升级前需评估数据迁移 |
| 插件未设置独立前缀导致键冲突 | README / fig23 显式标注"★ 必填"，示例设置 `XX_CADPlugs` |
| AutoCAD DLL 路径差异 | `ACAD_INSTALL_DIR` 环境变量覆盖；`Private=false` 不随包分发 |
| 元包 `AcadKit` 与 `AcadKit.Core` 名称混淆 | 包标题/描述区分"全量元包"/"轻量核心" |
| 无单测、无 CI | 先补 `Geometry` / `JsonSerializer` / `Matchers` 纯逻辑测试，再逐步接入 CI |
| 源码改动后未实机验证 | 发布前按第 5 节实机回归，未通过不得 push |

## 7. 变更记录

- **2026-12-01（v1.4）**：完成 `tests/SamplesLive` 的 6 条 `AKDEMO_*` 命令 AutoCAD 2022 实机回归（均 WillStart→Ended、数据写入正确），加入发版清单验证记录；新增探针工程与回归脚本、日志归档。
- **2026-12-01（v1.3）**：用修复后源码重新 pack 并验包；完成本地 NuGet source 安装验证（元包 + Core 单装）与包 ID 占用检查；修正 `RepositoryUrl` / `PackageProjectUrl` 从 GitHub 到实际 Gitee 仓库、CadTools 描述中"依赖 Core"的错误；补充发布凭据前置条件。
- **2026-11-26（v1.2）**：修正发版清单中的过时路径、工程名与依赖描述；补充当前编译验证结果与"实机回归未完成"的边界；与文档/图表一致性复核同步。
- **2026-09-24（v1.1）**：仓库重组、命名空间统一、包工程化、Init 增量注册、键前缀隔离补全。
