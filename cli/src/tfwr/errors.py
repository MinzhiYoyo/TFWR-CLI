"""Stable CLI error codes and their exit-code mapping.

The table follows ``documents/api.md`` sections 2.4 and 2.5.
"""

from __future__ import annotations

from collections.abc import Mapping
from types import MappingProxyType
from typing import Any, Final

EXIT_CODES: Final[Mapping[str, int]] = MappingProxyType(
    {
        # 0: success (not an error code)
        # 1: argument, config, validation, conflict, or user action required
        "invalid_argument": 1,
        "invalid_config": 1,
        "entry_missing": 1,
        "backup_dir_missing": 1,
        "invalid_file_name": 1,
        "file_too_large": 1,
        "overwrite_required": 1,
        "transaction_open": 1,
        "transaction_missing": 1,
        "restore_conflict": 1,
        "file_changed": 1,
        "file_running": 1,
        "game_running": 1,
        "not_affordable": 1,
        "max_level": 1,
        "prerequisite_missing": 1,
        "ambiguous_name": 1,
        "job_failed": 1,
        "internal_error": 1,
        # 2: game / GameRunTime unavailable, or doctor failed
        "game_not_running": 2,
        "game_not_ready": 2,
        "already_running": 2,
        "not_running": 2,
        "unauthorized": 2,
        "doctor_failed": 2,
        # 3: version mismatch or unsupported capability
        "version_mismatch": 3,
        "unsupported": 3,
        "surface_only": 3,
        # 4: timeout
        "timeout": 4,
        "bridge_timeout": 4,
        "stop_timeout": 4,
        "job_timeout": 4,
        "wait_timeout": 4,
    }
)

# Protocol-level codes are not part of the external contract. They are mapped
# before an error reaches the envelope so callers only see stable codes.
_PROTOCOL_ALIASES: Final[Mapping[str, str]] = MappingProxyType(
    {
        "not_found": "invalid_argument",
        "payload_too_large": "invalid_argument",
        "method_not_allowed": "internal_error",
    }
)


def normalize_error_code(code: str) -> str:
    """Return the external error code for a protocol or business code."""
    normalized = code.strip().lower().replace("-", "_")
    return _PROTOCOL_ALIASES.get(normalized, normalized)


def is_known_error_code(code: str) -> bool:
    return normalize_error_code(code) in EXIT_CODES


def exit_code_for(code: str) -> int:
    """Return the documented exit code for *code*."""
    return EXIT_CODES.get(normalize_error_code(code), EXIT_CODES["internal_error"])


class TfwrError(Exception):
    """An expected CLI failure with a stable code and optional hint."""

    code: str
    message: str
    hint: str | None
    details: dict[str, Any] | None

    def __init__(
        self,
        code: str,
        message: str,
        *,
        hint: str | None = None,
        details: dict[str, Any] | None = None,
    ) -> None:
        super().__init__(message)
        self.code = normalize_error_code(code)
        self.message = message
        self.hint = hint
        self.details = dict(details) if details is not None else None

    @property
    def exit_code(self) -> int:
        return exit_code_for(self.code)

    def __str__(self) -> str:
        return f"{self.code}: {self.message}"


def game_not_running_error(
    *,
    message: str | None = None,
    hint: str | None = None,
    details: dict[str, Any] | None = None,
) -> TfwrError:
    """Build the standard ``game_not_running`` error."""
    return TfwrError(
        "game_not_running",
        message or "GameRunTime is not reachable.",
        hint=hint
        or (
            "Start the game with the TFWR-cli mod installed, then run `tfwr doctor`; "
            "use --url or --port if the game listens on a non-default port."
        ),
        details=details,
    )
