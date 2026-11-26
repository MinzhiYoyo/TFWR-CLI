# 安装

> 目标：安装后能运行 `tfwr doctor`，并在游戏中完成一次 `deploy → run → output → stop`。

## 1. 发布包安装（推荐）

### 前置条件

- Windows 10/11。
- Steam 版《The Farmer Was Replaced》，至少启动过一次并有一个存档。
- 不需要安装 Python、uv、BepInEx、TEWR、MoreExpand 或其他 mod。
- 安装过程不需要联网。

### 步骤

1. 关闭游戏。
2. 解压发布 zip 到一个普通文件夹。
3. 双击 `install.cmd`。
4. 安装器自动检测 Steam 游戏目录；检测不到时手动选择。
5. 如果游戏在 `Program Files` 下，右键 `install.cmd` →「以管理员身份运行」。
6. 启动游戏，**手动加载存档**。
7. 打开新终端，运行：

```powershell
tfwr doctor
```

如果安装器没有把 `tfwr` 加入 PATH：

```powershell
& "$env:LOCALAPPDATA\tfwr\bin\tfwr.exe" doctor
```

`doctor` 全 pass 后：

```powershell
tfwr status
tfwr state
```

> GameRunTime 不模拟鼠标/键盘，也不能替你点击菜单或加载存档。必须手动进入存档，CLI 才能读取游戏数据。

### 安装落点

| 内容 | 位置 |
| --- | --- |
| BepInEx + GameRunTime | `<游戏目录>\BepInEx\`、`<游戏目录>\winhttp.dll`、`doorstop_config.ini` |
| `tfwr.exe` | `%LOCALAPPDATA%\tfwr\bin\tfwr.exe` |
| Documents / SKILL | `%LOCALAPPDATA%\tfwr\documents\` |
| 修复 payload | `%LOCALAPPDATA%\tfwr\payload\` |
| 安装清单 | `%LOCALAPPDATA%\tfwr\install.json` |
| 安装日志 | `%LOCALAPPDATA%\tfwr\logs\install.log` |

安装器会检测已有 BepInEx：兼容的 5.x 优先复用；需要替换时先备份到游戏目录下的 `TFWR-cli-backup-<时间>`；检测到 BepInEx 6 会停止并提示。

### 自检

```powershell
tfwr doctor --installation-only --json
tfwr doctor --json
```

`--installation-only` 不要求游戏在线，检查安装清单、游戏目录、BepInEx、GameRunTime、CLI、Documents 与 SKILL。

### 卸载

```powershell
& "$env:LOCALAPPDATA\tfwr\uninstall.ps1"
```

卸载不会修改存档、`save.json`、进度或选项文件。如果 BepInEx 是安装器装的且没有其他插件使用，会一并移除；否则保留并提示。

## 2. 自检项目

1. 启动游戏并加载存档。
2. 在项目目录创建 `config.json`（见 [quickstart.md](./quickstart.md)）。
3. 运行 `tfwr doctor`。任何 `fail` 按提示修复后再继续。

## 3. 常见安装问题

- **SmartScreen / “已保护你的电脑”**：未签名 exe 的常见提示；确认来源可信后选择「更多信息」→「仍要运行」。
- **PowerShell 执行策略**：`install.cmd` 已使用 `-ExecutionPolicy Bypass`；不要直接双击 `.ps1`。
- **找不到游戏目录**：运行 `install.cmd -GameDir "<游戏目录>"`。
- **已有 BepInEx**：安装器会复用或备份；BepInEx 6 不兼容，需要先移除。
- **`tfwr --version` 不是 1.0.0**：旧版 `tfwr` 可能仍在 PATH 中。安装器会把 `%LOCALAPPDATA%\tfwr\bin` 放到用户 PATH 最前；打开新终端，或直接用绝对路径 `& "$env:LOCALAPPDATA\tfwr\bin\tfwr.exe"`。
- **`in_game: no`**：游戏在菜单或未加载存档；手动进入存档，CLI 不会替你点击。

更多错误见 [troubleshooting.md](./troubleshooting.md)。
