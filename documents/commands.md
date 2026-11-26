# 命令参考

> 外部契约以 `tfwr --json` 为准；人类可读输出可能随版本变化。

## 全局参数

| 参数 | 默认 | 说明 |
| --- | --- | --- |
| `--config <path>` | `./config.json` | 项目配置；相对路径按当前目录解析 |
| `--json` | 关 | 输出 JSON 信封 |
| `--url <url>` | 自动 | 覆盖 GameRunTime 地址 |
| `--port <port>` | 自动 | 覆盖端口 |
| `--request-timeout <s>` | `5` | HTTP 超时 |
| `--token <token>` | 环境 | `X-TFWR-Token` |
| `--lang <lang>` | 游戏语言 | 文档语言 |
| `--cache-dir <path>` | `%LOCALAPPDATA%\tfwr` | 安装清单、截图、输出缓存 |
| `--verbose` / `--quiet` / `--no-color` | 关 | 诊断与显示 |

`run --timeout` 是真实时间执行预算；`run --game-time` 是游戏时间预算；HTTP 超时用 `--request-timeout`。

## 读

| 命令 | 说明 |
| --- | --- |
| `tfwr status` | 游戏、插件、端口、版本；可离线 |
| `tfwr doctor` | 安装、端口、版本、存档、文档、项目与事务诊断；`--installation-only` 只查安装文件、不要求游戏在线 |
| `tfwr state` | 状态快照：世界、无人机、库存、解锁、执行状态；`in_game: no` 时提示手动加载存档 |
| `tfwr grid` | 农场网格；`--region x,y,w,h`、`--summary`、`--max-cells N`、`--z 0` |
| `tfwr progress` | 科技树等级、上限、下一级成本、可负担、父节点、文档 id |
| `tfwr rules` | 物品、实体、地面、解锁、内置函数；`--section`、`--include-locked`、`--include-dlc` |
| `tfwr files list` | 项目源文件、部署状态、窗口状态 |
| `tfwr files read <name>` | 默认读项目源码；`--deployed` 读存档；`--live` 读窗口内存 |
| `tfwr output` | 输出；`--job ID`、`--since N`、`--follow` |
| `tfwr wait` | 阻塞等待 job 完成、失败、暂停或停止；`[JOB]` / `--job ID`、`--max-wait S`、`--tail N`、`--fail-on` |
| `tfwr rate` | 观察库存净变化；`--window S`、`--clock game\|wall`、`--items ID[,ID]`、`--interval S`、`--include-unchanged`、`--stall-timeout S` |
| `tfwr jobs` | 最近 job |

## 写与跑

| 命令 | 说明 |
| --- | --- |
| `tfwr backup` | 手动创建事务；`--include-save` 额外备份 `save.json`（只读快照） |
| `tfwr deploy` | 按 `include` 部署；`--dry-run`、`--overwrite` |
| `tfwr refresh` | 刷新代码窗口 |
| `tfwr run` | 备份 → 部署 → 刷新 → 运行 `entry`；`--no-deploy`、`--replace`、`--wait S`、`--until-done`、`--max-wait S`、`--timeout S`、`--game-time S`、`--speed X`、`--stop-on-error`、`--tail N`、`--fail-on` |
| `tfwr stop` | 停止；`--keep` 保留部署 |
| `tfwr restore` | 恢复事务；`--force`、`--include-save`（需要游戏停止） |
| `tfwr clean` | 清理旧事务；`--orphans` 删除孤儿代码文件（先备份） |
| `tfwr validate` | 用游戏解析器校验；`--all`、`--file NAME` |
| `tfwr unlock <name>` | 购买解锁；`--dry-run`、`--count N` |
| `tfwr pause` / `tfwr resume` | 暂停 / 继续当前执行 |
| `tfwr step` | 单步；`--count N`；当前 build 返回 `unsupported`，能力表 `step=false` |
| `tfwr speed <value>` | 设置执行速度 |
| `tfwr screenshot` | 截图；`--out PATH`、`--base64` |

## 问

| 命令 | 说明 |
| --- | --- |
| `tfwr docs search <query>` | top 5；`--limit N` |
| `tfwr docs read <id>` | 清洗后的 Markdown；`--spoilers`、`--include-locked` |
| `tfwr docs api <function>` | 函数名、参数与官方文档页 |
| `tfwr hint` | top 3 下一步建议；`--topic TEXT`、`--error TEXT` |
| `tfwr simulate` | 固定条件模拟；能力不支持时返回 `unsupported`（当前 v1.1） |
| `tfwr mcp` | MCP stdio 适配器 |

## 等待与产出示例

```powershell
# 最多运行 60 秒，阻塞到完成、报错、暂停或预算到点，然后返回报告
tfwr run --timeout 60 --until-done --json

# 按游戏时间运行 1 分钟，返回库存差值与每分钟速率；max-wait 防止暂停时无限等待
tfwr run --game-time 60 --max-wait 120 --until-done --json

# 已经启动的 job：等待结束；--max-wait 只是 CLI 等待上限，不会停止脚本
tfwr wait --job job_20261123... --max-wait 120 --json

# 不重启脚本，观察木材净变化
tfwr rate --window 60 --clock game --items wood --json
```

- `--timeout` / `--game-time` 是执行预算，到点由 GameRunTime 停止 job。
- `--max-wait` 只限制 CLI 等待；不设置时 `--until-done` / `wait` 会一直等待。游戏暂停时 `--game-time` 不会推进，建议同时设置 `--max-wait`。
- `run --fail-on` 只在 `--until-done` 下有效。
- `paused` 也会返回：运行时错误不会让命令永久阻塞。默认 job 保持暂停，需 `tfwr stop` 清理；`--stop-on-error` 会让错误 job 直接停止。
- `rates` 是库存净变化，不是累计获得量；种植、解锁与使用物品会抵消收益。

## 退出码

| 码 | 含义 |
| --- | --- |
| 0 | 成功 |
| 1 | 参数、配置、校验、冲突或需要人工处理；`--fail-on error` 时的 `job_failed` |
| 2 | 游戏 / GameRunTime 不可用，或 `doctor` 有失败项 |
| 3 | 版本不匹配或能力不支持 |
| 4 | 超时；`--fail-on timeout` 时的 `job_timeout` / `wait_timeout` |

## JSON 信封

```json
{
  "ok": true,
  "command": "state",
  "data": {},
  "error": null,
  "warnings": [],
  "meta": {}
}
```

错误时 `ok=false`，`data=null`，`error` 含 `code`、`message`、`hint`、`details`。使用 `--fail-on error` 时，job 报告仍放在 `error.details` 里。
