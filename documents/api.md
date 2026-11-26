# TFWR-CLI 接口契约

> 范围：v1（地表农场，`z = 0`）

本文件定义三层契约：

1. **外部契约**：`tfwr` CLI 的命令、参数、JSON 信封与退出码。
2. **项目契约**：`config.json`、事务目录、`manifest.json`、`latest.json`、`state.json`。
3. **内部契约**：CLI 与 `GameRunTime` 之间的 HTTP JSON。

外部契约稳定；内部契约可随插件升级调整，但必须保持 `api_version` 兼容。

## 0. 约定

- 所有 JSON 使用 UTF-8、`snake_case`、ISO 8601 时间、毫秒整数。
- 示例中的 `<project>`、`<user>`、`<game>` 是占位符，分别表示项目根目录、用户目录与游戏安装目录。
- 机器字段使用稳定内部 id；显示名放 `name`，不参与匹配。
- 客户端必须忽略未知字段；新增字段不算破坏性变更。
- 所有游戏数据命令都要求游戏已启动且 `GameRunTime` 已注入；`help`、`version`、`status`、`doctor` 的离线检查除外。
- `status` / `doctor` 可以离线运行并报告缺失项；其他命令在游戏不可用时返回 `game_not_running`，退出码 `2`。
- 本文件中的「mod」指 `GameRunTime`：它只做游戏内事实与动作，不负责项目文件拷贝、备份或恢复。
- `CLI` 负责项目源码、代码文件拷贝/备份/恢复、文档索引与提示；通过 HTTP 调 `GameRunTime`。
- 不直接改写非代码存档文件；购买解锁等状态变更走游戏自身方法。

## 1. 版本、端口与能力

### 1.1 版本

`GET /health` 返回：

- `api_version`：整数，当前 `1`。
- `plugin_version`：semver 字符串。
- `game_build`：游戏 build 字符串。
- `capabilities`：能力表。

规则：

- CLI 要求 `api_version` 主版本匹配；不匹配返回 `version_mismatch`，退出码 `3`。
- 未知 `game_build` 只产生 `compat_warning`，不直接失败；相关能力缺失时返回 `unsupported`。
- 事务文件 `schema_version` 当前 `1`；不匹配时 `restore` 拒绝，`clean` 只报告不删除。

### 1.2 端口发现

顺序：

1. `--url`
2. `TFWR_URL`
3. `--port` / `TFWR_PORT`
4. `%LOCALAPPDATA%\tfwr\port`
5. 依次探测 `127.0.0.1:8787`–`8797`

端口文件：

```json
{
  "port": 8787,
  "pid": 12345,
  "api_version": 1,
  "updated_at": "2026-11-21T14:03:00+08:00"
}
```

`GameRunTime` 启动时写入，退出时尽力删除；CLI 读取后仍需 `GET /ping` 验证。

### 1.3 能力表

`GET /health` 的 `capabilities`：

| 能力 | 说明 |
| --- | --- |
| `state` | 状态快照 |
| `grid` | 农场网格 |
| `progress` | 科技树与成本 |
| `rules` | 游戏规则数据 |
| `unlock` | 购买解锁 |
| `files` | 代码文件读写与刷新 |
| `run` | 运行与停止 |
| `pause` | 暂停 / 继续 |
| `step` | 单步 |
| `speed` | 速度 |
| `validate` | 代码校验 |
| `simulate` | 固定条件模拟 |
| `screenshot` | 截图 |
| `docs_virtual` | 官方虚拟文档页 |

值为 `true` / `false`。CLI 调用前检查；`false` 返回 `unsupported`，退出码 `3`。

### 1.4 认证

- `GameRunTime` 只绑定 `127.0.0.1`。
- `GET /ping` 不需要 token；其他端点可选要求 `X-TFWR-Token`。
- CLI token 来源：`--token` > `TFWR_TOKEN`。
- v1 默认关闭 token；开启时 `doctor` 检查 token 是否缺失。

## 2. CLI

### 2.1 全局参数

| 参数 | 默认 | 说明 |
| --- | --- | --- |
| `--config <path>` | `./config.json` | 项目配置；相对路径按当前目录解析 |
| `--json` | 关 | 输出 JSON 信封 |
| `--url <url>` | 自动 | 覆盖 `GameRunTime` 地址 |
| `--port <port>` | 自动 | 覆盖端口 |
| `--request-timeout <s>` | `5` | HTTP 请求超时 |
| `--token <token>` | 环境 | 认证 token |
| `--lang <lang>` | 游戏语言 / `TFWR_LANG` | 文档语言 |
| `--cache-dir <path>` | `%LOCALAPPDATA%\tfwr` | 截图、输出、索引缓存 |
| `--verbose` | 关 | 诊断日志到 stderr |
| `--quiet` | 关 | 抑制人类输出 |
| `--no-color` | 关 | 禁用颜色 |

`--help` / `--version` 不要求游戏。

### 2.2 命令表

| 命令 | 参数 | 游戏 | 返回 |
| --- | --- | --- | --- |
| `status` | — | 可离线 | `StatusData` |
| `doctor` | `--installation-only` | 可离线 | `DoctorData` |
| `state` | — | 是 | `StateData` |
| `grid` | `--region x,y,w,h`、`--summary`、`--max-cells N`、`--z 0` | 是 | `GridData` |
| `progress` | `--include-locked` | 是 | `ProgressData` |
| `unlock <name>` | `--count N`、`--dry-run` | 是 | `UnlockResult` |
| `rules` | `--section items\|entities\|grounds\|unlocks\|functions\|all`、`--include-locked`、`--include-dlc` | 是 | `RulesData` |
| `files list` | — | 是 | `FilesData` |
| `files read <name>` | `--deployed`、`--live` | 是 | `FileContent` |
| `backup` | `--include-save` | 是 | `TransactionData` |
| `deploy` | `--dry-run`、`--overwrite` | 是 | `DeployResult` |
| `refresh` | — | 是 | `RefreshResult` |
| `run` | `--no-deploy`、`--replace`、`--wait S`、`--until-done`、`--max-wait S`、`--timeout S`、`--game-time S`、`--speed X`、`--stop-on-error`、`--tail N`、`--fail-on none\|error\|timeout\|any` | 是 | `RunResult` |
| `wait` | `[JOB]` / `--job ID`、`--max-wait S`、`--tail N`、`--fail-on none\|error\|timeout\|any` | 是 | `RunResult` |
| `rate` | `--window S`、`--clock game\|wall`、`--interval S`、`--items ID[,ID]`、`--include-unchanged`、`--stall-timeout S` | 是 | `RateData` |
| `stop` | `--keep` | 是 | `StopResult` |
| `restore` | `--include-save`、`--force` | 是 / 停止游戏 | `RestoreResult` |
| `clean` | `--orphans`、`--keep N`、`--dry-run` | 部分 | `CleanResult` |
| `output` | `--job ID`、`--since N`、`--follow` | 是 | `OutputData` |
| `jobs` | — | 是 | `JobsData` |
| `validate` | `--all` / `--file NAME` | 是 | `ValidateData` |
| `docs search <query>` | `--limit N` | 是 | `DocSearchData` |
| `docs read <id>` | `--spoilers`、`--include-locked` | 是 | `DocReadData` |
| `hint` | `--topic TEXT`、`--error TEXT` | 是 | `HintData` |
| `simulate` | `--unlocks current\|all`、`--seed N`、`--random`、`--items ...`、`--speedup N`、`--timeout S` | 是 + 能力 | `SimulateData` |
| `screenshot` | `--out PATH`、`--base64` | 是 | `ScreenshotData` |
| `pause` / `resume` | — | 是 | `JobData` |
| `step` | `--count N` | 是 + 能力 | `JobData` |
| `speed <value>` | — | 是 | `SpeedData` |
| `mcp` | — | 按工具 | MCP |

规则：

- `doctor --installation-only` 只检查安装清单、游戏目录、BepInEx、GameRunTime、CLI、Documents 与 SKILL，不要求游戏在线。
- `run` 无位置参数；入口取 `config.json` 的必填 `entry`。
- `run --wait` 默认 `2` 秒，只做快速预览；`--until-done` 阻塞到 job 进入终态或 `paused`，不设置 `--max-wait` 时无限等待。
- `run --timeout` 是真实时间执行预算，到点由 GameRunTime 停止 job；`--game-time` 是游戏时间预算；两者可以同时设置，先到者停止。
- `--max-wait` 只限制 CLI 等待，不停止 job；到达后返回 `outcome=still_running`。
- `run --timeout` / `--game-time` 不是 HTTP 超时；HTTP 超时用全局 `--request-timeout`。
- `run --no-deploy` 不部署、不备份；直接运行当前存档的 `entry`，要求没有 `open` 事务。
- `wait` 不启动 job；不传 `JOB` 时等待最新 job。`paused` 也视为可返回状态，避免运行时错误让 Agent 永久阻塞。
- `rate` 只观察库存净变化，不重启脚本；`--clock game` 在游戏暂停且游戏时间不前进时，`--stall-timeout` 后返回部分结果。
- `--fail-on` 默认 `none`；`error` 在 `outcome=error` 时返回 `job_failed`，`timeout` 在 `outcome=timeout` 或 `wait_timeout` 时返回非零，`any` 覆盖两者。失败时 `data=null`，完整 job 报告放在 `error.details`。
- `grid --max-cells` 默认 `4096`，硬上限 `16384`；超过时返回 `truncated=true`。
- `unlock <name>` 接受内部 id 或当前语言显示名；歧义时返回 `ambiguous_name`。
- `restore --include-save` 要求游戏已停止；游戏运行中返回 `game_running`。
- `clean` 清理旧事务可离线；`--orphans` 删除存档文件时必须在线。
- `mcp` 的工具参数镜像命令参数；每个工具接受可选 `config`。

### 2.3 JSON 信封

`--json` 始终输出：

```json
{
  "ok": true,
  "command": "state",
  "data": {},
  "error": null,
  "warnings": [],
  "meta": {
    "cli_version": "1.0.0",
    "plugin_version": "1.0.0",
    "game_build": "26732695",
    "api_version": 1,
    "elapsed_ms": 12,
    "config": "<project>/config.json"
  }
}
```

- `ok=false` 时 `error` 为 `ErrorInfo`，`data` 为 `null`。
- `warnings` 为 `Warning[]`；警告不影响退出码。
- `meta` 字段可缺失，但字段名稳定。

```text
ErrorInfo = {
  code: string,
  message: string,
  hint: string | null,
  details: object | null
}

Warning = {
  code: string,
  message: string,
  details: object | null
}
```

### 2.4 退出码

| 码 | 含义 |
| --- | --- |
| 0 | 成功 |
| 1 | 参数、配置、校验、冲突或需要人工处理 |
| 2 | 游戏 / `GameRunTime` 不可用，或 `doctor` 有失败项 |
| 3 | 版本不匹配或能力不支持 |
| 4 | 超时 |

### 2.5 稳定错误码

| 错误码 | 退出码 | 说明 |
| --- | --- | --- |
| `invalid_argument` | 1 | 参数格式错误 |
| `invalid_config` | 1 | `config.json` 缺失或字段非法 |
| `entry_missing` | 1 | `entry` 未配置或不在 `include` 中 |
| `backup_dir_missing` | 1 | `backup_dir` 不存在或不可写 |
| `invalid_file_name` | 1 | 文件名非法 |
| `file_too_large` | 1 | 超过 1 MB |
| `overwrite_required` | 1 | 首次覆盖非本项目文件 |
| `transaction_open` | 1 | 上次运行未恢复（`prepared` 可被 `run` 复用） |
| `transaction_missing` | 1 | 没有可恢复事务 |
| `restore_conflict` | 1 | 存档文件被外部修改 |
| `file_changed` | 1 | 写入时期望的 MD5 不匹配 |
| `file_running` | 1 | 目标文件正在执行，先 `stop` |
| `game_running` | 1 | `restore --include-save` 要求游戏已停止 |
| `not_affordable` | 1 | 解锁成本不足 |
| `max_level` | 1 | 已满级 |
| `prerequisite_missing` | 1 | 前置未满足 |
| `ambiguous_name` | 1 | 名称匹配到多个对象 |
| `job_failed` | 1 | job 以运行时错误结束（`--fail-on error`） |
| `game_not_running` | 2 | 游戏未启动或 `GameRunTime` 未注入 |
| `game_not_ready` | 2 | 菜单、加载中或模拟中 |
| `already_running` | 2 | 已有执行 |
| `not_running` | 2 | 没有执行 |
| `unauthorized` | 2 | token 缺失或错误 |
| `doctor_failed` | 2 | 自检有失败项 |
| `version_mismatch` | 3 | `api_version` 不匹配 |
| `unsupported` | 3 | 当前 build 不支持该能力 |
| `surface_only` | 3 | 首版只支持地表 |
| `timeout` | 4 | CLI 请求超时 |
| `bridge_timeout` | 4 | `GameRunTime` 主线程 / 模拟线程超时 |
| `stop_timeout` | 4 | 停止执行超时 |
| `job_timeout` | 4 | 执行预算到点停止（`--fail-on timeout`） |
| `wait_timeout` | 4 | CLI 等待上限到达但 job 仍在运行（`--fail-on timeout`） |
| `internal_error` | 1 | 未归类内部错误 |

### 2.6 人类输出

人类可读输出不保证稳定；脚本必须使用 `--json`。ASCII 网格、颜色、表格列宽都可能随版本变化。

## 3. config.json

### 3.1 字段

| 字段 | 类型 | 必填 | 默认 | 说明 |
| --- | --- | --- | --- | --- |
| `$schema` | string | 否 | — | 可选 schema 引用 |
| `src` | string[] | 是 | — | 源目录，相对 config 所在目录 |
| `include` | string[] | 是 | — | 白名单 glob，相对每个 `src` 目录 |
| `entry` | string | 是 | — | 运行入口的部署文件名，必须被 `include` 命中 |
| `backup_dir` | string | 是 | — | 事务根目录，相对 config 所在目录 |
| `backup_keep` | int | 否 | `50` | 保留的已关闭事务数量 |
| `default_speed` | float | 否 | `1.0` | 未指定 `--speed` 时的运行速度 |

### 3.2 示例

```json
{
  "src": ["src"],
  "include": ["**/*.py"],
  "entry": "main.py",
  "backup_dir": ".tfwr/backups",
  "backup_keep": 50,
  "default_speed": 1.0
}
```

### 3.3 校验规则

- `src` 至少一项，每项目录必须存在。
- `include` 至少一项，支持 `*`、`?`、`**`。
- 多源目录扁平合并到存档顶层命名空间；部署名重复视为 `invalid_config`。
- `entry` 必须是部署名之一；缺失或未命中返回 `entry_missing`。
- `backup_dir` 必须存在且可写；工具不自动创建根目录，`doctor` 给出修复提示。
- 部署文件名必须是顶层 `.py`：无路径分隔符、无 `..`、不是 Windows 保留名、不是 `__builtins__.py`、大小写不敏感。
- 文件编码 UTF-8、LF、无 BOM；源文件 CRLF 在计算 MD5 前归一化。
- 单文件上限 1 MB。
- 点号模块只在目标文件已存在时允许读写；首版不主动创建。

### 3.4 项目标识

- `project_id = sha256(realpath(config.json))[:16]`。
- 同一 `backup_dir` 下按 `project_id` 分桶，不同项目互不覆盖。
- 一份 config 是一个项目；多份 config 是不同项目，即使共享 `src`。

## 4. 事务与文件布局

| 动作 | 操作对象 | 是否改变游戏进度 |
| --- | --- | --- |
| `deploy` | 存档目录的代码文件 | 否 |
| `restore` | 代码文件 | 否 |
| `restore --include-save` | 代码 + `save.json`；要求游戏停止 | 是，显式灾难恢复 |
| 游戏存档 / 读档 | `save.json` / 进度 | v1 不提供 |

本章的 `deploy` / `restore` 不是游戏存档 / 读档；游戏进度由游戏自身保存。`deploy` 只是把项目代码文件复制到存档目录，再让 `GameRunTime` 刷新代码窗口。

### 4.1 目录

```text
<backup_dir>/<project_id>/
  latest.json
  state.json
  transactions/<transaction_id>/
    manifest.json
    files/<name>.py
    save/save.json          # 仅 backup --include-save
```

`transaction_id` 格式：`YYYYMMDDTHHMMSS-<6位随机>`。

### 4.2 manifest.json

```json
{
  "schema_version": 1,
  "transaction_id": "20261121T140300-a1b2c3",
  "project_id": "9f8e7d6c5b4a3210",
  "config_path": "<project>/config.json",
  "created_at": "2026-11-21T14:03:00+08:00",
  "closed_at": null,
  "status": "prepared",
  "entry": "main.py",
  "game": {
    "build": "26732695",
    "plugin_version": "1.0.0"
  },
  "job_id": null,
  "files": [
    {
      "name": "main.py",
      "action": "overwritten",
      "source_path": "<project>/src/main.py",
      "source_md5": "…",
      "before_md5": "…",
      "after_md5": "…",
      "before_backup": "files/main.py",
      "restore_status": "none"
    }
  ],
  "save_backup": null
}
```

字段：

- `status`：`prepared` / `open` / `closed` / `aborted`。
  - `prepared`：已备份/部署，尚未运行；`run` 可以直接复用。
  - `open`：已经运行过，尚未恢复；下一次 `run` 拒绝。
  - `closed`：已恢复。
  - `aborted`：已放弃，未恢复。
- `action`：`created` / `unchanged` / `overwritten` / `skipped`。
- `before_backup`：相对事务目录的路径；`created` 时为 `null`。
- `restore_status`：`none` / `restored` / `deleted` / `conflict` / `skipped`。
- `save_backup`：相对事务目录的路径；仅 `--include-save`。

### 4.3 latest.json

```json
{
  "schema_version": 1,
  "project_id": "9f8e7d6c5b4a3210",
  "config_path": "<project>/config.json",
  "transaction_id": "20261121T140300-a1b2c3",
  "status": "prepared",
  "updated_at": "2026-11-21T14:03:00+08:00"
}
```

`latest.json` 只记录最近一次事务。`status=open` 时，下一次 `run` 拒绝；`status=prepared` 时，`run` 可以复用该事务。

### 4.4 state.json

```json
{
  "schema_version": 1,
  "project_id": "9f8e7d6c5b4a3210",
  "config_path": "<project>/config.json",
  "owned_files": ["main.py", "helper.py"],
  "updated_at": "2026-11-21T14:03:00+08:00"
}
```

`owned_files` 记录本项目曾经部署过的目标文件，跨事务保留。首次覆盖非 `owned_files` 中的文件需要 `--overwrite`；部署成功后加入，`restore` 不删除，以便后续自动覆盖。

### 4.5 事务生命周期

| 步骤 | 行为 |
| --- | --- |
| `backup` | 新建 `prepared` 事务，快照 `include` 命中的现有目标文件；不部署；已有 `prepared` / `open` 时拒绝 |
| `deploy` | 复用 `prepared` 或新建；逐文件比对 MD5，CLI 拷贝代码文件；保持 `prepared`；`open` 时拒绝 |
| `run` | 要求没有 `open`；没有 `prepared` 时先 `backup`；执行 `deploy → refresh → run`；运行前置为 `open` |
| `stop` | 停止执行；默认恢复并关闭事务，`--keep` 保留为 `open` |
| `restore` | `prepared` / `open` 均可；要求没有执行；CLI 按 manifest 写回代码文件；关闭事务 |
| `restore --force` | 放弃事务，不恢复，标记 `aborted` |
| `restore --include-save` | 离线灾难恢复：要求游戏停止，CLI 本地恢复代码与 `save.json` |
| `clean` | 删除超过 `backup_keep` 的 `closed` / `aborted` 事务；`--orphans` 先备份再删除孤儿目标文件，并从 `owned_files` 移除 |

### 4.6 覆盖与冲突

- 目标不存在：`created`，不备份。
- 目标存在且 MD5 相同：`unchanged`，不写入。
- 目标存在、MD5 不同、在 `owned_files` 中：`overwritten`，备份后写入。
- 目标存在、MD5 不同、不在 `owned_files` 中：返回 `overwrite_required`，除非 `--overwrite`。
- CLI 写入前比较目标当前 MD5 与 manifest 记录；不匹配返回 `file_changed`，不写入。
- 正在执行的目标文件拒绝写入 / 删除，返回 `file_running`；先 `tfwr stop`。
- `restore` 前比较目标当前 MD5 与 `after_md5`；不匹配返回 `restore_conflict`，不写入。

### 4.7 代码文件写入与刷新

- CLI 直接拷贝代码文件到存档目录；`GameRunTime` 不提供写文件端点。
- 写入后 CLI 调用 `POST /refresh`；`GameRunTime` 在主线程扫描顶层 `.py`，打开 / 更新 / 关闭代码窗口。
- `restore` 对 `created` 文件直接删除目标，对 `overwritten` 文件写回备份内容；完成后再次 `POST /refresh`。
- `GameRunTime` 只报告代码窗口状态（`window_open` / `running`），不负责文件拷贝。
- 唯一例外是 `restore --include-save` 的离线灾难恢复：游戏必须停止，CLI 直接从事务目录恢复代码与 `save.json`，不经过 HTTP。

### 4.8 save.json 例外

- `backup --include-save` 只复制 `save.json` 到事务目录，作为只读快照。
- `restore --include-save` 是离线灾难恢复：要求游戏停止，CLI 直接从事务目录恢复代码文件与 `save.json`，不经过 HTTP。
- 其他非代码存档文件不备份、不恢复、不直接改写。

## 5. HTTP bridge


### 5.1 基础

- Base URL：`http://127.0.0.1:<port>`。
- 请求与响应均为 JSON，`Content-Type: application/json`。
- 响应信封与 CLI 相同：`{ok, data, error, warnings, meta}`。
- 认证：`X-TFWR-Token`；`GET /ping` 免认证。
- 请求体上限 2 MB；代码文件上限 1 MB。

`GET /ping` 返回 `{ok:true, data:{api_version:1}, error:null, warnings:[], meta:{}}`。

HTTP 状态码：

| 码 | 用途 |
| --- | --- |
| 200 | 已处理的响应，包括 `ok=false` 的业务错误；错误码在 `error.code` |
| 400 | 请求体不是合法 JSON 或字段类型错误 |
| 404 | 未知路由 |
| 405 | 方法不允许 |
| 413 | 请求体超过 2 MB |
| 504 | 主线程 / 模拟线程超时；`error.code=bridge_timeout` |
| 500 | 未处理异常；`error.code=internal_error` |

协议层错误码包括 `not_found`、`method_not_allowed`、`payload_too_large`、`unauthorized`、`internal_error`；CLI 负责把它们映射为外部错误码。业务错误仍使用 §2.5 的稳定错误码。

### 5.2 端点

| 方法 | 路径 | 说明 |
| --- | --- | --- |
| GET | `/ping` | 存活检查，不需要 token |
| GET | `/health` | 版本、路径、语言、能力、兼容警告 |
| GET | `/state` | 状态快照 |
| GET | `/grid` | 网格；查询 `x,y,w,h,z,summary,max_cells` |
| GET | `/progress` | 科技树与成本 |
| GET | `/rules` | 规则；查询 `section,include_locked,include_dlc` |
| POST | `/unlock` | 购买解锁；body `{name,count,dry_run}` |
| GET | `/files` | 存档代码文件元数据（只读） |
| GET | `/files/{name}` | 读取窗口内存或文件元数据；`?live=true` |
| POST | `/refresh` | 扫描顶层 `.py`，打开/更新/关闭窗口 |
| POST | `/run` | 运行入口；body `{file,speed,timeout_s,stop_on_error}` |
| POST | `/stop` | 停止；body `{job_id?}` |
| POST | `/validate` | 用游戏 Tokenizer / Parser 校验；body `{file}` 或 `{files:[...]}` |
| POST | `/pause` | 暂停当前执行 |
| POST | `/resume` | 继续当前执行 |
| POST | `/step` | 单步；body `{count}` |
| POST | `/speed` | 设置速度；body `{value}` |
| GET | `/jobs` | job 列表 |
| GET | `/jobs/{id}` | job 详情 |
| GET | `/jobs/{id}/output` | 输出；查询 `since,limit` |
| GET | `/screenshot` | 截图；查询 `format,quality`，返回图片字节 |
| GET | `/virtual-docs` | 虚拟文档索引；能力 `docs_virtual` |
| GET | `/virtual-docs/{id}` | 虚拟文档页；能力 `docs_virtual` |

代码文件写入 / 删除由 CLI 直接完成；`GameRunTime` 不提供写文件端点。

输出统一走 `GET /jobs/{id}/output`；v1 不提供 `/output` 别名。

菜单、加载中或模拟中时，`GET /health` 与 `GET /ping` 仍可用；`GET /files`、`POST /refresh` 等游戏数据命令返回 `game_not_ready`（HTTP 200 + `ok=false`），不读取或修改窗口。

`POST /refresh` 在执行中只更新未执行窗口；无法安全更新时返回 `already_running`。

`/refresh` 的实现路径（游戏实测）：

1. 枚举 `save_dir` 顶层 `*.py`；
2. `workspace.codeWindows` 中已有：`ApplyExternalCode(code)` + `Parse()`；
3. 没有：`workspace.OpenCodeWindow(name, code, Vector2.zero, size)`；
4. 已删除：取窗口的 `Window` 组件并 `Close()`；
5. 跳过 `__builtins__.py`。

### 5.3 /health

```json
{
  "ok": true,
  "data": {
    "in_game": true,
    "api_version": 1,
    "plugin_version": "1.0.0",
    "game_build": "26732695",
    "game_version": "1.0",
    "port": 8787,
    "save_dir": "<user>/AppData/LocalLow/TheFarmerWasReplaced/TheFarmerWasReplaced",
    "docs_dir": "<game>/StreamingAssets/Languages/ZH/docs",
    "language": "ZH",
    "capabilities": {
      "state": true,
      "grid": true,
      "progress": true,
      "rules": true,
      "unlock": true,
      "files": true,
      "run": true,
      "pause": true,
      "step": true,
      "speed": true,
      "simulate": false,
      "screenshot": true,
      "job_stop_reason": true,
      "game_timeout": true,
      "docs_virtual": false
    },
    "compat_warnings": []
  },
  "error": null,
  "warnings": [],
  "meta": {}
}
```

`game_build`、`game_version`、`save_dir`、`docs_dir`、`language` 无法解析时返回 `null`，并在 `compat_warnings` 说明；不要把 Steam build、语言或安装路径写死。

### 5.4 /state

```json
{
  "ok": true,
  "data": {
    "in_game": true,
    "simulating": false,
    "execution": "idle",
    "world": { "x": 32, "y": 32 },
    "drones": [
      { "id": "0", "x": 0, "y": 0, "z": 0, "hat": "straw", "state": "idle" }
    ],
    "inventory": { "carrot": 10, "wood": 5 },
    "unlocks": { "carrot": 1 },
    "keywords": ["harvest"],
    "time": 123.4,
    "tick": 123,
    "speed": 1.0,
    "current_file": "main",
    "last_error": null,
    "game_version": "1.0",
    "plugin_version": "1.0.0",
    "snapshot_at": "2026-11-21T14:03:00+08:00"
  },
  "error": null,
  "warnings": [],
  "meta": {}
}
```

`in_game=false` 或 `simulating=true` 时，游戏字段按下表置空；`snapshot_at` 始终有值。

| 字段 | `in_game=false` | `simulating=true` |
| --- | --- | --- |
| `world` | `null` | `null` |
| `drones` | `[]` | `[]` |
| `inventory` | `{}` | `{}` |
| `unlocks` | `{}` | `{}` |
| `keywords` | `[]` | `[]` |
| `time` / `tick` | `null` | `null` |
| `current_file` | `null` | `null` |
| `last_error` | `null` | `null` |
| `speed` | `1.0`（未知时） | `1.0`（未知时） |
| `execution` | `idle` | `simulating` |

`tick`、`last_error`、`keywords` 不可读时返回 `null` / `[]` 并写 `compat_warnings`，不伪造。`execution=error` 只在能确认最近一次执行错误时使用；当前实现返回 `idle` / `running` / `paused` / `simulating`。

`/state.unlocks` 当前来自 `MainSim.GetUnlocks()`，是游戏“已授予内容”映射，可能包含 `speed_5`、`abs` 等非科技树 id；科技树 id 与等级由 `/progress` 提供。`/unlock` 的 `name` 使用 `ResourceManager` 的科技树名（如 `speed`、`pumpkins`、`watering`），不是 `save.json` 的授予内容名。

### 5.5 /grid

```json
{
  "ok": true,
  "data": {
    "world": { "x": 32, "y": 32 },
    "z": 0,
    "region": { "x": 0, "y": 0, "w": 32, "h": 32 },
    "cells": [
      { "x": 0, "y": 0, "entity": null, "ground": "soil", "water": 0.0, "depth": 0, "harvestable": null, "growth": null }
    ],
    "summary": null,
    "returned_cells": 1024,
    "truncated": false
  },
  "error": null,
  "warnings": [],
  "meta": {}
}
```

`--summary` 时 `cells=null`，`summary` 返回实体/地面计数、空地数、平均水分。

### 5.6 /files（只读）

`GET /files`：

```json
{
  "ok": true,
  "data": {
    "save_dir": "<user>/TheFarmerWasReplaced",
    "files": [
      { "name": "main.py", "size": 123, "mtime": "2026-11-21T14:00:00+08:00", "md5": "…", "window_open": true, "running": true, "readonly": false },
      { "name": "__builtins__.py", "size": 456, "mtime": "…", "md5": "…", "window_open": false, "running": false, "readonly": true }
    ]
  },
  "error": null,
  "warnings": [],
  "meta": {}
}
```

`GET /files/{name}?live=true` 返回窗口内存版本；CLI 的 `files read --live` 使用该端点。`files read --deployed` 直接读磁盘，不经过 HTTP。

### 5.7 /run 与输出

`POST /run`：

```json
{
  "file": "main.py",
  "speed": 1.0,
  "timeout_s": null,
  "game_timeout_s": null,
  "stop_on_error": false
}
```

响应：

```json
{
  "ok": true,
  "data": { "job_id": "job_01", "state": "running" },
  "error": null,
  "warnings": [],
  "meta": {}
}
```

`GET /jobs/job_01/output?since=0`：

```json
{
  "ok": true,
  "data": {
    "job_id": "job_01",
    "lines": [
      { "seq": 1, "ts": "2026-11-21T14:03:01+08:00", "level": "print", "text": "hello", "truncated": false }
    ],
    "next_cursor": 1,
    "done": false,
    "truncated": false
  },
  "error": null,
  "warnings": [],
  "meta": {}
}
```

`--follow` 由 CLI 轮询实现，默认间隔 200 ms。

`/run` / `/stop` / 输出规则：

- `file` 必须是已打开的顶层 `.py` 窗口；`/run` 不部署、不备份、不刷新文件，这些属于 CLI。
- `/run` 立即返回 `job_id`；已在执行返回 `already_running`，菜单 / 加载中返回 `game_not_ready`。
- `/run` 的 `state` 是启动后的实际状态：极短脚本可能直接 `completed`，解析 / 启动失败可能直接 `failed`；此时通过 `/jobs/{id}` 的 `error` 读取原因。运行时错误按游戏语义返回 `paused` + `last_error`，不强制改为 `failed`。
- `/stop` 只停止执行，不恢复代码、不关闭窗口；最多等待 1 秒；没有执行返回 `not_running`。
- 每个 job 的 `seq` 从 1 开始单调递增；`next_cursor` 是下一次 `since`；`done=true` 表示 job 进入终态。
- 输出 ring buffer 每 job 2000 行 / 2 MB；单行超过 1000 字符截断并标 `truncated`；ring 满时丢最旧行并置 `truncated`。
- 输出优先来自 `Logger.OnOutputChanged` / `GetOutputString()`；`output.txt` 只作回退，按字节偏移读取，避免半截行。
- `timeout_s` 为真实时间执行预算，到点停止并返回 `stopped` + `stop_reason=timeout`。
- `game_timeout_s` 为游戏时间执行预算，到点停止并返回 `stopped` + `stop_reason=game_timeout`；游戏时间不可读时跳过该预算并返回 `game_timeout_unavailable` warning。
- `stop_on_error=true` 时，运行时错误会停止执行并返回 `failed` + `stop_reason=error`；否则保持游戏语义 `paused` + `error`。
- 输出统一走 `GET /jobs/{id}/output`；不提供 `/output` 别名。

### 5.8 /unlock

请求：

```json
{ "name": "carrot", "count": 1, "dry_run": true }
```

响应：

```json
{
  "ok": true,
  "data": {
    "name": "carrot",
    "dry_run": true,
    "before_level": 1,
    "after_level": 1,
    "cost": { "carrot": 10 },
    "affordable": true,
    "purchased": 0,
    "stopped_reason": null,
    "inventory_before": { "carrot": 25 },
    "inventory_after": { "carrot": 25 }
  },
  "error": null,
  "warnings": [],
  "meta": {}
}
```

名称解析与购买规则：

- `name` 先按稳定内部 id（大小写不敏感）匹配，再按当前语言显示名（大小写不敏感）匹配；歧义返回 `ambiguous_name`，未知返回 `not_found`；响应 `name` 为规范内部 id。
- `count` 默认 `1`，范围 1–100；`dry_run` 默认 `false`。
- `cost` 是调用时下一级的成本；`count>1` 的实际消耗以 `inventory_before - inventory_after` 为准。
- `dry_run=true` 不调用购买，`purchased=0`，等级与库存不变。
- 已满级返回 `ok=true` + `purchased=0` + `stopped_reason=max_level`；成本不足 / 前置未满足返回 `ok=true` + 已买级数 + `stopped_reason`。
- 菜单 / 加载中 / 模拟中返回 `game_not_ready`；已有执行返回 `already_running`。
- 绑定缺失返回 `unsupported`，不回退到直接改写存档文件。

### 5.9 线程与超时

- 读取游戏状态在模拟线程或暂停时执行；Unity API 在主线程执行。
- 请求在 `GameRunTime` 内部排队，等待上限 5 秒；超时返回 HTTP 504 / `bridge_timeout`。
- 一次快照必须来自同一模拟时刻；无法在超时内取得时返回 504，不拼接新旧字段。
- `run` 只负责启动并立即返回；等待与轮询由 CLI 完成。
- `stop` 最多等待 1 秒；超时返回 `stop_timeout`。

### 5.10 执行控制与截图

`POST /pause`、`POST /resume`、`POST /step` 都要求当前有执行；否则返回 `not_running`。菜单 / 加载中返回 `game_not_ready`。成功时 `data` 为当前 `JobData`。

`POST /pause`：

```json
{ "ok": true, "data": { "id": "job_…", "state": "paused", "paused": true, "…": "…" }, "error": null, "warnings": [], "meta": {} }
```

`POST /resume` 把 `paused` 置为 `false`，`state` 回到 `running`。

`POST /step`：

```json
{ "count": 1 }
```

- `count` 默认 `1`，范围 `1–1000`；非法值返回 `invalid_argument`。
- 只有在暂停状态（`paused=true`）才推进；非暂停返回 `invalid_argument`，提示先 `POST /pause`。
- 不支持单步时 `capabilities.step=false`，返回 `unsupported`。

`POST /speed`：

```json
{ "value": 1.0 }
```

- `value` 必须为正数，且不超过 `Farm.MaxSpeedFactor()`；否则 `invalid_argument`。
- 返回：

```text
SpeedData = {
  value: float,
  previous_value: float,
  max_value: float
}
```

- 只影响当前模拟，不修改游戏选项文件；`/state.speed` 与后续 `JobData.speed` 使用同一值。

`GET /screenshot?format=png|jpg&quality=1–100`：

- 成功时 HTTP 200，`Content-Type: image/png` 或 `image/jpeg`，body 为图片字节，不使用 JSON 信封。
- 失败时 HTTP 200 + JSON 信封业务错误（`screenshot_unavailable` / `game_not_ready` / `unsupported`），或 500/504。
- 只在显式调用时执行；窗口最小化或渲染不可用时返回明确错误。
- 默认 PNG；`quality` 只对 JPEG 有效。

### 5.11 /validate

`POST /validate`：

```json
{ "file": "main.py" }
```

或批量：

```json
{ "files": ["main.py", "helper.py"] }
```

- 使用游戏自己的 `CodeWindow.Parse()`（`Tokenizer` / `Parser`）；不另建解析器。
- 成功 `ok=true`，`data` 为 `ValidateData`；不改变执行状态。
- 文件不存在 / 非法名称：`not_found` / `invalid_argument`；菜单 / 加载中 `game_not_ready`。
- 解析失败时 `ok=true`，对应文件 `ok=false`，`errors` 含 `message`、`line`、`column`；行列由游戏错误字符下标换算。
- 绑定缺失时 `capabilities.validate=false`，返回 `unsupported`。

## 6. 数据模型

### 6.1 StatusData

```text
StatusData = {
  game_running: bool,
  mod_loaded: bool,
  in_game: bool | null,
  url: string | null,
  port: int | null,
  api_version: int | null,
  plugin_version: string | null,
  game_build: string | null
}
```

`status` 即使游戏未运行也返回 `ok=true`，退出码 `0`。

### 6.2 DoctorData

```text
DoctorData = {
  checks: Check[],
  summary: { pass: int, warn: int, fail: int }
}

Check = {
  id: string,
  status: "pass" | "warn" | "fail",
  message: string,
  hint: string | null
}
```

`--installation-only` 时检查 id 包含 `install_manifest`、`install_version`、`game_dir`、`game_exe`、`game_core`、`bepinex`、`plugin`、`cli`、`documents`、`skill`、`payload`。

任一 `fail` 时 `ok=false`，错误码 `doctor_failed`，退出码 `2`。

### 6.3 StateData

```text
StateData = {
  in_game: bool,
  simulating: bool,
  execution: "idle" | "running" | "paused" | "simulating" | "error",
  world: { x: int, y: int } | null,
  drones: Drone[],
  inventory: { [item_id: string]: int },
  unlocks: { [unlock_id: string]: int },
  keywords: string[],
  time: float | null,
  tick: int | null,
  speed: float,
  current_file: string | null,
  last_error: RuntimeErrorInfo | null,
  game_version: string,
  plugin_version: string,
  snapshot_at: string
}

Drone = { id: string, x: int, y: int, z: int, hat: string | null, state: string }

RuntimeErrorInfo = {
  message: string,
  line: int | null,
  column: int | null,
  stack: string | null
}
```

### 6.4 GridData

```text
GridData = {
  world: { x: int, y: int },
  z: 0,
  region: { x: int, y: int, w: int, h: int },
  cells: Cell[] | null,
  summary: GridSummary | null,
  returned_cells: int,
  truncated: bool
}

Cell = {
  x: int,
  y: int,
  entity: string | null,
  ground: string,
  water: float,
  depth: float,
  harvestable: bool | null,
  growth: float | null
}

GridSummary = {
  entities: { [entity_id: string]: int },
  grounds: { [ground_id: string]: int },
  empty: int,
  avg_water: float
}
```

### 6.5 ProgressData

```text
ProgressData = { unlocks: UnlockProgress[] }

UnlockProgress = {
  id: string,
  name: string,
  level: int,
  max_level: int,
  next_cost: { [item_id: string]: int } | null,
  affordable: bool | null,
  status: "maxed" | "locked" | "upgradable",
  parent: string | null,
  requirements: string[],
  docs_id: string | null,
  dlc: bool
}
```

### 6.6 RulesData

```text
RulesData = {
  items: RuleItem[],
  entities: RuleItem[],
  grounds: RuleItem[],
  unlocks: UnlockRule[],
  functions: FunctionRule[]
}

RuleItem = {
  id: string,
  name: string,
  category: string | null,
  properties: object
}

UnlockRule = {
  id: string,
  name: string,
  parent: string | null,
  max_level: int,
  costs: object[],
  requirements: string[],
  docs_id: string | null,
  dlc: bool
}

FunctionRule = {
  name: string,
  params: { name: string, type: string | null, optional: bool }[],
  returns: string | null,
  docs_id: string | null
}
```

### 6.7 FilesData / FileContent

```text
FilesData = { save_dir: string, files: FileInfo[] }

FileInfo = {
  name: string,
  size: int,
  mtime: string,
  md5: string,
  window_open: bool,
  running: bool,
  readonly: bool
}

FileContent = {
  name: string,
  content: string,
  md5: string,
  source: "project" | "deployed" | "live",
  window_open: bool | null,
  running: bool | null,
  readonly: bool
}
```

### 6.8 JobData / OutputData

```text
JobData = {
  id: string,
  state: "queued" | "running" | "paused" | "completed" | "failed" | "stopped",
  file: string,
  started_at: string,
  ended_at: string | null,
  speed: float,
  paused: bool,
  error: RuntimeErrorInfo | null,
  output_cursor: int,
  stop_reason: "error" | "timeout" | "game_timeout" | "requested" | null,
  timeout_s: float | null,
  game_timeout_s: float | null,
  stop_on_error: bool,
  started_game_time: float | null,
  ended_game_time: float | null
}

`stop_reason` 只在停止/失败时出现：`error`、`timeout`、`game_timeout`、`requested`；正常完成时为 `null`。`started_game_time` / `ended_game_time` 来自 `MainSim.GetCurrentTime().Seconds`，不可读时为 `null`。

OutputData = {
  job_id: string,
  lines: OutputLine[],
  next_cursor: int,
  done: bool,
  truncated: bool
}

OutputLine = {
  seq: int,
  ts: string,
  level: "print" | "warning" | "error",
  text: string,
  truncated: bool
}
```

### 6.9 运行结果

```text
RunResult = {
  job_id: string,
  transaction_id: string | null,
  entry: string,
  state: "running" | "paused" | "completed" | "failed" | "stopped",
  outcome: "completed" | "error" | "timeout" | "stopped" | "paused" | "still_running",
  stop_reason: "error" | "timeout" | "game_timeout" | "requested" | null,
  started_at: string,
  ended_at: string | null,
  duration_s: float | null,
  game_duration_s: float | null,
  speed: float,
  paused: bool,
  error: RuntimeErrorInfo | null,
  output_tail: OutputLine[],
  output_truncated: bool,
  wait_timed_out: bool,
  inventory_delta: { [item_id: string]: int },
  rates: {
    [item_id: string]: {
      delta: int,
      per_game_minute: float | null,
      per_real_minute: float | null
    }
  },
  metrics_partial: bool
}

RateData = {
  clock: "game" | "wall",
  window_s: float,
  wall_seconds: float,
  game_seconds: float | null,
  started_at: string | null,
  ended_at: string | null,
  basis: "net_inventory",
  items: {
    [item_id: string]: {
      start: int,
      end: int,
      delta: int,
      per_minute: float | null
    }
  },
  metrics_partial: bool
}

`inventory_delta` / `rates` 仅 `run --until-done` 返回，是库存净变化：只比较 start/end 快照，无法区分收获、种植消耗、解锁购买和使用物品。差值可能为负；`metrics_partial=true` 表示窗口不完整或时间字段不可用，不应把速率当成完整产量。普通 `run --wait` 仍返回快速预览结果。

StopResult = {
  job_id: string | null,
  state: "stopped" | "completed" | "failed",
  restored: bool,
  transaction_id: string | null
}

RefreshResult = {
  refreshed: int,
  opened: int,
  updated: int,
  closed: int,
  warnings: Warning[]
}

JobsData = { jobs: JobData[] }

SpeedData = {
  value: float,
  previous_value: float,
  max_value: float
}
```

### 6.10 UnlockResult

```text
UnlockResult = {
  name: string,              // 规范内部 id
  dry_run: bool,
  before_level: int,
  after_level: int,
  cost: { [item_id: string]: int } | null,  // 调用时下一级成本
  affordable: bool,          // 调用时下一级是否可负担
  purchased: int,            // 实际购买级数；dry_run 为 0
  stopped_reason: "not_affordable" | "max_level" | "prerequisite" | "dlc" | "unsupported" | null,
  inventory_before: { [item_id: string]: int },
  inventory_after: { [item_id: string]: int }
}
```

`stopped_reason=prerequisite` 对应稳定错误码 `prerequisite_missing`。

### 6.11 事务结果

```text
TransactionData = {
  transaction_id: string,
  status: "prepared" | "open",
  entry: string,
  files: TransactionFile[],
  save_backup: string | null
}

TransactionFile = {
  name: string,
  action: "created" | "unchanged" | "overwritten" | "skipped",
  before_md5: string | null,
  after_md5: string,
  backup: string | null
}

DeployResult = {
  transaction_id: string | null,
  dry_run: bool,
  entry: string,
  files: TransactionFile[],
  summary: { created: int, unchanged: int, overwritten: int, skipped: int },
  warnings: Warning[]
}

RestoreResult = {
  transaction_id: string,
  status: "closed" | "aborted",
  restored: { name: string, action: "restored" | "deleted" | "skipped" }[],
  conflicts: { name: string, expected_md5: string, actual_md5: string }[],
  save_restored: bool
}

CleanResult = {
  dry_run: bool,
  removed_transactions: string[],
  removed_orphans: string[],
  kept: int
}
```

### 6.12 ValidateData

```text
ValidateData = {
  ok: bool,
  files: {
    name: string,
    ok: bool,
    errors: { message: string, line: int | null, column: int | null }[]
  }[]
}
```

### 6.13 DocSearchData / DocReadData

```text
DocSearchData = {
  query: string,
  results: {
    id: string,
    title: string,
    snippet: string,
    score: float,
    locked: bool,
    dlc: bool,
    lang: string,
    lang_fallback: bool,
    reason: "title" | "body" | "unlock" | "path"
  }[]
}

DocReadData = {
  id: string,
  title: string,
  lang: string,
  lang_fallback: bool,
  locked: bool,
  spoilers_hidden: bool,
  markdown: string
}
```

### 6.14 HintData

```text
HintData = {
  hints: {
    unlock_id: string,
    name: string,
    level: int,
    max_level: int,
    next_cost: { [item_id: string]: int } | null,
    affordable: bool,
    parent: string | null,
    docs_id: string | null,
    reason: string
  }[],
  resource_gaps: { [item_id: string]: int }[]
}
```

### 6.15 SimulateData / ScreenshotData

```text
SimulateData = {
  seed: int,
  unlocks: "current" | "all",
  items: { [item_id: string]: int },
  speedup: int,
  simulated_time: float,
  output: OutputLine[],
  inventory_delta: { [item_id: string]: int },
  error: RuntimeErrorInfo | null,
  restored: bool
}

ScreenshotData = {
  path: string,
  width: int,
  height: int,
  captured_at: string,
  data_base64: string | null
}
```

## 7. MCP 适配器

- 可选能力，`tfwr mcp` 启动 stdio JSON-RPC。
- 工具名：`tfwr_<command>`，例如 `tfwr_state`、`tfwr_run`、`tfwr_unlock`。
- 输入 schema 镜像 CLI 参数；每个工具接受可选 `config`。当前版本 `--until-done`、`wait`、`rate` 只走 CLI，不扩展 MCP。
- 输出为同一 JSON 信封；长任务返回 `job_id`，由 `tfwr_output` 读取。
- 不复制业务逻辑；直接调用 CLI core。

