# AcadKit 三包发版落地改造清单

> 版本：v1.1 ｜ 2026-09-24
> 范围：`E:\Code\CADPlugs.Infrastructure` 全仓库
> 目标产物：`AcadKit.Core`（轻量版）、`AcadKit.CadTools`（CAD 工具集）、`AcadKit`（全量元包）
>
> **执行状态（2026-09-24）**：阶段一~四、六（工程部分）、八 已执行完毕；
> 阶段五的 5.1（Init 增量注册）已实现；**剩余待办**：装 AutoCAD 的机器上全量编译验证（5.5）、
> 阶段七打包发布（dotnet pack / 本地 source 验证 / push）。

---

## 0. 目标布局总览

```
E:\Code\CADPlugs.Infrastructure\
├── AcadKit.sln                          ← 新解决方案（src 3 项目 + samples 3 项目）
├── Directory.Build.props                ← 统一版本/作者/License/仓库元数据
├── README.md                            ← NuGet 页面展示（安装指引 + 快速上手）
├── LICENSE                              ← 建议 MIT
├── build\
│   └── pack.ps1                         ← 一键打三包
├── src\
│   ├── AcadKit.Core\                    ← 轻量版（框架本体，不含 CAD 目录）
│   ├── AcadKit.CadTools\                ← CAD 目录 10 个文件
│   └── AcadKit\                         ← 全量元包（无源码，仅依赖声明）
├── samples\                             ← 示例（不进包、不发布）
│   ├── AcadKit.Samples.Model\           ← 现 Model\
│   ├── AcadKit.Samples.Service\         ← 现 Service\
│   └── AcadKit.Samples.UI\              ← 现 UI\（含 Startup.cs / InfrastructureInitializer.cs）
└── docs\                                ← 现框架 docs 整体上移
```

包依赖关系（杜绝同名类型冲突的关键）：

```
AcadKit (元包, 无 DLL)
 ├──→ AcadKit.CadTools (AcadKit.CadTools.dll)
 │      └──→ AcadKit.Core (AcadKit.Core.dll)
 └──→ AcadKit.Core
```

---

## 1. 阶段一：决策确认（✅ 2026-09-24 已全部拍板）

| # | 决策项 | 最终决定 | 状态 |
|---|--------|------|------|
| 1.1 | 起始版本号 | `1.0.0` | ✅ |
| 1.2 | License | MIT | ✅ |
| 1.3 | 缓存前缀后备值 | 直接切换为 `ACADKIT`，**不做**老图纸兼容声明（无前缀存量图纸不在考虑范围） | ✅ |
| 1.4 | Init 幂等多插件陷阱 | **发版前修复**：进程级装配一次性 + 程序集增量注册（`_scannedAssemblies` 防重） | ✅ 已实现 |
| 1.5 | Newtonsoft.Json | 13.0.1 → 13.0.3 | ✅ |
| 1.6 | 强签名 | 不做 | ✅ |
| 1.7 | Authors / 版权署名 | **luckychen** | ✅ |

---

## 2. 阶段二：仓库重组

### 2.1 Git 初始化
- [ ] `git init`（若尚未），建立初始提交作为重构前基线
- [ ] 新增 `.gitignore`：`bin/`、`obj/`、`.vs/`、`*.user`、`MigrationBackup/`、`artifacts/`、`*.nupkg`、`*.snupkg`
- [ ] **不要把 `ac*.dll`（Autodesk 专有 DLL）提交进 git**——许可不允许再分发，公开仓库会被投诉

### 2.2 目录搬迁（git mv 保留历史）

| 源 | 目标 |
|----|------|
| `TSY.XX.CADPlugs.Infrastructure\Core\` | `src\AcadKit.Core\Core\` |
| `TSY.XX.CADPlugs.Infrastructure\Events\` | `src\AcadKit.Core\Events\` |
| `TSY.XX.CADPlugs.Infrastructure\Pipeline\` | `src\AcadKit.Core\Pipeline\` |
| `TSY.XX.CADPlugs.Infrastructure\Middlewares\` | `src\AcadKit.Core\Middlewares\` |
| `TSY.XX.CADPlugs.Infrastructure\Bootstrapper\` | `src\AcadKit.Core\Bootstrapper\` |
| `TSY.XX.CADPlugs.Infrastructure\Attributes\` | `src\AcadKit.Core\Attributes\` |
| `TSY.XX.CADPlugs.Infrastructure\ModuleMatcherBuilder.cs` | `src\AcadKit.Core\` |
| `TSY.XX.CADPlugs.Infrastructure\CAD\`（10 个文件） | `src\AcadKit.CadTools\` |
| `TSY.XX.CADPlugs.Infrastructure\docs\` | `docs\` |
| `Model\` | `samples\AcadKit.Samples.Model\` |
| `Service\` | `samples\AcadKit.Samples.Service\` |
| `UI\` | `samples\AcadKit.Samples.UI\` |

### 2.3 删除项
- [ ] `MigrationBackup\` 整个目录（packages.config 迁移残留，git 历史已有备份）
- [ ] `Properties\AssemblyInfo.cs`（SDK 风格自动生成；已核实**不含** AutoCAD 装配级特性，可安全删除）
- [ ] `samples\AcadKit.Samples.Model\AutoMapper\Profiles\` 空目录（业务 Profile 已删空）
- [ ] 旧 csproj / 旧 sln（被新文件替代）
- [ ] `bin\`、`obj\`

---

## 3. 阶段三：csproj SDK 化（3 个项目）

### 3.1 `Directory.Build.props`（仓库根，统一元数据）

```xml
<Project>
  <PropertyGroup>
    <Version>1.0.0</Version>
    <Authors>待填</Authors>
    <Company>待填</Company>
    <Product>AcadKit</Product>
    <Copyright>Copyright © 2026</Copyright>
    <PackageLicenseExpression>MIT</PackageLicenseExpression>
    <RepositoryUrl>https://github.com/待填/acadkit</RepositoryUrl>
    <PackageProjectUrl>https://github.com/待填/acadkit</PackageProjectUrl>
    <PackageRequireLicenseAcceptance>false</PackageRequireLicenseAcceptance>
    <GenerateDocumentationFile>true</GenerateDocumentationFile>
    <NoWarn>$(NoWarn);1591</NoWarn>
    <LangVersion>latest</LangVersion>
    <Deterministic>true</Deterministic>
    <!-- AutoCAD 安装目录：优先环境变量，默认本机安装路径；DLL 不进包（Private=false） -->
    <AcadInstallDir Condition="'$(AcadInstallDir)' == '' AND '$(ACAD_INSTALL_DIR)' != ''">$(ACAD_INSTALL_DIR)</AcadInstallDir>
    <AcadInstallDir Condition="'$(AcadInstallDir)' == ''">C:\Program Files\Autodesk\AutoCAD 2024</AcadInstallDir>
  </PropertyGroup>
</Project>
```

### 3.2 `src\AcadKit.Core\AcadKit.Core.csproj`（轻量版）

依赖面已核实：Core 部分仅用 `ApplicationServices`（Document/DocumentCollection，accoremgd）+ `DatabaseServices`（acdbmgd）+ `Runtime`（accoremgd），**不依赖 acmgd/EditorInput**。

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net48</TargetFramework>
    <RootNamespace>AcadKit</RootNamespace>
    <AssemblyName>AcadKit.Core</AssemblyName>
    <PackageId>AcadKit.Core</PackageId>
    <Title>AcadKit.Core — Event-driven framework for AutoCAD .NET plugins</Title>
    <Description>
      轻量核心：多文档数据隔离、事件风暴治理、撤销重做数据一致性。
      事件总线 + 中间件管线 + 多级缓存 + 生命周期管理，依赖 accoremgd/acdbmgd/acmgd。
    </Description>
    <PackageTags>autocad acad cad plugin framework events pipeline cache undo multidocument</PackageTags>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Newtonsoft.Json" Version="13.0.3" />
  </ItemGroup>
  <ItemGroup>
    <Reference Include="accoremgd">
      <HintPath>$(AcadInstallDir)\accoremgd.dll</HintPath>
      <Private>false</Private>
    </Reference>
    <Reference Include="acdbmgd">
      <HintPath>$(AcadInstallDir)\acdbmgd.dll</HintPath>
      <Private>false</Private>
    </Reference>
  </ItemGroup>
</Project>
```

### 3.3 `src\AcadKit.CadTools\AcadKit.CadTools.csproj`（CAD 工具集）

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net48</TargetFramework>
    <RootNamespace>AcadKit</RootNamespace>
    <AssemblyName>AcadKit.CadTools</AssemblyName>
    <PackageId>AcadKit.CadTools</PackageId>
    <Title>AcadKit.CadTools — CadTools helper library for AutoCAD .NET</Title>
    <Description>
      AcadKit 的 CAD 辅助工具库：实体/块/图层/文字/几何/XRecord/交互选择等静态工具集，
      含键前缀隔离的扩展数据存取。依赖 AcadKit.Core。
    </Description>
    <PackageTags>autocad acad cad utils xrecord entity block layer geometry</PackageTags>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="..\AcadKit.Core\AcadKit.Core.csproj" />
  </ItemGroup>
  <ItemGroup>
    <Reference Include="accoremgd"><HintPath>$(AcadInstallDir)\accoremgd.dll</HintPath><Private>false</Private></Reference>
    <Reference Include="acdbmgd"><HintPath>$(AcadInstallDir)\acdbmgd.dll</HintPath><Private>false</Private></Reference>
    <Reference Include="acmgd"><HintPath>$(AcadInstallDir)\acmgd.dll</HintPath><Private>false</Private></Reference>
    <Reference Include="acdbmgdbrep"><HintPath>$(AcadInstallDir)\acdbmgdbrep.dll</HintPath><Private>false</Private></Reference>
  </ItemGroup>
</Project>
```

### 3.4 `src\AcadKit\AcadKit.csproj`（全量元包，无源码）

SDK 打包时会把 packable 的 ProjectReference 自动转成包依赖，配合 `IncludeBuildOutput=false` 即得纯元包：

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net48</TargetFramework>
    <PackageId>AcadKit</PackageId>
    <Title>AcadKit — 一站式 AutoCAD .NET 插件框架（全量版）</Title>
    <Description>
      AcadKit 全量元包 = AcadKit.Core（事件驱动框架）+ AcadKit.CadTools（CAD 工具集）。
      一次安装即得全部能力；只需核心框架可改装 AcadKit.Core。
    </Description>
    <PackageTags>autocad acad cad plugin framework toolkit</PackageTags>
    <IncludeBuildOutput>false</IncludeBuildOutput>
    <SuppressDependenciesWhenPacking>false</SuppressDependenciesWhenPacking>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="..\AcadKit.Core\AcadKit.Core.csproj" ReferenceOutputAssembly="false" />
    <ProjectReference Include="..\AcadKit.CadTools\AcadKit.CadTools.csproj" ReferenceOutputAssembly="false" />
  </ItemGroup>
</Project>
```

### 3.5 `AcadKit.sln`
- [ ] 纳入 6 个项目：src ×3 + samples ×3
- [ ] 建立 `src`、`samples`、`build` 三个解决方案文件夹
- [ ] 删除旧 sln

---

## 4. 阶段四：命名空间与前缀替换

### 4.1 命名空间映射表

| 旧命名空间 | 新命名空间 | 所在程序集 |
|-----------|-----------|-----------|
| `TSY.XX.CADPlugs.Infrastructure.Core.*` | `AcadKit.Core.*` | AcadKit.Core.dll |
| `TSY.XX.CADPlugs.Infrastructure.Events` | `AcadKit.Events` | AcadKit.Core.dll |
| `TSY.XX.CADPlugs.Infrastructure.Pipeline` | `AcadKit.Pipeline` | AcadKit.Core.dll |
| `TSY.XX.CADPlugs.Infrastructure.Middlewares` | `AcadKit.Middlewares` | AcadKit.Core.dll |
| `TSY.XX.CADPlugs.Infrastructure.Bootstrapper` | `AcadKit.Bootstrapper` | AcadKit.Core.dll |
| `TSY.XX.CADPlugs.Infrastructure.Attributes` | `AcadKit.Attributes` | AcadKit.Core.dll |
| `TSY.XX.CADPlugs.Infrastructure`（根级类型） | `AcadKit` | AcadKit.Core.dll |
| `TSY.XX.CADPlugs.Infrastructure.CAD` | `AcadKit.CadTools` | AcadKit.CadTools.dll |

> 替换顺序：**先长后短**——先替换 `TSY.XX.CADPlugs.Infrastructure.CAD`，再替换其余 `TSY.XX.CADPlugs.Infrastructure`，避免短串先替换污染长串。

### 4.2 替换清单与易漏点

- [x] 全部 `namespace XXX` 声明（src 两项目约 55 文件 + samples）
- [x] 全部 `using TSY.XX.CADPlugs.Infrastructure...` 引用
- [ ] **字符串形式的命名空间/程序集名**（易漏！）：
  - [ ] 全局搜 `"TSY`（带引号）：`ModuleMatcherBuilder`、`AutoRegisterModuleAttribute` 的反射扫描、`InfrastructureBootstrapper` 的程序集遍历逻辑
  - [ ] `nameof()` / `typeof()` 无需改，但日志字符串里的类型全名要改
- [ ] **CadTools.XRecord 内对 Core 的引用**：`Core.CacheKeyHelper` → 同根命名空间下路径不变（`AcadKit.Core.CacheKeyHelper` 相对引用仍成立，需编译验证）
- [x] **缓存前缀后备值**：`CacheKeyHelper` / `InfrastructureConfiguration` 中 `"TSY_XX_CADPlugs"` → `"ACADKIT"`（决策 1.3）
- [x] samples 三个项目同步替换 using（业务命名空间 `Crfsdi.Cabling.*`、`TSY.XX.CADPlugs.Main` 保留不动）
- [x] `Startup.cs` 里 `using TSY.XX.CADPlugs.Infrastructure.Bootstrapper` → `using AcadKit.Bootstrapper`
- [ ] XML 注释中所有 `<see cref>` 与文字提及的旧命名空间

---

## 5. 阶段五：发版前必修项

| # | 事项 | 说明 | 优先级 |
|---|------|------|--------|
| 5.1 | **Init 幂等改增量注册** | 现 `InfrastructureBootstrapper.Init` 幂等返回导致同进程第二插件的模块/中间件静默不注册；改为"进程级只建一次管线，但每次 Init 都把本程序集的模块增量并入"。**多插件共存正是 NuGet 分发的主场景** | 🔴 必修 |
| 5.2 | AutoCAD 引用 `Private=false` | 已在 csproj 模板落实；同时验证输出目录不含 `ac*.dll` | 🔴 必修 |
| 5.3 | Newtonsoft.Json 13.0.3 | 决策 1.5 | 🟡 建议 |
| 5.4 | XML 文档完整性 | `GenerateDocumentationFile=true` 后编译告警（1591 已豁免）；公开 API 注释抽查 | 🟡 建议 |
| 5.5 | 编译验证 | 无 AutoCAD 引用环境下无法本机编译，**必须在装有 AutoCAD 的机器上 VS 全量编译通过**（Debug+Release） | 🔴 必修 |

> 业务层 P1/P2 问题（AutoMapperHelper 重建配置、EntityTypeConverter 调试残留等）属 samples 范畴，不阻塞发版，但建议发版前至少清理 `source==4229` 调试残留——示例代码会被当作"官方推荐写法"效仿。

---

## 6. 阶段六：Samples 工程化

- [ ] 三个 samples 各建 SDK 风格 csproj（net48），`<IsPackable>false</IsPackable>`，`ProjectReference` 指向 src 两项目
- [ ] `AcadKit.Samples.Model`：补 `PackageReference AutoMapper`（版本对齐现用 API）；删除空 `Profiles\` 目录；`AutoMapperHelper`/`TypeConverters` 保留
- [ ] `AcadKit.Samples.UI`：`Startup.cs`（IExtensionApplication 入口）+ `InfrastructureInitializer.cs` 作为**启动配置示例**；`Autodesk.Windows`（AdWindows.dll）引用 `Private=false`
- [ ] samples 引用的外部依赖（Dto/Models/BaseTool/EasyElasticLogger、TSY.XX.CADPlugs.Main.*）不在仓库内——在 samples README 中明示"示例代码演示用法，依赖需自行替换"，或提供可编译的最小 stub
- [ ] samples 命名空间保留业务域（`Crfsdi.Cabling.*`），只改框架 using

---

## 7. 阶段七：打包与发布

### 7.1 `build\pack.ps1`

```powershell
dotnet pack src\AcadKit.Core\AcadKit.Core.csproj -c Release -o artifacts
dotnet pack src\AcadKit.CadTools\AcadKit.CadTools.csproj -c Release -o artifacts
dotnet pack src\AcadKit\AcadKit.csproj -c Release -o artifacts
```

### 7.2 README.md（NuGet 页面首页）
- [ ] 一句话定位 + 三大能力（多文档隔离 / 事件风暴治理 / 撤销一致性）
- [ ] 安装指引：`Install-Package AcadKit`（全量）/ `Install-Package AcadKit.Core`（轻量）
- [ ] 快速上手：`IExtensionApplication.Initialize()` 中调用 Init 的最小示例（参照 samples 的 Startup.cs）
- [ ] 兼容性说明：net48 / AutoCAD 2021–2024（按实际目标版本填写）；引用 `ac*.dll` 需本机装 AutoCAD
- [ ] 老图纸键前缀兼容说明（决策 1.3）
- [ ] 链接 docs 与 samples

### 7.3 本地验证（发布前必做）
- [ ] `artifacts\` 下用 NuGet Package Explorer 检查三包：lib/net48 内容正确、依赖关系正确、XML 文档随包、**无 ac*.dll 混入**
- [ ] 建本地 NuGet source，新建一个测试插件项目分别安装 `AcadKit` 与 `AcadKit.Core`，验证编译 + NETLOAD 加载
- [ ] ~~`AcadKit.Core` 单装在 Core Console（accoreconsole）环境验证可跑~~（已放弃：Core 的 BusinessScope 依赖 acmgd 的 DocumentManager/GetAcadDocument，不再声称 Core Console 兼容）

### 7.4 发布顺序
1. `dotnet nuget push AcadKit.Core.1.0.0.nupkg`
2. `dotnet nuget push AcadKit.CadTools.1.0.0.nupkg`
3. `dotnet nuget push AcadKit.1.0.0.nupkg`（等前两个索引生效后）
4. GitHub 打 `v1.0.0` tag + Release（附 nupkg）

---

## 8. 阶段八：docs 同步

- [ ] 全部 md/html/svg 中的 `AcadKit` → 新命名（注意 fig02 分层图、fig03 依赖图需反映三包结构）
- [ ] docs 新增「NuGet 安装与版本策略」章节
- [ ] 变更记录追加本次重构条目

---

## 9. 验收标准

1. `dotnet build AcadKit.sln -c Release` 全绿（6 项目）
2. `build\pack.ps1` 产出 3 个 nupkg，NuGet Package Explorer 检查通过
3. 新测试插件装 `AcadKit` 后：Init 正常、模块注册、事件管线工作、NETLOAD 无缺失程序集
4. 装 `AcadKit.Core` 的项目引用 `CadTools` 应编译失败（边界正确）
5. 同进程两个插件分别 Init，两边模块都注册成功（5.1 修复的直接验证）
6. 输出目录无 `ac*.dll`、`MigrationBackup`、旧命名空间字符串全局搜索为零

---

## 10. 风险与注意事项

| 风险 | 缓解 |
|------|------|
| 老图纸缓存键兼容（前缀后备值变更） | README + Init 显式配置旧前缀；读回退链已含裸键兜底 |
| 程序集改名导致既有插件引用断裂 | 本次是首次公开发布，无历史包袱；内部既有插件统一迁移 |
| AutoCAD DLL 路径差异（不同版本/机器） | `ACAD_INSTALL_DIR` 环境变量覆盖；README 说明 |
| 元包 `AcadKit` 与 `AcadKit.Core` 同名前缀混淆 | 标题/描述写清"全量元包"与"轻量核心"的区别 |
| samples 外部依赖无法编译 | samples README 明示定位；或最小 stub 保证 sln 可编译 |
