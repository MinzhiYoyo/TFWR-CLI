"""Minimal MCP stdio adapter for the tfwr CLI.

Only ``initialize``, ``tools/list`` and ``tools/call`` are implemented.  Tool
calls run through the same ``tfwr.cli.run`` entry point as the shell command,
so business logic is not duplicated.
"""

from __future__ import annotations

import contextlib
import io
import json
import sys
from collections.abc import Callable, Mapping, Sequence
from dataclasses import dataclass
from typing import Any, Final

from . import __version__
from .cli import run

PROTOCOL_VERSION: Final = "2024-11-05"
SERVER_NAME: Final = "tfwr"
SERVER_VERSION: Final = __version__

ToolArgs = Mapping[str, Any]


@dataclass(frozen=True)
class ToolSpec:
    name: str
    description: str
    build_argv: Callable[[ToolArgs], list[str]]
    schema: dict[str, Any]


def _flag(args: ToolArgs, key: str) -> bool:
    return args.get(key) is True


def _value(args: ToolArgs, key: str) -> Any:
    return args.get(key)


def _add_optional(argv: list[str], args: ToolArgs, key: str, flag: str) -> None:
    value = _value(args, key)
    if value is not None:
        argv.extend([flag, str(value)])


def _bool_flag(argv: list[str], args: ToolArgs, key: str, flag: str) -> None:
    if _flag(args, key):
        argv.append(flag)


def _simple_builder(command: Sequence[str]) -> Callable[[ToolArgs], list[str]]:
    def build(args: ToolArgs) -> list[str]:
        del args
        return list(command)

    return build


def _grid_argv(args: ToolArgs) -> list[str]:
    argv = ["grid", "--json"]
    region = args.get("region")
    if isinstance(region, str) and region:
        argv.extend(["--region", region])
    _bool_flag(argv, args, "summary", "--summary")
    _add_optional(argv, args, "max_cells", "--max-cells")
    _add_optional(argv, args, "z", "--z")
    return argv


def _rules_argv(args: ToolArgs) -> list[str]:
    argv = ["rules", "--json"]
    _add_optional(argv, args, "section", "--section")
    _bool_flag(argv, args, "include_locked", "--include-locked")
    _bool_flag(argv, args, "include_dlc", "--include-dlc")
    return argv


def _files_read_argv(args: ToolArgs) -> list[str]:
    name = args.get("name")
    if not isinstance(name, str) or not name:
        raise ValueError("files_read requires a name")
    argv = ["files", "read", name, "--json"]
    _bool_flag(argv, args, "deployed", "--deployed")
    _bool_flag(argv, args, "live", "--live")
    return argv


def _unlock_argv(args: ToolArgs) -> list[str]:
    name = args.get("name")
    if not isinstance(name, str) or not name:
        raise ValueError("unlock requires a name")
    argv = ["unlock", name, "--json"]
    _bool_flag(argv, args, "dry_run", "--dry-run")
    _add_optional(argv, args, "count", "--count")
    return argv


def _run_argv(args: ToolArgs) -> list[str]:
    argv = ["run", "--json"]
    for key, flag in (
        ("no_deploy", "--no-deploy"),
        ("replace", "--replace"),
        ("stop_on_error", "--stop-on-error"),
    ):
        _bool_flag(argv, args, key, flag)
    _add_optional(argv, args, "wait", "--wait")
    _add_optional(argv, args, "timeout", "--timeout")
    _add_optional(argv, args, "speed", "--speed")
    return argv


def _output_argv(args: ToolArgs) -> list[str]:
    argv = ["output", "--json"]
    _add_optional(argv, args, "job", "--job")
    _add_optional(argv, args, "since", "--since")
    _bool_flag(argv, args, "follow", "--follow")
    return argv


def _clean_argv(args: ToolArgs) -> list[str]:
    argv = ["clean", "--json"]
    _bool_flag(argv, args, "orphans", "--orphans")
    _bool_flag(argv, args, "dry_run", "--dry-run")
    _add_optional(argv, args, "keep", "--keep")
    return argv


def _docs_search_argv(args: ToolArgs) -> list[str]:
    query = args.get("query")
    if not isinstance(query, str) or not query:
        raise ValueError("docs_search requires a query")
    argv = ["docs", "search", query, "--json"]
    _add_optional(argv, args, "limit", "--limit")
    return argv


def _docs_read_argv(args: ToolArgs) -> list[str]:
    doc_id = args.get("id")
    if not isinstance(doc_id, str) or not doc_id:
        raise ValueError("docs_read requires an id")
    argv = ["docs", "read", doc_id, "--json"]
    _bool_flag(argv, args, "spoilers", "--spoilers")
    _bool_flag(argv, args, "include_locked", "--include-locked")
    return argv


def _docs_api_argv(args: ToolArgs) -> list[str]:
    function = args.get("function")
    if not isinstance(function, str) or not function:
        raise ValueError("docs_api requires a function")
    return ["docs", "api", function, "--json"]


def _hint_argv(args: ToolArgs) -> list[str]:
    argv = ["hint", "--json"]
    _add_optional(argv, args, "topic", "--topic")
    _add_optional(argv, args, "error", "--error")
    _add_optional(argv, args, "limit", "--limit")
    return argv


def _validate_argv(args: ToolArgs) -> list[str]:
    argv = ["validate", "--json"]
    _bool_flag(argv, args, "all", "--all")
    _add_optional(argv, args, "file", "--file")
    return argv


def _step_argv(args: ToolArgs) -> list[str]:
    argv = ["step", "--json"]
    _add_optional(argv, args, "count", "--count")
    return argv


def _speed_argv(args: ToolArgs) -> list[str]:
    value = args.get("value")
    if not isinstance(value, (int, float)) or isinstance(value, bool):
        raise ValueError("speed requires a numeric value")
    return ["speed", str(value), "--json"]


def _screenshot_argv(args: ToolArgs) -> list[str]:
    argv = ["screenshot", "--json"]
    _add_optional(argv, args, "out", "--out")
    _bool_flag(argv, args, "base64", "--base64")
    return argv


def _schema(
    properties: Mapping[str, Any] | None = None,
    required: Sequence[str] = (),
) -> dict[str, Any]:
    return {
        "type": "object",
        "properties": dict(properties or {}),
        "required": list(required),
        "additionalProperties": False,
    }


_STRING = {"type": "string"}
_INT = {"type": "integer"}
_NUMBER = {"type": "number"}
_BOOL = {"type": "boolean"}


TOOLS: Final[tuple[ToolSpec, ...]] = (
    ToolSpec(
        "tfwr_status",
        "Check whether the game and GameRunTime are online.",
        _simple_builder(["status", "--json"]),
        _schema(),
    ),
    ToolSpec(
        "tfwr_doctor",
        "Run installation and connection checks.",
        _simple_builder(["doctor", "--json"]),
        _schema(),
    ),
    ToolSpec(
        "tfwr_state", "Read a state snapshot.", _simple_builder(["state", "--json"]), _schema()
    ),
    ToolSpec(
        "tfwr_grid",
        "Read the farm grid or a summary.",
        _grid_argv,
        _schema(
            {
                "region": _STRING,
                "summary": _BOOL,
                "max_cells": _INT,
                "z": _INT,
            }
        ),
    ),
    ToolSpec(
        "tfwr_progress",
        "Read technology-tree progress and costs.",
        lambda args: [
            "progress",
            "--json",
            *(["--include-locked"] if _flag(args, "include_locked") else []),
        ],
        _schema({"include_locked": _BOOL}),
    ),
    ToolSpec(
        "tfwr_rules",
        "Read game rules (items, entities, grounds, unlocks, functions).",
        _rules_argv,
        _schema(
            {
                "section": {"type": "string"},
                "include_locked": _BOOL,
                "include_dlc": _BOOL,
            }
        ),
    ),
    ToolSpec(
        "tfwr_files_list",
        "List project and deployed code files.",
        _simple_builder(["files", "list", "--json"]),
        _schema(),
    ),
    ToolSpec(
        "tfwr_files_read",
        "Read a project, deployed, or live code file.",
        _files_read_argv,
        _schema({"name": _STRING, "deployed": _BOOL, "live": _BOOL}, ("name",)),
    ),
    ToolSpec(
        "tfwr_unlock",
        "Buy an unlock level through the game.",
        _unlock_argv,
        _schema({"name": _STRING, "count": _INT, "dry_run": _BOOL}, ("name",)),
    ),
    ToolSpec(
        "tfwr_backup",
        "Create a prepared transaction snapshot.",
        lambda args: [
            "backup",
            "--json",
            *(["--include-save"] if _flag(args, "include_save") else []),
        ],
        _schema({"include_save": _BOOL}),
    ),
    ToolSpec(
        "tfwr_deploy",
        "Deploy project files to the active save.",
        lambda args: [
            "deploy",
            "--json",
            *(["--dry-run"] if _flag(args, "dry_run") else []),
            *(["--overwrite"] if _flag(args, "overwrite") else []),
        ],
        _schema({"dry_run": _BOOL, "overwrite": _BOOL}),
    ),
    ToolSpec(
        "tfwr_refresh", "Refresh code windows.", _simple_builder(["refresh", "--json"]), _schema()
    ),
    ToolSpec(
        "tfwr_run",
        "Backup, deploy, refresh, and run the project entry.",
        _run_argv,
        _schema(
            {
                "no_deploy": _BOOL,
                "replace": _BOOL,
                "wait": _NUMBER,
                "timeout": _NUMBER,
                "speed": _NUMBER,
                "stop_on_error": _BOOL,
            }
        ),
    ),
    ToolSpec(
        "tfwr_stop",
        "Stop the current execution.",
        lambda args: ["stop", "--json", *(["--keep"] if _flag(args, "keep") else [])],
        _schema({"keep": _BOOL}),
    ),
    ToolSpec(
        "tfwr_restore",
        "Restore the active transaction.",
        lambda args: [
            "restore",
            "--json",
            *(["--force"] if _flag(args, "force") else []),
            *(["--include-save"] if _flag(args, "include_save") else []),
        ],
        _schema({"force": _BOOL, "include_save": _BOOL}),
    ),
    ToolSpec(
        "tfwr_clean",
        "Remove old transactions and optional orphaned files.",
        _clean_argv,
        _schema({"orphans": _BOOL, "dry_run": _BOOL, "keep": _INT}),
    ),
    ToolSpec(
        "tfwr_output",
        "Read job output.",
        _output_argv,
        _schema({"job": _STRING, "since": _INT, "follow": _BOOL}),
    ),
    ToolSpec("tfwr_jobs", "List recent jobs.", _simple_builder(["jobs", "--json"]), _schema()),
    ToolSpec(
        "tfwr_validate",
        "Validate project code with the game parser.",
        _validate_argv,
        _schema({"all": _BOOL, "file": _STRING}),
    ),
    ToolSpec(
        "tfwr_pause",
        "Pause the current execution.",
        _simple_builder(["pause", "--json"]),
        _schema(),
    ),
    ToolSpec(
        "tfwr_resume",
        "Resume the current execution.",
        _simple_builder(["resume", "--json"]),
        _schema(),
    ),
    ToolSpec(
        "tfwr_step",
        "Advance the paused execution (unsupported on this build).",
        _step_argv,
        _schema({"count": _INT}),
    ),
    ToolSpec(
        "tfwr_speed",
        "Set the execution speed.",
        _speed_argv,
        _schema({"value": _NUMBER}, ("value",)),
    ),
    ToolSpec(
        "tfwr_screenshot",
        "Capture the game window.",
        _screenshot_argv,
        _schema({"out": _STRING, "base64": _BOOL}),
    ),
    ToolSpec(
        "tfwr_simulate",
        "Run a fixed-condition simulation (v1.1).",
        _simple_builder(["simulate", "--json"]),
        _schema(),
    ),
    ToolSpec(
        "tfwr_docs_search",
        "Search the official game documentation.",
        _docs_search_argv,
        _schema({"query": _STRING, "limit": _INT}, ("query",)),
    ),
    ToolSpec(
        "tfwr_docs_read",
        "Read one official documentation page.",
        _docs_read_argv,
        _schema(
            {"id": _STRING, "spoilers": _BOOL, "include_locked": _BOOL},
            ("id",),
        ),
    ),
    ToolSpec(
        "tfwr_docs_api",
        "Show a built-in function and its official documentation.",
        _docs_api_argv,
        _schema({"function": _STRING}, ("function",)),
    ),
    ToolSpec(
        "tfwr_hint",
        "Suggest next unlocks, a reading order, or related docs.",
        _hint_argv,
        _schema({"topic": _STRING, "error": _STRING, "limit": _INT}),
    ),
)

_TOOL_BY_NAME: Final = {tool.name: tool for tool in TOOLS}


def _response(request_id: Any, result: Any) -> dict[str, Any]:
    return {"jsonrpc": "2.0", "id": request_id, "result": result}


def _error(request_id: Any, code: int, message: str) -> dict[str, Any]:
    return {
        "jsonrpc": "2.0",
        "id": request_id,
        "error": {"code": code, "message": message},
    }


def _envelope_from_output(text: str) -> dict[str, Any]:
    stripped = text.strip()
    if not stripped:
        return {"ok": False, "error": {"code": "internal_error", "message": "No CLI output."}}
    start = stripped.find("{")
    if start < 0:
        return {"ok": False, "error": {"code": "internal_error", "message": stripped[:500]}}
    try:
        value, _ = json.JSONDecoder().raw_decode(stripped[start:])
    except ValueError:
        return {"ok": False, "error": {"code": "internal_error", "message": stripped[:500]}}
    return value if isinstance(value, dict) else {"ok": False, "data": value}


def _call_tool(arguments: Mapping[str, Any]) -> dict[str, Any]:
    name = arguments.get("name")
    if not isinstance(name, str) or name not in _TOOL_BY_NAME:
        raise ValueError(f"Unknown tool: {name!r}")
    raw_args = arguments.get("arguments")
    tool_args = dict(raw_args) if isinstance(raw_args, Mapping) else {}
    argv = _TOOL_BY_NAME[name].build_argv(tool_args)
    config = tool_args.get("config")
    if isinstance(config, str) and config:
        argv.extend(["--config", config])

    output = io.StringIO()
    errors = io.StringIO()
    try:
        with contextlib.redirect_stdout(output), contextlib.redirect_stderr(errors):
            exit_code = run(argv)
    except Exception as exc:  # pragma: no cover - defensive adapter boundary
        return {
            "content": [
                {
                    "type": "text",
                    "text": json.dumps(
                        {"ok": False, "error": {"code": "internal_error", "message": str(exc)}},
                        ensure_ascii=False,
                    ),
                }
            ],
            "isError": True,
        }

    envelope = _envelope_from_output(output.getvalue())
    existing_meta = envelope.get("meta")
    metadata: dict[str, Any] = dict(existing_meta) if isinstance(existing_meta, Mapping) else {}
    metadata["mcp_tool"] = name
    metadata["exit_code"] = exit_code
    envelope["meta"] = metadata
    return {
        "content": [{"type": "text", "text": json.dumps(envelope, ensure_ascii=False)}],
        "isError": not bool(envelope.get("ok")),
    }


def handle(message: Mapping[str, Any]) -> dict[str, Any] | None:
    method = message.get("method")
    request_id = message.get("id")
    if method == "initialize":
        return _response(
            request_id,
            {
                "protocolVersion": PROTOCOL_VERSION,
                "capabilities": {"tools": {}},
                "serverInfo": {"name": SERVER_NAME, "version": SERVER_VERSION},
            },
        )
    if method == "notifications/initialized":
        return None
    if method == "tools/list":
        return _response(
            request_id,
            {
                "tools": [
                    {
                        "name": tool.name,
                        "description": tool.description,
                        "inputSchema": tool.schema,
                    }
                    for tool in TOOLS
                ]
            },
        )
    if method == "tools/call":
        try:
            params = message.get("params")
            params_dict = dict(params) if isinstance(params, Mapping) else {}
            result = _call_tool(params_dict)
        except ValueError as exc:
            return _error(request_id, -32602, str(exc))
        return _response(request_id, result)
    if method in {"ping"}:
        return _response(request_id, {})
    return _error(request_id, -32601, f"Method not found: {method!r}")


def main() -> int:
    for line in sys.stdin:
        text = line.strip()
        if not text:
            continue
        response: dict[str, Any] | None
        try:
            message = json.loads(text)
        except ValueError as exc:
            response = _error(None, -32700, f"Parse error: {exc}")
        else:
            if not isinstance(message, Mapping):
                response = _error(None, -32600, "Invalid Request")
            else:
                response = handle(message)
        if response is not None:
            sys.stdout.write(json.dumps(response, ensure_ascii=False) + "\n")
            sys.stdout.flush()
    return 0
