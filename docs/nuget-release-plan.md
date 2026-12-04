# AcadKit 四包发版落地清单

> 版本：v2.0 ｜ 2026-12-02
> 范围：`E:\Code\AcadKit` 全仓库
> 目标产物：`AcadKit.Primitives`（共享原语）、`AcadKit.Core`（轻量核心）、`AcadKit.CadTools`（工具集）、`AcadKit`（全量元包）

## 1. 当前状态总览

| 阶段 | 内容 | 状态 |
| --- | --- | --- |
| 一 | 版本 / License / 前缀后备值 / Authors 等决策 | ✅ `Version 2.0.1`、MIT、`luckychen`、前缀 `ACADKIT` |
| 二 | 仓库重组：`src` 4 项目 + `samples` 3 项目 + `tests` 2 类验证 + `docs` + `build` | ✅ 已按目标布局落地（Primitives 已拆分） |
| 三 | csproj SDK 化（net48）、AcadKit 元包、统一 `Directory.Build.props` | ✅ 已实现 |
| 四 | 命名空间统一为 `AcadKit.*` | ✅ 框架 `src` 使用 `AcadKit.*`；示例业务命名空间为 `XX.CADPlugs.*` |
| 五 | 发版前必修项 | ✅ 增量 Init、引用 `Private=false`、Newtonsoft.Json 13.0.3、Debug/Release 编译 0 错误；✅ AutoCAD 2022 实机回归（多插件键隔离 + 命令深度）已通过 |
| 六 | samples 工程化 | ✅ 三工程纳入 `AcadKit.sln`，`AutoMapper 10.1.1` 已记录，外部业务依赖已清空 |
| 七 | `dotnet pack` / 本地安装验证 / 发布 | ✅ 2026-12-04 四包 2.0.0 已发布；同日四包 2.0.1 修正包元数据（英文描述 + 双仓库地址）后再次发布（线上 1.0.0 保留） |
| 八 | docs 同步（含本次文档与图表一致性复核） | ✅ 已同步 |

## 2. 目标布局与实际目录

```
E:\Code\AcadKit\
├── AcadKit.sln                       7 个项目：src ×4 + samples ×3
├── .github\workflows\publish-nuget.yml  Trusted Publishing 发布流程（OIDC 临时密钥，无长期 API Key）
├── Directory.Build.props             Version=2.0.1 / Authors=luckychen / MIT / PackageReadmeFile
├── README.md                         NuGet 页面首页（安装 + 快速上手 + 前缀配置）
├── LICENSE                           MIT
├── build\pack.ps1                    一键打四包到 artifacts\
├── build\rename_namespaces.py        历史一次性迁移脚本（硬编码旧路径，勿再执行）
├── src\
│   ├── AcadKit.Primitives\          5 个 .cs；引用 Newtonsoft.Json 13.0.3（共享原语）
│   ├── AcadKit.Core\                 41 个 .cs；经 Primitives 引用 Newtonsoft.Json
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
| `dotnet pack` | ✅ 2026-12-01 重新产出 4 个 nupkg（`AcadKit` / `Primitives` / `Core` / `CadTools` 2.0.0），含修复后全部源码 |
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
5. ~~**发布凭据（改用 Trusted Publishing，不再推荐长期 API Key）**~~ ✅ 已完成：nuget.org Trusted Publishing 策略 + GitHub 镜像 + `NUGET_USER` secret 均已配置，OIDC 换临时密钥链路已跑通。本机不保存任何 nuget.org API Key。
6. ~~**发布**~~ ✅ 已完成（2026-12-04）：四包 2.0.0 已上架 nuget.org。**关键顺序：先建 draft Release → 上传 4 个 nupkg 资产 → 再发布 Release**，详见 5.2。workflow 由 `release: published` 自动触发，按依赖顺序 push（Primitives → Core → CadTools → 元包）。

### 5.1 Trusted Publishing 一次性配置

> nuget.org 官方说明：API keys are strongly discouraged for automated publishing；Trusted Publishing 目前支持 GitHub Actions 与 GitLab CI/CD，命令行手动 push 仍可用 API Key。本项目选择 GitHub 镜像 + Actions。

**为什么不能在 GitHub 云端从源码 `dotnet pack`**：`thirdparty\AutoCAD` 下的 `ac*.dll` 是 Autodesk 专有二进制，被 `.gitignore` 排除、许可证禁止随包/仓库分发，云端 runner 拿不到引用。因此打包固定在本机完成，云端 workflow 只做"下载 Release 里的 nupkg → OIDC 换临时密钥 → push"，不编译源码。

**步骤**：

1. 新建 GitHub 公开仓库（建议名 `acad-kit`），作为 Gitee 主仓库的发布镜像：
   ```bash
   git remote add github https://github.com/<你的用户名>/acad-kit.git
   git push github master
   ```
2. 登录 nuget.org → 用户名 → **Trusted Publishing** → Add a new trusted publishing policy：
   - Repository Owner：`<你的 GitHub 用户名>`
   - Repository：`acad-kit`
   - Workflow File：`publish-nuget.yml`（只填文件名，不含 `.github/workflows/`）
   - Environment：留空
   - Owner：与包所有者一致；Scopes 设为允许新包 + 新版本，Glob `AcadKit*`
3. GitHub 仓库 → Settings → Secrets and variables → Actions → New repository secret：
   - `NUGET_USER` = nuget.org 账户名（profile name，**不是邮箱**）
4. 发版时在本机执行 `powershell -File build\pack.ps1`，按 5.2 的顺序在 GitHub 镜像上创建 **draft** Release、上传 `artifacts\*.nupkg`（4 个）后再发布；workflow 由 `release: published` 自动触发。
5. 临时密钥 1 小时有效、单次使用，workflow 请求后立即 push，不缓存、不落盘。

> 若只用命令行手动发布，API Key 仍被官方允许；但不再作为本项目自动化发版方案。详见 `.github/workflows/publish-nuget.yml` 顶部注释与 [Microsoft Learn](https://learn.microsoft.com/nuget/nuget-org/trusted-publishing)。

### 5.2 发版操作顺序（关键：先 draft，再上传，最后发布）

**为什么顺序重要**：`release: published` 事件在 Release 发布的瞬间就会触发 workflow，而 workflow 第一步就是 `gh release download` 下载 Release 里的 4 个 nupkg。如果先发布空 Release、再上传资产，runner 会报 `no assets to download` 直接失败。2026-12-04 首发 2.0.0 时即踩到此坑，靠 `workflow_dispatch` 重跑才完成。

**推荐顺序（一次成功）**：

1. 本机 `powershell -File build\pack.ps1` 产出 4 个 nupkg，并验包（README 与源码逐字一致、英文 `Description` 同时含 GitHub / Gitee 地址、`projectUrl`=GitHub / `repository`=Gitee、无 `ac*.dll` 混入）。
2. 推送 `master` 与 `v<version>` tag 到 GitHub 镜像与 Gitee 主仓。
3. 创建 **draft Release**（`POST /repos/<owner>/<repo>/releases`，`"draft": true`），此时**不会**触发 workflow。
4. 上传 4 个 nupkg 到该 Release（`POST .../releases/<id>/assets?name=<文件名>`，共 4 次）。
5. 确认 4 个资产齐全后，把 Release 改为正式发布（`PATCH .../releases/<id>`，`"draft": false`）。此刻才触发 workflow，下载资产 → OIDC 换临时密钥 → 按 Primitives → Core → CadTools → 元包顺序 push。
6. 等待约 5–10 分钟（NuGet 验证队列有延迟），用 `https://api.nuget.org/v3-flatcontainer/<包名>/index.json` 确认目标版本出现，并在 `nuget.org/packages/<包名>/<version>` 页面核对 README 与双平台链接。

**兜底（已发布但资产当时为空）**：无需删除重建 Release，也无需改 workflow。直接在 Actions 页 `workflow_dispatch` 并填入 tag（如 `v2.0.1`）重跑；资产此时已齐全，重跑会成功。这是 2026-12-04 首发实际采用的方式。

**网络备注**：本机代理可能对 `github.com` 网页域名返回 502，但 `api.github.com` 与 `uploads.github.com` 通常仍可用。此时可用 Git 凭据管理器中的 token 通过 REST API 完成建 tag / 建 Release / 传资产，Gitee 侧 `git push` 不受影响。

## 6. 风险与缓解

| 风险 | 缓解 |
| --- | --- |
| 老图纸缓存键兼容 | 仅 XRecord 直存路径支持裸键 / `LegacyCacheKeyPrefix` 回退；其余缓存域无回退，升级前需评估数据迁移 |
| 插件未设置独立前缀导致键冲突 | README / fig23 显式标注"★ 必填"，示例设置 `XX_CADPlugs` |
| AutoCAD DLL 路径差异 | `ACAD_INSTALL_DIR` 环境变量覆盖；`Private=false` 不随包分发 |
| 元包 `AcadKit` 与 `AcadKit.Core` 名称混淆 | 包标题/描述区分"全量元包"/"轻量核心" |
| 无单元测试工程 / 测试未接入 CI（发布 workflow 已先行） | 先补 `Geometry` / `JsonSerializer` / `Matchers` 纯逻辑测试，再接入 CI |
| 源码改动后未实机验证 | 发布前按第 5 节实机回归，未通过不得 push |
| Gitee 主仓库与 GitHub 镜像漂移 | 每次发版先 `git push github master` 对齐后再建 Release；镜像仅用于 OIDC 发布，Gitee 仍是开发主仓库 |
| AutoCAD DLL 无法上云 | 云端不编译，只 push 本机产出的 nupkg；本机 pack 前须完成实机回归 |

## 7. 变更记录

- **2026-12-04（2.0.1 元数据修正）**：四个包的 `Description` 改为英文并写出 GitHub / Gitee 两个完整地址（VS 包管理器只显示 `projectUrl`，因此把 Gitee 地址同时写进描述）；`AcadKit` / `AcadKit.Primitives` 的中文 `Title` 改为英文；作者与版权仍保留 `luckychen`。NuGet 不允许覆盖已发布版本，故以补丁版 2.0.1 发布，2.0.0 保留可下载。
- **2026-12-04（2.0.0 正式发布）**：四包 2.0.0 通过 Trusted Publishing 上架 nuget.org；新增 5.2 节明确"先 draft Release → 上传资产 → 再发布"的操作顺序（首发因先发布空 Release 导致 `no assets to download`，用 `workflow_dispatch` 重跑补齐）；补记代理对 `github.com` 502 时走 API 的兜底方式。
- **2026-12-04（v2.0.0 文档定稿）**：四个包改为各自专属 README（英文版打包进 nupkg、中文版仓库另存）；包元数据改为 GitHub / Gitee 双平台分工——`PackageProjectUrl` 指向 GitHub（NuGet 页面 "Project website"），`RepositoryUrl` 仍为 Gitee 主仓（"Source repository"）。
- **2026-12-02（v2.0.0）**：破坏性主版本。Primitives 的 5 个公开类型统一迁入 `AcadKit.Primitives` 命名空间，移除 `AcadKit.Core.dll` 的 4 条 `TypeForwardedTo`；包版本升至 2.0.0，旧插件必须重编译。

- **2026-12-01（v1.5）**：发布方式从长期 API Key 改为 Trusted Publishing（GitHub Actions + OIDC 临时密钥）；新增 `.github/workflows/publish-nuget.yml`（Release 资产 → 按依赖顺序 push，含 4 包数量校验）；发版清单补充 GitHub 镜像、OIDC 策略与 Secret 配置，以及"云端不编译"的约束说明。
- **2026-12-01（v1.4）**：完成 `tests/SamplesLive` 的 6 条 `AKDEMO_*` 命令 AutoCAD 2022 实机回归（均 WillStart→Ended、数据写入正确），加入发版清单验证记录；新增探针工程与回归脚本、日志归档。
- **2026-12-01（v1.3）**：用修复后源码重新 pack 并验包；完成本地 NuGet source 安装验证（元包 + Core 单装）与包 ID 占用检查；将两个仓库地址统一到实际 Gitee 仓库（当时两者都指向 Gitee；2.0.0 起改为 GitHub / Gitee 分工，见上方 v2.0.0 文档定稿条目）、CadTools 描述中"依赖 Core"的错误；补充发布凭据前置条件。
- **2026-11-26（v1.2）**：修正发版清单中的过时路径、工程名与依赖描述；补充当前编译验证结果与"实机回归未完成"的边界；与文档/图表一致性复核同步。
- **2026-09-24（v1.1）**：仓库重组、命名空间统一、包工程化、Init 增量注册、键前缀隔离补全。
