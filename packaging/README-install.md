# TFWR-cli 安装指南

> 版本：1.0.0
> 适用：Windows 10/11、Steam 版《The Farmer Was Replaced》

这个 zip 是**自包含安装包**。安装后你会得到：

| 组件 | 作用 |
| --- | --- |
| GameRunTime | 游戏内 BepInEx 插件，提供状态、网格、运行、输出、截图等能力 |
| `tfwr.exe` | 给玩家和 AI 使用的命令行工具 |
| Documents / SKILL | 安装、命令、MCP、AI 使用与排障文档 |

## 1. 前置条件

- Windows 10/11。
- 已经安装 Steam 版《The Farmer Was Replaced》，并且至少启动过一次。
- **不需要**安装 Python、uv、BepInEx、TEWR、MoreExpand 或其他 mod。
- 安装过程不需要联网。

> 这个 zip 不包含游戏本身。BepInEx 5.4.23.5 已经打包在安装器里，由安装器写入游戏目录。

## 2. 安装

1. **先关闭游戏。**
2. 把 zip 解压到一个普通文件夹。不要在压缩包里直接运行。
3. 双击 `install.cmd`。
4. 安装器会自动检测 Steam 游戏目录；检测不到时会让你手动选择。
5. 如果游戏在 `Program Files` 下，Windows 可能要求管理员权限。右键 `install.cmd` →「以管理员身份运行」。
6. 安装完成后，启动游戏，**手动加载一个存档**。
7. 打开一个新的 PowerShell 或终端，运行：

```powershell
tfwr doctor
```

如果安装器没有把 `tfwr` 加入 PATH，可以直接运行：

```powershell
& "$env:LOCALAPPDATA\tfwr\bin\tfwr.exe" doctor
```

`doctor` 全部 pass 后，再运行：

```powershell
tfwr status
tfwr state
```

> **重要：** GameRunTime 不会模拟鼠标或键盘，也不能替你点击菜单或读取存档。必须由你启动游戏并加载存档；之后 CLI 才能读取游戏数据。
>
> **Important:** the CLI cannot click through the menu or load a save for you. Start the game and load a save manually before running state commands.

AI / 自动化安装可以关闭交互提示：

```powershell
.\install.cmd -NoPrompt -GameDir "<游戏目录>" -NoPath
```

`-NoPath` 不修改用户 PATH；之后用 `%LOCALAPPDATA%\tfwr\bin\tfwr.exe` 的绝对路径。

## 3. 安装到哪里

| 内容 | 位置 |
| --- | --- |
| BepInEx + GameRunTime | `<游戏目录>\BepInEx\`、`<游戏目录>\winhttp.dll`、`doorstop_config.ini` |
| `tfwr.exe` | `%LOCALAPPDATA%\tfwr\bin\tfwr.exe` |
| Documents / SKILL | `%LOCALAPPDATA%\tfwr\documents\` |
| 本地修复 payload | `%LOCALAPPDATA%\tfwr\payload\` |
| 安装清单 | `%LOCALAPPDATA%\tfwr\install.json` |
| 安装日志 | `%LOCALAPPDATA%\tfwr\logs\install.log` |

安装器会先检测已有的 BepInEx：

- 没有：安装 zip 内置的 BepInEx 5.4.23.5。
- 已有兼容的 BepInEx 5.x：优先复用，不覆盖配置。
- 已有 BepInEx 6 或其他 loader：停止安装并提示，不会强行覆盖。

已有 BepInEx 或插件需要备份时，备份会放在游戏目录下的 `TFWR-cli-backup-<时间>`。

## 4. 第一个项目

在任意目录创建：

```text
demo/
  config.json
  src/
    main.py
```

`config.json`：

```json
{
  "src": ["src"],
  "include": ["**/*.py"],
  "entry": "main.py",
  "backup_dir": "../.tfwr/backups",
  "backup_keep": 50
}
```

`src/main.py`：

```python
quick_print("hello from tfwr")
```

先创建 `backup_dir`（示例中是 `demo/../.tfwr/backups`），然后在 `demo/` 下运行：

```powershell
tfwr deploy
tfwr run
tfwr output
tfwr stop
```

`stop` 默认停止并恢复本次部署的代码；`--keep` 保留部署。

## 5. 给 AI 使用

推荐把以下文件交给 AI：

- `documents/SKILL.md`
- `documents/commands.md`
- `documents/mcp.md`
- `documents/troubleshooting.md`

MCP 客户端配置示例：

```json
{
  "command": "%LOCALAPPDATA%\\tfwr\\bin\\tfwr.exe",
  "args": ["mcp"]
}
```

不同客户端的字段名不同，以客户端文档为准。AI 只需要调用 `tfwr.exe`，不需要 Python。

## 6. 卸载

运行：

```powershell
& "$env:LOCALAPPDATA\tfwr\uninstall.ps1"
```

或双击安装目录下的 `uninstall.cmd`。

卸载会：

- 删除 GameRunTime 插件。
- 删除 CLI、Documents 与本地 payload。
- 从用户 PATH 中移除 `%LOCALAPPDATA%\tfwr\bin`。
- 不删除游戏存档、`save.json`、进度或选项文件。
- 如果 BepInEx 是安装器装的，且没有其他插件使用它，则一并移除；如果检测到其他插件，保留 BepInEx 并提示。

## 7. 常见问题

### Windows 提示“已保护你的电脑”或 SmartScreen

这是未签名 exe 的常见提示。确认 zip 来源可信后，点击「更多信息」→「仍要运行」。正式发布建议使用代码签名证书。

### 解压后运行 install.cmd 没反应

- 确认已经把 zip 完整解压。
- 右键 `install.cmd` →「以管理员身份运行」。
- 查看 `%LOCALAPPDATA%\tfwr\logs\install.log`。

### `tfwr --version` 不是 1.0.0

安装器会把 `%LOCALAPPDATA%\tfwr\bin` 放到用户 PATH 最前面，但已经打开的终端不会自动刷新。请打开一个新的终端再试。如果仍然命中旧版（例如 `uv tool` 装的 `tfwr`）：

```powershell
& "$env:LOCALAPPDATA\tfwr\bin\tfwr.exe" --version
```

也可以卸载旧的 `tfwr` 工具，或把 `%LOCALAPPDATA%\tfwr\bin` 手动移到 PATH 最前。

### `tfwr doctor` 说找不到游戏

- 确认游戏已经安装。
- 重新运行 `install.cmd -GameDir "你的游戏目录"`。
- 游戏目录下应该能看到 `TheFarmerWasReplaced.exe` 和 `TheFarmerWasReplaced_Data\Managed\Core.dll`。

### `tfwr state` 显示 `in_game: no`

游戏已经启动，但还没有加载存档。请手动进入存档；CLI 不会替你点击。

### 游戏更新后不能用了

BepInEx 或 GameRunTime 可能需要更新。运行 `tfwr doctor --json` 查看 `game_build`、插件版本和 `compat_warnings`，然后安装新的发布包。

### 想卸载但找不到 uninstall

运行：

```powershell
& "$env:LOCALAPPDATA\tfwr\uninstall.ps1"
```

如果脚本也不存在，删除 `%LOCALAPPDATA%\tfwr\`，并从游戏目录删除 `BepInEx\plugins\TFWR.Cli.GameRunTime\`。不要删除存档。

## 8. 许可证

本项目使用 **GNU General Public License v3.0 only**（GPL-3.0-only）。

发布包内含 BepInEx 5.4.23.5 等第三方组件，它们保留各自的许可证；详见 `THIRD-PARTY-NOTICES.md`。

## 9. 反馈

提交问题时请附上：

- `tfwr doctor --json` 输出。
- `<游戏目录>\BepInEx\LogOutput.log`。
- `%LOCALAPPDATA%\tfwr\logs\install.log`。
- 游戏版本、Windows 版本与复现步骤。

不要把 token 写进 issue。
