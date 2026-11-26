# 故障排查

## 安装失败 / `doctor --installation-only` 失败

1. 查看 `%LOCALAPPDATA%\tfwr\logs\install.log`。
2. 运行：

```powershell
& "$env:LOCALAPPDATA\tfwr\bin\tfwr.exe" doctor --installation-only --json
```

3. 常见原因：
   - 游戏目录选错：目录下必须有 `TheFarmerWasReplaced.exe` 和 `TheFarmerWasReplaced_Data\Managed\Core.dll`。
   - 游戏在 `Program Files`：右键 `install.cmd` →「以管理员身份运行」。
   - 已有 BepInEx 6：先移除，再安装内置的 BepInEx 5.4.23.5。
   - 杀软/SmartScreen 拦截：确认来源可信后允许运行；正式发布应使用代码签名。

## `in_game: no` / `game_not_ready`

游戏已经启动，但在菜单或没有加载存档。请手动进入存档；CLI 不模拟鼠标/键盘，不会替你点击。

## `game_not_running`

游戏进程未启动，或 `GameRunTime` 未注入。

1. 启动游戏并进入存档。
2. 检查 `<游戏目录>/BepInEx/LogOutput.log` 是否有 `TFWR CLI GameRunTime ... initialized`。
3. 运行 `tfwr doctor`。

## 端口 / 连接失败

- 检查 `%LOCALAPPDATA%\tfwr\port` 是否存在且端口可连接。
- 默认端口 8787–8797；如果被占用，插件会顺序探测。
- 运行：

```powershell
Invoke-RestMethod http://127.0.0.1:8787/ping
```

- 仍失败时，检查防火墙 / 安全软件是否拦截 loopback。

## `version_mismatch`

CLI 与 `GameRunTime` 的 `api_version` 不匹配。升级到同一发布版本；不要混用旧插件与新 CLI。

## `unsupported`

当前游戏 build 缺少某个反射绑定或能力。运行 `tfwr doctor --json` / 查看 `/health.compat_warnings`；不要回退到改存档。

## 命令一直不返回 / Agent 不动

- `tfwr run --until-done` 和 `tfwr wait` 默认会一直等待；没有执行预算时不会主动停止脚本。
- 推荐显式设置预算：`tfwr run --timeout 60 --until-done --json`，或 `tfwr run --game-time 60 --max-wait 120 --until-done --json`。
- 只限制 CLI 等待、不停止脚本：`--max-wait 120`。
- 如果命令返回 `outcome=still_running`，job 仍在运行；用 `tfwr wait --job <id>` 继续等待，或 `tfwr stop`。
- 运行时错误应该以 `paused + error` 返回；如果一直不返回，先 `tfwr jobs` 查看状态，再 `tfwr stop`。

## `job_failed` / `job_timeout` / `wait_timeout`

- `job_failed`：job 以运行时错误结束，检查返回的 `error` 与 `output_tail`。
- `job_timeout`：`--timeout` 或 `--game-time` 预算到点，属于正常停止；需要把超时视为失败时使用 `--fail-on timeout`。
- `wait_timeout`：CLI 的 `--max-wait` 到点，但 job 仍在运行；job 没有被停止。

## `transaction_open`

上一次运行没有恢复。先查看：

```powershell
tfwr jobs
tfwr restore
```

确认不需要保留时，才使用 `tfwr restore --force`。

## `restore_conflict`

部署后代码文件被外部修改。CLI 不会覆盖冲突文件。先备份或手动比对，再决定是否强制恢复。

## `overwrite_required`

目标文件已存在且不属于本项目。确认要覆盖后：

```powershell
tfwr deploy --overwrite
```

首次覆盖会备份到 `backup_dir`。

## `file_running`

目标文件正在执行。先：

```powershell
tfwr stop
```

## `docs_stale` / 文档缺失

- `tfwr docs` 只读取当前游戏安装目录的官方文档。
- 游戏更新后重启 CLI 让索引重建。
- 缺失页面按游戏规则回退 EN；响应中会标注 `lang_fallback`。
- 不安装社区 wiki 或手写 gotchas 作为替代。

## 截图失败

- 游戏窗口最小化或渲染不可用时，`tfwr screenshot` 返回明确错误。
- 先把游戏窗口恢复并重试；截图不是状态读取的替代品。

## 日志

- 插件日志：`<游戏目录>/BepInEx/LogOutput.log`。
- CLI 诊断：`tfwr --verbose ...`，错误输出在 stderr。
- 提交问题时附 `tfwr doctor --json`、游戏 build、插件版本与复现步骤；不要附 token。
