# 三大能力评估：多文档隔离 · 事件风暴治理 · 撤销重做一致性

> 本框架的设计初衷是解决 AutoCAD 二次开发的三大难题。本文逐项对照源码核证当前实现是否具备这些能力，并给出完整度评级与残留缺口。
>
> 配套总报告：[`index.html`](./index.html) / [`README.md`](./README.md)

## 结论速览

| # | 能力 | 判定 | 完整度 | 一句话 |
| --- | --- | --- | --- | --- |
| 1 | 多文档数据隔离 | ✅ 已具备 | ★★★★★ (4.5/5) | 系统性防线：指针映射 + 世代号防 ABA + 全链路按 IntPtr 分桶 |
| 2 | 事件风暴治理 | ✅ 已具备 | ★★★★☆ (4/5) | 命令内风暴治理完整（合并 + 源头过滤 + 降级守护）；命令外固定立即直投、无节流 |
| 3 | 撤销重做数据一致性 | ⚠️ 基本具备 | ★★★☆☆ (3.5/5) | 机制存在且有深度，但属"约定式"实现：强依赖调用方主动使用 Scope API，REDO 有已知残留 |

---

## 1. 多文档数据隔离 —— ✅ 已具备

### 源码证据

| 证据 | 位置 | 说明 |
| --- | --- | --- |
| 指针映射注册表 | `Core/Registry/DatabaseRegistry.cs` | 维护 `IntPtr → Database` 全局映射（O(1)），统一订阅 `DocumentCreated / DocumentToBeDestroyed`，避免各 CacheManager 重复订阅 |
| **世代号防 ABA** | 同上（类注释 + `OnDocumentCreated` / `OnDocumentToBeDestroyed`） | 文档关闭/创建世代号 +1；CacheEntry 保存创建时世代号，读取时比对——指针被复用时新文档世代号必然大于旧条目，验证失败。销毁时递增后保留作"墓碑" |
| 业务上下文隔离 | `Core/Registry/DocumentContextRegistry.cs` | `ConcurrentDictionary<IntPtr, ConcurrentDictionary<string,object>>` 外层按文档分桶；文档销毁时由 DatabaseRegistry 回调 `Cleanup(ptr)` |
| 缓存条目隔离 | `Core/Caching/CacheManager.cs`（容器定义） | 容器内 `ConcurrentDictionary<IntPtr, CacheEntry<T>>` —— 每个数据库一份条目表；`LoadLocks`、`FlushRetryCount` 同样按 IntPtr |
| 事件缓冲隔离 | `Events/EventHub.cs`（`_coalescing` 字段） | 合并缓冲 `_coalescing` 按文档指针 IntPtr 分桶，纪律①"不跨文档" |
| 失效请求隔离 | `Middlewares/CacheInvalidationMiddleware.cs` | `_pendingInvalidation` 为 `Database` 集合，按图纸批量失效 |
| 热重载预填充 | `DatabaseRegistry.Initialize()` | Init 时遍历已打开文档补映射，覆盖热重载场景 |

### 判定

隔离不是"某个类里做了隔离"，而是**贯穿全链路的统一维度**：注册表、缓存、事件缓冲、失效队列全部以 `Database` 指针为隔离键，且用世代号系统性防住了指针复用（ABA）这一 AutoCAD 多文档场景最阴险的坑。文档销毁路径上还有事件取消订阅 + 上下文清理的对称释放。

### 残留缺口

1. **隔离键是指针而非文档身份**：安全性完全依赖世代号防线。若 Shutdown 异常中断导致世代号字典被清而缓存残留，防线退化为裸指针比对。
2. **弱约束 API**：所有接口靠调用方传入正确的 `db`，框架不校验"当前活动文档"；业务误传其他文档的 db 无护栏。
3. `RuntimeCache` / `EntityCache` 的清理时机依赖文档事件回调，若宿主以非标准路径关闭文档（崩溃恢复），可能残留到下一次 CleanupDocument。

---

## 2. 事件风暴治理 —— ✅ 已具备（命令内完整，命令外按契约不治理）

### 源码证据（`Events/EventHub.cs`）

| 机制 | 位置 | 说明 |
| --- | --- | --- |
| **命令边界合并** | `Events/EventHub.cs`（P0′ 合并区） | 命令进行中 `ObjectModified` 按 `Handle` 去重缓冲，`CommandEnded` 冲刷一次：拖拽风暴从"每条事件走管道"降为"每唯一实体走一次" |
| 冲刷顺序保证 | 同上（`Publish` / 冲刷入口） | 冲刷严格**先于** CommandEnded 分发，使采集落在命令撤销步内 |
| **源头过滤** | 同上（对象事件入口） | 非实体对象（Xrecord/DBDictionary——框架自身 Flush 的自写噪音）在事件源头 no-op，下游全程不跑 |
| 兴趣预检 | 同上（`Publish` 门禁） | `HasInterest(eventType)` 无订阅者直接 return，不进管道 |
| **降级守护** | 同上（`CanOptimizeObjectEvents`） | 一旦存在逐事件消费者，全局退回逐事件投递，保证语义不因优化而变 |
| 取消对称递减 | `Events/EventHub.cs` | 新增 `CommandCancelled`/`CommandFailed` 订阅，像 `CommandEnded` 一样对称递减深度并丢弃回滚命令的缓冲；嵌套/透明命令仅根命令清零 |
| 文档销毁清桶 | 同上（文档销毁回调） | 纪律④：文档销毁即移除该文档的合并缓冲桶 |
| 一致性契约 | 同上（类注释） | 投递固定"立即直投"，**不提供 Idle/Debounce/Throttle**；削峰职责全部由合并缓冲承担 |

### 判定

对 AutoCAD 事件风暴的主战场——**命令执行期间的高频 `ObjectModified`（拖拽、夹点编辑、批量修改）**——治理是完整且深思熟虑的：去重合并 + 源头过滤 + 冲刷时机与撤销步对齐 + 降级守护保语义 + 取消对称递减保鲁棒。这是有意识的设计（"五纪律"注释），不是碰巧能用。

### 残留缺口

1. **命令上下文之外的风暴不治理**：非命令期间的对象修改（LISP 脚本、`Application.Idle` 期间的后台写库、第三方模态工具）逐条立即直投。这是文档明示的契约而非缺陷，但意味着"风暴治理"的覆盖域 = 命令边界内。
2. 只有 `ObjectModified` 参与合并；`ObjectErased/ObjectAppended` 仅源头过滤、不缓冲（这两类天然低频，影响有限）。
3. 合并激活依赖配置开关 + `CanOptimizeObjectEvents`，逐事件消费者一旦注册，合并全部失效——性能回退是"全有或全无"，没有按订阅粒度的部分合并。

---

## 3. 撤销重做数据一致性 —— ⚠️ 基本具备（约定式实现，有已知残留）

### 源码证据

| 机制 | 位置 | 说明 |
| --- | --- | --- |
| **同撤销步写入** | `Core/Context/BusinessScope.cs`（`Start` / `Dispose` / `Flush`） | 进入时 `StartUndoMark`、Dispose 中 `EndUndoMark`，保证"实体改动 + NOD 业务数据写入"落在同一撤销步，一起回滚 |
| **UNDO/REDO 无条件失效** | `Middlewares/CacheInvalidationMiddleware.cs` | 对 `UNDO/U/REDO/MREDO/OOPS` **不依赖嵌套深度**直接执行三步（幂等），保证任何情况下撤销后缓存一定失效 |
| 三步失效序列 | 同上 | ① `DiscardPendingChanges`（丢弃待写脏数据，防止旧值回写已回滚的库）→ ② `Invalidate`（条目置 Stale，下次读取从 NOD 重载）→ ③ `RuntimeCacheManager.CleanupDocument`（清运行时缓存与实体引用） |
| 命令深度对称递减 | `Middlewares/CacheInvalidationMiddleware.cs`、`Events/EventHub.cs` | `CommandWillStart` 仅根命令清零（嵌套保留外层）；`Ended`/`Cancelled`/`Failed` 对称递减且幂等，从源头避免深度残留与缓存提前冲刷 |
| 事件抑制 | `Core/Context/EventSuppressor.cs` | 抑制框架自身写库产生的事件回流，避免自我风暴 |
| 作用域谱系 | `OperationScope / BusinessScope / NonCommandScope / MultipleStepsScope` | 撤销标记被抽象为可组合的作用域原语，覆盖单步、业务配对、非命令、多步场景 |

### 判定

机制链路完整且防御纵深可观（无条件失效 + 取消对称递减 + 脏数据丢弃三重防线），特别是对"命令取消导致深度残留进而废掉 UNDO 失效"这类边角的覆盖，说明作者真实踩过坑。

但它是**"约定式"而非"强制式"**的一致性：

### 残留缺口

1. **REDO 不重建撤销标记**（源码注释自认）：`BusinessScope` 类注释 —— 撤销分组是 COM 撤销标记，**REDO 时不会重建标记**。多步撤销的"分组"语义在重做一次后退化，用户可能拿到与业务预期不一致的回滚粒度。
2. **读时修复（lazy）语义**：UNDO 后只置 `IsStale`，数据靠下次读取回源 NOD；若业务方在失效前持有旧对象引用（`RuntimeCache` 的实体强引用已清，但业务侧自行持有的引用不受控），仍可能读到撤销前的数据。
3. **依赖调用方纪律**：`CadTools` 的写操作默认不建立撤销标记、不包裹 `EventSuppressor`——一致性只在使用 `BusinessScope` 等原语时成立。框架未提供"写路径强制要求 Scope 上下文，否则抛异常"的护栏。
4. **命令名匹配的脆弱性**：UNDO 识别靠 `GlobalCommandName` 字符串枚举（已覆盖 UNDO/U/REDO/MREDO/OOPS），第三方自定义命令内部调 `doc.SendStringToExecute("._UNDO ")` 之类的包装场景需逐一验证（GlobalCommandName 通常稳定，风险低但非零）。

---

## 总评

**三大能力均已实现，且实现深度明显高于"能用"水准**——世代号防 ABA、合并缓冲五纪律、UNDO 无条件失效 + 取消对称递减等细节，都是对 AutoCAD 多文档/事件/撤销体系真实痛点有过深入理解后才写得出的防御。

能力间的落差在于**强制力**：

- 多文档隔离、事件风暴治理是**框架内建**的——业务方不参与也自动生效；
- 撤销一致性是**合作式**的——业务方必须主动把写操作包进 Scope API，漏包即不一致。

若要把第三项拉齐到前两项的水准，优先级建议：① 在 `CadTools` 写路径内检测"无活跃 BusinessScope 则抛异常/记录警告"（把约定变强制）；② 评估 REDO 重建标记的可行性或至少在文档中显著标注该限制。
