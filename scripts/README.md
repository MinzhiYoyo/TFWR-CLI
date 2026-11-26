# scripts

构建/打包脚本：

| 脚本 | 作用 |
| --- | --- |
| `build-cli-exe.ps1` | 使用 PyInstaller 构建单文件 `tfwr.exe`，输出到 `artifacts/cli-exe/` |
| `fetch-bepinex.ps1` | 下载打包所需的 BepInEx 5.4.23.5 |
| `package.ps1` | 构建 CLI、GameRunTime 并生成发布 zip |

## 前置条件

- Windows 10/11
- .NET SDK
- Python 3.11+
- `uv`
- 构建 GameRunTime 时需要本机游戏目录和 BepInEx

## 生成发布包

```powershell
powershell -File scripts/package.ps1 -GameDir "<游戏目录>"
```

产物在 `artifacts/TFWR-cli-<version>.zip`。

安装和卸载脚本在 `packaging/`：

- `packaging/install.ps1` / `install.cmd`
- `packaging/uninstall.ps1` / `uninstall.cmd`

本目录只包含上表脚本。