# 快速开始

> 目标：从空项目到 `quick_print("hello")` 出现在 `tfwr output`。

## 1. 创建项目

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

`backup_dir` 必须已经存在，工具不会自动创建根目录。建议放在项目外并加入 `.gitignore`。

## 2. 检查连接

启动游戏并**手动加载存档**（CLI 不模拟鼠标/键盘，不能替你点击菜单），然后在 `demo/` 下运行：

```powershell
tfwr status
tfwr doctor
tfwr state --json
```

`state.in_game` 应为 `true`。如果为 `false`，先进入存档。

## 3. 部署与运行

```powershell
tfwr deploy
tfwr run
tfwr output
```

`deploy` 会把 `include` 命中的文件复制到当前存档目录，并调用 `GameRunTime` 刷新代码窗口。`run` 默认组合：

```text
backup → deploy → refresh → run
```

`run` 默认只等待 2 秒并返回 `job_id`、运行状态和输出尾部，适合快速预览。需要等脚本真正结束、报错或到达执行预算时，使用：

```powershell
tfwr run --timeout 60 --until-done --json
```

- `--timeout` 是真实时间预算；`--game-time` 是游戏时间预算；到点会主动停止脚本。
- `--max-wait` 只限制 CLI 等待，不停止脚本；不设置时 `--until-done` 会一直等待。游戏暂停时 `--game-time` 不推进，建议同时设置 `--max-wait`。
- 运行时错误会以 `paused + error` 返回，不会让 Agent 永久阻塞；加 `--stop-on-error` 可在出错后直接停止。
- 想观察已有脚本的产出速度：`tfwr rate --window 60 --clock game --items wood --json`。
- 只需要流式输出时，仍可使用 `tfwr output --follow`。

## 4. 停止与恢复

```powershell
tfwr stop
```

默认停止执行并恢复本次事务部署的代码。需要保留部署时：

```powershell
tfwr stop --keep
```

之后可手动恢复：

```powershell
tfwr restore
```

未恢复的 `open` 事务会阻止下一次 `run`；先 `restore`，或明确丢弃：

```powershell
tfwr restore --force
```

## 5. 读取游戏数据

```powershell
tfwr state
tfwr grid --region 0,0,8,8
tfwr grid --summary
tfwr progress
tfwr rules --section items
tfwr files list
tfwr files read main.py --live
```

所有命令都支持 `--json`。脚本和 Agent 应使用 `--json`，人类输出不保证稳定。

## 6. 文档与提示

```powershell
tfwr docs search carrot
tfwr docs read unlocks/carrots
tfwr hint
tfwr hint --topic watering
```

`docs` 从当前游戏安装目录读取官方文档；默认隐藏 `<spoiler>` 与未解锁正文。

## 7. 购买解锁

```powershell
tfwr unlock carrots --dry-run
tfwr unlock carrots
```

购买走游戏自身方法，不直接改 `save.json`。购买不可逆；`restore` 不恢复游戏进度。
