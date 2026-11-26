"""Execution-control and screenshot commands."""

from __future__ import annotations

import base64
import time
from collections.abc import Mapping
from pathlib import Path
from typing import Any

from ..context import CliContext
from ..envelope import CommandResult
from ..errors import TfwrError


def _mapping(value: object) -> dict[str, Any]:
    return dict(value) if isinstance(value, Mapping) else {}


def render_job(data: Mapping[str, Any]) -> str:
    return (
        f"{data.get('id') or data.get('job_id')}  {data.get('state')}  paused={data.get('paused')}"
    )


def command_pause(ctx: CliContext) -> CommandResult:
    with ctx.require_bridge("pause") as bridge:
        response = bridge.post("/pause")
    data = _mapping(response.data)
    return CommandResult(data=data, human=render_job(data))


def command_resume(ctx: CliContext) -> CommandResult:
    with ctx.require_bridge("pause") as bridge:
        response = bridge.post("/resume")
    data = _mapping(response.data)
    return CommandResult(data=data, human=render_job(data))


def command_step(ctx: CliContext, *, count: int) -> CommandResult:
    with ctx.require_bridge("step") as bridge:
        response = bridge.post("/step", json_body={"count": count})
    data = _mapping(response.data)
    return CommandResult(data=data, human=render_job(data))


def command_speed(ctx: CliContext, *, value: float) -> CommandResult:
    with ctx.require_bridge("speed") as bridge:
        response = bridge.post("/speed", json_body={"value": value})
    data = _mapping(response.data)
    human = (
        f"speed: {data.get('value')} "
        f"(previous={data.get('previous_value')}, max={data.get('max_value')})"
    )
    return CommandResult(data=data, human=human)


def _png_size(data: bytes) -> tuple[int, int]:
    if len(data) >= 24 and data[:8] == b"\x89PNG\r\n\x1a\n" and data[12:16] == b"IHDR":
        return int.from_bytes(data[16:20], "big"), int.from_bytes(data[20:24], "big")
    return 0, 0


def _jpeg_size(data: bytes) -> tuple[int, int]:
    if len(data) < 4 or data[:2] != b"\xff\xd8":
        return 0, 0
    index = 2
    while index + 9 < len(data):
        if data[index] != 0xFF:
            index += 1
            continue
        marker = data[index + 1]
        if marker in {0xC0, 0xC1, 0xC2, 0xC3, 0xC5, 0xC6, 0xC7, 0xC9, 0xCA, 0xCB, 0xCD, 0xCE, 0xCF}:
            height = int.from_bytes(data[index + 5 : index + 7], "big")
            width = int.from_bytes(data[index + 7 : index + 9], "big")
            return width, height
        if index + 4 > len(data):
            break
        length = int.from_bytes(data[index + 2 : index + 4], "big")
        if length < 2:
            break
        index += 2 + length
    return 0, 0


def command_screenshot(
    ctx: CliContext,
    *,
    out: str | None,
    base64_data: bool,
) -> CommandResult:
    suffix = Path(out).suffix.lower() if out else ".png"
    if suffix not in {".png", ".jpg", ".jpeg"}:
        raise TfwrError("invalid_argument", "Screenshot path must end with .png, .jpg, or .jpeg.")
    request_format = "jpg" if suffix in {".jpg", ".jpeg"} else "png"
    with ctx.require_bridge("screenshot") as bridge:
        response = bridge.get_bytes("/screenshot", params={"format": request_format})
    target = (
        Path(out).expanduser()
        if out
        else ctx.settings.cache_dir / "screenshots" / f"{time.strftime('%Y%m%d-%H%M%S')}{suffix}"
    )
    target.parent.mkdir(parents=True, exist_ok=True)
    target.write_bytes(response.data)
    width, height = (
        _png_size(response.data) if request_format == "png" else _jpeg_size(response.data)
    )
    data = {
        "path": str(target),
        "width": width,
        "height": height,
        "captured_at": time.strftime("%Y-%m-%dT%H:%M:%S%z"),
        "data_base64": base64.b64encode(response.data).decode("ascii") if base64_data else None,
    }
    return CommandResult(data=data, human=f"screenshot: {target} ({width}x{height})")


def command_simulate(ctx: CliContext) -> CommandResult:
    with ctx.require_bridge("simulate"):
        pass
    raise TfwrError(
        "unsupported",
        "simulate is not available in this version.",
        hint="The game build does not expose seed/save isolation yet.",
    )
