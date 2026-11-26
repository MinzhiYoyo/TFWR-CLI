"""Project transactions: backups, deploys, restores, cleanup, and locking.

The on-disk layout follows ``documents/api.md`` section 4:

``<backup_dir>/<project_id>/latest.json``
``<backup_dir>/<project_id>/state.json``
``<backup_dir>/<project_id>/transactions/<transaction_id>/manifest.json``

All write operations take the project lock. Read-only helpers never lock and
never create directories.
"""

from __future__ import annotations

import json
import os
import re
import secrets
import shutil
import tempfile
import threading
import time
from collections.abc import Callable, Iterator, Mapping
from contextlib import contextmanager
from dataclasses import dataclass, field
from datetime import datetime
from pathlib import Path
from typing import Any

from .bridge import Bridge
from .config import (
    ProjectConfig,
    SourceFile,
    normalize_newlines,
    read_source_text,
    text_md5,
    validate_deploy_name,
)
from .envelope import WarningInfo
from .errors import TfwrError

SCHEMA_VERSION = 1
MAX_FILE_BYTES = 1024 * 1024
ACTIVE_STATUSES = frozenset({"prepared", "open"})
CLOSED_STATUSES = frozenset({"closed", "aborted"})
_TRANSACTION_ID_PATTERN = re.compile(r"^\d{8}T\d{6}-[0-9a-z]{6}$")
_TOKEN_PATTERN = re.compile(r"^[0-9a-z]{6}$")
_LOCK_ATTEMPTS = 3
_STALE_UNREADABLE_LOCK_SECONDS = 10.0

Clock = Callable[[], datetime]
TokenFactory = Callable[[], str]


# ---------------------------------------------------------------------------
# Public result types
# ---------------------------------------------------------------------------


@dataclass(frozen=True)
class TransactionFile:
    """A file entry as returned by ``TransactionData`` / ``DeployResult``."""

    name: str
    action: str
    before_md5: str | None
    after_md5: str | None
    backup: str | None

    @classmethod
    def from_manifest(cls, entry: Mapping[str, Any]) -> TransactionFile:
        return cls(
            name=str(entry.get("name", "")),
            action=str(entry.get("action", "skipped")),
            before_md5=_optional_str(entry.get("before_md5")),
            after_md5=_optional_str(entry.get("after_md5")),
            backup=_optional_str(entry.get("before_backup")),
        )

    def to_dict(self) -> dict[str, Any]:
        return {
            "name": self.name,
            "action": self.action,
            "before_md5": self.before_md5,
            "after_md5": self.after_md5,
            "backup": self.backup,
        }


@dataclass(frozen=True)
class TransactionData:
    """The transaction result shared by ``backup`` and ``mark_open``."""

    transaction_id: str
    status: str
    entry: str
    files: tuple[TransactionFile, ...]
    save_backup: str | None

    def to_dict(self) -> dict[str, Any]:
        return {
            "transaction_id": self.transaction_id,
            "status": self.status,
            "entry": self.entry,
            "files": [item.to_dict() for item in self.files],
            "save_backup": self.save_backup,
        }


@dataclass(frozen=True)
class DeploySummary:
    created: int = 0
    unchanged: int = 0
    overwritten: int = 0
    skipped: int = 0

    def to_dict(self) -> dict[str, int]:
        return {
            "created": self.created,
            "unchanged": self.unchanged,
            "overwritten": self.overwritten,
            "skipped": self.skipped,
        }


@dataclass(frozen=True)
class DeployResult:
    transaction_id: str | None
    dry_run: bool
    entry: str
    files: tuple[TransactionFile, ...]
    summary: DeploySummary
    warnings: tuple[WarningInfo, ...] = ()

    def to_dict(self) -> dict[str, Any]:
        return {
            "transaction_id": self.transaction_id,
            "dry_run": self.dry_run,
            "entry": self.entry,
            "files": [item.to_dict() for item in self.files],
            "summary": self.summary.to_dict(),
            "warnings": [warning.to_dict() for warning in self.warnings],
        }


@dataclass(frozen=True)
class RestoredFile:
    name: str
    action: str

    def to_dict(self) -> dict[str, str]:
        return {"name": self.name, "action": self.action}


@dataclass(frozen=True)
class RestoreConflict:
    name: str
    expected_md5: str
    actual_md5: str | None

    def to_dict(self) -> dict[str, Any]:
        return {
            "name": self.name,
            "expected_md5": self.expected_md5,
            "actual_md5": self.actual_md5,
        }


@dataclass(frozen=True)
class RestoreResult:
    transaction_id: str
    status: str
    restored: tuple[RestoredFile, ...]
    conflicts: tuple[RestoreConflict, ...]
    save_restored: bool
    warnings: tuple[WarningInfo, ...] = field(default=(), repr=False, compare=False)

    def to_dict(self) -> dict[str, Any]:
        return {
            "transaction_id": self.transaction_id,
            "status": self.status,
            "restored": [item.to_dict() for item in self.restored],
            "conflicts": [item.to_dict() for item in self.conflicts],
            "save_restored": self.save_restored,
        }


@dataclass(frozen=True)
class CleanResult:
    dry_run: bool
    removed_transactions: tuple[str, ...]
    removed_orphans: tuple[str, ...]
    kept: int

    def to_dict(self) -> dict[str, Any]:
        return {
            "dry_run": self.dry_run,
            "removed_transactions": list(self.removed_transactions),
            "removed_orphans": list(self.removed_orphans),
            "kept": self.kept,
        }


@dataclass(frozen=True)
class FileStatus:
    """Project source file versus its deployed copy, for ``files list``."""

    name: str
    source_path: str
    source_md5: str
    deployed_path: str
    deployed_md5: str | None
    status: str
    owned: bool

    def to_dict(self) -> dict[str, Any]:
        return {
            "name": self.name,
            "source_path": self.source_path,
            "source_md5": self.source_md5,
            "deployed_path": self.deployed_path,
            "deployed_md5": self.deployed_md5,
            "status": self.status,
            "owned": self.owned,
        }


# ---------------------------------------------------------------------------
# Internal helpers
# ---------------------------------------------------------------------------


@dataclass
class _HeldLock:
    depth: int = 1


_HELD_LOCK_GUARD = threading.Lock()
_HELD_LOCKS: dict[str, _HeldLock] = {}


@dataclass(frozen=True)
class _DeployedFile:
    raw: bytes
    text: str
    md5: str


@dataclass(frozen=True)
class _ActiveTransaction:
    transaction_id: str
    directory: Path
    manifest: dict[str, Any]

    @property
    def status(self) -> str:
        return _optional_str(self.manifest.get("status")) or ""


@dataclass
class _PlannedFile:
    source: SourceFile
    target: Path
    text: str
    source_md5: str
    action: str
    expected_md5: str | None
    actual_md5: str | None
    before_md5: str | None
    after_md5: str | None
    backup: str | None = None
    needs_backup: bool = False
    before_raw: bytes | None = None
    error_code: str | None = None
    error_message: str | None = None

    @property
    def name(self) -> str:
        return self.source.deploy_name

    @property
    def writes(self) -> bool:
        return self.action in {"created", "overwritten"} and self.source_md5 != self.actual_md5

    def as_transaction_file(self) -> TransactionFile:
        return TransactionFile(
            name=self.name,
            action=self.action,
            before_md5=self.before_md5,
            after_md5=self.after_md5,
            backup=self.backup,
        )


@dataclass
class _RestorePlan:
    name: str
    target: Path
    action: str
    backup: bytes | None = None


def _optional_str(value: object) -> str | None:
    return value if isinstance(value, str) else None


def _int_or_none(value: object) -> int | None:
    if isinstance(value, bool) or not isinstance(value, int):
        return None
    return value


def _lock_key(path: Path) -> str:
    return os.path.normcase(os.path.abspath(os.fspath(path)))


def _pid_alive(pid: int) -> bool:
    """Return whether *pid* exists without sending it a signal."""
    if pid <= 0:
        return False
    if os.name == "nt":
        return _windows_pid_alive(pid)
    try:
        os.kill(pid, 0)
    except ProcessLookupError:
        return False
    except PermissionError:
        return True
    except OSError:
        return False
    return True


def _windows_pid_alive(pid: int) -> bool:
    import ctypes

    process_query_limited_information = 0x1000
    error_access_denied = 5
    kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)
    handle = kernel32.OpenProcess(process_query_limited_information, False, pid)
    if not handle:
        return ctypes.get_last_error() == error_access_denied
    kernel32.CloseHandle(handle)
    return True


def _write_json(path: Path, payload: Mapping[str, Any]) -> None:
    """Write JSON atomically with UTF-8, LF, no BOM, and 2-space indentation."""
    try:
        path.parent.mkdir(parents=True, exist_ok=True)
    except OSError as exc:
        raise TfwrError(
            "backup_dir_missing",
            f"Cannot create backup directory: {path.parent}",
            hint="Check permissions for backup_dir.",
            details={"path": path.parent.as_posix()},
        ) from exc

    descriptor, temporary_name = tempfile.mkstemp(
        prefix=f".{path.name}.", suffix=".tmp", dir=path.parent
    )
    temporary_path = Path(temporary_name)
    try:
        with os.fdopen(descriptor, "w", encoding="utf-8", newline="\n") as handle:
            json.dump(payload, handle, ensure_ascii=False, indent=2)
            handle.write("\n")
            handle.flush()
            os.fsync(handle.fileno())
        os.replace(temporary_path, path)
    except OSError as exc:
        raise TfwrError(
            "internal_error",
            f"Cannot write transaction metadata: {path}",
            hint="Check free disk space and permissions for backup_dir.",
            details={"path": path.as_posix()},
        ) from exc
    finally:
        try:
            temporary_path.unlink()
        except FileNotFoundError:
            pass
        except OSError:
            pass


def _read_json(path: Path) -> dict[str, Any] | None:
    try:
        raw = path.read_bytes()
    except FileNotFoundError:
        return None
    except OSError as exc:
        raise TfwrError(
            "invalid_argument",
            f"Cannot read transaction metadata: {path}",
            hint="Check permissions for backup_dir.",
            details={"path": path.as_posix()},
        ) from exc
    try:
        text = raw.decode("utf-8-sig")
    except UnicodeDecodeError as exc:
        raise TfwrError(
            "internal_error",
            f"Transaction metadata is not valid UTF-8: {path}",
            hint="Inspect or remove the damaged backup transaction.",
            details={"path": path.as_posix()},
        ) from exc
    try:
        payload: object = json.loads(text)
    except ValueError as exc:
        raise TfwrError(
            "internal_error",
            f"Transaction metadata is not valid JSON: {path}",
            hint="Inspect or remove the damaged backup transaction.",
            details={"path": path.as_posix()},
        ) from exc
    if not isinstance(payload, Mapping):
        raise TfwrError(
            "internal_error",
            f"Transaction metadata is not a JSON object: {path}",
            hint="Inspect or remove the damaged backup transaction.",
            details={"path": path.as_posix()},
        )
    return {str(key): value for key, value in payload.items()}


def _read_raw(path: Path) -> bytes:
    try:
        return path.read_bytes()
    except FileNotFoundError as exc:
        raise TfwrError(
            "invalid_argument",
            f"File not found: {path}",
            hint="Check the path and try again.",
            details={"path": path.as_posix()},
        ) from exc
    except OSError as exc:
        raise TfwrError(
            "invalid_argument",
            f"Cannot read file: {path}",
            hint="Check file permissions.",
            details={"path": path.as_posix()},
        ) from exc


def _atomic_write_bytes(path: Path, data: bytes) -> None:
    try:
        path.parent.mkdir(parents=True, exist_ok=True)
    except OSError as exc:
        raise TfwrError(
            "invalid_argument",
            f"Cannot create directory: {path.parent}",
            hint="Check file permissions.",
            details={"path": path.parent.as_posix()},
        ) from exc
    descriptor, temporary_name = tempfile.mkstemp(
        prefix=f".{path.name}.", suffix=".tmp", dir=path.parent
    )
    temporary_path = Path(temporary_name)
    try:
        with os.fdopen(descriptor, "wb") as handle:
            handle.write(data)
            handle.flush()
            os.fsync(handle.fileno())
        os.replace(temporary_path, path)
    except OSError as exc:
        raise TfwrError(
            "invalid_argument",
            f"Cannot write file: {path}",
            hint="Check file permissions and free disk space.",
            details={"path": path.as_posix()},
        ) from exc
    finally:
        try:
            temporary_path.unlink()
        except FileNotFoundError:
            pass
        except OSError:
            pass


def _read_deployed(path: Path) -> _DeployedFile | None:
    try:
        raw = path.read_bytes()
    except FileNotFoundError:
        return None
    except OSError as exc:
        raise TfwrError(
            "invalid_argument",
            f"Cannot read deployed file: {path}",
            hint="Check permissions in the save directory.",
            details={"path": path.as_posix()},
        ) from exc
    if len(raw) > MAX_FILE_BYTES:
        raise TfwrError(
            "file_too_large",
            f"Deployed file exceeds the 1 MB limit: {path.name}",
            hint="Reduce the file size before deploying it.",
            details={"name": path.name, "size": len(raw), "limit": MAX_FILE_BYTES},
        )
    try:
        text = raw.decode("utf-8-sig")
    except UnicodeDecodeError as exc:
        raise TfwrError(
            "invalid_argument",
            f"Deployed file is not valid UTF-8: {path}",
            hint="Save the file as UTF-8, or restore it from a backup.",
            details={"path": path.as_posix()},
        ) from exc
    normalized = normalize_newlines(text)
    return _DeployedFile(raw=raw, text=normalized, md5=text_md5(normalized))


def _resolve_transaction_path(transaction_dir: Path, relative: str) -> Path:
    relative_path = Path(relative.replace("\\", "/"))
    if relative_path.is_absolute() or ".." in relative_path.parts:
        raise TfwrError(
            "internal_error",
            f"Transaction manifest contains an unsafe path: {relative!r}",
            hint="Inspect the transaction manifest.",
        )
    resolved = (transaction_dir / relative_path).resolve()
    try:
        inside = resolved.is_relative_to(transaction_dir.resolve())
    except OSError:
        inside = False
    if not inside:
        raise TfwrError(
            "internal_error",
            f"Transaction manifest path escapes the transaction: {relative!r}",
            hint="Inspect the transaction manifest.",
        )
    return resolved


def _transaction_id_or_error(transaction_id: str) -> str:
    if not _TRANSACTION_ID_PATTERN.fullmatch(transaction_id):
        raise TfwrError(
            "invalid_argument",
            f"Invalid transaction id: {transaction_id!r}",
            hint="Use an id from `tfwr status` or backup_dir transactions.",
        )
    return transaction_id


# ---------------------------------------------------------------------------
# Manager
# ---------------------------------------------------------------------------


class TransactionManager:
    """Backups, deployments, restores, and cleanup for one project."""

    def __init__(
        self,
        config: ProjectConfig,
        bridge: Bridge,
        *,
        backup_root: Path | None = None,
        clock: Clock | None = None,
        token: TokenFactory | None = None,
    ) -> None:
        self.config = config
        self.bridge = bridge
        self._backup_root = (
            Path(backup_root).expanduser().resolve()
            if backup_root is not None
            else config.backup_dir
        )
        self._clock = clock or (lambda: datetime.now().astimezone())
        self._token_factory = token or (lambda: secrets.token_hex(3))
        self._health_cache: dict[str, Any] | None = None

    # -- paths ---------------------------------------------------------

    @property
    def project_dir(self) -> Path:
        return self._backup_root / self.config.project_id

    @property
    def transactions_dir(self) -> Path:
        return self.project_dir / "transactions"

    def transaction_dir(self, transaction_id: str) -> Path:
        return self.transactions_dir / _transaction_id_or_error(transaction_id)

    # -- read-only status ---------------------------------------------

    def latest_status(self) -> dict[str, Any] | None:
        """Return ``latest.json`` content, or ``None`` when nothing ran yet."""
        return _read_json(self.project_dir / "latest.json")

    def read_manifest(self, transaction_id: str) -> dict[str, Any]:
        """Return one manifest; missing manifests raise ``transaction_missing``."""
        path = self.transaction_dir(transaction_id) / "manifest.json"
        manifest = _read_json(path)
        if manifest is None:
            raise TfwrError(
                "transaction_missing",
                f"Transaction not found: {transaction_id}",
                hint="List backup_dir transactions, or run backup/deploy first.",
                details={"transaction_id": transaction_id},
            )
        return manifest

    def files_status(self) -> list[FileStatus]:
        """Compare project sources with deployed files for ``files list``."""
        health = self._health_required()
        save_dir = self._save_dir(health)
        owned = self._owned_keys()
        result: list[FileStatus] = []
        for source in self.config.files:
            text = self._read_source(source)
            source_md5 = text_md5(text)
            target = save_dir / source.deploy_name
            deployed = _read_deployed(target)
            key = source.deploy_name.casefold()
            if deployed is None:
                status = "missing"
                deployed_md5 = None
            elif deployed.md5 == source_md5:
                status = "unchanged"
                deployed_md5 = deployed.md5
            elif key in owned:
                status = "modified"
                deployed_md5 = deployed.md5
            else:
                status = "overwrite_required"
                deployed_md5 = deployed.md5
            result.append(
                FileStatus(
                    name=source.deploy_name,
                    source_path=source.path.as_posix(),
                    source_md5=source_md5,
                    deployed_path=target.as_posix(),
                    deployed_md5=deployed_md5,
                    status=status,
                    owned=key in owned,
                )
            )
        return result

    # -- write operations ---------------------------------------------

    def backup(
        self,
        *,
        include_save: bool = False,
        reuse_prepared: bool = False,
    ) -> TransactionData:
        """Create a ``prepared`` transaction snapshot; reject active transactions."""
        with self._project_lock():
            health = self._health_required()
            save_dir = self._save_dir(health)
            active = self._find_active_transaction()
            if active is not None:
                if active.status != "prepared" or not reuse_prepared:
                    raise self._transaction_open_error(active)
                changed = False
                if include_save and not _optional_str(active.manifest.get("save_backup")):
                    active.manifest["save_backup"] = self._snapshot_save(active.directory, save_dir)
                    active.manifest["game"] = self._game_info(health)
                    changed = True
                if changed:
                    self._commit_transaction(
                        active.manifest,
                        active.directory,
                        owned=self._load_owned_files(),
                    )
                return self._transaction_data(active.manifest)

            transaction_id, transaction_path = self._create_transaction_path()
            try:
                files: list[dict[str, Any]] = []
                for source in self.config.files:
                    validate_deploy_name(source.deploy_name)
                    target = save_dir / source.deploy_name
                    deployed = _read_deployed(target)
                    if deployed is None:
                        continue
                    text = self._read_source(source)
                    relative = f"files/{source.deploy_name}"
                    _atomic_write_bytes(
                        transaction_path / relative,
                        deployed.raw,
                    )
                    files.append(
                        {
                            "name": source.deploy_name,
                            "action": "unchanged",
                            "source_path": source.path.as_posix(),
                            "source_md5": text_md5(text),
                            "before_md5": deployed.md5,
                            "after_md5": deployed.md5,
                            "before_backup": relative,
                            "restore_status": "none",
                        }
                    )
                save_backup = (
                    self._snapshot_save(transaction_path, save_dir) if include_save else None
                )
                manifest = self._new_manifest(
                    transaction_id,
                    health,
                    status="prepared",
                    files=files,
                    save_backup=save_backup,
                )
                self._commit_transaction(
                    manifest,
                    transaction_path,
                    owned=self._load_owned_files(),
                )
            except BaseException:
                shutil.rmtree(transaction_path, ignore_errors=True)
                raise
            return self._transaction_data(manifest)

    def deploy(self, *, dry_run: bool = False, overwrite: bool = False) -> DeployResult:
        """Compare sources with deployed files and copy changed files."""
        if dry_run:
            return self._deploy(dry_run=True, overwrite=overwrite)
        with self._project_lock():
            return self._deploy(dry_run=False, overwrite=overwrite)

    def mark_open(
        self,
        *,
        job_id: str | None = None,
        transaction_id: str | None = None,
    ) -> TransactionData:
        """Mark a ``prepared`` transaction as ``open`` before running code."""
        with self._project_lock():
            active = self._find_active_transaction()
            if active is None:
                raise TfwrError(
                    "transaction_missing",
                    "No prepared transaction is available.",
                    hint="Run `tfwr deploy` or `tfwr backup` first.",
                )
            if transaction_id is not None and active.transaction_id != transaction_id:
                raise TfwrError(
                    "transaction_missing",
                    f"Transaction is not active: {transaction_id}",
                    hint="Run `tfwr status` to see the active transaction.",
                    details={"transaction_id": transaction_id},
                )
            if active.status == "open":
                raise self._transaction_open_error(active)
            active.manifest["status"] = "open"
            active.manifest["job_id"] = job_id
            self._commit_transaction(
                active.manifest,
                active.directory,
                owned=self._load_owned_files(),
            )
            return self._transaction_data(active.manifest)

    def restore(self, *, force: bool = False, include_save: bool = False) -> RestoreResult:
        """Restore files from the active manifest and close the transaction."""
        with self._project_lock():
            active = self._find_active_transaction()
            if active is None:
                raise TfwrError(
                    "transaction_missing",
                    "No prepared or open transaction can be restored.",
                    hint="Run `tfwr backup` / `tfwr deploy` first, or use --force only "
                    "when an active transaction exists.",
                )
            manifest = active.manifest
            if force:
                self._mark_aborted(manifest, active.directory)
                return RestoreResult(
                    transaction_id=active.transaction_id,
                    status="aborted",
                    restored=(),
                    conflicts=(),
                    save_restored=False,
                )

            save_dir: Path
            save_backup: Path | None = None
            if include_save:
                self._require_game_stopped()
                save_dir = self._save_dir_from_origin(active.directory)
                relative = _optional_str(manifest.get("save_backup"))
                if relative is None:
                    raise TfwrError(
                        "transaction_missing",
                        "This transaction has no save backup.",
                        hint="Create one with `tfwr backup --include-save` while the "
                        "game is running.",
                        details={"transaction_id": active.transaction_id},
                    )
                save_backup = _resolve_transaction_path(active.directory, relative)
                if not save_backup.is_file():
                    raise TfwrError(
                        "transaction_missing",
                        "The save backup file is missing from this transaction.",
                        hint="Inspect the transaction directory.",
                        details={"transaction_id": active.transaction_id, "path": relative},
                    )
            else:
                health = self._health_required()
                save_dir = self._save_dir(health)

            plans, conflicts = self._plan_restore(manifest, active.directory, save_dir)
            if conflicts:
                raise TfwrError(
                    "restore_conflict",
                    "Deployed files changed since this transaction; nothing was restored.",
                    hint="Inspect the conflicts, then restore --force to abandon the "
                    "transaction, or fix the files manually.",
                    details={
                        "transaction_id": active.transaction_id,
                        "conflicts": [conflict.to_dict() for conflict in conflicts],
                    },
                )

            save_restored = False
            if include_save and save_backup is not None:
                self._snapshot_current_save(active.directory, save_dir)
                save_restored = False

            for plan in plans:
                if plan.action == "deleted":
                    self._delete_target(plan.target)
                elif plan.action == "restored":
                    if plan.backup is None:
                        raise TfwrError(
                            "internal_error",
                            f"Restore backup is missing for {plan.name}.",
                            hint="Inspect the transaction directory.",
                            details={"name": plan.name},
                        )
                    _atomic_write_bytes(plan.target, plan.backup)

            if include_save and save_backup is not None:
                _atomic_write_bytes(save_dir / "save.json", _read_raw(save_backup))
                save_restored = True

            statuses = {plan.name.casefold(): plan.action for plan in plans}
            for entry in _manifest_entry_refs(manifest):
                name = _optional_str(entry.get("name"))
                if name is None:
                    continue
                entry["restore_status"] = statuses.get(name.casefold(), "skipped")
            manifest["status"] = "closed"
            manifest["closed_at"] = self._timestamp()

            self._commit_transaction(
                manifest,
                active.directory,
                owned=self._load_owned_files(),
            )
            warnings = self._refresh()
            restored = tuple(RestoredFile(name=plan.name, action=plan.action) for plan in plans)
            return RestoreResult(
                transaction_id=active.transaction_id,
                status="closed",
                restored=restored,
                conflicts=(),
                save_restored=save_restored,
                warnings=warnings,
            )

    def clean(
        self,
        *,
        orphans: bool = False,
        dry_run: bool = False,
        keep: int | None = None,
    ) -> CleanResult:
        """Remove old closed/aborted transactions and optionally orphaned files."""
        limit = self.config.backup_keep if keep is None else keep
        if limit < 1:
            raise TfwrError("invalid_argument", f"backup keep must be >= 1 (got {limit}).")
        if dry_run:
            return self._clean(orphans=orphans, dry_run=True, limit=limit)
        with self._project_lock():
            return self._clean(orphans=orphans, dry_run=False, limit=limit)

    # -- deploy internals ---------------------------------------------

    def _deploy(self, *, dry_run: bool, overwrite: bool) -> DeployResult:
        health = self._health_required()
        save_dir = self._save_dir(health)
        active = self._find_active_transaction()
        if active is not None and active.status == "open":
            raise self._transaction_open_error(active)

        prior_manifest = active.manifest if active is not None else None
        plans = self._plan_deploy(
            save_dir=save_dir,
            prior_manifest=prior_manifest,
            overwrite=overwrite,
        )
        blockers = [plan for plan in plans if plan.error_code is not None]

        if dry_run:
            dry_warnings: list[WarningInfo] = []
            for plan in blockers:
                dry_warnings.append(
                    WarningInfo(
                        code=plan.error_code or "invalid_argument",
                        message=plan.error_message or "Deploy is blocked.",
                        details={"name": plan.name},
                    )
                )
            return self._deploy_result(
                transaction_id=None,
                dry_run=True,
                plans=plans,
                warnings=tuple(dry_warnings),
            )

        if blockers:
            self._raise_deploy_blockers(blockers)

        self._verify_planned_targets(plans)

        created_transaction = active is None
        transaction_path: Path | None = None
        transaction_id: str | None = None
        wrote_targets = False
        try:
            if active is None:
                transaction_id, transaction_path = self._create_transaction_path()
                manifest = self._new_manifest(
                    transaction_id,
                    health,
                    status="prepared",
                    files=[],
                    save_backup=None,
                )
            else:
                transaction_id = active.transaction_id
                transaction_path = active.directory
                manifest = active.manifest

            for plan in plans:
                if plan.needs_backup:
                    if plan.before_raw is None:
                        raise TfwrError(
                            "internal_error",
                            f"No backup data for {plan.name}.",
                            hint="Re-run deploy; the file changed while planning.",
                            details={"name": plan.name},
                        )
                    relative = f"files/{plan.name}"
                    _atomic_write_bytes(transaction_path / relative, plan.before_raw)
                    plan.backup = relative
                elif plan.backup is not None:
                    self._verify_backup(transaction_path, plan)

            for plan in plans:
                if not plan.writes:
                    continue
                self._verify_planned_target(plan)
                _atomic_write_bytes(plan.target, plan.text.encode("utf-8"))
                wrote_targets = True

            entries = self._merge_manifest_files(prior_manifest, plans)
            manifest["files"] = entries
            manifest["status"] = "prepared"
            manifest["closed_at"] = None
            manifest["game"] = self._game_info(health)
            if active is None:
                manifest["job_id"] = None

            owned = self._load_owned_files()
            for plan in plans:
                if plan.action in {"created", "overwritten"}:
                    owned = self._add_owned(owned, plan.name)
            self._commit_transaction(manifest, transaction_path, owned=owned)
        except BaseException:
            if created_transaction and transaction_path is not None and not wrote_targets:
                shutil.rmtree(transaction_path, ignore_errors=True)
            raise

        warnings = self._refresh()
        return self._deploy_result(
            transaction_id=transaction_id,
            dry_run=False,
            plans=plans,
            warnings=warnings,
        )

    def _plan_deploy(
        self,
        *,
        save_dir: Path,
        prior_manifest: dict[str, Any] | None,
        overwrite: bool,
    ) -> list[_PlannedFile]:
        owned = self._owned_keys()
        prior_entries = {
            str(entry.get("name", "")).casefold(): entry
            for entry in _manifest_files(prior_manifest)
            if _optional_str(entry.get("name"))
        }
        plans: list[_PlannedFile] = []
        for source in self.config.files:
            validate_deploy_name(source.deploy_name)
            text = self._read_source(source)
            source_md5 = text_md5(text)
            target = save_dir / source.deploy_name
            deployed = _read_deployed(target)
            current_md5 = deployed.md5 if deployed is not None else None
            prior = prior_entries.get(source.deploy_name.casefold())
            plan = _PlannedFile(
                source=source,
                target=target,
                text=text,
                source_md5=source_md5,
                action="unchanged",
                expected_md5=current_md5,
                actual_md5=current_md5,
                before_md5=current_md5,
                after_md5=source_md5,
            )

            prior_action = _optional_str(prior.get("action")) if prior is not None else None

            if current_md5 is None:
                if prior is not None:
                    expected = _optional_str(prior.get("after_md5"))
                    plan.action = "skipped"
                    plan.after_md5 = None
                    plan.actual_md5 = None
                    plan.expected_md5 = expected
                    plan.error_code = "file_changed"
                    plan.error_message = (
                        "Deployed file disappeared after this transaction began: "
                        f"{source.deploy_name}"
                    )
                    plan.before_md5 = _optional_str(prior.get("before_md5"))
                    plan.backup = _optional_str(prior.get("before_backup"))
                else:
                    plan.action = "created"
                    plan.before_md5 = None
                    plan.after_md5 = source_md5
                    plan.expected_md5 = None
                    plan.actual_md5 = None
                plans.append(plan)
                continue

            if current_md5 == source_md5:
                plan.action = "unchanged"
                plan.expected_md5 = current_md5
                plan.actual_md5 = current_md5
                plan.after_md5 = source_md5
                if prior is not None:
                    plan.before_md5 = _optional_str(prior.get("before_md5"))
                    plan.backup = _optional_str(prior.get("before_backup"))
                    if prior_action == "created":
                        plan.action = "created"
                        plan.before_md5 = None
                        plan.backup = None
                    elif prior_action == "overwritten":
                        plan.action = "overwritten"
                else:
                    plan.before_md5 = current_md5
                plans.append(plan)
                continue

            if prior is not None:
                prior_after = _optional_str(prior.get("after_md5"))
                if prior_after != current_md5:
                    plan.action = "skipped"
                    plan.expected_md5 = prior_after
                    plan.actual_md5 = current_md5
                    plan.before_md5 = _optional_str(prior.get("before_md5"))
                    plan.backup = _optional_str(prior.get("before_backup"))
                    plan.after_md5 = current_md5
                    plan.error_code = "file_changed"
                    plan.error_message = (
                        f"Deployed file changed outside this transaction: {source.deploy_name}"
                    )
                    plans.append(plan)
                    continue

                if prior_action == "created":
                    plan.action = "created"
                    plan.expected_md5 = current_md5
                    plan.actual_md5 = current_md5
                    plan.before_md5 = None
                    plan.backup = None
                    plan.after_md5 = source_md5
                    plans.append(plan)
                    continue

                if (
                    prior_action == "overwritten"
                    or overwrite
                    or (source.deploy_name.casefold() in owned)
                ):
                    plan.action = "overwritten"
                    plan.expected_md5 = current_md5
                    plan.actual_md5 = current_md5
                    plan.after_md5 = source_md5
                    plan.before_md5 = _optional_str(prior.get("before_md5"))
                    plan.backup = _optional_str(prior.get("before_backup"))
                    if prior_action == "unchanged" and plan.backup is None:
                        plan.before_md5 = current_md5
                        plan.needs_backup = True
                        plan.before_raw = deployed.raw if deployed is not None else None
                    plans.append(plan)
                    continue

                plan.action = "skipped"
                plan.expected_md5 = current_md5
                plan.actual_md5 = current_md5
                plan.before_md5 = current_md5
                plan.after_md5 = current_md5
                plan.error_code = "overwrite_required"
                plan.error_message = (
                    f"Deployed file was not created by this project: {source.deploy_name}"
                )
                plans.append(plan)
                continue

            if overwrite or source.deploy_name.casefold() in owned:
                plan.action = "overwritten"
                plan.expected_md5 = current_md5
                plan.actual_md5 = current_md5
                plan.before_md5 = current_md5
                plan.after_md5 = source_md5
                plan.needs_backup = True
                plan.before_raw = deployed.raw if deployed is not None else None
            else:
                plan.action = "skipped"
                plan.expected_md5 = current_md5
                plan.actual_md5 = current_md5
                plan.before_md5 = current_md5
                plan.after_md5 = current_md5
                plan.error_code = "overwrite_required"
                plan.error_message = (
                    f"Deployed file was not created by this project: {source.deploy_name}"
                )
            plans.append(plan)
        return plans

    def _raise_deploy_blockers(self, blockers: list[_PlannedFile]) -> None:
        overwrite = [plan for plan in blockers if plan.error_code == "overwrite_required"]
        chosen = overwrite if overwrite else blockers
        first = chosen[0]
        code = first.error_code or "invalid_argument"
        if code == "overwrite_required":
            message = (
                "Refusing to overwrite files that were not deployed by this project. "
                "Nothing was written."
            )
            hint = "Re-run with --overwrite to replace these files and back them up."
        else:
            message = "Deployed files changed outside this transaction. Nothing was written."
            hint = "Verify the files, or run `tfwr restore --force` to abandon the transaction."
        details = {
            "name": first.name,
            "expected_md5": first.expected_md5,
            "actual_md5": first.actual_md5,
            "files": [
                {
                    "name": plan.name,
                    "code": plan.error_code,
                    "expected_md5": plan.expected_md5,
                    "actual_md5": plan.actual_md5,
                }
                for plan in chosen
            ],
        }
        raise TfwrError(code, message, hint=hint, details=details)

    def _verify_planned_targets(self, plans: list[_PlannedFile]) -> None:
        for plan in plans:
            if plan.writes:
                self._verify_planned_target(plan)

    def _verify_planned_target(self, plan: _PlannedFile) -> None:
        deployed = _read_deployed(plan.target)
        actual = deployed.md5 if deployed is not None else None
        if actual != plan.expected_md5:
            raise TfwrError(
                "file_changed",
                f"Deployed file changed before it could be written: {plan.name}",
                hint="Retry deploy after the other process finishes, or inspect the file.",
                details={
                    "name": plan.name,
                    "expected_md5": plan.expected_md5,
                    "actual_md5": actual,
                },
            )

    def _verify_backup(self, transaction_dir: Path, plan: _PlannedFile) -> None:
        if plan.backup is None:
            return
        path = _resolve_transaction_path(transaction_dir, plan.backup)
        if not path.is_file():
            raise TfwrError(
                "transaction_missing",
                f"Backup file is missing for {plan.name}.",
                hint="Inspect the transaction directory.",
                details={"name": plan.name, "path": plan.backup},
            )
        if plan.before_md5 is not None:
            backup = _read_deployed(path)
            if backup is None or backup.md5 != plan.before_md5:
                raise TfwrError(
                    "internal_error",
                    f"Backup file does not match the manifest: {plan.name}",
                    hint="Inspect the transaction directory.",
                    details={"name": plan.name, "path": plan.backup},
                )

    def _merge_manifest_files(
        self,
        prior_manifest: dict[str, Any] | None,
        plans: list[_PlannedFile],
    ) -> list[dict[str, Any]]:
        entries = {
            str(entry.get("name", "")).casefold(): dict(entry)
            for entry in _manifest_files(prior_manifest)
            if _optional_str(entry.get("name"))
        }
        for plan in plans:
            entries[plan.name.casefold()] = {
                "name": plan.name,
                "action": plan.action,
                "source_path": plan.source.path.as_posix(),
                "source_md5": plan.source_md5,
                "before_md5": plan.before_md5,
                "after_md5": plan.after_md5,
                "before_backup": plan.backup,
                "restore_status": "none",
            }
        return sorted(entries.values(), key=lambda entry: str(entry["name"]).casefold())

    def _deploy_result(
        self,
        *,
        transaction_id: str | None,
        dry_run: bool,
        plans: list[_PlannedFile],
        warnings: tuple[WarningInfo, ...],
    ) -> DeployResult:
        summary = DeploySummary(
            created=sum(1 for plan in plans if plan.action == "created"),
            unchanged=sum(1 for plan in plans if plan.action == "unchanged"),
            overwritten=sum(1 for plan in plans if plan.action == "overwritten"),
            skipped=sum(1 for plan in plans if plan.action == "skipped"),
        )
        return DeployResult(
            transaction_id=transaction_id,
            dry_run=dry_run,
            entry=self.config.entry,
            files=tuple(plan.as_transaction_file() for plan in plans),
            summary=summary,
            warnings=warnings,
        )

    # -- restore internals ---------------------------------------------

    def _plan_restore(
        self,
        manifest: Mapping[str, Any],
        transaction_dir: Path,
        save_dir: Path,
    ) -> tuple[list[_RestorePlan], list[RestoreConflict]]:
        plans: list[_RestorePlan] = []
        conflicts: list[RestoreConflict] = []
        for entry in _manifest_files(manifest):
            name = _optional_str(entry.get("name"))
            action = _optional_str(entry.get("action"))
            if name is None or action is None:
                raise TfwrError(
                    "internal_error",
                    "Transaction manifest has a file entry without a name or action.",
                    hint="Inspect the transaction manifest.",
                )
            validate_deploy_name(name)
            target = save_dir / name
            if action in {"unchanged", "skipped"}:
                plans.append(_RestorePlan(name=name, target=target, action="skipped"))
                continue
            if action == "created":
                expected = _optional_str(entry.get("after_md5"))
                if expected is None:
                    raise TfwrError(
                        "internal_error",
                        f"Transaction has no after_md5 for {name}.",
                        hint="Inspect the transaction manifest.",
                        details={"name": name},
                    )
                deployed = _read_deployed(target)
                if deployed is None:
                    plans.append(_RestorePlan(name=name, target=target, action="skipped"))
                elif deployed.md5 == expected:
                    plans.append(_RestorePlan(name=name, target=target, action="deleted"))
                else:
                    conflicts.append(
                        RestoreConflict(
                            name=name,
                            expected_md5=expected,
                            actual_md5=deployed.md5,
                        )
                    )
                continue
            if action == "overwritten":
                expected = _optional_str(entry.get("after_md5"))
                backup_relative = _optional_str(entry.get("before_backup"))
                if expected is None or backup_relative is None:
                    raise TfwrError(
                        "internal_error",
                        f"Transaction has incomplete restore data for {name}.",
                        hint="Inspect the transaction manifest.",
                        details={"name": name},
                    )
                backup_path = _resolve_transaction_path(transaction_dir, backup_relative)
                deployed = _read_deployed(target)
                if deployed is None or deployed.md5 != expected:
                    conflicts.append(
                        RestoreConflict(
                            name=name,
                            expected_md5=expected,
                            actual_md5=deployed.md5 if deployed is not None else None,
                        )
                    )
                    continue
                if not backup_path.is_file():
                    raise TfwrError(
                        "transaction_missing",
                        f"Backup file is missing for {name}.",
                        hint="Inspect the transaction directory.",
                        details={"name": name, "path": backup_relative},
                    )
                before_md5 = _optional_str(entry.get("before_md5"))
                backup_bytes = _read_raw(backup_path)
                if before_md5 is not None:
                    backup = _read_deployed(backup_path)
                    if backup is None or backup.md5 != before_md5:
                        raise TfwrError(
                            "internal_error",
                            f"Backup file does not match the manifest: {name}",
                            hint="Inspect the transaction directory.",
                            details={"name": name, "path": backup_relative},
                        )
                plans.append(
                    _RestorePlan(
                        name=name,
                        target=target,
                        action="restored",
                        backup=backup_bytes,
                    )
                )
                continue
            raise TfwrError(
                "internal_error",
                f"Transaction has an unknown file action: {action}",
                hint="Inspect the transaction manifest.",
                details={"name": name, "action": action},
            )
        return plans, conflicts

    def _mark_aborted(self, manifest: dict[str, Any], transaction_dir: Path) -> None:
        for entry in _manifest_entry_refs(manifest):
            entry["restore_status"] = "skipped"
        manifest["status"] = "aborted"
        manifest["closed_at"] = self._timestamp()
        self._commit_transaction(
            manifest,
            transaction_dir,
            owned=self._load_owned_files(),
        )

    def _require_game_stopped(self) -> None:
        try:
            self.bridge.get("/health")
        except TfwrError as exc:
            if exc.code == "game_not_running":
                return
            if exc.code in {"timeout", "bridge_timeout"}:
                raise TfwrError(
                    "game_running",
                    "GameRunTime is still responding; stop the game before restore --include-save.",
                    hint="Quit the game completely, then retry.",
                    details={"error_code": exc.code},
                ) from exc
            raise
        raise TfwrError(
            "game_running",
            "The game is still running; stop it before restore --include-save.",
            hint="Quit the game completely, then retry; save restoration is offline-only.",
        )

    def _snapshot_current_save(self, transaction_dir: Path, save_dir: Path) -> None:
        current = save_dir / "save.json"
        if not current.is_file():
            return
        _atomic_write_bytes(
            transaction_dir / "save" / "save.before-restore.json",
            _read_raw(current),
        )

    def _snapshot_save(self, transaction_dir: Path, save_dir: Path) -> str:
        source = save_dir / "save.json"
        if not source.is_file():
            raise TfwrError(
                "invalid_argument",
                f"save.json was not found in the save directory: {source}",
                hint="Open a save in the game, then retry backup --include-save.",
                details={"path": source.as_posix()},
            )
        _atomic_write_bytes(transaction_dir / "save" / "save.json", _read_raw(source))
        _write_json(
            transaction_dir / "save" / "source.json",
            {"schema_version": SCHEMA_VERSION, "save_dir": save_dir.as_posix()},
        )
        return "save/save.json"

    def _save_dir_from_origin(self, transaction_dir: Path) -> Path:
        origin = _read_json(transaction_dir / "save" / "source.json")
        raw = _optional_str(origin.get("save_dir")) if origin is not None else None
        if raw is None:
            raise TfwrError(
                "invalid_argument",
                "The transaction does not record the original save directory.",
                hint="The game is offline; create a new backup --include-save while "
                "the game is running.",
            )
        save_dir = Path(raw)
        if not save_dir.is_dir():
            raise TfwrError(
                "invalid_argument",
                f"Recorded save directory is not available: {save_dir}",
                hint="Check the save path; the game may have moved or been uninstalled.",
                details={"path": save_dir.as_posix()},
            )
        return save_dir

    # -- clean internals ----------------------------------------------

    def _clean(self, *, orphans: bool, dry_run: bool, limit: int) -> CleanResult:
        if orphans and not dry_run:
            active = self._find_active_transaction()
            if active is not None:
                raise TfwrError(
                    "transaction_open",
                    "Cannot remove orphan files while a transaction is active.",
                    hint="Run `tfwr restore` or `tfwr restore --force` first.",
                    details={
                        "transaction_id": active.transaction_id,
                        "status": active.status,
                    },
                )

        latest = self.latest_status()
        latest_id = _optional_str(latest.get("transaction_id")) if latest is not None else None
        records = self._transaction_records()
        closed = [
            (transaction_id, manifest)
            for transaction_id, manifest in records
            if manifest is not None and _optional_str(manifest.get("status")) in CLOSED_STATUSES
        ]
        closed.sort(key=lambda item: item[0], reverse=True)
        keep_ids = {transaction_id for transaction_id, _ in closed[:limit]}
        if latest_id is not None:
            keep_ids.add(latest_id)
        removed_transactions = sorted(
            transaction_id for transaction_id, _ in closed if transaction_id not in keep_ids
        )
        original_count = len(records)

        if not dry_run:
            for transaction_id in removed_transactions:
                shutil.rmtree(self.transactions_dir / transaction_id, ignore_errors=True)

        removed_orphans: list[str] = []
        if orphans:
            save_dir = self._save_dir(self._health_required())
            owned = self._load_owned_files()
            config_keys = {source.deploy_name.casefold() for source in self.config.files}
            orphan_names = [name for name in owned if name.casefold() not in config_keys]
            existing: list[tuple[str, Path, _DeployedFile]] = []
            for name in orphan_names:
                try:
                    validate_deploy_name(name)
                except TfwrError:
                    continue
                target = save_dir / name
                deployed = _read_deployed(target)
                if deployed is not None:
                    existing.append((name, target, deployed))
            removed_orphans = [name for name, _, _ in existing]

            if not dry_run:
                if existing:
                    transaction_id, transaction_path = self._create_transaction_path()
                    files: list[dict[str, Any]] = []
                    for name, target, deployed in existing:
                        relative = f"files/{name}"
                        _atomic_write_bytes(
                            transaction_path / relative,
                            deployed.raw,
                        )
                        files.append(
                            {
                                "name": name,
                                "action": "overwritten",
                                "source_path": target.as_posix(),
                                "source_md5": deployed.md5,
                                "before_md5": deployed.md5,
                                "after_md5": deployed.md5,
                                "before_backup": relative,
                                "restore_status": "none",
                            }
                        )
                    manifest = self._new_manifest(
                        transaction_id,
                        self._health_required(),
                        status="aborted",
                        files=files,
                        save_backup=None,
                    )
                    manifest["closed_at"] = self._timestamp()
                    _write_json(transaction_path / "manifest.json", manifest)
                    self._write_latest(manifest)
                    for _, target, _ in existing:
                        self._delete_target(target)

                removed_keys = {name.casefold() for name in orphan_names}
                owned = [name for name in owned if name.casefold() not in removed_keys]
                self._write_state(owned)

        if dry_run:
            kept = max(0, original_count - len(removed_transactions))
        else:
            kept = len(self._transaction_ids())
        return CleanResult(
            dry_run=dry_run,
            removed_transactions=tuple(removed_transactions),
            removed_orphans=tuple(removed_orphans),
            kept=kept,
        )

    # -- transaction helpers ------------------------------------------

    def _transaction_records(
        self,
    ) -> list[tuple[str, dict[str, Any] | None]]:
        records: list[tuple[str, dict[str, Any] | None]] = []
        for transaction_id in self._transaction_ids():
            manifest: dict[str, Any] | None
            try:
                manifest = _read_json(self.transactions_dir / transaction_id / "manifest.json")
            except TfwrError:
                manifest = None
            records.append((transaction_id, manifest))
        return records

    def _transaction_ids(self) -> list[str]:
        try:
            entries = list(self.transactions_dir.iterdir())
        except FileNotFoundError:
            return []
        except OSError as exc:
            raise TfwrError(
                "invalid_argument",
                f"Cannot list transaction directory: {self.transactions_dir}",
                hint="Check permissions for backup_dir.",
                details={"path": self.transactions_dir.as_posix()},
            ) from exc
        return sorted(
            entry.name
            for entry in entries
            if entry.is_dir() and _TRANSACTION_ID_PATTERN.fullmatch(entry.name)
        )

    def _find_active_transaction(self) -> _ActiveTransaction | None:
        latest = self.latest_status()
        latest_id: str | None = None
        if latest is not None:
            latest_id = _optional_str(latest.get("transaction_id"))
            if latest_id is not None and _optional_str(latest.get("status")) in ACTIVE_STATUSES:
                manifest = self.read_manifest(latest_id)
                if _optional_str(manifest.get("status")) in ACTIVE_STATUSES:
                    return _ActiveTransaction(
                        transaction_id=latest_id,
                        directory=self.transactions_dir / latest_id,
                        manifest=manifest,
                    )
        for transaction_id in reversed(self._transaction_ids()):
            if transaction_id == latest_id:
                continue
            scanned = _read_json(self.transactions_dir / transaction_id / "manifest.json")
            if scanned is None:
                continue
            if _optional_str(scanned.get("status")) in ACTIVE_STATUSES:
                return _ActiveTransaction(
                    transaction_id=transaction_id,
                    directory=self.transactions_dir / transaction_id,
                    manifest=scanned,
                )
        return None

    def _new_manifest(
        self,
        transaction_id: str,
        health: Mapping[str, Any] | None,
        *,
        status: str,
        files: list[dict[str, Any]],
        save_backup: str | None,
    ) -> dict[str, Any]:
        now = self._timestamp()
        return {
            "schema_version": SCHEMA_VERSION,
            "transaction_id": transaction_id,
            "project_id": self.config.project_id,
            "config_path": self.config.path.as_posix(),
            "created_at": now,
            "closed_at": None,
            "status": status,
            "entry": self.config.entry,
            "game": self._game_info(health),
            "job_id": None,
            "files": files,
            "save_backup": save_backup,
        }

    def _commit_transaction(
        self,
        manifest: dict[str, Any],
        transaction_path: Path,
        *,
        owned: list[str],
    ) -> None:
        _write_json(transaction_path / "manifest.json", manifest)
        self._write_latest(manifest)
        self._write_state(owned)

    def _write_latest(self, manifest: Mapping[str, Any]) -> None:
        _write_json(
            self.project_dir / "latest.json",
            {
                "schema_version": SCHEMA_VERSION,
                "project_id": self.config.project_id,
                "config_path": self.config.path.as_posix(),
                "transaction_id": _optional_str(manifest.get("transaction_id")),
                "status": _optional_str(manifest.get("status")),
                "updated_at": self._timestamp(),
            },
        )

    def _write_state(self, owned: list[str]) -> None:
        normalized: dict[str, str] = {}
        for name in owned:
            normalized.setdefault(name.casefold(), name)
        _write_json(
            self.project_dir / "state.json",
            {
                "schema_version": SCHEMA_VERSION,
                "project_id": self.config.project_id,
                "config_path": self.config.path.as_posix(),
                "owned_files": [normalized[key] for key in sorted(normalized)],
                "updated_at": self._timestamp(),
            },
        )

    def _load_owned_files(self) -> list[str]:
        state = _read_json(self.project_dir / "state.json")
        if state is None:
            return []
        raw = state.get("owned_files")
        if not isinstance(raw, list):
            raise TfwrError(
                "internal_error",
                "state.json has an invalid owned_files field.",
                hint="Inspect or remove state.json in backup_dir.",
                details={"path": (self.project_dir / "state.json").as_posix()},
            )
        owned: list[str] = []
        seen: set[str] = set()
        for item in raw:
            if not isinstance(item, str) or not item:
                continue
            key = item.casefold()
            if key in seen:
                continue
            seen.add(key)
            owned.append(item)
        return sorted(owned, key=str.casefold)

    def _owned_keys(self) -> set[str]:
        return {name.casefold() for name in self._load_owned_files()}

    @staticmethod
    def _add_owned(owned: list[str], name: str) -> list[str]:
        if any(item.casefold() == name.casefold() for item in owned):
            return owned
        return [*owned, name]

    def _transaction_data(self, manifest: Mapping[str, Any]) -> TransactionData:
        return TransactionData(
            transaction_id=_optional_str(manifest.get("transaction_id")) or "",
            status=_optional_str(manifest.get("status")) or "prepared",
            entry=_optional_str(manifest.get("entry")) or self.config.entry,
            files=tuple(
                TransactionFile.from_manifest(entry) for entry in _manifest_files(dict(manifest))
            ),
            save_backup=_optional_str(manifest.get("save_backup")),
        )

    # -- filesystem helpers -------------------------------------------

    def _read_source(self, source: SourceFile) -> str:
        try:
            size = source.path.stat().st_size
        except OSError as exc:
            raise TfwrError(
                "invalid_argument",
                f"Cannot read project file: {source.path}",
                hint="Check that the file exists and is readable.",
                details={"path": source.path.as_posix()},
            ) from exc
        if size > MAX_FILE_BYTES:
            raise TfwrError(
                "file_too_large",
                f"Project file exceeds the 1 MB limit: {source.deploy_name}",
                hint="Reduce the file size before deploying it.",
                details={
                    "name": source.deploy_name,
                    "size": size,
                    "limit": MAX_FILE_BYTES,
                },
            )
        return read_source_text(source.path)

    def _health_required(self) -> dict[str, Any]:
        if self._health_cache is not None:
            return self._health_cache
        response = self.bridge.get("/health")
        if not isinstance(response.data, Mapping):
            raise TfwrError(
                "internal_error",
                "GameRunTime /health returned invalid data.",
                hint="Update GameRunTime and run `tfwr doctor`.",
            )
        health = {str(key): value for key, value in response.data.items()}
        self._health_cache = health
        return health

    def _save_dir(self, health: Mapping[str, Any]) -> Path:
        raw = health.get("save_dir")
        if not isinstance(raw, str) or not raw.strip():
            raise TfwrError(
                "game_not_ready",
                "GameRunTime did not report a save directory.",
                hint="Open a save in the game, then retry.",
            )
        save_dir = Path(raw)
        if not save_dir.is_dir():
            raise TfwrError(
                "game_not_ready",
                f"Save directory is not available: {save_dir}",
                hint="Open a save in the game, then retry; check `tfwr doctor`.",
                details={"path": save_dir.as_posix()},
            )
        return save_dir

    @staticmethod
    def _game_info(health: Mapping[str, Any] | None) -> dict[str, Any]:
        if health is None:
            return {"build": None, "plugin_version": None}
        build = health.get("game_build")
        plugin = health.get("plugin_version")
        return {
            "build": build if isinstance(build, str) and build else None,
            "plugin_version": plugin if isinstance(plugin, str) and plugin else None,
        }

    def _refresh(self) -> tuple[WarningInfo, ...]:
        try:
            response = self.bridge.post("/refresh")
        except TfwrError as exc:
            return (
                WarningInfo(
                    code="refresh_failed",
                    message=f"POST /refresh failed ({exc.code}): {exc.message}",
                    details={"error_code": exc.code},
                ),
            )
        return response.warnings

    def _delete_target(self, path: Path) -> None:
        try:
            path.unlink()
        except FileNotFoundError:
            return
        except OSError as exc:
            raise TfwrError(
                "invalid_argument",
                f"Cannot delete deployed file: {path}",
                hint="Stop the game and check permissions in the save directory.",
                details={"path": path.as_posix()},
            ) from exc

    # -- transaction ids and time -------------------------------------

    def _timestamp(self) -> str:
        moment = self._clock()
        if moment.tzinfo is None:
            moment = moment.astimezone()
        return moment.isoformat(timespec="seconds")

    def _create_transaction_path(self) -> tuple[str, Path]:
        self._ensure_project_dir()
        for _ in range(10):
            stamp = self._clock()
            if stamp.tzinfo is None:
                stamp = stamp.astimezone()
            transaction_id = f"{stamp.strftime('%Y%m%dT%H%M%S')}-{self._token()}"
            path = self.transactions_dir / transaction_id
            try:
                path.mkdir(parents=True, exist_ok=False)
            except FileExistsError:
                continue
            except OSError as exc:
                raise TfwrError(
                    "backup_dir_missing",
                    f"Cannot create transaction directory: {path}",
                    hint="Check permissions for backup_dir.",
                    details={"path": path.as_posix()},
                ) from exc
            return transaction_id, path
        raise TfwrError(
            "internal_error",
            "Could not allocate a unique transaction id.",
            hint="Retry, or inspect the transactions directory.",
        )

    def _token(self) -> str:
        value = self._token_factory().strip().lower()
        if not _TOKEN_PATTERN.fullmatch(value):
            raise TfwrError(
                "internal_error",
                "Transaction token generator returned an invalid value.",
                hint="This is an internal CLI error; report it.",
            )
        return value

    def _transaction_open_error(self, active: _ActiveTransaction) -> TfwrError:
        return TfwrError(
            "transaction_open",
            f"Transaction {active.transaction_id} is still {active.status}.",
            hint=(
                "Run `tfwr stop` or `tfwr restore` first; use `tfwr restore --force` "
                "to abandon it without restoring."
            ),
            details={
                "transaction_id": active.transaction_id,
                "status": active.status,
            },
        )

    # -- project directory and lock -----------------------------------

    def _ensure_project_dir(self) -> None:
        if not self._backup_root.is_dir():
            raise TfwrError(
                "backup_dir_missing",
                f"backup_dir does not exist: {self._backup_root}",
                hint="Create the backup directory; the CLI does not create its root.",
                details={"path": self._backup_root.as_posix()},
            )
        try:
            self.transactions_dir.mkdir(parents=True, exist_ok=True)
        except OSError as exc:
            raise TfwrError(
                "backup_dir_missing",
                f"Cannot create project backup directory: {self.project_dir}",
                hint="Check permissions for backup_dir.",
                details={"path": self.project_dir.as_posix()},
            ) from exc

    @contextmanager
    def _project_lock(self) -> Iterator[None]:
        """Serialize write operations; reentrant within one process."""
        self._ensure_project_dir()
        key = _lock_key(self.project_dir)
        acquired_file_lock = False
        with _HELD_LOCK_GUARD:
            held = _HELD_LOCKS.get(key)
            if held is not None:
                held.depth += 1
            else:
                self._acquire_file_lock()
                _HELD_LOCKS[key] = _HeldLock()
                acquired_file_lock = True
        try:
            yield
        finally:
            release = False
            with _HELD_LOCK_GUARD:
                held = _HELD_LOCKS.get(key)
                if held is not None:
                    held.depth -= 1
                    if held.depth <= 0:
                        del _HELD_LOCKS[key]
                        release = acquired_file_lock
            if release:
                self._release_file_lock()

    def _acquire_file_lock(self) -> None:
        lock_path = self.project_dir / ".lock"
        for _ in range(_LOCK_ATTEMPTS):
            try:
                descriptor = os.open(
                    lock_path,
                    os.O_CREAT | os.O_EXCL | os.O_WRONLY,
                    0o600,
                )
            except FileExistsError:
                holder = self._inspect_lock(lock_path)
                if holder is None:
                    continue
                raise TfwrError(
                    "transaction_open",
                    f"Another tfwr process is using this project (pid {holder}).",
                    hint=(
                        "Wait for it to finish. If that process is gone, delete "
                        f"{lock_path} and retry."
                    ),
                    details={"pid": holder, "lock": lock_path.as_posix()},
                ) from None
            except OSError as exc:
                raise TfwrError(
                    "invalid_argument",
                    f"Cannot create project lock: {lock_path}",
                    hint="Check permissions for backup_dir.",
                    details={"path": lock_path.as_posix()},
                ) from exc

            payload = {"pid": os.getpid(), "created_at": self._timestamp()}
            try:
                with os.fdopen(descriptor, "w", encoding="utf-8", newline="\n") as handle:
                    json.dump(payload, handle, ensure_ascii=False, indent=2)
                    handle.write("\n")
                    handle.flush()
                    os.fsync(handle.fileno())
            except OSError as exc:
                try:
                    os.close(descriptor)
                except OSError:
                    pass
                try:
                    lock_path.unlink()
                except OSError:
                    pass
                raise TfwrError(
                    "invalid_argument",
                    f"Cannot write project lock: {lock_path}",
                    hint="Check permissions for backup_dir.",
                    details={"path": lock_path.as_posix()},
                ) from exc
            return
        raise TfwrError(
            "transaction_open",
            "Could not acquire the project lock.",
            hint=f"Inspect or remove {lock_path} if no tfwr process is running.",
            details={"path": lock_path.as_posix()},
        )

    def _inspect_lock(self, lock_path: Path) -> int | None:
        """Return the live holder pid, or ``None`` after removing a stale lock."""
        try:
            raw = lock_path.read_text(encoding="utf-8-sig")
        except FileNotFoundError:
            return None
        except OSError as exc:
            raise TfwrError(
                "invalid_argument",
                f"Cannot read project lock: {lock_path}",
                hint="Check permissions for backup_dir.",
                details={"path": lock_path.as_posix()},
            ) from exc
        try:
            payload: object = json.loads(raw)
        except ValueError:
            payload = None
        pid = _int_or_none(payload.get("pid")) if isinstance(payload, Mapping) else None
        if pid is not None:
            if pid == os.getpid():
                return None if self._remove_lock(lock_path) else pid
            if _pid_alive(pid):
                return pid
            return None if self._remove_lock(lock_path) else pid

        try:
            age = time.time() - lock_path.stat().st_mtime
        except FileNotFoundError:
            return None
        except OSError:
            return -1
        if age < _STALE_UNREADABLE_LOCK_SECONDS:
            return -1
        return None if self._remove_lock(lock_path) else -1

    @staticmethod
    def _remove_lock(lock_path: Path) -> bool:
        try:
            lock_path.unlink()
        except FileNotFoundError:
            return True
        except OSError:
            return False
        return True

    def _release_file_lock(self) -> None:
        try:
            (self.project_dir / ".lock").unlink()
        except FileNotFoundError:
            pass
        except OSError:
            pass


def _manifest_files(manifest: Mapping[str, Any] | None) -> list[dict[str, Any]]:
    if manifest is None:
        return []
    raw = manifest.get("files")
    if not isinstance(raw, list):
        return []
    return [
        {str(key): value for key, value in entry.items()}
        for entry in raw
        if isinstance(entry, Mapping)
    ]


def _manifest_entry_refs(manifest: Mapping[str, Any]) -> list[dict[str, Any]]:
    """Return the manifest's file entries without copying them."""
    raw = manifest.get("files")
    if not isinstance(raw, list):
        return []
    return [entry for entry in raw if isinstance(entry, dict)]
