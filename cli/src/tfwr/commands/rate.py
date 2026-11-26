"""Passive inventory-rate observation command."""

from __future__ import annotations

import time
from collections.abc import Mapping
from typing import Any

from ..context import CliContext
from ..envelope import CommandResult, WarningInfo
from ..errors import TfwrError
from .metrics import inventory, mapping, number

_RATE_POLL_MIN_SECONDS = 0.05


def _read_state(bridge: Any) -> dict[str, Any]:
    last_error: TfwrError | None = None
    data: dict[str, Any] = {}
    for _ in range(3):
        try:
            response = bridge.get("/state")
            data = mapping(response.data)
            break
        except TfwrError as exc:
            if exc.code != "bridge_timeout":
                raise
            last_error = exc
            time.sleep(0.2)
    else:
        if last_error is not None:
            raise last_error
    if not data:
        raise TfwrError("internal_error", "GameRunTime returned no state data.")
    if data.get("in_game") is not True:
        raise TfwrError(
            "game_not_ready",
            "The game is not in a loaded save.",
            hint="Load a save and wait for the farm, then retry.",
        )
    if data.get("simulating") is True:
        raise TfwrError(
            "unsupported",
            "Inventory rates are not available while the game is simulating.",
        )
    return data


def _selected_items(raw: str | None) -> list[str] | None:
    if raw is None:
        return None
    items = [item.strip() for item in raw.split(",")]
    result = [item for item in items if item]
    if not result:
        raise TfwrError("invalid_argument", "--items must contain at least one item id.")
    return result


def _per_minute(delta: int, seconds: float | None) -> float | None:
    if seconds is None or seconds <= 0.0:
        return None
    return delta * 60.0 / seconds


def render_rate(data: Mapping[str, Any]) -> str:
    clock = data.get("clock")
    window = data.get("window_s")
    wall_seconds = data.get("wall_seconds")
    game_seconds = data.get("game_seconds")
    lines = [
        f"clock:  {clock}",
        f"window: {window}s  wall={wall_seconds}s  game={game_seconds}s",
        f"basis:  {data.get('basis')}",
    ]
    if data.get("metrics_partial") is True:
        lines.append("metrics: partial")
    items = data.get("items")
    if not isinstance(items, Mapping) or not items:
        lines.append("items: no inventory change")
        return "\n".join(lines)
    lines.append("items:")
    for item_id in sorted(items):
        entry = items[item_id]
        if not isinstance(entry, Mapping):
            continue
        per_minute = entry.get("per_minute")
        rate_text = "-" if per_minute is None else f"{float(per_minute):.2f}"
        lines.append(
            f"  {item_id}: {entry.get('start')} -> {entry.get('end')}  "
            f"delta={entry.get('delta'):+d}  {rate_text}/min"
        )
    return "\n".join(lines)


def command_rate(
    ctx: CliContext,
    *,
    window: float,
    clock: str,
    interval: float,
    items: str | None,
    include_unchanged: bool,
    stall_timeout: float,
) -> CommandResult:
    if window <= 0.0:
        raise TfwrError("invalid_argument", "--window must be greater than 0.")
    if interval <= 0.0:
        raise TfwrError("invalid_argument", "--interval must be greater than 0.")
    if stall_timeout <= 0.0:
        raise TfwrError("invalid_argument", "--stall-timeout must be greater than 0.")
    selected = _selected_items(items)

    warnings: list[WarningInfo] = []
    with ctx.require_bridge("state") as bridge:
        start_state = _read_state(bridge)
        start_wall = time.monotonic()
        start_game = number(start_state.get("time"))
        if clock == "game" and start_game is None:
            raise TfwrError(
                "unsupported",
                "Game time is not readable; use --clock wall.",
            )

        last_progress_wall = start_wall
        last_game = start_game
        metrics_partial = False
        current_state = start_state

        while True:
            elapsed_wall = time.monotonic() - start_wall
            if clock == "wall":
                remaining = window - elapsed_wall
                if remaining <= 0.0:
                    break
                time.sleep(min(interval, max(_RATE_POLL_MIN_SECONDS, remaining)))
            else:
                time.sleep(interval)

            current_state = _read_state(bridge)
            now_wall = time.monotonic()
            elapsed_wall = now_wall - start_wall
            current_game = number(current_state.get("time"))

            if clock == "wall":
                if elapsed_wall >= window:
                    break
                continue

            if current_game is not None and last_game is not None and current_game > last_game:
                last_game = current_game
                last_progress_wall = now_wall

            if (
                start_game is not None
                and current_game is not None
                and current_game - start_game >= window
            ):
                break

            if now_wall - last_progress_wall >= stall_timeout:
                metrics_partial = True
                warnings.append(
                    WarningInfo(
                        code="game_time_stalled",
                        message=(
                            "Game time did not advance before --stall-timeout; "
                            "returning a partial observation."
                        ),
                    )
                )
                break

        end_state = current_state
        end_wall = time.monotonic()
        wall_seconds = end_wall - start_wall
        end_game = number(end_state.get("time"))
        game_seconds = (
            end_game - start_game if start_game is not None and end_game is not None else None
        )
        if clock == "game" and game_seconds is None:
            metrics_partial = True
            warnings.append(
                WarningInfo(
                    code="game_time_unavailable",
                    message="Game time was not readable at the end of the window.",
                )
            )

        start_inventory = inventory(start_state.get("inventory"))
        end_inventory = inventory(end_state.get("inventory"))
        if selected is None:
            keys = sorted(set(start_inventory) | set(end_inventory))
        else:
            keys = list(dict.fromkeys(selected))

        result_items: dict[str, dict[str, Any]] = {}
        for item_id in keys:
            start_amount = start_inventory.get(item_id, 0)
            end_amount = end_inventory.get(item_id, 0)
            delta = end_amount - start_amount
            if selected is None and delta == 0 and not include_unchanged:
                continue
            if (
                selected is not None
                and item_id not in start_inventory
                and item_id not in end_inventory
            ):
                warnings.append(
                    WarningInfo(
                        code="item_not_found",
                        message=f"Item {item_id!r} was not present in either inventory snapshot.",
                    )
                )
            seconds = game_seconds if clock == "game" else wall_seconds
            result_items[item_id] = {
                "start": start_amount,
                "end": end_amount,
                "delta": delta,
                "per_minute": _per_minute(delta, seconds),
            }

        if not result_items:
            warnings.append(
                WarningInfo(
                    code="no_inventory_change",
                    message="No inventory changes were observed in the window.",
                )
            )

        data = {
            "clock": clock,
            "window_s": window,
            "wall_seconds": round(wall_seconds, 6),
            "game_seconds": None if game_seconds is None else round(game_seconds, 6),
            "started_at": start_state.get("snapshot_at"),
            "ended_at": end_state.get("snapshot_at"),
            "basis": "net_inventory",
            "items": result_items,
            "metrics_partial": metrics_partial,
        }

    return CommandResult(data=data, human=render_rate(data), warnings=warnings)
