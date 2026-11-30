# 分支说明：feature/primitives-split

> 本文件说明当前分支的定位与用途。仓库整体分支策略见文末。

## 定位

**功能开发分支：Primitives 拆分与配套缺陷修复**

从 `master` 的 `e21f8f3` 分出，承载本轮全部架构拆分与缺陷修复工作。

## 主要改动

1. 新建 `AcadKit.Primitives` 项目：`CacheKeyHelper`、`JsonSerializer<T>`、`IDataSerializer<T>`、`InfrastructureConfiguration`，依赖 Newtonsoft.Json 13.0.3
2. `AcadKit.Core` 通过 `TypeForwarding.cs` 提供类型转发，保持旧插件二进制兼容
3. 修复 `EntityCache` 反序列化恒 null 的 P1 缺陷
4. 实现多插件缓存键自动隔离（程序集身份识别，无需手动 scope），附 17 项断言 + AutoCAD 2022 实机验证
5. 修复命令嵌套深度被无条件清零的 P2 缺陷（CMDACTIVE 判定 + Cancelled/Failed 对称递减）
6. NuGet 元包依赖修正（`PrivateAssets="none"`），4 个 nupkg 已产出但未 push
7. 文档与 25 张 SVG 同步、架构报告风险清单清理、XML 注释警告清零

## 验证

- `tests/KeyIsolationTests`：17/17 通过
- `tests/LiveVerification`：AutoCAD 2022 多插件共存、命令嵌套、CMDACTIVE 实机通过

## 状态

本分支已完成开发并合并到 `master`（2026-11-30）。保留作开发历史记录，不再新增提交。

## 分支策略

| 分支 | 定位 | 说明 |
|------|------|------|
| `master` | 主线 | 稳定版本，拆分后代码 |
| `feature/primitives-split` | 功能分支 | 本分支，拆分与配套修复的开发记录 |
| `backup/pre-primitives-split` | 备份分支 | 拆分前只读存档 |
