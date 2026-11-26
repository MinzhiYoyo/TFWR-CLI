"""Project-file commands: backup, deploy, refresh, restore, clean, files."""

from __future__ import annotations

from collections.abc import Mapping
from typing import Any

from ..context import CliContext
from ..envelope import CommandResult
from ..errors import TfwrError
from ..transaction import (
    CleanResult,
    DeployResult,
    RestoreResult,
    TransactionData,
    TransactionManager,
)
from .read import render_files


def _manager(ctx: CliContext, bridge: Any) -> TransactionManager:
    config = ctx.project(required=True)
    if config is None:
        raise TfwrError("invalid_config", "A project config is required.")
    return TransactionManager(config, bridge)


def _warnings(items: Any) -> list[Any]:
    return list(items) if items is not None else []


def render_transaction(data: TransactionData) -> str:
    lines = [
        f"transaction: {data.transaction_id} ({data.status})",
        f"entry:       {data.entry}",
    ]
    for item in data.files:
        lines.append(f"  {item.action:<11} {item.name}")
    if data.save_backup:
        lines.append(f"save backup: {data.save_backup}")
    return "\n".join(lines)


def render_deploy(data: DeployResult) -> str:
    summary = data.summary
    lines = [
        f"deploy: {'dry-run' if data.dry_run else 'applied'}",
        f"entry:  {data.entry}",
        (
            f"files:  created={summary.created} unchanged={summary.unchanged} "
            f"overwritten={summary.overwritten} skipped={summary.skipped}"
        ),
    ]
    for item in data.files:
        lines.append(f"  {item.action:<11} {item.name}")
    return "\n".join(lines)


def render_restore(data: RestoreResult) -> str:
    lines = [f"restore: {data.transaction_id} ({data.status})"]
    for item in data.restored:
        lines.append(f"  {item.action:<9} {item.name}")
    for conflict in data.conflicts:
        lines.append(f"  conflict  {conflict.name}")
    if data.save_restored:
        lines.append("save.json restored")
    return "\n".join(lines)


def render_clean(data: CleanResult) -> str:
    lines = [
        f"clean: {'dry-run' if data.dry_run else 'applied'}",
        f"kept: {data.kept}",
    ]
    for transaction_id in data.removed_transactions:
        lines.append(f"  removed transaction {transaction_id}")
    for name in data.removed_orphans:
        lines.append(f"  removed orphan {name}")
    return "\n".join(lines)


def render_file_status(data: Mapping[str, Any]) -> str:
    files = data.get("files")
    if not isinstance(files, list):
        files = []
    lines = [f"save_dir: {data.get('save_dir') or '?'}"]
    for item in files:
        if not isinstance(item, Mapping):
            continue
        lines.append(
            "  {name:<24} {status:<12} source={source_md5:.8} deployed={deployed_md5:.8}".format(
                name=str(item.get("name", "")),
                status=str(item.get("status", "")),
                source_md5=str(item.get("source_md5") or "-"),
                deployed_md5=str(item.get("deployed_md5") or "-"),
            )
        )
    return "\n".join(lines)


def command_backup(ctx: CliContext, *, include_save: bool) -> CommandResult:
    with ctx.require_bridge("files") as bridge:
        result = _manager(ctx, bridge).backup(include_save=include_save)
    return CommandResult(data=result.to_dict(), human=render_transaction(result))


def command_deploy(
    ctx: CliContext,
    *,
    dry_run: bool,
    overwrite: bool,
) -> CommandResult:
    with ctx.require_bridge("files") as bridge:
        result = _manager(ctx, bridge).deploy(dry_run=dry_run, overwrite=overwrite)
    return CommandResult(
        data=result.to_dict(),
        human=render_deploy(result),
        warnings=_warnings(result.warnings),
    )


def command_refresh(ctx: CliContext) -> CommandResult:
    with ctx.require_bridge("files") as bridge:
        response = bridge.post("/refresh")
    data = response.data if isinstance(response.data, Mapping) else {}
    if not isinstance(data, Mapping):
        data = {}
    human = (
        "refresh: "
        f"refreshed={data.get('refreshed', 0)} opened={data.get('opened', 0)} "
        f"updated={data.get('updated', 0)} closed={data.get('closed', 0)}"
    )
    return CommandResult(data=dict(data), human=human)


def command_restore(
    ctx: CliContext,
    *,
    force: bool,
    include_save: bool,
) -> CommandResult:
    with ctx.require_bridge("files") as bridge:
        result = _manager(ctx, bridge).restore(force=force, include_save=include_save)
    return CommandResult(
        data=result.to_dict(),
        human=render_restore(result),
        warnings=_warnings(result.warnings),
    )


def command_clean(
    ctx: CliContext,
    *,
    orphans: bool,
    dry_run: bool,
    keep: int | None,
) -> CommandResult:
    with ctx.require_bridge("files") as bridge:
        result = _manager(ctx, bridge).clean(
            orphans=orphans,
            dry_run=dry_run,
            keep=keep,
        )
    return CommandResult(data=result.to_dict(), human=render_clean(result))


def command_files_list(ctx: CliContext) -> CommandResult:
    config = ctx.project(required=False)
    with ctx.require_bridge("files") as bridge:
        response = bridge.get("/files")
        if not isinstance(response.data, Mapping):
            raise TfwrError(
                "internal_error",
                "GameRunTime returned invalid /files data.",
                hint="Update GameRunTime and run `tfwr doctor`.",
            )
        raw = dict(response.data)
        if config is None:
            return CommandResult(data=raw, human=render_files(raw))

        save_dir = raw.get("save_dir")
        save_dir = save_dir if isinstance(save_dir, str) else ""
        raw_files = raw.get("files")
        game_files = list(raw_files) if isinstance(raw_files, list) else []
        manager = _manager(ctx, bridge)
        statuses = manager.files_status()

    game_by_name = {
        str(item.get("name", "")).casefold(): item
        for item in game_files
        if isinstance(item, Mapping)
    }
    files: list[dict[str, Any]] = []
    for status in statuses:
        game = game_by_name.get(status.name.casefold(), {})
        entry = status.to_dict()
        entry["window_open"] = bool(game.get("window_open", False))
        entry["running"] = bool(game.get("running", False))
        entry["readonly"] = bool(game.get("readonly", False))
        entry["size"] = int(game.get("size", 0) or 0)
        entry["mtime"] = game.get("mtime")
        files.append(entry)

    data = {"save_dir": save_dir, "files": files}
    return CommandResult(data=data, human=render_file_status(data))
