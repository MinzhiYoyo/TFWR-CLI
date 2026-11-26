# cli

`tfwr` 命令行：通过 HTTP 读取 `GameRunTime` 的游戏事实，负责项目源码、部署/恢复、运行/输出、文档检索、提示、执行控制与 MCP。发布包把它打包为单文件 `tfwr.exe`。

## 边界

- 项目源码、代码文件拷贝/部署/备份/恢复；不直接读写游戏内存。
- HTTP 客户端、语义化命令、`--json`、错误归一化；游戏内动作通过 `GameRunTime` 的 HTTP 服务端调用。
- 文档索引与提示引擎。
- 可选 `tfwr mcp`，复用同一套 core，不复制业务逻辑。

## 命令

| 命令 | 说明 |
| --- | --- |
| `status` / `doctor` | 在线/离线诊断；`doctor --installation-only` 只查安装文件 |
| `state` / `grid` / `progress` / `rules` | 状态、网格、科技树与规则数据 |
| `files list/read` | 项目、存档、窗口内存三种视图 |
| `backup` / `deploy` / `refresh` / `restore` / `clean` | 事务与部署 |
| `run` / `wait` / `rate` / `stop` / `output` / `jobs` / `validate` | 运行、阻塞等待、库存净速率、输出与校验 |
| `pause` / `resume` / `step` / `speed` / `screenshot` | 执行控制与截图 |
| `unlock` | 通过游戏方法购买解锁 |
| `docs search/read/api` / `hint` | 官方文档与下一步建议 |
| `mcp` | MCP stdio 适配器 |

全局参数：`--config`、`--json`、`--url`、`--port`、`--request-timeout`、`--token`、`--lang`、`--cache-dir`、`--verbose`、`--quiet`、`--no-color`；`--help` / `--version` 不要求游戏。

端口顺序：`--url` > `TFWR_URL` > `--port` / `TFWR_PORT` > `%LOCALAPPDATA%\tfwr\port` > 8787–8797 探测；端口文件与探测结果都要通过 `GET /ping`。

## 构建

```powershell
cd cli
uv sync
uv run tfwr --version
```

单文件 exe：

```powershell
powershell -File scripts/build-cli-exe.ps1 -Clean
```

产物是 `artifacts/cli-exe/tfwr.exe`。发布 zip 不包含 CLI 的 `.py` 源码。

## 依赖

- 构建/运行：Python 3.11+、`uv`、`httpx`。
- 发布：单文件 `tfwr.exe`，用户不需要安装 Python。
- MCP：Python 标准库 JSON-RPC，不引入额外 SDK。
- 不使用模拟按键或屏幕识别作为主路径。
