"""Documentation search/read/api and hint commands."""

from __future__ import annotations

from collections.abc import Mapping
from typing import Any

from ..bridge import Bridge
from ..context import CliContext
from ..docs_index import DocSearchData, DocsIndex, build_docs_index
from ..envelope import CommandResult, WarningInfo
from ..errors import TfwrError
from ..hints import HintData, build_hints


def _health(ctx: CliContext, bridge: Bridge) -> dict[str, Any]:
    if isinstance(ctx.health, Mapping):
        return dict(ctx.health)
    response = bridge.get("/health")
    if not isinstance(response.data, Mapping):
        raise TfwrError("internal_error", "GameRunTime /health returned invalid data.")
    return dict(response.data)


def _optional_mapping(response: Any) -> dict[str, Any]:
    data = getattr(response, "data", None)
    return dict(data) if isinstance(data, Mapping) else {}


def _build_index(ctx: CliContext, bridge: Bridge, health: Mapping[str, Any]) -> DocsIndex:
    raw_docs_dir = health.get("docs_dir")
    if not isinstance(raw_docs_dir, str) or not raw_docs_dir:
        raise TfwrError(
            "game_not_ready",
            "GameRunTime did not report a documentation directory.",
            hint="Check that the game is installed and loaded a language, then run `tfwr doctor`.",
        )
    language = ctx.settings.lang or str(health.get("language") or "EN")
    state = _optional_mapping(bridge.get("/state"))
    rules = _optional_mapping(
        bridge.get(
            "/rules",
            params={
                "section": "all",
                "include_locked": "true",
                "include_dlc": "true",
            },
        )
    )
    return build_docs_index(
        raw_docs_dir,
        language,
        lang_override=ctx.settings.lang,
        rules_data=rules,
        unlocks=state.get("unlocks") if isinstance(state.get("unlocks"), Mapping) else None,
    )


def _warnings(items: Any) -> list[WarningInfo]:
    return [item for item in items if isinstance(item, WarningInfo)] if items else []


def render_docs_search(data: DocSearchData) -> str:
    lines = [f"query: {data.query}", f"results: {len(data.results)}"]
    for result in data.results:
        lock = " locked" if result.locked else ""
        dlc = " dlc" if result.dlc else ""
        lines.append(f"  {result.id} [{result.reason}{lock}{dlc}] {result.title}")
        if result.snippet:
            lines.append(f"    {result.snippet}")
    return "\n".join(lines)


def render_docs_read(data: Any) -> str:
    header = f"{data.title} ({data.id}, {data.lang})"
    if data.lang_fallback:
        header += " [fallback EN]"
    if data.locked:
        header += " [locked]"
    return str(header + "\n\n" + data.markdown)


def render_docs_api(data: Any) -> str:
    lines = [f"{data.name}  docs: {data.docs_id or '-'}"]
    for param in data.params:
        optional = "?" if param.optional else ""
        lines.append(f"  {param.name}{optional}: {param.type or '?'}")
    if data.markdown:
        lines.append("")
        lines.append(data.markdown)
    return "\n".join(lines)


def render_hint(data: HintData) -> str:
    lines: list[str] = []
    for hint in data.hints:
        lines.append(
            f"{hint.unlock_id}  Lv {hint.level}/{hint.max_level}  "
            f"{'affordable' if hint.affordable else 'not affordable'}  "
            f"{hint.next_cost or {}}  {hint.reason}"
        )
        if hint.docs_id:
            lines.append(f"  docs: {hint.docs_id}")
    for reference in data.reading_order:
        lines.append(f"read: {reference.id}  {reference.title}")
    if not lines and data.warnings:
        lines.extend(warning.message for warning in data.warnings)
    return "\n".join(lines)


def command_docs_search(ctx: CliContext, query: str, *, limit: int) -> CommandResult:
    with ctx.require_bridge("state") as bridge:
        health = _health(ctx, bridge)
        with _build_index(ctx, bridge, health) as index:
            data = index.search(query, limit=limit)
    return CommandResult(data=data.to_dict(), human=render_docs_search(data))


def command_docs_read(
    ctx: CliContext,
    doc_id: str,
    *,
    spoilers: bool,
    include_locked: bool,
) -> CommandResult:
    with ctx.require_bridge("state") as bridge:
        health = _health(ctx, bridge)
        with _build_index(ctx, bridge, health) as index:
            data = index.read(doc_id, spoilers=spoilers, include_locked=include_locked)
    return CommandResult(data=data.to_dict(), human=render_docs_read(data))


def command_docs_api(ctx: CliContext, function_name: str) -> CommandResult:
    with ctx.require_bridge("state") as bridge:
        health = _health(ctx, bridge)
        with _build_index(ctx, bridge, health) as index:
            data = index.api(function_name)
    return CommandResult(data=data.to_dict(), human=render_docs_api(data))


def command_hint(
    ctx: CliContext,
    *,
    topic: str | None,
    error: str | None,
    limit: int,
) -> CommandResult:
    with ctx.require_bridge("state") as bridge:
        health = _health(ctx, bridge)
        progress = _optional_mapping(bridge.get("/progress", params={"include_locked": "true"}))
        state = _optional_mapping(bridge.get("/state"))
        index: DocsIndex | None = None
        try:
            if health.get("docs_dir"):
                index = _build_index(ctx, bridge, health)
            data = build_hints(
                progress,
                state,
                index,
                topic=topic,
                error=error,
                limit=limit,
            )
        finally:
            if index is not None:
                index.close()
    return CommandResult(
        data=data.to_dict(),
        human=render_hint(data),
        warnings=_warnings(data.warnings),
    )
