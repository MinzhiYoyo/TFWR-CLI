"""Read-only and diagnostic ``tfwr`` commands."""

from __future__ import annotations

import hashlib
import json
import os
from collections.abc import Mapping, Sequence
from dataclasses import dataclass
from pathlib import Path
from typing import Any
from urllib.parse import quote

from .. import __version__
from ..bridge import API_VERSION
from ..config import ProjectConfig, read_source_text, text_md5, validate_deploy_name
from ..context import CliContext
from ..envelope import CommandResult, WarningInfo
from ..errors import TfwrError

_RULES_SECTIONS = ("items", "entities", "grounds", "unlocks", "functions", "all")

_ENTITY_GLYPHS = "ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789@#$%&*+="
_GROUND_COMMON = {
    "soil": ".",
    "grass": ",",
    "water": "~",
    "sand": ":",
    "stone": "%",
    "dirt": ";",
}
_GROUND_POOL = ".,:~;'_-+%"


@dataclass(frozen=True)
class Region:
    """A ``--region x,y,w,h`` rectangle."""

    x: int
    y: int
    w: int
    h: int

    @property
    def cell_count(self) -> int:
        return self.w * self.h

    def to_params(self) -> dict[str, int]:
        return {"x": self.x, "y": self.y, "w": self.w, "h": self.h}


def parse_region(text: str) -> Region:
    """Parse ``x,y,w,h``; raise ``invalid_argument`` for malformed values."""
    parts = text.split(",")
    if len(parts) != 4:
        raise TfwrError(
            "invalid_argument",
            f"Invalid region {text!r}; expected x,y,w,h.",
            hint="Example: --region 0,0,16,16.",
        )
    try:
        x, y, w, h = (int(part.strip()) for part in parts)
    except ValueError as exc:
        raise TfwrError(
            "invalid_argument",
            f"Invalid region {text!r}; all values must be integers.",
        ) from exc
    if x < 0 or y < 0 or w < 1 or h < 1:
        raise TfwrError(
            "invalid_argument",
            f"Invalid region {text!r}; x/y must be >= 0 and w/h must be >= 1.",
        )
    return Region(x=x, y=y, w=w, h=h)


def _mapping(value: object) -> dict[str, Any]:
    if isinstance(value, Mapping):
        return {str(key): item for key, item in value.items()}
    return {}


def _require_mapping(value: object, what: str) -> dict[str, Any]:
    if not isinstance(value, Mapping):
        raise TfwrError(
            "internal_error",
            f"GameRunTime returned invalid {what} data.",
            hint="Update GameRunTime and run `tfwr doctor`.",
        )
    return {str(key): item for key, item in value.items()}


def _sequence(value: object) -> list[Any]:
    if isinstance(value, list):
        return value
    return []


def _int_value(value: object, default: int = 0) -> int:
    if isinstance(value, bool) or not isinstance(value, int):
        return default
    return value


def _str_value(value: object, default: str = "") -> str:
    return value if isinstance(value, str) else default


def _str_or_none(value: object) -> str | None:
    return value if isinstance(value, str) else None


def _bool_or_none(value: object) -> bool | None:
    return value if isinstance(value, bool) else None


def _yes_no(value: object) -> str:
    if value is True:
        return "yes"
    if value is False:
        return "no"
    return "unknown"


def _bool_query(value: bool) -> str:
    return "true" if value else "false"


def _format_inventory(value: object) -> str:
    mapping = _mapping(value)
    if not mapping:
        return "-"
    return ", ".join(f"{key}={mapping[key]}" for key in sorted(mapping))


def _format_cost(value: object) -> str:
    mapping = _mapping(value)
    if not mapping:
        return "-"
    return ", ".join(f"{key}={mapping[key]}" for key in sorted(mapping))


def _format_table(headers: Sequence[str], rows: Sequence[Sequence[str]]) -> str:
    widths = [len(header) for header in headers]
    for row in rows:
        for index, cell in enumerate(row):
            if index < len(widths):
                widths[index] = max(widths[index], len(cell))
    lines = [
        "  ".join(header.ljust(widths[index]) for index, header in enumerate(headers)).rstrip()
    ]
    for row in rows:
        lines.append(
            "  ".join(
                cell.ljust(widths[index]) for index, cell in enumerate(row) if index < len(widths)
            ).rstrip()
        )
    return "\n".join(lines)


def _in_game_hint() -> str:
    return (
        "hint: start the game and load a save; "
        "tfwr cannot click through the menu or load a save for you."
    )


def render_status(data: Mapping[str, Any]) -> str:
    api_version = data.get("api_version")
    lines = [
        f"game_running: {_yes_no(data.get('game_running'))}",
        f"mod_loaded: {_yes_no(data.get('mod_loaded'))}",
        f"in_game: {_yes_no(data.get('in_game'))}",
        f"url: {data.get('url') or '-'}",
        f"port: {data.get('port') if data.get('port') is not None else '-'}",
        f"api_version: {api_version if api_version is not None else '-'}",
        f"plugin_version: {data.get('plugin_version') or '-'}",
        f"game_build: {data.get('game_build') or '-'}",
    ]
    if not data.get("game_running") or data.get("in_game") is not True:
        lines.append(_in_game_hint())
    return "\n".join(lines)


def render_state(data: Mapping[str, Any]) -> str:
    lines = [
        f"in_game: {_yes_no(data.get('in_game'))}",
        f"simulating: {_yes_no(data.get('simulating'))}",
        f"execution: {data.get('execution') or '-'}",
    ]
    world = _mapping(data.get("world"))
    if world:
        lines.append(f"world: {world.get('x')}x{world.get('y')}")
    else:
        lines.append("world: -")
    lines.append(f"speed: {data.get('speed') if data.get('speed') is not None else '-'}")
    lines.append(f"time: {data.get('time') if data.get('time') is not None else '-'}")
    lines.append(f"tick: {data.get('tick') if data.get('tick') is not None else '-'}")
    drones = _sequence(data.get("drones"))
    lines.append(f"drones: {len(drones)}")
    for drone in drones:
        drone_data = _mapping(drone)
        lines.append(
            "  {id} at ({x},{y},{z}) hat={hat} state={state}".format(
                id=drone_data.get("id", "?"),
                x=drone_data.get("x", "?"),
                y=drone_data.get("y", "?"),
                z=drone_data.get("z", "?"),
                hat=drone_data.get("hat") or "-",
                state=drone_data.get("state") or "-",
            )
        )
    lines.append(f"inventory: {_format_inventory(data.get('inventory'))}")
    unlocks = _mapping(data.get("unlocks"))
    lines.append(f"unlocks: {len(unlocks)}")
    keywords = _sequence(data.get("keywords"))
    lines.append("keywords: " + (", ".join(str(item) for item in keywords) or "-"))
    lines.append(f"current_file: {data.get('current_file') or '-'}")
    last_error = _mapping(data.get("last_error"))
    if last_error:
        message = _str_value(last_error.get("message"), "unknown error")
        line = last_error.get("line")
        column = last_error.get("column")
        location = ""
        if line is not None:
            location = f" (line {line}"
            location += f", column {column})" if column is not None else ")"
        lines.append(f"last_error: {message}{location}")
    else:
        lines.append("last_error: -")
    lines.append(f"game_version: {data.get('game_version') or '-'}")
    lines.append(f"plugin_version: {data.get('plugin_version') or '-'}")
    lines.append(f"snapshot_at: {data.get('snapshot_at') or '-'}")
    if data.get("in_game") is not True:
        lines.append(_in_game_hint())
    return "\n".join(lines)


def _assign_entity_symbols(identifiers: Sequence[str]) -> dict[str, str]:
    symbols: dict[str, str] = {}
    for index, identifier in enumerate(sorted(identifiers)):
        symbols[identifier] = _ENTITY_GLYPHS[index] if index < len(_ENTITY_GLYPHS) else "?"
    return symbols


def _assign_ground_symbols(identifiers: Sequence[str]) -> dict[str, str]:
    symbols: dict[str, str] = {}
    used: set[str] = set()
    for identifier in sorted(identifiers):
        common = _GROUND_COMMON.get(identifier)
        if common is not None and common not in used:
            symbols[identifier] = common
            used.add(common)
    for identifier in sorted(identifiers):
        if identifier in symbols:
            continue
        for candidate in _GROUND_POOL:
            if candidate not in used:
                symbols[identifier] = candidate
                used.add(candidate)
                break
        else:
            symbols[identifier] = "?"
    return symbols


def _render_grid_summary(summary: Mapping[str, Any]) -> list[str]:
    lines = ["summary:"]
    lines.append(f"  entities: {_format_inventory(summary.get('entities'))}")
    lines.append(f"  grounds: {_format_inventory(summary.get('grounds'))}")
    lines.append(f"  empty: {_int_value(summary.get('empty'))}")
    average_water = summary.get("avg_water")
    if isinstance(average_water, int | float) and not isinstance(average_water, bool):
        lines.append(f"  avg_water: {float(average_water):.3f}")
    else:
        lines.append("  avg_water: -")
    return lines


def render_grid(data: Mapping[str, Any]) -> str:
    world = _mapping(data.get("world"))
    region = _mapping(data.get("region"))
    world_x = _int_value(world.get("x"))
    world_y = _int_value(world.get("y"))
    region_x = _int_value(region.get("x"))
    region_y = _int_value(region.get("y"))
    region_w = _int_value(region.get("w"))
    region_h = _int_value(region.get("h"))
    lines = [
        f"world {world_x}x{world_y}  region x={region_x} y={region_y} "
        f"w={region_w} h={region_h}  z={_int_value(data.get('z'))}",
        f"returned_cells: {_int_value(data.get('returned_cells'))}"
        f"  truncated: {_yes_no(data.get('truncated'))}",
    ]

    summary = data.get("summary")
    cells = data.get("cells")
    if isinstance(summary, Mapping) and cells is None:
        lines.extend(_render_grid_summary(summary))
        if region_w > 64 or region_h > 64:
            lines.append("Region is larger than 64x64; use --region x,y,w,h for cells.")
        return "\n".join(lines)
    if not isinstance(cells, list):
        lines.append("no cell data")
        return "\n".join(lines)
    if region_w <= 0 or region_h <= 0:
        lines.append("no region data")
        return "\n".join(lines)
    if region_w > 64 or region_h > 64:
        lines.append(f"region is {region_w}x{region_h} (> 64x64); ASCII map skipped.")
        lines.append("Use --region x,y,w,h (at most 64x64) or --summary.")
        return "\n".join(lines)

    cells_by_position: dict[tuple[int, int], tuple[str | None, str]] = {}
    entity_ids: set[str] = set()
    ground_ids: set[str] = set()
    for cell in cells:
        cell_data = _mapping(cell)
        x = _int_value(cell_data.get("x"), -1)
        y = _int_value(cell_data.get("y"), -1)
        entity = _str_or_none(cell_data.get("entity"))
        ground = _str_value(cell_data.get("ground"), "unknown")
        cells_by_position[(x, y)] = (entity, ground)
        if entity:
            entity_ids.add(entity)
        ground_ids.add(ground)

    entity_symbols = _assign_entity_symbols(sorted(entity_ids))
    ground_symbols = _assign_ground_symbols(sorted(ground_ids))

    legend: dict[str, tuple[str, str, int]] = {}
    for y in range(region_y + region_h - 1, region_y - 1, -1):
        row: list[str] = []
        for x in range(region_x, region_x + region_w):
            cell = cells_by_position.get((x, y))
            if cell is None:
                row.append("?")
                continue
            entity, ground = cell
            if entity:
                symbol = entity_symbols.get(entity, "?")
                kind, identifier = "entity", entity
            else:
                symbol = ground_symbols.get(ground, "?")
                kind, identifier = "ground", ground
            row.append(symbol)
            previous = legend.get(symbol)
            legend[symbol] = (kind, identifier, (previous[2] if previous else 0) + 1)
        lines.append("".join(row))

    if legend:
        lines.append("")
        lines.append("legend:")
        for symbol in sorted(legend):
            kind, identifier, count = legend[symbol]
            lines.append(f"  {symbol} = {identifier} ({kind}, {count})")
    return "\n".join(lines)


def render_progress(data: Mapping[str, Any]) -> str:
    unlocks = _sequence(data.get("unlocks"))
    if not unlocks:
        return "No unlock progress data."
    rows: list[list[str]] = []
    for unlock in unlocks:
        unlock_data = _mapping(unlock)
        level = _int_value(unlock_data.get("level"))
        max_level = _int_value(unlock_data.get("max_level"))
        affordable = unlock_data.get("affordable")
        rows.append(
            [
                _str_value(unlock_data.get("id"), "?"),
                _str_value(unlock_data.get("name"), "?"),
                f"{level}/{max_level}",
                _str_value(unlock_data.get("status"), "?"),
                _format_cost(unlock_data.get("next_cost")),
                "-" if affordable is None else _yes_no(affordable),
            ]
        )
    return _format_table(("ID", "NAME", "LEVEL", "STATUS", "NEXT COST", "AFFORDABLE"), rows)


def render_rules(data: Mapping[str, Any]) -> str:
    labels = (
        ("items", "items"),
        ("entities", "entities"),
        ("grounds", "grounds"),
        ("unlocks", "unlocks"),
        ("functions", "functions"),
    )
    return "\n".join(f"{label}: {len(_sequence(data.get(section)))}" for section, label in labels)


def render_files(data: Mapping[str, Any]) -> str:
    save_dir = _str_value(data.get("save_dir"), "-")
    files = _sequence(data.get("files"))
    if not files:
        return f"save_dir: {save_dir}\nNo code files."
    rows: list[list[str]] = []
    for file_info in files:
        info = _mapping(file_info)
        md5 = _str_value(info.get("md5"))
        rows.append(
            [
                _str_value(info.get("name"), "?"),
                str(info.get("size", "?")),
                _yes_no(info.get("running")),
                _yes_no(info.get("window_open")),
                _yes_no(info.get("readonly")),
                md5[:8] if md5 else "-",
            ]
        )
    table = _format_table(("NAME", "SIZE", "RUNNING", "WINDOW", "READONLY", "MD5"), rows)
    return f"save_dir: {save_dir}\n{table}"


def render_unlock(data: Mapping[str, Any]) -> str:
    before = _int_value(data.get("before_level"))
    after = _int_value(data.get("after_level"))
    return "\n".join(
        [
            f"name: {data.get('name') or '-'}",
            f"dry_run: {_yes_no(data.get('dry_run'))}",
            f"level: {before} -> {after}",
            f"purchased: {_int_value(data.get('purchased'))}",
            f"cost: {_format_cost(data.get('cost'))}",
            f"affordable: {_yes_no(data.get('affordable'))}",
            f"inventory_before: {_format_inventory(data.get('inventory_before'))}",
            f"inventory_after: {_format_inventory(data.get('inventory_after'))}",
            f"stopped_reason: {data.get('stopped_reason') or '-'}",
        ]
    )


def render_doctor(checks: Sequence[Mapping[str, Any]], summary: Mapping[str, Any]) -> str:
    lines: list[str] = []
    for check in checks:
        status = _str_value(check.get("status"), "warn").upper()
        check_id = _str_value(check.get("id"), "?")
        message = _str_value(check.get("message"), "")
        lines.append(f"[{status}] {check_id}: {message}")
        hint = check.get("hint")
        if isinstance(hint, str) and hint:
            lines.append(f"       hint: {hint}")
    lines.append(
        "summary: pass={pass_count} warn={warn_count} fail={fail_count}".format(
            pass_count=_int_value(summary.get("pass")),
            warn_count=_int_value(summary.get("warn")),
            fail_count=_int_value(summary.get("fail")),
        )
    )
    return "\n".join(lines)


def _endpoint_warning(endpoint_url: str, error: TfwrError) -> WarningInfo:
    return WarningInfo(
        code="endpoint_unreachable",
        message=f"GameRunTime is not reachable at {endpoint_url}.",
        details={"error_code": error.code},
    )


def command_status(ctx: CliContext) -> CommandResult:
    data: dict[str, Any] = {
        "game_running": False,
        "mod_loaded": False,
        "in_game": None,
        "url": None,
        "port": None,
        "api_version": None,
        "plugin_version": None,
        "game_build": None,
    }
    warnings: list[WarningInfo] = []
    endpoint = ctx.resolve_endpoint()
    if endpoint is None:
        return CommandResult(data=data, human=render_status(data))

    data["url"] = endpoint.base_url
    data["port"] = endpoint.port
    try:
        with ctx.raw_bridge(endpoint) as bridge:
            ping_response = bridge.get("/ping")
            data["game_running"] = True
            data["mod_loaded"] = True
            ping_data = _mapping(ping_response.data)
            ping_api_version = ping_data.get("api_version")
            if isinstance(ping_api_version, int) and not isinstance(ping_api_version, bool):
                data["api_version"] = ping_api_version
            try:
                health_response = bridge.get("/health")
                health = _require_mapping(health_response.data, "health")
                ctx.set_health(health)
                data["in_game"] = _bool_or_none(health.get("in_game"))
                for key in ("api_version", "plugin_version", "game_build"):
                    value = health.get(key)
                    if isinstance(value, int | str) and not isinstance(value, bool):
                        data[key] = value
            except TfwrError as exc:
                warnings.append(
                    WarningInfo(
                        code="health_unavailable",
                        message=exc.message,
                        details={"error_code": exc.code},
                    )
                )
    except TfwrError as exc:
        data["game_running"] = False
        data["mod_loaded"] = False
        warnings.append(_endpoint_warning(endpoint.base_url, exc))
    return CommandResult(data=data, human=render_status(data), warnings=warnings)


def command_state(ctx: CliContext) -> CommandResult:
    with ctx.require_bridge("state") as bridge:
        response = bridge.get("/state")
    data = _require_mapping(response.data, "state")
    return CommandResult(data=data, human=render_state(data))


def _world_size(value: object) -> tuple[int, int]:
    world = _require_mapping(value, "grid world")
    x = world.get("x")
    y = world.get("y")
    if (
        isinstance(x, bool)
        or not isinstance(x, int)
        or isinstance(y, bool)
        or not isinstance(y, int)
    ):
        raise TfwrError(
            "internal_error",
            "GameRunTime returned an invalid grid world size.",
            hint="Update GameRunTime and run `tfwr doctor`.",
        )
    return x, y


def command_grid(
    ctx: CliContext,
    *,
    region: Region | None,
    summary: bool,
    max_cells: int,
    z: int,
) -> CommandResult:
    if z != 0:
        raise TfwrError(
            "unsupported",
            "Only the surface farm (z=0) is supported.",
            details={"z": z},
        )
    if max_cells < 1 or max_cells > 16384:
        raise TfwrError(
            "invalid_argument",
            f"--max-cells must be between 1 and 16384 (got {max_cells}).",
        )
    warnings: list[WarningInfo] = []
    with ctx.require_bridge("grid") as bridge:
        if summary or region is not None:
            params: dict[str, str | int] = {"max_cells": max_cells, "z": 0}
            if summary:
                params["summary"] = "true"
            if region is not None:
                params.update(region.to_params())
            response = bridge.get("/grid", params=params)
            data = _require_mapping(response.data, "grid")
        else:
            probe_response = bridge.get("/grid", params={"summary": "true", "max_cells": 1, "z": 0})
            probe = _require_mapping(probe_response.data, "grid")
            world_x, world_y = _world_size(probe.get("world"))
            if world_x > 64 or world_y > 64:
                data = probe
                warnings.append(
                    WarningInfo(
                        code="grid_summary",
                        message=(
                            f"World is {world_x}x{world_y} (larger than 64x64); "
                            "showing a summary. Use --region or --summary."
                        ),
                        details={"world": {"x": world_x, "y": world_y}},
                    )
                )
            else:
                response = bridge.get("/grid", params={"max_cells": max_cells, "z": 0})
                data = _require_mapping(response.data, "grid")
    return CommandResult(data=data, human=render_grid(data), warnings=warnings)


def command_progress(ctx: CliContext, *, include_locked: bool) -> CommandResult:
    with ctx.require_bridge("progress") as bridge:
        response = bridge.get("/progress", params={"include_locked": _bool_query(include_locked)})
    data = _require_mapping(response.data, "progress")
    return CommandResult(data=data, human=render_progress(data))


def command_rules(
    ctx: CliContext,
    *,
    section: str,
    include_locked: bool,
    include_dlc: bool,
) -> CommandResult:
    if section not in _RULES_SECTIONS:
        raise TfwrError(
            "invalid_argument",
            f"Unknown rules section {section!r}; expected one of {', '.join(_RULES_SECTIONS)}.",
        )
    with ctx.require_bridge("rules") as bridge:
        response = bridge.get(
            "/rules",
            params={
                "section": section,
                "include_locked": _bool_query(include_locked),
                "include_dlc": _bool_query(include_dlc),
            },
        )
    data = _require_mapping(response.data, "rules")
    return CommandResult(data=data, human=render_rules(data))


def command_files_list(ctx: CliContext) -> CommandResult:
    with ctx.require_bridge("files") as bridge:
        response = bridge.get("/files")
    data = _require_mapping(response.data, "files")
    return CommandResult(data=data, human=render_files(data))


def _read_deployed_file(ctx: CliContext, name: str) -> dict[str, Any]:
    with ctx.require_bridge("files"):
        health = ctx.health or {}
    raw_save_dir = health.get("save_dir")
    if not isinstance(raw_save_dir, str) or not raw_save_dir:
        raise TfwrError(
            "game_not_ready",
            "GameRunTime did not report a save directory.",
            hint="Open a save in the game, then retry; check compat warnings with `tfwr doctor`.",
        )
    save_dir = Path(raw_save_dir)
    if not save_dir.is_dir():
        raise TfwrError(
            "invalid_argument",
            f"Save directory does not exist: {save_dir}",
            hint="Check the save_dir reported by `tfwr doctor`.",
        )
    path = save_dir / name
    try:
        raw = path.read_bytes()
    except OSError as exc:
        raise TfwrError(
            "invalid_argument",
            f"Deployed file not found: {path}",
            hint="Deploy the project first, or run with --live.",
        ) from exc
    try:
        content = raw.decode("utf-8-sig")
    except UnicodeDecodeError as exc:
        raise TfwrError(
            "invalid_argument",
            f"Deployed file is not valid UTF-8: {path}",
        ) from exc
    return {
        "name": name,
        "content": content,
        "md5": hashlib.md5(raw, usedforsecurity=False).hexdigest(),
        "source": "deployed",
        "window_open": None,
        "running": None,
    }


def _read_live_file(ctx: CliContext, name: str) -> dict[str, Any]:
    with ctx.require_bridge("files") as bridge:
        response = bridge.get(f"/files/{quote(name, safe='')}", params={"live": "true"})
    raw = _require_mapping(response.data, "file")
    content = raw.get("content")
    if not isinstance(content, str):
        raise TfwrError(
            "internal_error",
            "GameRunTime returned file data without content.",
            hint="Update GameRunTime and run `tfwr doctor`.",
        )
    raw_md5 = raw.get("md5")
    raw_source = raw.get("source")
    return {
        "name": _str_value(raw.get("name"), name),
        "content": content,
        "md5": raw_md5 if isinstance(raw_md5, str) else text_md5(content),
        "source": raw_source if raw_source in {"project", "deployed", "live"} else "live",
        "window_open": _bool_or_none(raw.get("window_open")),
        "running": _bool_or_none(raw.get("running")),
    }


def _read_project_file(ctx: CliContext, name: str) -> dict[str, Any]:
    project = ctx.project(required=True)
    if project is None:
        raise TfwrError(
            "invalid_config",
            f"Config file not found: {ctx.settings.config_path}",
            hint="Create config.json, or pass --config <path>.",
        )
    source_file = project.find(name)
    if source_file is None:
        raise TfwrError(
            "invalid_argument",
            f"File is not included by the project: {name}",
            hint=f"Entry is {project.entry!r}; check `include` in config.json.",
        )
    content = read_source_text(source_file.path)
    return {
        "name": source_file.deploy_name,
        "content": content,
        "md5": text_md5(content),
        "source": "project",
        "window_open": None,
        "running": None,
    }


def command_files_read(
    ctx: CliContext,
    name: str,
    *,
    deployed: bool,
    live: bool,
) -> CommandResult:
    if deployed and live:
        raise TfwrError("invalid_argument", "--deployed and --live are mutually exclusive.")
    validate_deploy_name(name, allow_builtins=True)
    if deployed:
        data = _read_deployed_file(ctx, name)
        content = data["content"]
    elif live:
        data = _read_live_file(ctx, name)
        content = data["content"]
    else:
        data = _read_project_file(ctx, name)
        content = data["content"]
    return CommandResult(data=data, human=content)


def command_unlock(
    ctx: CliContext,
    name: str,
    *,
    count: int,
    dry_run: bool,
) -> CommandResult:
    target = name.strip()
    if not target:
        raise TfwrError("invalid_argument", "Unlock name must not be empty.")
    if count < 1 or count > 100:
        raise TfwrError("invalid_argument", f"--count must be between 1 and 100 (got {count}).")
    with ctx.require_bridge("unlock") as bridge:
        response = bridge.post(
            "/unlock",
            json_body={"name": target, "count": count, "dry_run": dry_run},
        )
    data = _require_mapping(response.data, "unlock")
    return CommandResult(data=data, human=render_unlock(data))


def _check(
    check_id: str,
    status: str,
    message: str,
    hint: str | None = None,
) -> dict[str, Any]:
    return {"id": check_id, "status": status, "message": message, "hint": hint}


def _check_readable_dir(field: str, health: Mapping[str, Any] | None) -> dict[str, Any]:
    if health is None:
        return _check(field, "warn", f"{field} not checked: GameRunTime is unavailable.")
    raw_path = health.get(field)
    if not isinstance(raw_path, str) or not raw_path.strip():
        return _check(
            field,
            "fail",
            f"GameRunTime did not report {field}.",
            "Check GameRunTime compatibility warnings or open a save in the game.",
        )
    path = Path(raw_path)
    if not path.is_dir() or not os.access(path, os.R_OK):
        return _check(
            field,
            "fail",
            f"{field} is missing or unreadable: {path}",
            "Check the installation / save path and filesystem permissions.",
        )
    return _check(field, "pass", f"{field} is readable: {path}")


def _transaction_check(project: ProjectConfig | None) -> dict[str, Any] | None:
    if project is None:
        return None
    latest_path = project.backup_dir / project.project_id / "latest.json"
    if not latest_path.is_file():
        return _check(
            "transaction",
            "pass",
            "No transaction has been created for this project.",
        )
    try:
        raw = json.loads(latest_path.read_text(encoding="utf-8"))
    except (OSError, ValueError) as exc:
        return _check(
            "transaction",
            "fail",
            f"latest.json is unreadable: {latest_path}",
            f"Fix or remove the transaction record: {exc}",
        )
    if not isinstance(raw, Mapping):
        return _check(
            "transaction",
            "fail",
            f"latest.json is not a JSON object: {latest_path}",
            "Fix or remove the transaction record.",
        )
    status = raw.get("status")
    transaction_id = raw.get("transaction_id")
    if status == "open":
        return _check(
            "transaction",
            "warn",
            f"Transaction {transaction_id} is open; the next run will be refused.",
            "Run `tfwr restore`, or `tfwr restore --force` to discard it.",
        )
    if status == "prepared":
        return _check(
            "transaction",
            "warn",
            f"Transaction {transaction_id} is prepared and has not been run.",
            "Run `tfwr run` to reuse it, or `tfwr restore` to close it.",
        )
    return _check(
        "transaction",
        "pass",
        f"Latest transaction {transaction_id} is {status}.",
    )


def _install_manifest_path(ctx: CliContext) -> Path:
    return ctx.settings.cache_dir / "install.json"


def _path_check(
    check_id: str,
    value: object,
    *,
    kind: str,
    hint: str,
) -> dict[str, Any]:
    if not isinstance(value, str) or not value.strip():
        return _check(check_id, "fail", f"install.json does not define {check_id}.", hint)
    path = Path(value)
    exists = path.is_dir() if kind == "dir" else path.is_file()
    if not exists:
        return _check(check_id, "fail", f"{check_id} is missing: {path}", hint)
    return _check(check_id, "pass", f"{check_id}: {path}")


def _installation_checks(ctx: CliContext, *, required: bool) -> list[dict[str, Any]]:
    manifest_path = _install_manifest_path(ctx)
    if not manifest_path.is_file():
        if not required:
            return []
        return [
            _check(
                "install_manifest",
                "fail",
                f"Install manifest not found: {manifest_path}",
                "Run install.cmd from the release zip, or pass --cache-dir.",
            )
        ]

    try:
        raw = json.loads(manifest_path.read_text(encoding="utf-8"))
    except (OSError, ValueError) as exc:
        return [
            _check(
                "install_manifest",
                "fail",
                f"Install manifest is unreadable: {manifest_path}",
                f"Re-run install.cmd; details: {exc}",
            )
        ]
    if not isinstance(raw, Mapping):
        return [
            _check(
                "install_manifest",
                "fail",
                f"Install manifest is not a JSON object: {manifest_path}",
                "Re-run install.cmd.",
            )
        ]

    checks = [_check("install_manifest", "pass", f"Install manifest: {manifest_path}")]
    manifest_version = raw.get("cli_version")
    if manifest_version == __version__:
        checks.append(_check("install_version", "pass", f"CLI version is {__version__}."))
    else:
        checks.append(
            _check(
                "install_version",
                "fail",
                f"Install manifest version {manifest_version!r} does not match CLI {__version__}.",
                "Re-run install.cmd so the CLI and GameRunTime versions match.",
            )
        )

    game_dir = raw.get("game_dir")
    checks.append(
        _path_check(
            "game_dir",
            game_dir,
            kind="dir",
            hint="Re-run install.cmd and choose the game directory.",
        )
    )
    if isinstance(game_dir, str) and game_dir.strip():
        game_path = Path(game_dir)
        checks.append(
            _path_check(
                "game_exe",
                str(game_path / "TheFarmerWasReplaced.exe"),
                kind="file",
                hint="Check the game directory; the Steam install may have moved.",
            )
        )
        checks.append(
            _path_check(
                "game_core",
                str(game_path / "TheFarmerWasReplaced_Data" / "Managed" / "Core.dll"),
                kind="file",
                hint="The game files are incomplete; verify the Steam installation.",
            )
        )
        bepinex_default = game_path / "BepInEx"
    else:
        checks.append(
            _check("game_exe", "fail", "game_dir is missing, so game_exe was not checked.")
        )
        checks.append(
            _check("game_core", "fail", "game_dir is missing, so game_core was not checked.")
        )
        bepinex_default = None

    bepinex_dir = raw.get("bepinex_dir")
    if not isinstance(bepinex_dir, str) or not bepinex_dir.strip():
        bepinex_dir = str(bepinex_default) if bepinex_default is not None else ""
    checks.append(
        _path_check(
            "bepinex",
            str(Path(bepinex_dir) / "core" / "BepInEx.dll"),
            kind="file",
            hint="Re-run install.cmd; it installs the bundled BepInEx.",
        )
    )

    plugin_dir_value = raw.get("plugin_dir")
    if not isinstance(plugin_dir_value, str) or not plugin_dir_value.strip():
        plugin_dir_value = (
            str(Path(bepinex_dir) / "plugins" / "TFWR.Cli.GameRunTime")
            if isinstance(bepinex_dir, str) and bepinex_dir
            else ""
        )
    plugin_dir = Path(plugin_dir_value) if plugin_dir_value else None
    plugin_ok = plugin_dir is not None and (
        (plugin_dir / "TFWR.Cli.GameRunTime.dll").is_file()
        and (plugin_dir / "TFWR.Cli.GameRunTime.Core.dll").is_file()
    )
    if plugin_ok:
        checks.append(_check("plugin", "pass", f"GameRunTime plugin: {plugin_dir}"))
    else:
        checks.append(
            _check(
                "plugin",
                "fail",
                f"GameRunTime plugin is missing: {plugin_dir or 'unknown'}",
                "Re-run install.cmd, or run the installer again to restore GameRunTime.",
            )
        )

    checks.append(
        _path_check(
            "cli",
            raw.get("cli_path"),
            kind="file",
            hint="Re-run install.cmd to restore tfwr.exe.",
        )
    )
    checks.append(
        _path_check(
            "documents",
            raw.get("documents_dir"),
            kind="dir",
            hint="Re-run install.cmd to restore Documents and SKILL.md.",
        )
    )
    documents_dir = raw.get("documents_dir")
    if isinstance(documents_dir, str) and documents_dir.strip():
        skill = Path(documents_dir) / "SKILL.md"
        if skill.is_file():
            checks.append(_check("skill", "pass", f"SKILL.md: {skill}"))
        else:
            checks.append(
                _check(
                    "skill",
                    "fail",
                    f"SKILL.md is missing: {skill}",
                    "Re-run install.cmd to restore Documents.",
                )
            )
    else:
        checks.append(
            _check("skill", "fail", "documents_dir is missing, so SKILL.md was not checked.")
        )

    if isinstance(raw.get("payload_dir"), str) and raw["payload_dir"].strip():
        payload_plugin = Path(raw["payload_dir"]) / "GameRunTime" / "TFWR.Cli.GameRunTime.dll"
        checks.append(
            _path_check(
                "payload",
                str(payload_plugin),
                kind="file",
                hint="Re-run install.cmd; the local repair payload is incomplete.",
            )
        )
    else:
        checks.append(
            _check(
                "payload",
                "fail",
                "install.json does not define payload_dir.",
                "Re-run install.cmd to restore the local repair payload.",
            )
        )

    return checks


def _doctor_result(checks: list[dict[str, Any]]) -> CommandResult:
    summary = {
        "pass": sum(1 for check in checks if check["status"] == "pass"),
        "warn": sum(1 for check in checks if check["status"] == "warn"),
        "fail": sum(1 for check in checks if check["status"] == "fail"),
    }
    data = {"checks": checks, "summary": summary}
    error: TfwrError | None = None
    if summary["fail"] > 0:
        error = TfwrError(
            "doctor_failed",
            f"{summary['fail']} doctor check(s) failed.",
            hint="Fix the failed checks above, then run `tfwr doctor` again.",
            details={"checks": checks, "summary": summary},
        )
    return CommandResult(data=data, human=render_doctor(checks, summary), error=error)


def command_doctor(ctx: CliContext, *, installation_only: bool = False) -> CommandResult:
    if installation_only:
        return _doctor_result(_installation_checks(ctx, required=True))

    checks: list[dict[str, Any]] = _installation_checks(ctx, required=False)
    health: dict[str, Any] | None = None
    endpoint = ctx.resolve_endpoint()
    if endpoint is None:
        checks.append(
            _check(
                "port",
                "fail",
                "No GameRunTime endpoint was found.",
                "Start the game, or pass --url / --port; run `tfwr status` to inspect.",
            )
        )
        checks.append(_check("ping", "warn", "Not checked: no GameRunTime endpoint was found."))
        checks.append(_check("health", "warn", "Not checked: no GameRunTime endpoint was found."))
        checks.append(
            _check("api_version", "warn", "Not checked: no GameRunTime endpoint was found.")
        )
    else:
        checks.append(
            _check(
                "port",
                "pass",
                f"GameRunTime endpoint: {endpoint.base_url} (source: {endpoint.source}).",
            )
        )
        try:
            with ctx.raw_bridge(endpoint) as bridge:
                bridge.get("/ping")
                checks.append(_check("ping", "pass", "GET /ping succeeded."))
                try:
                    response = bridge.get("/health")
                    health = _require_mapping(response.data, "health")
                    ctx.set_health(health)
                except TfwrError as exc:
                    checks.append(
                        _check(
                            "health",
                            "fail",
                            f"GET /health failed ({exc.code}): {exc.message}",
                            exc.hint,
                        )
                    )
                    checks.append(
                        _check("api_version", "warn", "Not checked because /health is unavailable.")
                    )
                else:
                    checks.append(
                        _check(
                            "health",
                            "pass",
                            "GET /health succeeded "
                            f"(api_version={health.get('api_version')}, "
                            f"plugin={health.get('plugin_version')}).",
                        )
                    )
                    api_version = health.get("api_version")
                    if (
                        isinstance(api_version, int)
                        and not isinstance(api_version, bool)
                        and api_version == API_VERSION
                    ):
                        checks.append(
                            _check("api_version", "pass", f"api_version is {API_VERSION}.")
                        )
                    else:
                        checks.append(
                            _check(
                                "api_version",
                                "fail",
                                f"api_version {api_version!r} is not supported "
                                f"(expected {API_VERSION}).",
                                "Update the CLI or GameRunTime so api_version matches.",
                            )
                        )
        except TfwrError as exc:
            checks.append(
                _check(
                    "ping",
                    "fail",
                    f"GET /ping failed ({exc.code}): {exc.message}",
                    exc.hint,
                )
            )
            checks.append(_check("health", "warn", "Not checked because ping failed."))
            checks.append(_check("api_version", "warn", "Not checked because ping failed."))

    project = None
    try:
        project = ctx.project(required=False)
    except TfwrError as exc:
        checks.append(_check("config", "fail", f"{exc.code}: {exc.message}", exc.hint))
    else:
        if project is None:
            checks.append(
                _check(
                    "config",
                    "warn",
                    f"config.json not found: {ctx.settings.config_path}",
                    "Create config.json to use project commands; "
                    "read-only game commands still work.",
                )
            )
        else:
            checks.append(
                _check(
                    "config",
                    "pass",
                    f"Loaded {project.path.name} (project_id={project.project_id}, "
                    f"entry={project.entry}, files={len(project.files)}).",
                )
            )

    checks.append(_check_readable_dir("save_dir", health))
    checks.append(_check_readable_dir("docs_dir", health))

    transaction_check = _transaction_check(project)
    if transaction_check is not None:
        checks.append(transaction_check)

    return _doctor_result(checks)
