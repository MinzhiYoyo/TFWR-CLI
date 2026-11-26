# MCP 适配器

`tfwr mcp` 是可选的 MCP stdio 适配器，把同一套 CLI core 暴露为工具。主路径仍然是 shell 调用 `tfwr`；MCP 只用于支持 MCP 的客户端。

## 启动

```powershell
tfwr mcp
```

发布包安装后，如果 PATH 中没有 `tfwr`：

```powershell
& "$env:LOCALAPPDATA\tfwr\bin\tfwr.exe" mcp
```

进程使用 stdin/stdout 传输 JSON-RPC 2.0，不监听网络端口。日志写 stderr。

## 协议

最小实现支持：

- `initialize`
- `tools/list`
- `tools/call`

不支持资源、采样、提示模板等扩展。

## 工具

工具名格式：`tfwr_<command>`，例如：

- `tfwr_state`
- `tfwr_grid`
- `tfwr_progress`
- `tfwr_rules`
- `tfwr_files_list`
- `tfwr_run`
- `tfwr_stop`
- `tfwr_output`
- `tfwr_docs_search`
- `tfwr_hint`

现有工具参数镜像 CLI；每个工具接受可选 `config`。返回值是同一 JSON 信封。`--until-done`、`tfwr wait`、`tfwr rate` 当前版本未加入 MCP 参数/工具。

长任务（`run`）返回 `job_id`，由 `tfwr_output` 读取；MCP 的 `tfwr_run` 当前版本不暴露 `--until-done` / `--game-time`。

`tfwr wait` 和 `tfwr rate` 当前版本只提供 CLI 入口，未加入 MCP 工具列表。需要阻塞等待时，优先使用 shell 调用 `tfwr run --until-done`，不要让 MCP 客户端自行 `Sleep` 轮询。

## 客户端配置示例

不同客户端配置格式不同，通常需要：

```json
{
  "command": "%LOCALAPPDATA%\\tfwr\\bin\\tfwr.exe",
  "args": ["mcp"]
}
```

具体字段以客户端文档为准。不要把 token 写进客户端配置文件；用环境变量 `TFWR_TOKEN`。

## 边界

- 不复制业务逻辑；MCP 工具直接调用 CLI core。
- 不提供 shell、任意文件读写或网络代理。
- 游戏未运行时数据工具返回 `game_not_running`，不伪造数据。
