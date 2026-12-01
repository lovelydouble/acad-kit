# AcadKit：一个面向 AutoCAD .NET 插件开发的事件驱动基础设施框架

> 关键词：AutoCAD 二次开发、.NET Framework、事件驱动、多文档隔离、事件风暴、撤销重做一致性、NuGet

## 一、为什么又造一个轮子

做过 AutoCAD .NET 插件开发的同学，大概率都踩过这三个坑：

**坑一：多文档（MDI）数据串台。** 插件一般用静态字典缓存业务数据，键常常是 `Database` 对象或其 `UnmanagedObject`（IntPtr）。但 AutoCAD 关闭文档后，**同一块非托管内存指针会被新文档复用**（ABA 问题）——你打开第二张图，读到的可能是第一张图残留的缓存。轻则数据显示错乱，重则把 A 图的数据写进 B 图。

**坑二：事件风暴。** 订阅 `Database.ObjectModified` 之后你会发现：一次 MOVE 命令拖动 500 个实体，就触发 500 次事件；某些命令执行期间事件量轻松破万。在事件里做业务处理（哪怕只是刷新 UI），界面直接卡死。更麻烦的是事件里还混着大量非实体噪音（图层表记录、字典对象被内部触碰等）。

**坑三：撤销/重做后数据不一致。** 业务数据通常以 XRecord 写进图纸 NOD（Named Objects Dictionary）。用户在命令中途按 Ctrl+Z，AutoCAD 会回滚实体改动和 XRecord 写入，但**你内存里的缓存不会自动回滚**——缓存与图纸从此脱节，之后读到的全是脏数据。

这三个问题彼此纠缠，几乎每个有点规模的插件都要各自造一遍轮子。AcadKit 就是把这三套轮子收敛成的一个统一基础设施框架——可以粗略理解为 **"AutoCAD 插件界的 ASP.NET Core"**：事件总线 + 中间件管线 + 多级缓存 + 生命周期管理 + 约定式装配。

框架已在实际生产项目（电缆敷设设计插件）中打磨验证，当前 `src/` 下 57 个源文件 / 18,584 行，按四个 NuGet 包组织（源码见仓库；发版进度详见发版清单）：

| NuGet 包            | 内容                                  | 适用场景       |
| ------------------ | ----------------------------------- | ---------- |
| `AcadKit`          | 全量元包 = Primitives + Core + CadTools   | 常规插件开发（推荐） |
| `AcadKit.Core`     | 轻量核心：事件总线、中间件管线、多级缓存、生命周期           | 只要框架能力     |
| `AcadKit.CadTools` | CAD 辅助工具库（实体/块/图层/XRecord/交互等静态工具集） | 按需单独引用     |
| `AcadKit.Primitives` | 共享原语：缓存键生成、XRecord 序列化契约、全局配置       | Core/CadTools 共用 |

目标框架 .NET Framework 4.8，支持 AutoCAD 2021–2024，第三方依赖仅 Newtonsoft.Json。

## 二、总体架构：七层同步事件驱动

```
┌─────────────────────────────────────────────────────────┐
│ L7 业务层     你的插件模块（ModuleEventBase 子类）         │
├─────────────────────────────────────────────────────────┤
│ L6 CadTools   AcadKit.CadTools：实体/XRecord/交互工具集    │
├─────────────────────────────────────────────────────────┤
│ L5 核心能力   多级缓存 / 撤销作用域 / 会话与上下文           │
├─────────────────────────────────────────────────────────┤
│ L4 中间件     操作作用域 → 性能监控 → 缓存失效 → 审计日志    │
├─────────────────────────────────────────────────────────┤
│ L3 管线       EventPipeline：事件编排、按文档路由分发        │
├─────────────────────────────────────────────────────────┤
│ L2 事件集线器  EventHub：订阅管理、噪音过滤、命令边界合并    │
├─────────────────────────────────────────────────────────┤
│ L1 装配       InfrastructureBootstrapper：约定式自动装配    │
├─────────────────────────────────────────────────────────┤
│ L0 宿主       AutoCAD（accoremgd / acdbmgd / acmgd）      │
└─────────────────────────────────────────────────────────┘
```

几个关键设计决策：

- **全链路同步**。AutoCAD API 天然要求主线程 + 文档锁，异步只会徒增复杂度。框架所有事件投递都是同步直投，风暴削峰靠"合并"而不是"节流/异步队列"。
- **一切按文档分桶**。从事件合并缓冲、缓存容器到会话上下文，第一维键永远是文档（IntPtr + 世代号），从结构上杜绝跨文档串台。
- **约定优于配置**。模块、数据模型、中间件全部通过特性（`[AutoRegisterModule]`、`[AutoRegisterDataModel]`）声明，`Init()` 扫描程序集自动装配。

## 三、多文档数据隔离：世代号防 ABA

核心组件是 `DatabaseRegistry`：维护 **IntPtr → (Database, Generation)** 的映射。

```
文档 A 打开   → 注册 (0x1F3A0000, gen=1)
文档 A 关闭   → 移除指针映射，但保留"墓碑"：0x1F3A0000 → gen=2
文档 B 打开   → 指针复用 0x1F3A0000，创建事件再 +1 → gen=3
              → 残留 CacheEntry(gen=1) 三重校验失败，不会命中
```

内部容器以 `IntPtr` 为第一维键（`ConcurrentDictionary<IntPtr, CacheEntry<T>>` 等），世代号作为条目校验条件而非复合键的一部分：`entry.Generation == 当前世代 && !entry.IsStale` 才允许命中。即使指针复用，旧世代的数据也永远不会被新文档读到。`DocumentToBeDestroyed` 时还会做对称清理（上下文、合并缓冲、中间件静态集合）。

## 四、事件风暴治理：合并，而不是限流

事件治理的思路是**在命令边界上合并**，分五道纪律：

1. **源头过滤**：非实体对象（表记录、字典、材质等）的修改事件直接在 EventHub 订阅层丢弃，不进管线；
2. **缓冲去重**：命令执行期间，`ObjectModified` 按实体 Handle 去重缓冲——同一个实体被改 100 次，业务只看到 1 次；
3. **边界冲刷**：`CommandEnded` 时把缓冲里的事件一次性有序冲刷给业务模块；
4. **降级守护**：框架探测到环境不支持优化（`CanOptimizeObjectEvents` 为假）时自动降级为逐条直投，行为正确性优先；
5. **取消对称递减**：Esc 取消（或命令失败）触发 `CommandCancelled` / `CommandFailed` 时，框架像 `CommandEnded` 一样对称递减深度并丢弃该命令的合并缓冲（命令已回滚，不发布失效事件）；嵌套/透明命令保留外层深度。深度不会残留，缓冲也不泄漏。

效果：一次拖动 500 实体的 MOVE 命令，业务模块收到的不是 500 次回调，而是**命令结束时一批 500 个 Handle 的合并通知**。缓存失效等廉价操作仍在事件当时打标（保证撤销步内一致性），昂贵的业务处理推迟到命令边界——廉价与昂贵各得其所。

投递语义被刻意固定为"立即直投"作为一致性契约：这是撤销一致性的前提（中间事件必须在命令撤销步内即时可见），削峰职责全部交给合并缓冲承担。

## 五、撤销/重做一致性：三层防线

这是最见功力的一层，框架给了三道防线：

### 防线一：业务作用域，把"实体改动 + 数据写入"绑进同一个撤销步

`BusinessScope` 进入时开启 COM 撤销标记（`StartUndoMark`），期间所有实体改动和 NOD 写入同属一个撤销组；Dispose 时（try/finally 兜底）关闭标记。用户按一次 U，实体和数据**一起**回滚，不会出现"实体没了数据还在"。

```csharp
using (BusinessScope scope = BusinessScope.Start(db))
{
    AppendCircle(db, doc, Point3d.Origin, 50);            // 实体改动
    RuntimeCacheService<DemoDto, DemoModel>.SaveSingle(   // NOD 写入
        db, model, "DEMO_KEY", (m, d) => m.MapTo<DemoModel, DemoDto>());
    scope.Flush();                                        // 撤销组内同步落盘
}
```

命令外（非模态窗体回调）用 `NonCommandScope.Execute(db, ...)`，自动搞定文档锁、事件抑制、撤销标记、落盘四件样板。

### 防线二：分步作用域，解决 COM 标记的 REDO 先天缺陷

COM 撤销标记有个深坑：**UNDO 会消费标记，REDO 只重放数据不重建标记**——多次操作逐条反复撤销/重做时，第二次撤销会越过标记多撤销。框架如实把这个限制写进了 API 文档，并给出唯一可靠的解法：**每条业务 = 一条顶层命令 = 一个命令撤销组**（命令级 UNDO/REDO 由 AutoCAD 原生机制保证，REDO 正确重建）。

`MultipleStepsScope` 提供两个入口：

```csharp
// 纯数据多次操作：排队 3 条，每条一个撤销组，可逐条反复 U/REDO
for (int i = 1; i <= 3; i++)
{
    int step = i;
    MultipleStepsScope.Execute(db, targetDb => { /* 第 step 条改动 */ });
}

// 多轮循环交互（选点→改动→选点→……，所见即所得，ESC 结束无空撤销步）
MultipleStepsScope.RunCycle(db,
    interact: targetDb => /* 选点，返回 null 结束 */,
    modify: (targetDb, data) => /* 在独立命令撤销组内改动 */);
```

为什么不能用 `while` 循环 + `SendCommand`？因为编辑器交互提示（`GetPoint` 等阻塞输入）与命令排队共用同一输入通道，当前提示未结束时排队的 ESC 会误杀提示——所以"交互"与"发命令"必须分配在不同的命令执行周期，由命令队列驱动循环，这是框架帮你踩平的又一个坑。

### 防线三：缓存失效中间件，Undo/Redo 无条件三步失效

`CacheInvalidationMiddleware` 监听命令流，遇到 `UNDO / U / REDO / MREDO / OOPS` 无条件执行：

```
DiscardPendingChanges（丢弃挂起变更）→ Invalidate（标脏全部缓存）→ CleanupDocument（清理会话上下文）
```

撤销发生后，任何缓存读取都会因为"脏标记"穿透到 NOD 重新加载——而 NOD 里的 XRecord 已被 AutoCAD 原生撤销机制回滚，内存数据与图纸状态**自动收敛一致**，业务代码零感知。

## 六、多插件共存：键前缀四域隔离

框架（以及使用框架的各个插件）写进图纸的自定义键——NOD 数据、实体扩展字典、XRecord——全部自动携带插件前缀，四个存储域各自独立：

```
{前缀}_NOD_DATA_{key}        缓存层 NOD 数据
{前缀}_EXTENSION_DATA_{key}  缓存层实体扩展数据
{前缀}_XREC_NOD_{key}        XRecord 直存 · 文档级
{前缀}_XREC_EXT_{key}        XRecord 直存 · 实体级
```

默认前缀 `ACADKIT`，可通过 `InfrastructureConfiguration.CustomCacheKeyPrefix` 自定义。裸键 / 旧前缀回退**只在 `CadTools.XRecord` 直存读取路径**生效（先查前缀键、未命中再查裸键与 `LegacyCacheKeyPrefix`），写入永远写新前缀；`NodCache`、`EntityCache`、`RuntimeCache` 不提供旧键回退。`ClearAllData` 默认只清本前缀的键，不会误伤同图其他插件的数据。

多插件共存的另一个关键修复是**增量装配**：进程级组件（事件订阅、中间件链）只装配一次，但每个插件各自调用 `Init()` 时，其程序集的模块和数据模型会增量并入——不存在"第二个插件的模块静默丢失"的陷阱。

## 七、十分钟上手

**1. 安装**（AutoCAD 的 ac*.dll 按 Autodesk 许可不随包分发，引用本机 AutoCAD 安装目录并保持 Copy Local = False）：

```powershell
Install-Package AcadKit
```

**2. 初始化**（先设唯一前缀，再传入包含模型/模块的程序集；仓库示例见 `samples` 的 `InfrastructureInitializer.cs`）：

```csharp
public class Startup : IExtensionApplication
{
    public void Initialize()
    {
        InfrastructureConfiguration.CustomCacheKeyPrefix = "MY_PLUGIN";
        InfrastructureBootstrapper.Init(new[]
        {
            typeof(CableDto).Assembly,     // 示意：数据模型层
            typeof(CableModule).Assembly   // 示意：业务模块层
        });
    }
    public void Terminate() => InfrastructureBootstrapper.Terminate();
}
```

> 下文 `CableDto` / `CableModule` 是示意类名；仓库示例中对应 `DemoDto` / `DemoEvent`、`SimpleDemoEvent`。

**3. 声明数据模型**（DTO 打特性，自动纳入缓存失效管理）：

```csharp
using System;
using AcadKit.Attributes;

[Serializable, AutoRegisterDataModel]
public class CableDto
{
    public string Name { get; set; }
    public long BlockRefHandle { get; set; }   // 实体以 HandleId 解耦
}
```

**4. 声明事件模块**（事件已按文档隔离、按命令边界合并）：

```csharp
[AutoRegisterModule]
public class CableModule : ModuleEventBase
{
    public override string Name => "电缆模块";   // 抽象成员，必须实现
    public override int Order => 10;

    protected override void OnObjectModified(Database db, ObjectModifiedArgs args)
    {
        // 实体修改事件已按文档隔离、按命令边界合并；中间事件只采集、不写库
    }
}
```

**5. 读写业务数据**（示例门面 `RuntimeCacheService<TDto,TModel>`：内存 Model 缓存 → DTO 缓存（NOD / 实体扩展字典）→ 图纸存储；写路径"更新缓存 + 同步 Flush"）：

```csharp
[CommandMethod("SAVE_CABLE")]
public void SaveCable()
{
    var db = Application.DocumentManager.MdiActiveDocument.Database;
    using (var scope = BusinessScope.Start(db))
    {
        RuntimeCacheService<CableDto, CableModel>.SaveSingle(
            db, model, "CABLE_001", (m, d) => m.MapTo<CableModel, CableDto>());
        scope.Flush();
    }
}
```

## 八、文档与示例

仓库随附一套完整的架构文档（`docs/` 目录）：

- **架构分析报告**：25 张原创架构图（分层图、类图、时序图、数据流图、部署图、状态机等），覆盖每个子系统的设计细节；
- **三大能力评估**：逐项源码证据的能力核证（多文档隔离 4.5/5、事件治理 4/5、撤销一致性 3.5/5，失分项也如实列出）；
- **可运行示例**（`samples/` 目录）：AutoMapper 实体↔DTO（HandleId 解耦）双向映射、RuntimeCacheService 三级缓存读写、四种撤销形态（单步/多步/循环交互/命令外）的完整命令示例。

## 九、写在最后

AcadKit 的设计哲学可以归纳为三句话：

1. **一致性优先于性能**——投递端绝不限流，削峰靠合并；缓存失效宁多勿少，脏读是不可接受的事故；
2. **限制如实写进文档**——COM 撤销标记的 REDO 缺陷、多插件前缀约定，每个坑都标明边界并给出绕行方案，而不是假装不存在；
3. **业务代码应该只剩业务**——事件治理、文档隔离、撤销一致这些"基础设施焦虑"，应该像 ASP.NET Core 的 Kestrel 一样，装好就在，不用就想不起来它。

如果你也在做 AutoCAD 二次开发，欢迎试用、提 Issue。框架采用 MIT 协议；四个 NuGet 包已打包产出，正式推送发布尚在进行中（发版进度见 `docs/nuget-release-plan.md`）。

---

*本文配图可参考仓库 `docs/diagrams/` 下的 25 张架构图（SVG 格式），发布时按需上传。*
