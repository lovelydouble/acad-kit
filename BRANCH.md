# 分支说明：master

> 本文件说明当前分支的定位与用途。仓库整体分支策略见文末。

## 定位

**主分支 / 稳定版本线**

本仓库的默认分支。所有经过验证的改动最终合并到这里，对外发布的 NuGet 包以本分支代码为准。

## 当前状态

- 2026-12-02：发布 2.0.0 破坏性主版本：Primitives 类型命名空间统一为 `AcadKit.Primitives`，移除类型转发
- 2026-11-30：fast-forward 合并 `feature/primitives-split`（`82318d3`），完成 Primitives 拆分及配套缺陷修复
- 拆分前的代码基线保存在 `backup/pre-primitives-split`（`e21f8f3`），只读存档
- 4 个项目：`AcadKit`（元包）+ `AcadKit.Primitives` + `AcadKit.Core` + `AcadKit.CadTools`
- 含 `tests/` 测试工程（17 项键隔离断言 + AutoCAD 实机验证脚本）

## 合并内容摘要

- `AcadKit.Primitives` 拆分；2.0 起移除类型转发，Primitives 类型改用 `AcadKit.Primitives` 命名空间
- 修复 `EntityCache` 反序列化恒 null、多插件缓存键冲突、命令嵌套深度无条件清零
- 多插件键自动隔离（程序集身份识别，无需手动 scope）
- NuGet 元包依赖修正；4 个 nupkg 已产出但未 push
- 文档与 25 张 SVG 同步、架构报告风险清单清理、XML 注释警告清零

## 分支策略

| 分支 | 定位 | 说明 |
|------|------|------|
| `master` | 主线 | 本分支，稳定版本 |
| `feature/primitives-split` | 功能分支 | 拆分与配套修复的开发记录（已合并） |
| `backup/pre-primitives-split` | 备份分支 | 拆分前只读存档 |
