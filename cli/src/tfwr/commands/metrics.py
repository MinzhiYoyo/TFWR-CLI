"""Inventory snapshot helpers shared by run reports and the rate command."""

from __future__ import annotations

from collections.abc import Mapping
from datetime import datetime
from typing import Any


def mapping(value: object) -> dict[str, Any]:
    """Return a string-keyed copy of a mapping, or an empty dict."""

    return {str(key): item for key, item in value.items()} if isinstance(value, Mapping) else {}


def number(value: object) -> float | None:
    """Return a finite float for an int/float value, otherwise ``None``."""

    if isinstance(value, bool) or not isinstance(value, int | float):
        return None
    result = float(value)
    if result != result or result in (float("inf"), float("-inf")):
        return None
    return result


def integer(value: object) -> int:
    """Return an int for an int value, otherwise zero."""

    if isinstance(value, bool) or not isinstance(value, int):
        return 0
    return value


def inventory(value: object) -> dict[str, int]:
    """Return the stable item-id -> amount map."""

    return {key: integer(amount) for key, amount in mapping(value).items()}


def parse_timestamp(value: object) -> datetime | None:
    """Parse an ISO 8601 timestamp; return ``None`` when it is not valid."""

    if not isinstance(value, str) or not value:
        return None
    text = value[:-1] + "+00:00" if value.endswith("Z") else value
    try:
        return datetime.fromisoformat(text)
    except ValueError:
        return None


def duration_seconds(started_at: object, ended_at: object) -> float | None:
    """Return the wall-clock duration between two ISO timestamps."""

    started = parse_timestamp(started_at)
    ended = parse_timestamp(ended_at)
    if started is None or ended is None:
        return None
    seconds = (ended - started).total_seconds()
    return seconds if seconds >= 0.0 else None


def _per_minute(delta: int, seconds: float | None) -> float | None:
    if seconds is None or seconds <= 0.0:
        return None
    return delta * 60.0 / seconds


def inventory_rates(
    start: object,
    end: object,
    *,
    wall_seconds: float | None = None,
    game_seconds: float | None = None,
    partial: bool = False,
) -> dict[str, Any]:
    """Build net inventory deltas and per-minute rates for two state snapshots.

    The contract is deliberately based on inventory differences. It cannot
    separate gains from spending or planting, so callers must label the result
    as a net inventory rate.
    """

    start_state = mapping(start)
    end_state = mapping(end)

    start_time = number(start_state.get("time"))
    end_time = number(end_state.get("time"))
    if game_seconds is None and start_time is not None and end_time is not None:
        game_seconds = end_time - start_time

    if wall_seconds is None:
        wall_seconds = duration_seconds(
            start_state.get("snapshot_at"),
            end_state.get("snapshot_at"),
        )

    usable = (
        bool(start_state)
        and bool(end_state)
        and start_state.get("in_game") is not False
        and end_state.get("in_game") is not False
        and start_state.get("simulating") is not True
        and end_state.get("simulating") is not True
    )
    if not usable:
        return {
            "inventory_delta": {},
            "rates": {},
            "game_seconds": game_seconds,
            "wall_seconds": wall_seconds,
            "metrics_partial": True,
        }

    start_inventory = inventory(start_state.get("inventory"))
    end_inventory = inventory(end_state.get("inventory"))
    keys = sorted(set(start_inventory) | set(end_inventory))
    delta = {key: end_inventory.get(key, 0) - start_inventory.get(key, 0) for key in keys}
    changed = {key: value for key, value in delta.items() if value != 0}
    rates = {
        key: {
            "delta": value,
            "per_game_minute": _per_minute(value, game_seconds),
            "per_real_minute": _per_minute(value, wall_seconds),
        }
        for key, value in changed.items()
    }

    return {
        "inventory_delta": changed,
        "rates": rates,
        "game_seconds": game_seconds,
        "wall_seconds": wall_seconds,
        "metrics_partial": partial or game_seconds is None or wall_seconds is None,
    }
