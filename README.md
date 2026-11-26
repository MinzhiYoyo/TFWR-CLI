# TFWR-CLI

> 《The Farmer Was Replaced》的 BepInEx 游戏内运行时 + `tfwr` 命令行 + AI 文档包。

TFWR-CLI 为玩家和 AI Agent 提供一条受控通道：读取游戏状态与规则、编辑项目脚本、部署并运行、获取输出与提示。

## 组成

| 名称 | 作用 |
| --- | --- |
| `GameRunTime` | 游戏内 BepInEx 插件；提供状态、网格、规则、运行、输出、截图与解锁 |
| `tfwr` CLI | 项目源码、部署/备份/恢复、文档检索、提示、错误归一化与 MCP 适配 |
| `documents` | 安装、快速开始、命令、语法、MCP、排障与接口契约 |

`CLI + documents = SKILL`；`GameRunTime + SKILL = TFWR-CLI`。

## 能做什么

- 读：无人机、库存、解锁、网格、游戏时间、执行状态与规则数据。
- 写：在项目目录编辑源码，CLI 按 `config.json` 部署到存档；覆盖前备份。
- 跑：`tfwr run` 部署并运行入口；支持停止、暂停、输出与截图。
- 等：`tfwr run --until-done` / `tfwr wait` 阻塞到完成、失败或预算到点。
- 量：`tfwr rate` 返回库存净变化与每分钟速率。
- 问：索引本机游戏官方文档，按解锁过滤并结合科技树成本给出建议。
- 装：自包含发布包内置 BepInEx 与 `tfwr.exe`，不需要另装 Python。

## 安装

发布包用户：解压 zip，运行 `install.cmd`，按 zip 根目录的 `README.md` 操作。

从源码运行 CLI：

```powershell
cd cli
uv sync
uv run tfwr --version
```

## 快速开始

1. 启动游戏并**手动加载存档**。
2. 在项目目录创建 `config.json`，参考 [documents/quickstart.md](documents/quickstart.md)。
3. 运行：

```powershell
tfwr doctor
tfwr run --until-done
```

## 文档

| 文档 | 内容 |
| --- | --- |
| [documents/install.md](documents/install.md) | 发布包安装、自检与卸载 |
| [documents/quickstart.md](documents/quickstart.md) | 五分钟跑通第一个项目 |
| [documents/commands.md](documents/commands.md) | 命令、参数、退出码与 JSON 信封 |
| [documents/syntax.md](documents/syntax.md) | 游戏脚本语法速查 |
| [documents/mcp.md](documents/mcp.md) | MCP stdio 适配器 |
| [documents/troubleshooting.md](documents/troubleshooting.md) | 常见错误与修复 |
| [documents/api.md](documents/api.md) | HTTP bridge 与 CLI 接口契约 |
| [documents/SKILL.md](documents/SKILL.md) | 给 AI Agent 的使用说明 |

## 从源码构建

前置条件：Windows 10/11、.NET SDK、Python 3.11+、`uv`；构建 GameRunTime 需要本机游戏目录和 BepInEx 5.4.23.5。

### CLI

```powershell
cd cli
uv sync
uv run tfwr --version
```

构建单文件 exe：

```powershell
powershell -File scripts/build-cli-exe.ps1 -Clean
```

### GameRunTime

```powershell
dotnet build mod/src/TFWR.Cli.GameRunTime/TFWR.Cli.GameRunTime.csproj -c Release -p:GameDir="<游戏目录>"
```

把 `mod/src/TFWR.Cli.GameRunTime/bin/Release/` 下的两个 DLL 复制到游戏的 `BepInEx/plugins/TFWR.Cli.GameRunTime/`。

### 发布包

```powershell
powershell -File scripts/package.ps1 -GameDir "<游戏目录>"
```

脚本说明见 [scripts/README.md](scripts/README.md)。

## 架构

```text
Agent / 人类
    │ shell
    ▼
CLI（tfwr, Python）──────────────┐
    │ HTTP 127.0.0.1              │ 可选：tfwr mcp
    ▼                             ▼
GameRunTime（C# / net46）     MCP 客户端
    │ 反射 + Harmony
    ▼
The Farmer Was Replaced（Unity Mono）
```

GameRunTime 只绑定 `127.0.0.1`；CLI 通过 HTTP 调用；MCP 是可选兼容层。

## 边界与限制

- 不直接改写 `save.json`、进度或选项文件。
- 游戏未运行或插件未注入时，数据命令返回 `game_not_running`。
- 首版只处理地表农场（`z = 0`）；采矿 DLC 返回 `surface_only`。
- `/step` 在当前游戏 build 返回 `unsupported`；`simulate` 尚未实现。
- 不复制游戏官方文档；`tfwr docs` 在运行时从本机安装目录读取。

## 参考与致谢

- [The Editor Was Replaced](https://github.com/LoreleiAurora/The-Editor-Was-Replaced)（MIT）
- [Kalteew/the-farmer-was-replaced-mcp](https://github.com/Kalteew/the-farmer-was-replaced-mcp)（MIT）
- [msmith93/tfwr_leaderboard_mod](https://github.com/msmith93/tfwr_leaderboard_mod)
- 游戏内置文档：CC0，仅在运行时读取。

## 许可证

本项目采用 **GNU General Public License v3.0 only**（GPL-3.0-only）。发布包内置的 BepInEx、UnityDoorstop、HarmonyX、MonoMod 等第三方组件保留各自许可证，详见 `packaging/THIRD-PARTY-NOTICES.md`。