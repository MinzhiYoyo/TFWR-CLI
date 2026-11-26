# TFWR-cli 文档

> 版本：1.0.0
> 适用：Windows 10/11、《The Farmer Was Replaced》Steam 版

这套文档面向玩家和 AI Agent，说明如何安装 `TFWR-cli`、用 `tfwr` 读取游戏状态、在项目目录写脚本、部署并运行，以及如何排查常见问题。

游戏官方文档不随本项目分发；`tfwr docs` 在运行时从玩家本机的游戏安装目录读取。

## 目录

| 文档 | 内容 |
| --- | --- |
| [install.md](./install.md) | 发布包安装、自检与卸载 |
| [quickstart.md](./quickstart.md) | 五分钟跑通第一个项目 |
| [commands.md](./commands.md) | 命令、参数、退出码与 JSON 信封 |
| [api.md](./api.md) | HTTP bridge 与 CLI 接口契约 |
| [syntax.md](./syntax.md) | 游戏脚本语法速查（非官方文档副本） |
| [mcp.md](./mcp.md) | 可选 MCP stdio 适配器 |
| [troubleshooting.md](./troubleshooting.md) | 常见错误与修复 |
| [config.example.json](./config.example.json) | 最小项目配置示例 |

## 三层交付物

| 名称 | 作用 |
| --- | --- |
| `GameRunTime` | 游戏内 BepInEx 插件；只读游戏事实、刷新窗口、运行脚本、输出与截图 |
| `tfwr` CLI | 项目源码、部署/备份/恢复、文档检索、提示与错误归一化 |
| `documents` | 本文档目录 |

`CLI + documents = SKILL`；`GameRunTime + SKILL = TFWR-cli`。

## 边界

- 不直接改写 `save.json`、进度或选项文件；购买解锁等状态变更走游戏自身方法。
- 不提供离线游戏数据；游戏未运行或插件未注入时，数据命令返回 `game_not_running`。
- 不复制官方文档全文，不引入社区攻略作为运行时数据源。
- 截图只在显式调用 `tfwr screenshot` 时执行。
