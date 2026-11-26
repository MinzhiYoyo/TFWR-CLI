---
name: tfwr-cli
description: 通过 tfwr CLI 读取《The Farmer Was Replaced》状态、部署并运行项目脚本、检索官方文档与提示。需要在 Windows 上操作游戏、写游戏脚本或排查 tfwr 问题时使用。
version: 1.0.0
---

# TFWR CLI SKILL

## 何时使用

- 玩家或 Agent 需要读取游戏状态、网格、科技树、规则或输出。
- 需要把项目目录里的脚本部署到当前存档并运行。
- 需要检索本机游戏官方文档，或获取下一步解锁建议。
- 需要诊断 `tfwr` 与 GameRunTime 的连接或安装问题。

## 先决条件

1. 游戏已启动并**手动加载存档**。CLI 不模拟鼠标/键盘，不能替你点击菜单或读档。
2. GameRunTime 已注入，`tfwr status` 显示在线。
3. 项目目录有 `config.json`，至少包含 `src`、`include`、`entry`、`backup_dir`。

发布包安装后，`tfwr.exe` 位于：

```text
%LOCALAPPDATA%\tfwr\bin\tfwr.exe
```

如果 PATH 中没有 `tfwr`，直接使用上面的绝对路径。

## 安装自检

```powershell
tfwr doctor --installation-only --json
tfwr doctor --json
```

- `--installation-only` 不要求游戏在线，检查安装清单、游戏目录、BepInEx、GameRunTime、CLI、Documents 与 SKILL。
- `tfwr doctor --json` 在游戏加载存档后运行，检查端口、`/ping`、`/health`、`api_version`、存档与文档路径。

失败时把 `doctor --json` 输出和 `%LOCALAPPDATA%\tfwr\logs\install.log` 一起报告。

## 首选流程

```powershell
tfwr doctor
tfwr state --json
tfwr grid --summary --json
tfwr progress --json
tfwr deploy
tfwr run --timeout 60 --until-done --json
tfwr stop
```

脚本与 Agent 使用 `--json`；人类可读输出不保证稳定。

### 运行与等待（Agent 必读）

- 不要用 `Start-Sleep` / `sleep` 轮询同步。
- 启动并等待：`tfwr run --timeout 60 --until-done --json`。
- 已经启动的 job：`tfwr wait --job <id> --max-wait 120 --json`。
- `--until-done` / `wait` 在 `completed`、`failed`、`stopped`、`paused` 时返回；运行时错误是 `paused + error`，不会永久阻塞。默认 job 保持暂停，后续用 `tfwr stop` 清理；加 `--stop-on-error` 可直接停止。
- `--timeout` / `--game-time` 是执行预算，到点由 GameRunTime 主动停止 job。
- `--max-wait` 只是 CLI 等待上限，不停止 job；不设置时 `--until-done` / `wait` 会一直等待。游戏暂停时 `--game-time` 不推进，建议同时设置 `--max-wait`。
- 文档推荐显式设置预算，避免 Agent 无限阻塞。
- 需要把脚本错误变成非零退出码时加 `--fail-on error`；到点停止默认是正常结果 `outcome=timeout`。
- `tfwr rate --window 60 --clock game --items wood --json` 返回库存净变化和每分钟速率；净变化不是累计获得量。

## 写代码

1. 只编辑项目 `src/` 下的源码。
2. 运行 `tfwr validate` 或直接 `tfwr run`；语法错误会带行号与列号。
3. 用 `tfwr files read <name> --live` 查看游戏内窗口版本。
4. 不要直接改 `save.json`、进度或选项文件。

## 查询文档

```powershell
tfwr docs search <关键词>
tfwr docs read <文档 id>
tfwr docs api <函数名>
tfwr hint
tfwr hint --topic <主题>
tfwr hint --error <错误文本>
```

文档来自玩家本机游戏安装目录；引用时保留文档 id。不要编造文档内容。

## MCP

主路径仍然是 shell 调用 `tfwr`。需要 MCP 客户端时：

```json
{
  "command": "%LOCALAPPDATA%\\tfwr\\bin\\tfwr.exe",
  "args": ["mcp"]
}
```

MCP 适配器只实现 `initialize`、`tools/list`、`tools/call`；返回值是同一 JSON 信封。`tfwr wait`、`tfwr rate` 与 `run --until-done` 当前仅提供 CLI，不新增 MCP 工具。

## 安全边界

- 购买解锁不可逆；先 `tfwr unlock <name> --dry-run`。
- `restore` 只恢复代码，不恢复游戏进度。
- 截图只在显式调用时执行；优先用 `state` / `grid` / `rules` / `output` 的结构化数据。
- 不把 token 写进脚本或日志；使用 `TFWR_TOKEN` 环境变量。

## 故障排查

先运行 `tfwr doctor --json`，再按 `troubleshooting.md` 处理。常见错误码：`game_not_running`、`game_not_ready`、`transaction_open`、`restore_conflict`、`unsupported`、`version_mismatch`、`doctor_failed`。

如果 `state.in_game` 为 `false`，先手动进入存档，不要反复重试或尝试自动点击。
