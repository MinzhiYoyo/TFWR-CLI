"""JSON envelope and human-output result types."""

from __future__ import annotations

import json
from collections.abc import Iterable, Mapping
from dataclasses import dataclass, field
from typing import Any, TextIO

from .errors import TfwrError


def _details_map(value: object) -> dict[str, Any] | None:
    if isinstance(value, Mapping):
        return {str(key): item for key, item in value.items()}
    return None


@dataclass(frozen=True)
class ErrorInfo:
    """Serialized ``ErrorInfo`` from the CLI contract."""

    code: str
    message: str
    hint: str | None = None
    details: dict[str, Any] | None = None

    @classmethod
    def from_error(cls, error: TfwrError) -> ErrorInfo:
        return cls(
            code=error.code,
            message=error.message,
            hint=error.hint,
            details=dict(error.details) if error.details is not None else None,
        )

    def to_dict(self) -> dict[str, Any]:
        return {
            "code": self.code,
            "message": self.message,
            "hint": self.hint,
            "details": self.details,
        }


@dataclass(frozen=True)
class WarningInfo:
    """Serialized ``Warning`` from the CLI contract."""

    code: str
    message: str
    details: dict[str, Any] | None = None

    def to_dict(self) -> dict[str, Any]:
        return {"code": self.code, "message": self.message, "details": self.details}


def warning_from_wire(raw: object) -> WarningInfo | None:
    """Convert a warning object or compatibility string into ``WarningInfo``."""
    if isinstance(raw, str):
        message = raw.strip()
        if not message:
            return None
        return WarningInfo(code="warning", message=message)
    if isinstance(raw, Mapping):
        raw_code = raw.get("code")
        raw_message = raw.get("message")
        code = raw_code if isinstance(raw_code, str) and raw_code else "warning"
        message = raw_message if isinstance(raw_message, str) else ""
        if not message:
            message = code
        return WarningInfo(code=code, message=message, details=_details_map(raw.get("details")))
    return None


def warnings_from_wire(raw: object) -> list[WarningInfo]:
    if not isinstance(raw, list):
        return []
    result: list[WarningInfo] = []
    for item in raw:
        warning = warning_from_wire(item)
        if warning is not None:
            result.append(warning)
    return result


def dedupe_warnings(warnings: Iterable[WarningInfo]) -> list[WarningInfo]:
    seen: set[tuple[str, str]] = set()
    result: list[WarningInfo] = []
    for warning in warnings:
        key = (warning.code, warning.message)
        if key in seen:
            continue
        seen.add(key)
        result.append(warning)
    return result


@dataclass
class Envelope:
    """CLI JSON envelope with stable field names."""

    ok: bool
    command: str
    data: Any
    error: ErrorInfo | None = None
    warnings: list[WarningInfo] = field(default_factory=list)
    meta: dict[str, Any] = field(default_factory=dict)

    def to_dict(self) -> dict[str, Any]:
        return {
            "ok": self.ok,
            "command": self.command,
            "data": self.data,
            "error": self.error.to_dict() if self.error is not None else None,
            "warnings": [warning.to_dict() for warning in self.warnings],
            "meta": dict(self.meta),
        }

    def to_json(self) -> str:
        return json.dumps(self.to_dict(), ensure_ascii=False, indent=2)

    def write(self, stream: TextIO) -> None:
        stream.write(self.to_json())
        stream.write("\n")


def success_envelope(
    command: str,
    data: Any,
    *,
    warnings: Iterable[WarningInfo] = (),
    meta: Mapping[str, Any] | None = None,
) -> Envelope:
    return Envelope(
        ok=True,
        command=command,
        data=data,
        error=None,
        warnings=list(warnings),
        meta=dict(meta) if meta is not None else {},
    )


def failure_envelope(
    command: str,
    error: TfwrError,
    *,
    warnings: Iterable[WarningInfo] = (),
    meta: Mapping[str, Any] | None = None,
) -> Envelope:
    return Envelope(
        ok=False,
        command=command,
        data=None,
        error=ErrorInfo.from_error(error),
        warnings=list(warnings),
        meta=dict(meta) if meta is not None else {},
    )


@dataclass
class CommandResult:
    """A command's data plus its human-readable rendering."""

    data: Any
    human: str = ""
    warnings: list[WarningInfo] = field(default_factory=list)
    meta: dict[str, Any] = field(default_factory=dict)
    error: TfwrError | None = None
