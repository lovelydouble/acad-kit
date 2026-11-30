# AcadKit

面向 AutoCAD .NET 插件开发的事件驱动基础设施框架，解决插件开发的三大核心难题：

| 难题 | AcadKit 方案 |
|------|-------------|
| **多文档数据隔离** | DatabaseRegistry 指针→世代号映射（防 ABA 复用），全链路按文档分桶 |
| **事件风暴治理** | EventHub 命令边界合并缓冲 + 源头噪音过滤 + 降级守护，中间件管线统一调度 |
| **撤销重做数据一致性** | BusinessScope 同撤销步写入 + Undo/Redo 无条件三步失效 |

## 包组成

| 包 | 内容 | 适用场景 |
|----|------|---------|
| **AcadKit** | 全量元包 = AcadKit.Primitives + AcadKit.Core + AcadKit.CadTools | 常规插件开发（推荐） |
| **AcadKit.Core** | 轻量核心：事件总线、中间件管线、多级缓存、生命周期管理 | 只要框架能力，不需要 CadTools 工具集 |
| **AcadKit.CadTools** | CAD 辅助工具库：实体/块/图层/文字/几何/XRecord/交互，扩展数据存取内置键前缀隔离 | 按需单独引用（自动带入 AcadKit.Primitives，不依赖整个 Core） |
| **AcadKit.Primitives** | 共享原语：缓存键生成、XRecord 序列化契约、全局配置 | Core 与 CadTools 的共同基础；一般无需直接引用 |

## 安装

```powershell
# 全量（推荐）
Install-Package AcadKit

# 只要核心框架（轻量）
Install-Package AcadKit.Core

# 只要 CAD 工具集（不带整个框架核心）
Install-Package AcadKit.CadTools
```

## 快速上手

在插件入口（`IExtensionApplication`）中一行初始化：

```csharp
using Autodesk.AutoCAD.Runtime;
using AcadKit.Bootstrapper;

public class Startup : IExtensionApplication
{
    public void Initialize()
    {
        // 自动扫描本程序集：注册 [AutoRegisterModule] 模块与 [AutoRegisterDataModel] 数据模型
        InfrastructureBootstrapper.Init();
    }

    public void Terminate()
    {
        InfrastructureBootstrapper.Terminate();
    }
}
```

多程序集 / 分层架构：

```csharp
InfrastructureBootstrapper.Init(new[]
{
    typeof(MyDto).Assembly,      // 数据模型层
    typeof(MyModule).Assembly    // 业务模块层
});
```

多插件共存：每个插件各自调用 `Init()` 即可——进程级组件只装配一次，
各插件程序集的模块与数据模型会**增量注册**，互不影响。

业务模块示例（更多见 [samples](samples/)）：

```csharp
[AutoRegisterModule]
public class MyModule : ModuleEventBase
{
    public override int Order => 10;

    protected override void OnObjectModified(Database db, ObjectModifiedArgs args)
    {
        // 实体修改事件已按文档隔离、按命令边界合并
        // 中间事件只采集、不写库；写库请用 OnCommandEnded 或 NonCommandScope.Execute
    }
}
```

## 兼容性

- **目标框架**：.NET Framework 4.8
- **AutoCAD 版本**：2021–2024（ac*.dll 需本机安装 AutoCAD，引用不随包分发）
- 引用 AutoCAD 程序集时请保持 **Copy Local = False**
- 第三方依赖：仅 Newtonsoft.Json（经 AcadKit.Primitives 带入，各包一致）

## 扩展数据键前缀隔离

框架所有写入图纸的自定义键（NOD / 实体扩展字典 / XRecord）自动携带插件前缀，
用于隔离多插件数据。**请务必在调用 Init 之前设置唯一前缀**（用插件名或公司缩写）：

```csharp
// ★ 所有配置项必须在 Init 之前设置
InfrastructureConfiguration.CustomCacheKeyPrefix = "MY_PLUGIN";
InfrastructureBootstrapper.Init(new[] { typeof(Startup).Assembly });
```

`Init()` 会把这一刻的前缀**快照**绑定到当前插件的程序集，之后所有键生成按"数据模型类型
所在程序集"或"调用栈中的插件程序集"解析该快照。因此：

- 后加载插件改写 `CustomCacheKeyPrefix` **不会影响**先加载插件的读写；
- 插件在命令、Application/Document 事件、Ribbon 回调、定时器、异步 continuation 中
  直接调用 `NodCache` / `EntityCache` / `CadTools.XRecord` 即可，**无需手动包任何 scope**；
- 泛型缓存 API（`CacheManager<T>`、`EntityCache.GetData<T>/SetData<T>`）用
  `typeof(T).Assembly` 查表，零栈扫描；无泛型参数的 API 走调用栈探测；
- 注册表为空时回退到 static 前缀（旧版本行为），单插件时走快路径零栈扫描。

若两个插件共用同一数据模型程序集且未显式设置前缀，该共享程序集按第一个登记它的插件前缀归属。
未配置前缀时使用后备值 `ACADKIT`；多插件均不配置时按各自程序集名自动隔离。

## 文档

- [架构分析报告（25 图）](docs/index.html)
- [三大能力评估](docs/capability-assessment.md)
- [发版改造清单](docs/nuget-release-plan.md)
- [示例代码](samples/)

## License

[MIT](LICENSE) © 2026 luckychen
