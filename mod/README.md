# mod

`GameRunTime`：`TFWR-cli` 的游戏运行时注入件。

当前实现：状态、网格、进度、规则、文件、运行 / 停止、输出、执行控制、截图、校验与解锁端点；接口契约见 [documents/api.md](../documents/api.md)。

## 边界

- 只提供 HTTP JSON：版本、健康、代码文件元数据、代码窗口刷新、状态快照、运行 / 停止、job 与输出。
- 不负责项目文件拷贝/备份/恢复；代码文件由 CLI 写入，`GameRunTime` 只提供 `/refresh`。
- `/refresh` 只读存档顶层 `.py`，不写文件、不重载存档。
- `/state` 在模拟线程读取同一 `lockSimulation` 下的快照；菜单 / 加载中返回 `in_game=false`，不返回 `game_not_ready`。
- `/run`/`/stop` 在主线程执行；`/run` 不部署、不刷新、不备份；运行错误按游戏语义为 `paused` + `last_error`。
- `/jobs/{id}/output` 使用每 job 的 ring buffer；输出统一走该端点，不提供 `/output` 别名。
- `/unlock` 在主线程执行，调用游戏 `MainSim.GetUnlockCost` / `MainSim.UnlockOrUpgrade`；菜单 / 模拟中返回 `game_not_ready`，执行中返回 `already_running`，不直接改写 `save.json`。
- `/unlock` 的 `name` 使用 `ResourceManager` 科技树名（如 `speed`、`pumpkins`、`watering`）；`/state.unlocks` 是已授予内容映射，不等同科技树。
- `/files`、`/refresh` 只在已加载存档并进入游戏后可用；菜单、加载中返回 `ok=false, error.code=game_not_ready`，不扫描或更新窗口。`/ping`、`/health`、`/state` 在菜单仍可用。
- 不直接读写 `save.json`、进度、选项等非代码存档文件。
- 只绑定 `127.0.0.1`，端口 `8787`–`8797` 顺序探测。
- 只接受顶层 `.py` 文件名；拒绝路径分隔符、`..`、Windows 保留名和 `__builtins__.py` 写入。
- 产品代码不使用鼠标 / 键盘输入模拟。

## 布局

```text
mod/
  Directory.Build.props
  src/
    TFWR.Cli.GameRunTime.Core/   # netstandard2.0 + net46，纯逻辑，无 Unity/BepInEx 依赖
      State/                     # StateMapper / StateSnapshot
      Jobs/                      # OutputRingBuffer / JobTable / RunRequest / OutputFileTailer
      Unlocks/                   # 名称解析 / count 校验 / 停止原因
      Items/                     # ItemBlock double[] → int 映射
    TFWR.Cli.GameRunTime/        # net46，BepInEx 5 插件
      GameStateReader.cs         # 同刻状态快照
      SimThreadDispatcher.cs     # 模拟线程队列
      SimulationHook.cs          # Harmony postfix，仅 drain 队列
      JobManager.cs              # job / 输出 / 停止 / 超时
      LoggerLevelPatch.cs        # Logger 错误 / 警告级别
```

`Core` 同时输出 `netstandard2.0` 与 `net46`：`net46` 不能直接引用 `netstandard2.0` 程序集，插件使用 `net46` 目标。

## 构建

`GameDir` 必须由 `-p:GameDir` 或 `TFWR_GAME_DIR` 传入，仓库不写死本机路径。

```powershell
dotnet build mod/src/TFWR.Cli.GameRunTime/TFWR.Cli.GameRunTime.csproj -c Release `
  -p:GameDir="<game root>"
```

或：

```powershell
$env:TFWR_GAME_DIR = '<game root>'
dotnet build mod/src/TFWR.Cli.GameRunTime/TFWR.Cli.GameRunTime.csproj -c Release
```

游戏/BepInEx 引用均为 `Private=false`，构建输出只包含插件与 `Core` 程序集。

## 端口与 token

- 端口文件：`%LOCALAPPDATA%\tfwr\port`，格式 `{port,pid,api_version,updated_at}`；启动时原子写，退出时尽力删除。
- token：BepInEx 配置 `BepInEx\config\tfwr.cli.gameruntime.cfg` 的 `[Http] Token`，默认空（关闭）；非空时除 `/ping` 外要求 `X-TFWR-Token`。

## 约束

- Unity / 游戏 API 只在主线程队列执行；HTTP 后台线程不直接碰游戏对象。
- `/state` 的 `Farm` / `GridManager` / `Drone` 读取只在模拟线程队列中执行；模拟线程空闲 / 暂停时由 `lockSimulation` + `Monitor.PulseAll` 唤醒。Harmony hook 不可用时只允许暂停 / 空闲读取，执行中返回 504。
- `/run` / `/stop` / job 状态轮询在主线程；输出来自 `Logger.OnOutputChanged`（游戏线程），写入 job ring 时加锁；`/jobs` 读取最近一次 Tick 快照，最坏约 100 ms 滞后。
- `Logger.LogError` / `LogWarning` / `WriteLog` 的 Harmony patch 只用于输出级别；失效时回退行前缀分类与 `GetOutputString` 轮询。
- ring 每 job 2000 行 / 2 MB，单行 1000 字符截断；输出统一走 `/jobs/{id}/output`。
- `/unlock` 在主线程队列执行；要求 `in_game && !simulating && !executing`；DLC 返回 `surface_only`，绑定缺失返回 `unsupported`；购买开始后超时不回滚。
- 反射集中在 `Compat/ReflectionFacade.cs`，启动时解析并缓存；缺失绑定写入 `compat_warnings`，相关端点返回 `unsupported`。
- 不提交 `bin/`、`obj/`、游戏 DLL、插件二进制、日志或 token。
- 产品代码不使用鼠标 / 键盘输入模拟。