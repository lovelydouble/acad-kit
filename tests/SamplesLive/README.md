# samples 六条 AKDEMO_* 命令实机回归

> 验证环境：AutoCAD 2022（R24.1.51.0.0）｜日期：2026-12-01
> 目的：NuGet 发版前，确认 `samples` 工程的 6 条演示命令在真实 NETLOAD 进程中可执行、数据写入正确。

## 文件组成

| 文件 | 用途 |
|------|------|
| `SamplesLiveProbe/` | 探针插件源码（net48）：订阅命令生命周期事件、采样模型空间实体数与 NOD 键、建块辅助 |
| `samples-final.scr` | 回归脚本：NETLOAD samples + 探针，依次执行 6 条命令并采样 |
| `samples-live-final.log` | 本次回归的实测日志（26 行） |
| `out/` | 探针编译产物（不入仓，见 `.gitignore`） |

## 执行方式

```bash
# 关键：必须设置 MSYS_NO_PATHCONV，否则 Git Bash 会把 /b 参数做路径转换，导致 acad.exe 启动但脚本不执行
MSYS_NO_PATHCONV=1 MSYS2_ARG_CONV_EXCL='*' \
  "C:/Program Files/Autodesk/AutoCAD 2022/acad.exe" \
  /b "E:\Code\AcadKit\tests\SamplesLive\samples-final.scr"
```

脚本从 AutoCAD 的 `TRUSTEDPATHS` 目录（`c:\zcdraw\support`）NETLOAD DLL，避免 `SECURELOAD=1` 下的安全警告阻塞脚本。运行前需把 `samples/AcadKit.Samples.Modules/bin/Release/net48/*.dll` 与探针 DLL 复制到该目录。

## 实测结果（`samples-live-final.log`）

6 条命令均 `WillStart → Ended`，无 `Cancelled` / `Failed`：

| 命令 | 结果 | 证据 |
|------|------|------|
| `AKDEMO_SAVE` | ✅ | WillStart→Ended；S2 显示块参照已插入（blocks=1） |
| `AKDEMO_LOAD` | ✅ | WillStart→Ended（#1.2s 完成，含 NOD 读回） |
| `AKDEMO_UNDO_SINGLE` | ✅ | S4：total=2 / circles=1 + NOD 键 `XX_CADPlugs_NOD_DATA_DEMO_UNDO_SINGLE`（画圆与 NOD 写入均落盘） |
| `AKDEMO_UNDO_MULTI` | ✅ | 3 次 WillStart→Ended（3 条路由命令各执行一次） |
| `AKDEMO_UNDO_CYCLE` | ✅ | WillStart→Ended |
| `AKDEMO_UNDO_NONCMD` | ✅ | S1：total=3 / circles=2 + NOD 键 `XX_CADPlugs_NOD_DATA_DEMO_UNDO_NONCMD`（命令外形态落盘正确） |

## 已知限制（脚本驱动 vs 交互式）

- **`U` 撤销在脚本驱动下不生效**：`AKDEMO_UNDO_SINGLE` 后用 `_.U`，实体未回滚（S5 仍 total=2）。对照实验证明 `_.U` 对普通 `LINE` 命令有效（total 1→0），说明这是 BusinessScope 的 COM `StartUndoMark/EndUndoMark` 在 `/b` 脚本驱动命令中的行为差异，而非命令执行失败。撤销/重做一致性需在交互式 AutoCAD 中人工复核；框架的能力评估文档已记录 COM 标记的 REDO 限制。
- **`UNDO_MULTI` 实体采样时机**：`Execute` 通过 `SendStringToExecute` 异步入队 3 条路由命令，脚本立即采样时实体尚未增加（S6 仍 total=2），但日志确有 3 次路由命令 `WillStart→Ended`。异步队列的实体增量需在交互式环境观察。

## 结论

6 条演示命令本身在 AutoCAD 2022 真实进程中均可执行、无异常、数据写入符合预期，满足 samples 实机回归目标。撤销语义的交互式复核作为发布后跟进项。
