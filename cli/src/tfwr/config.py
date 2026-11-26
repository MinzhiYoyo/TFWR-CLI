"""``config.json`` loading, path resolution, and project identity."""

from __future__ import annotations

import hashlib
import json
import os
import re
from collections.abc import Mapping, Sequence
from dataclasses import dataclass
from functools import lru_cache
from pathlib import Path
from typing import Any

from .errors import TfwrError

DEFAULT_BACKUP_KEEP = 50
DEFAULT_SPEED = 1.0

_RESERVED_WINDOWS_NAMES = frozenset(
    {
        "con",
        "prn",
        "aux",
        "nul",
        *(f"com{index}" for index in range(1, 10)),
        *(f"lpt{index}" for index in range(1, 10)),
    }
)
_INVALID_WINDOWS_CHARS = frozenset('<>:"|?*')


@dataclass(frozen=True)
class SourceFile:
    """An included project source file and its deployment name."""

    deploy_name: str
    path: Path
    relative: str


@dataclass(frozen=True)
class ProjectConfig:
    """Validated project configuration."""

    path: Path
    project_id: str
    src: tuple[Path, ...]
    include: tuple[str, ...]
    entry: str
    backup_dir: Path
    backup_keep: int
    default_speed: float
    files: tuple[SourceFile, ...]

    def find(self, deploy_name: str) -> SourceFile | None:
        key = deploy_name.casefold()
        for source_file in self.files:
            if source_file.deploy_name.casefold() == key:
                return source_file
        return None


def _config_error(message: str, *, hint: str | None = None) -> TfwrError:
    return TfwrError("invalid_config", message, hint=hint)


def normalize_newlines(text: str) -> str:
    return text.replace("\r\n", "\n").replace("\r", "\n")


def text_md5(text: str) -> str:
    """MD5 of UTF-8 text with CRLF/CR normalized to LF."""
    normalized = normalize_newlines(text).encode("utf-8")
    return hashlib.md5(normalized, usedforsecurity=False).hexdigest()


def read_source_text(path: Path) -> str:
    """Read a UTF-8 source file and normalize line endings to LF."""
    try:
        raw = path.read_bytes()
    except OSError as exc:
        raise TfwrError(
            "invalid_argument",
            f"Cannot read project file: {path}",
            hint="Check that the file exists and is readable.",
        ) from exc
    try:
        text = raw.decode("utf-8-sig")
    except UnicodeDecodeError as exc:
        raise TfwrError(
            "invalid_argument",
            f"Project file is not valid UTF-8: {path}",
            hint="Save the file as UTF-8 without a BOM.",
        ) from exc
    return normalize_newlines(text)


def validate_deploy_name(name: str, *, allow_builtins: bool = False) -> str:
    """Validate a top-level ``.py`` deployment file name."""
    if not name or name != name.strip():
        raise TfwrError("invalid_file_name", "File name is empty or has surrounding whitespace.")
    if name in {".", ".."} or "/" in name or "\\" in name:
        raise TfwrError(
            "invalid_file_name",
            f"File name must not contain path separators: {name!r}",
        )
    if len(name) > 255:
        raise TfwrError("invalid_file_name", f"File name is too long: {name!r}")
    if not name.casefold().endswith(".py"):
        raise TfwrError(
            "invalid_file_name",
            f"File name must be a top-level .py file: {name!r}",
        )
    if any(character in _INVALID_WINDOWS_CHARS or ord(character) < 32 for character in name):
        raise TfwrError(
            "invalid_file_name",
            f"File name contains characters that are invalid on Windows: {name!r}",
        )
    if name.endswith(".") or name.endswith(" "):
        raise TfwrError(
            "invalid_file_name",
            f"File name must not end with a dot or space: {name!r}",
        )
    stem = name[: -len(".py")]
    if stem.casefold() in _RESERVED_WINDOWS_NAMES:
        raise TfwrError(
            "invalid_file_name",
            f"File name is reserved on Windows: {name!r}",
        )
    if not allow_builtins and name.casefold() == "__builtins__.py":
        raise TfwrError(
            "invalid_file_name",
            "__builtins__.py is read-only and cannot be deployed.",
        )
    return name


@lru_cache(maxsize=256)
def _compile_glob(pattern: str) -> re.Pattern[str]:
    normalized = pattern.replace("\\", "/")
    while normalized.startswith("./"):
        normalized = normalized[2:]
    pieces: list[str] = ["^"]
    index = 0
    while index < len(normalized):
        character = normalized[index]
        if character == "*":
            if index + 1 < len(normalized) and normalized[index + 1] == "*":
                index += 2
                if index < len(normalized) and normalized[index] == "/":
                    pieces.append("(?:.*/)?")
                    index += 1
                else:
                    pieces.append(".*")
            else:
                pieces.append("[^/]*")
                index += 1
        elif character == "?":
            pieces.append("[^/]")
            index += 1
        else:
            pieces.append(re.escape(character))
            index += 1
    pieces.append("$")
    return re.compile("".join(pieces), re.IGNORECASE)


def glob_matches(pattern: str, relative_path: str) -> bool:
    return _compile_glob(pattern).match(relative_path.replace("\\", "/")) is not None


def _relative_pattern(base: Path, value: str) -> Path:
    candidate = Path(value).expanduser()
    if candidate.is_absolute():
        return candidate.resolve()
    return (base / candidate).resolve()


def _string_list(raw: Mapping[str, Any], field: str) -> list[str]:
    value = raw.get(field)
    if not isinstance(value, list) or not value:
        raise _config_error(
            f"config.json field '{field}' must be a non-empty array of strings.",
            hint='Example: "src": ["src"], "include": ["**/*.py"].',
        )
    result: list[str] = []
    for item in value:
        if not isinstance(item, str) or not item.strip():
            raise _config_error(f"config.json field '{field}' contains an empty value.")
        result.append(item)
    return result


def _collect_files(src: Sequence[Path], include: Sequence[str]) -> tuple[SourceFile, ...]:
    files: list[SourceFile] = []
    seen: dict[str, str] = {}
    for source_dir in src:
        for path in sorted(source_dir.rglob("*.py")):
            if not path.is_file():
                continue
            relative = path.relative_to(source_dir).as_posix()
            if not any(glob_matches(pattern, relative) for pattern in include):
                continue
            if path.name.casefold() == "__builtins__.py":
                continue
            try:
                validate_deploy_name(path.name)
            except TfwrError as exc:
                raise _config_error(
                    f"Included file has an invalid deployment name: {relative}",
                    hint=exc.hint,
                ) from exc
            key = path.name.casefold()
            if key in seen:
                raise _config_error(
                    "Multiple included files deploy to the same name: "
                    f"{path.name} ({seen[key]} and {relative}).",
                    hint="Rename one file or narrow `include` so deployment names are unique.",
                )
            seen[key] = relative
            files.append(SourceFile(deploy_name=path.name, path=path, relative=relative))
    files.sort(key=lambda item: item.deploy_name.casefold())
    return tuple(files)


def project_id_for(config_path: Path) -> str:
    real_path = os.path.realpath(os.fspath(config_path))
    return hashlib.sha256(real_path.encode("utf-8")).hexdigest()[:16]


def load_config(path: Path | str, *, required: bool = True) -> ProjectConfig | None:
    """Load and validate a project config.

    A missing file returns ``None`` when ``required`` is false. Invalid content
    always raises a ``TfwrError``.
    """
    config_path = Path(path).expanduser()
    if not config_path.is_file():
        if not required:
            return None
        raise _config_error(
            f"Config file not found: {config_path}",
            hint="Create config.json, or pass --config <path>.",
        )

    try:
        text = config_path.read_text(encoding="utf-8-sig")
    except OSError as exc:
        raise _config_error(
            f"Cannot read config file: {config_path}",
            hint="Check file permissions.",
        ) from exc
    try:
        raw: object = json.loads(text)
    except ValueError as exc:
        raise _config_error(
            f"Config file is not valid JSON: {config_path}",
            hint=f"Fix the JSON syntax near: {exc}",
        ) from exc
    if not isinstance(raw, Mapping):
        raise _config_error("config.json must contain a JSON object.")

    base_dir = config_path.resolve().parent
    src_raw = _string_list(raw, "src")
    include = _string_list(raw, "include")
    src = tuple(_relative_pattern(base_dir, item) for item in src_raw)
    for source_dir in src:
        if not source_dir.is_dir():
            raise _config_error(
                f"Source directory does not exist: {source_dir}",
                hint="Create the directory or fix `src` in config.json.",
            )

    entry_raw = raw.get("entry")
    if not isinstance(entry_raw, str) or not entry_raw.strip():
        raise TfwrError(
            "entry_missing",
            "config.json field 'entry' is required.",
            hint='Set "entry" to one included deployment file, for example "main.py".',
        )
    entry = entry_raw.strip()
    try:
        validate_deploy_name(entry)
    except TfwrError as exc:
        raise TfwrError(
            "entry_missing",
            f"config.json entry is not a valid deployment name: {entry!r}",
            hint=exc.hint,
        ) from exc

    backup_dir_raw = raw.get("backup_dir")
    if not isinstance(backup_dir_raw, str) or not backup_dir_raw.strip():
        raise _config_error(
            "config.json field 'backup_dir' is required.",
            hint='Set "backup_dir" to a directory such as ".tfwr/backups".',
        )
    backup_dir = _relative_pattern(base_dir, backup_dir_raw.strip())
    if not backup_dir.is_dir():
        raise TfwrError(
            "backup_dir_missing",
            f"backup_dir does not exist: {backup_dir}",
            hint="Create the backup directory; the CLI does not create its root.",
        )
    if not os.access(backup_dir, os.W_OK):
        raise TfwrError(
            "backup_dir_missing",
            f"backup_dir is not writable: {backup_dir}",
            hint="Fix permissions or choose another backup_dir.",
        )

    backup_keep_raw = raw.get("backup_keep", DEFAULT_BACKUP_KEEP)
    if (
        isinstance(backup_keep_raw, bool)
        or not isinstance(backup_keep_raw, int)
        or backup_keep_raw < 1
    ):
        raise _config_error("config.json field 'backup_keep' must be an integer >= 1.")
    backup_keep = backup_keep_raw

    speed_raw = raw.get("default_speed", DEFAULT_SPEED)
    if isinstance(speed_raw, bool) or not isinstance(speed_raw, int | float) or speed_raw <= 0:
        raise _config_error("config.json field 'default_speed' must be a number > 0.")
    default_speed = float(speed_raw)

    files = _collect_files(src, include)
    entry_key = entry.casefold()
    matched = next(
        (source_file for source_file in files if source_file.deploy_name.casefold() == entry_key),
        None,
    )
    if matched is None:
        available = ", ".join(source_file.deploy_name for source_file in files) or "none"
        raise TfwrError(
            "entry_missing",
            f"entry {entry!r} is not matched by `include`. Included files: {available}.",
            hint="Add the entry file to `include`, or fix `entry` in config.json.",
        )

    resolved_config = config_path.resolve()
    return ProjectConfig(
        path=resolved_config,
        project_id=project_id_for(resolved_config),
        src=src,
        include=tuple(include),
        entry=matched.deploy_name,
        backup_dir=backup_dir,
        backup_keep=backup_keep,
        default_speed=default_speed,
        files=files,
    )
