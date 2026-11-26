# 语法速查

> 这是给 Agent 的简短速查，不是游戏官方文档的副本。完整语法、解锁条件与示例以 `tfwr docs` 从本机游戏安装目录读取的官方页面为准。

## 基本结构

```python
quick_print("hello")

for i in range(10):
    move(North)
    if can_harvest():
        harvest()
```

- 缩进表示代码块。
- 支持 `if` / `elif` / `else`、`for`、`while`、函数、列表、字典、集合与元组。
- 具体可用语法受当前解锁限制。

## 常用内置函数

| 函数 | 作用 |
| --- | --- |
| `move(direction)` | 向 `North` / `South` / `East` / `West` 移动 |
| `get_pos_x()` / `get_pos_y()` | 当前无人机坐标 |
| `get_world_size()` | 当前农场边长 |
| `can_move(direction)` | 是否可移动 |
| `harvest()` | 收获当前格 |
| `can_harvest()` | 当前格是否可收获 |
| `plant(entity)` | 种植，例如 `plant(Entities.Bush)` |
| `get_entity_type()` | 当前格实体类型 |
| `get_ground_type()` | 当前格地面类型 |
| `till()` | 翻地 |
| `get_water()` | 当前格水分 |
| `use_item(item)` | 使用物品，例如浇水 |
| `do_a_flip()` | 装饰动作 |
| `quick_print(value)` | 输出一行，供 `tfwr output` 读取 |
| `get_time()` | 当前游戏时间 |
| `num_items(item)` | 库存数量 |
| `unlock(name)` | 用库存解锁 |
| `get_cost(name)` | 下一级成本 |

方向和实体通常是内置常量：

```python
move(North)
plant(Entities.Bush)
use_item(Items.Water)
```

## 脚本入口

`config.json` 的 `entry` 必须是部署后的顶层 `.py` 文件名。CLI 不猜默认入口：

```json
{
  "entry": "main.py"
}
```

## 输出与错误

- `quick_print` 输出进入 job ring buffer，`tfwr output --since` 按序号读取。
- 语法错误在执行前由 `tfwr validate` 或 `tfwr run` 返回，带行号与列号。
- 运行时错误会暂停游戏；`tfwr output` 与 `tfwr state.last_error` 可读取。
- 单行超过 1000 字符会截断并标记 `truncated`。

## 不要做的事

- 不要直接改 `save.json`、进度或选项文件。
- 不要把未解锁内容当作已知；用 `tfwr progress` / `tfwr docs` 查询。
- 不要在脚本里依赖未写入 `config.json` 的入口文件名。
