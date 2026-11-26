"""``tfwr`` command-line entry point."""

from __future__ import annotations

import argparse
import logging
import os
import sys
import time
from collections.abc import Mapping, Sequence
from pathlib import Path
from typing import Any, NoReturn

import httpx

from . import __version__
from .commands import (
    Region,
    command_backup,
    command_clean,
    command_deploy,
    command_docs_api,
    command_docs_read,
    command_docs_search,
    command_doctor,
    command_files_list,
    command_files_read,
    command_grid,
    command_hint,
    command_jobs,
    command_output,
    command_pause,
    command_progress,
    command_rate,
    command_refresh,
    command_restore,
    command_resume,
    command_rules,
    command_run,
    command_screenshot,
    command_simulate,
    command_speed,
    command_state,
    command_status,
    command_step,
    command_stop,
    command_unlock,
    command_validate,
    command_wait,
    parse_region,
)
from .context import CliContext, Settings
from .envelope import (
    CommandResult,
    WarningInfo,
    dedupe_warnings,
    failure_envelope,
    success_envelope,
)
from .errors import TfwrError
from .portfile import PingFunc, default_cache_dir

logger = logging.getLogger("tfwr")

_COMMAND_TOKENS = {
    "status",
    "doctor",
    "state",
    "grid",
    "progress",
    "rules",
    "files",
    "unlock",
    "backup",
    "deploy",
    "refresh",
    "restore",
    "clean",
    "docs",
    "hint",
    "run",
    "wait",
    "rate",
    "stop",
    "output",
    "jobs",
    "validate",
    "mcp",
    "pause",
    "resume",
    "step",
    "speed",
    "screenshot",
    "simulate",
}


class TfwrArgumentParser(argparse.ArgumentParser):
    """ArgumentParser that reports usage errors through ``TfwrError``."""

    def error(self, message: str) -> NoReturn:
        raise TfwrError(
            "invalid_argument",
            message,
            hint=f"Run '{self.prog} --help' for usage.",
        )


def _port_type(value: str) -> int:
    try:
        port = int(value)
    except ValueError as exc:
        raise argparse.ArgumentTypeError(f"invalid port: {value!r}") from exc
    if not 1 <= port <= 65535:
        raise argparse.ArgumentTypeError("port must be between 1 and 65535")
    return port


def _timeout_type(value: str) -> float:
    try:
        timeout = float(value)
    except ValueError as exc:
        raise argparse.ArgumentTypeError(f"invalid timeout: {value!r}") from exc
    if timeout <= 0:
        raise argparse.ArgumentTypeError("timeout must be greater than 0")
    return timeout


def _max_cells_type(value: str) -> int:
    try:
        max_cells = int(value)
    except ValueError as exc:
        raise argparse.ArgumentTypeError(f"invalid cell count: {value!r}") from exc
    if max_cells < 1:
        raise argparse.ArgumentTypeError("max cells must be at least 1")
    return max_cells


def _count_type(value: str) -> int:
    try:
        count = int(value)
    except ValueError as exc:
        raise argparse.ArgumentTypeError(f"invalid count: {value!r}") from exc
    if not 1 <= count <= 100:
        raise argparse.ArgumentTypeError("count must be between 1 and 100")
    return count


def _limit_type(value: str) -> int:
    try:
        limit = int(value)
    except ValueError as exc:
        raise argparse.ArgumentTypeError(f"invalid limit: {value!r}") from exc
    if limit < 1:
        raise argparse.ArgumentTypeError("limit must be at least 1")
    return limit


def _region_arg(value: str) -> Region:
    try:
        return parse_region(value)
    except TfwrError as exc:
        raise argparse.ArgumentTypeError(exc.message) from exc


def _add_global_options(parser: argparse.ArgumentParser) -> None:
    parser.add_argument(
        "--config",
        metavar="PATH",
        default=argparse.SUPPRESS,
        help="project config (default: ./config.json)",
    )
    parser.add_argument(
        "--json",
        action="store_true",
        default=argparse.SUPPRESS,
        help="emit the stable JSON envelope",
    )
    parser.add_argument(
        "--url",
        metavar="URL",
        default=argparse.SUPPRESS,
        help="GameRunTime base URL (default: auto-discovery)",
    )
    parser.add_argument(
        "--port",
        type=_port_type,
        metavar="PORT",
        default=argparse.SUPPRESS,
        help="GameRunTime port (default: auto-discovery)",
    )
    parser.add_argument(
        "--request-timeout",
        type=_timeout_type,
        metavar="SECONDS",
        default=argparse.SUPPRESS,
        help="HTTP request timeout (default: 5)",
    )
    parser.add_argument(
        "--token",
        metavar="TOKEN",
        default=argparse.SUPPRESS,
        help="GameRunTime token (default: TFWR_TOKEN)",
    )
    parser.add_argument(
        "--lang",
        metavar="LANG",
        default=argparse.SUPPRESS,
        help="documentation language (default: TFWR_LANG / game language)",
    )
    parser.add_argument(
        "--cache-dir",
        metavar="PATH",
        default=argparse.SUPPRESS,
        help="cache directory (default: %%LOCALAPPDATA%%\\tfwr)",
    )
    parser.add_argument(
        "--verbose",
        action="store_true",
        default=argparse.SUPPRESS,
        help="write diagnostic logs to stderr",
    )
    parser.add_argument(
        "--quiet",
        action="store_true",
        default=argparse.SUPPRESS,
        help="suppress human-readable output",
    )
    parser.add_argument(
        "--no-color",
        action="store_true",
        default=argparse.SUPPRESS,
        help="disable color (the current output is always plain text)",
    )
    parser.add_argument(
        "--version",
        action="version",
        version=f"tfwr {__version__}",
        help="show the CLI version and exit",
    )


def build_parser() -> argparse.ArgumentParser:
    """Build the full argparse tree."""
    global_options = TfwrArgumentParser(add_help=False)
    _add_global_options(global_options)

    parser = TfwrArgumentParser(
        prog="tfwr",
        description="Read The Farmer Was Replaced state through the GameRunTime bridge.",
        parents=[global_options],
    )
    subparsers = parser.add_subparsers(
        dest="command",
        metavar="COMMAND",
        required=True,
    )

    subparsers.add_parser(
        "status",
        parents=[global_options],
        help="show whether the game and GameRunTime are online",
    )
    doctor = subparsers.add_parser(
        "doctor",
        parents=[global_options],
        help="run offline and online installation checks",
    )
    doctor.add_argument(
        "--installation-only",
        action="store_true",
        help="check installed files without contacting the game",
    )
    subparsers.add_parser(
        "state",
        parents=[global_options],
        help="read a state snapshot",
    )

    grid = subparsers.add_parser(
        "grid",
        parents=[global_options],
        help="read the farm grid as ASCII or JSON",
    )
    grid.add_argument(
        "--region",
        type=_region_arg,
        metavar="X,Y,W,H",
        default=None,
        help="crop the grid to a rectangle",
    )
    grid.add_argument(
        "--summary",
        action="store_true",
        help="return entity/ground counts instead of cells",
    )
    grid.add_argument(
        "--max-cells",
        type=_max_cells_type,
        metavar="N",
        default=4096,
        help="maximum returned cells (default: 4096, hard limit: 16384)",
    )
    grid.add_argument(
        "--z",
        type=int,
        metavar="Z",
        default=0,
        help="surface layer; only 0 is supported",
    )

    progress = subparsers.add_parser(
        "progress",
        parents=[global_options],
        help="show the technology tree and costs",
    )
    progress.add_argument(
        "--include-locked",
        action="store_true",
        help="include locked unlocks",
    )

    rules = subparsers.add_parser(
        "rules",
        parents=[global_options],
        help="show game rule data",
    )
    rules.add_argument(
        "--section",
        choices=("items", "entities", "grounds", "unlocks", "functions", "all"),
        default="all",
        help="rules section to request (default: all)",
    )
    rules.add_argument(
        "--include-locked",
        action="store_true",
        help="include locked rules",
    )
    rules.add_argument(
        "--include-dlc",
        action="store_true",
        help="include DLC rules",
    )

    files = subparsers.add_parser(
        "files",
        parents=[global_options],
        help="inspect save code files",
    )
    files_subparsers = files.add_subparsers(
        dest="files_command",
        metavar="ACTION",
        required=True,
    )
    files_subparsers.add_parser(
        "list",
        parents=[global_options],
        help="list deployed code files",
    )
    files_read = files_subparsers.add_parser(
        "read",
        parents=[global_options],
        help="read a project, deployed, or live code file",
    )
    files_read.add_argument("name", metavar="NAME", help="top-level .py file name")
    files_source = files_read.add_mutually_exclusive_group()
    files_source.add_argument(
        "--deployed",
        action="store_true",
        help="read the file currently in the save directory",
    )
    files_source.add_argument(
        "--live",
        action="store_true",
        help="read the window's in-memory version from GameRunTime",
    )

    unlock = subparsers.add_parser(
        "unlock",
        parents=[global_options],
        help="buy unlock levels through the game",
    )
    unlock.add_argument("name", metavar="NAME", help="internal id or current-language name")
    unlock.add_argument(
        "--count",
        type=_count_type,
        metavar="N",
        default=1,
        help="maximum levels to buy (1-100, default: 1)",
    )
    unlock.add_argument(
        "--dry-run",
        action="store_true",
        help="report cost and affordability without buying",
    )

    backup = subparsers.add_parser(
        "backup",
        parents=[global_options],
        help="create a prepared transaction snapshot",
    )
    backup.add_argument(
        "--include-save",
        action="store_true",
        help="also snapshot save.json",
    )

    deploy = subparsers.add_parser(
        "deploy",
        parents=[global_options],
        help="deploy project files to the active save",
    )
    deploy.add_argument("--dry-run", action="store_true", help="show the plan without writing")
    deploy.add_argument(
        "--overwrite",
        action="store_true",
        help="allow the first overwrite of a file outside this project",
    )

    subparsers.add_parser(
        "refresh",
        parents=[global_options],
        help="refresh code windows from the save directory",
    )

    restore = subparsers.add_parser(
        "restore",
        parents=[global_options],
        help="restore the active transaction",
    )
    restore.add_argument(
        "--force",
        action="store_true",
        help="discard the transaction without restoring",
    )
    restore.add_argument(
        "--include-save",
        action="store_true",
        help="also restore save.json (requires the game to be stopped)",
    )

    clean = subparsers.add_parser(
        "clean",
        parents=[global_options],
        help="remove old transactions and optional orphaned files",
    )
    clean.add_argument(
        "--orphans",
        action="store_true",
        help="remove files owned by a removed project",
    )
    clean.add_argument("--dry-run", action="store_true", help="show what would be removed")
    clean.add_argument("--keep", type=int, metavar="N", default=None, help="transactions to keep")

    docs = subparsers.add_parser(
        "docs",
        parents=[global_options],
        help="search, read, or inspect the official game documentation",
    )
    docs_subparsers = docs.add_subparsers(
        dest="docs_command",
        metavar="ACTION",
        required=True,
    )
    docs_search = docs_subparsers.add_parser(
        "search",
        parents=[global_options],
        help="search official documentation",
    )
    docs_search.add_argument("query", metavar="QUERY")
    docs_search.add_argument("--limit", type=_limit_type, default=5, metavar="N")
    docs_read = docs_subparsers.add_parser(
        "read",
        parents=[global_options],
        help="read one official documentation page",
    )
    docs_read.add_argument("id", metavar="ID")
    docs_read.add_argument("--spoilers", action="store_true")
    docs_read.add_argument("--include-locked", action="store_true")
    docs_api = docs_subparsers.add_parser(
        "api",
        parents=[global_options],
        help="show one built-in function and its documentation",
    )
    docs_api.add_argument("function", metavar="FUNCTION")

    hint = subparsers.add_parser(
        "hint",
        parents=[global_options],
        help="suggest next unlocks or documentation",
    )
    hint.add_argument("--topic", metavar="TEXT")
    hint.add_argument("--error", metavar="TEXT")
    hint.add_argument("--limit", type=_limit_type, default=3, metavar="N")

    run = subparsers.add_parser(
        "run",
        parents=[global_options],
        help="backup, deploy, refresh and run the project entry",
    )
    run.add_argument("--no-deploy", action="store_true", help="run the already deployed entry")
    run.add_argument("--replace", action="store_true", help="stop and restore before running")
    run.add_argument(
        "--wait",
        type=_timeout_type,
        default=None,
        metavar="SECONDS",
        help="maximum seconds to wait for a result; default 2",
    )
    run.add_argument(
        "--until-done",
        action="store_true",
        help="block until the job completes, fails, pauses, or stops",
    )
    run.add_argument(
        "--max-wait",
        type=_timeout_type,
        default=None,
        metavar="SECONDS",
        help="CLI wait cap with --until-done; does not stop the job",
    )
    run.add_argument(
        "--timeout",
        type=_timeout_type,
        default=None,
        metavar="SECONDS",
        help="execution budget in real seconds; the job is stopped at the deadline",
    )
    run.add_argument(
        "--game-time",
        type=_timeout_type,
        default=None,
        metavar="SECONDS",
        help="execution budget in game seconds; the job is stopped at the deadline",
    )
    run.add_argument("--speed", type=float, default=None, metavar="VALUE")
    run.add_argument("--stop-on-error", action="store_true")
    run.add_argument("--tail", type=_limit_type, default=100, metavar="N")
    run.add_argument(
        "--fail-on",
        choices=("none", "error", "timeout", "any"),
        default="none",
        help="return a non-zero exit code for job errors or execution-budget stops",
    )

    wait = subparsers.add_parser(
        "wait",
        parents=[global_options],
        help="block until a job completes, fails, pauses, or stops",
    )
    wait.add_argument("job", nargs="?", metavar="ID")
    wait.add_argument("--job", dest="job_option", metavar="ID")
    wait.add_argument(
        "--max-wait",
        type=_timeout_type,
        default=None,
        metavar="SECONDS",
        help="maximum seconds to wait; default is unlimited",
    )
    wait.add_argument("--tail", type=_limit_type, default=100, metavar="N")
    wait.add_argument(
        "--fail-on",
        choices=("none", "error", "timeout", "any"),
        default="none",
        help="return a non-zero exit code for job errors or execution-budget stops",
    )

    rate = subparsers.add_parser(
        "rate",
        parents=[global_options],
        help="observe net inventory rates over a window",
    )
    rate.add_argument("--window", type=_timeout_type, default=60.0, metavar="SECONDS")
    rate.add_argument("--clock", choices=("game", "wall"), default="game")
    rate.add_argument("--interval", type=_timeout_type, default=1.0, metavar="SECONDS")
    rate.add_argument("--items", metavar="ID[,ID]")
    rate.add_argument("--include-unchanged", action="store_true")
    rate.add_argument(
        "--stall-timeout",
        type=_timeout_type,
        default=10.0,
        metavar="SECONDS",
        help="return a partial observation when game time stops advancing",
    )

    stop = subparsers.add_parser(
        "stop",
        parents=[global_options],
        help="stop the current execution",
    )
    stop.add_argument("--keep", action="store_true", help="keep the deployed files")

    output = subparsers.add_parser(
        "output",
        parents=[global_options],
        help="read job output",
    )
    output.add_argument("--job", metavar="ID")
    output.add_argument("--since", type=int, default=0, metavar="N")
    output.add_argument("--follow", action="store_true")

    subparsers.add_parser(
        "jobs",
        parents=[global_options],
        help="list recent jobs",
    )

    validate = subparsers.add_parser(
        "validate",
        parents=[global_options],
        help="validate project code with the game parser",
    )
    validate_group = validate.add_mutually_exclusive_group()
    validate_group.add_argument("--all", action="store_true", dest="all_files")
    validate_group.add_argument("--file", metavar="NAME")

    subparsers.add_parser("pause", parents=[global_options], help="pause the current execution")
    subparsers.add_parser("resume", parents=[global_options], help="resume the current execution")
    step = subparsers.add_parser(
        "step", parents=[global_options], help="advance one execution step"
    )
    step.add_argument("--count", type=_limit_type, default=1, metavar="N")
    speed = subparsers.add_parser("speed", parents=[global_options], help="set execution speed")
    speed.add_argument("value", type=float, metavar="VALUE")
    screenshot = subparsers.add_parser(
        "screenshot", parents=[global_options], help="capture the game window"
    )
    screenshot.add_argument("--out", metavar="PATH")
    screenshot.add_argument("--base64", action="store_true")
    subparsers.add_parser(
        "simulate", parents=[global_options], help="run a fixed-condition simulation (v1.1)"
    )

    subparsers.add_parser(
        "mcp",
        parents=[global_options],
        help="run the MCP stdio adapter",
    )

    return parser


def _env_value(environ: Mapping[str, str], key: str) -> str | None:
    value = environ.get(key)
    return value if value is not None and value.strip() else None


def _settings_from_namespace(
    namespace: argparse.Namespace,
    environ: Mapping[str, str],
) -> Settings:
    verbose = bool(getattr(namespace, "verbose", False))
    quiet = bool(getattr(namespace, "quiet", False))
    if verbose and quiet:
        raise TfwrError("invalid_argument", "--verbose and --quiet are mutually exclusive.")
    raw_cache_dir = getattr(namespace, "cache_dir", None)
    cache_dir = (
        Path(raw_cache_dir).expanduser()
        if isinstance(raw_cache_dir, str) and raw_cache_dir
        else default_cache_dir(environ)
    )
    raw_token = getattr(namespace, "token", None)
    if isinstance(raw_token, str):
        token = raw_token or None
    else:
        token = _env_value(environ, "TFWR_TOKEN")
    raw_lang = getattr(namespace, "lang", None)
    if isinstance(raw_lang, str):
        lang = raw_lang or None
    else:
        lang = _env_value(environ, "TFWR_LANG")
    raw_config = getattr(namespace, "config", "config.json")
    config_path = Path(raw_config).expanduser() if raw_config else Path("config.json")
    raw_url = getattr(namespace, "url", None)
    return Settings(
        config_path=config_path,
        json_output=bool(getattr(namespace, "json", False)),
        url=raw_url if isinstance(raw_url, str) else None,
        port=getattr(namespace, "port", None),
        request_timeout=float(getattr(namespace, "request_timeout", 5.0)),
        token=token,
        lang=lang,
        cache_dir=cache_dir,
        verbose=verbose,
        quiet=quiet,
        no_color=bool(getattr(namespace, "no_color", False)),
    )


def _command_name(namespace: argparse.Namespace) -> str:
    command = str(namespace.command)
    if command == "files":
        return f"files {namespace.files_command}"
    return command


def _guess_command(argv: Sequence[str]) -> str:
    for token in argv:
        if token in _COMMAND_TOKENS:
            return token
    return "unknown"


def _dispatch(namespace: argparse.Namespace, ctx: CliContext) -> CommandResult:
    command = str(namespace.command)
    if command == "status":
        return command_status(ctx)
    if command == "doctor":
        return command_doctor(ctx, installation_only=bool(namespace.installation_only))
    if command == "state":
        return command_state(ctx)
    if command == "grid":
        return command_grid(
            ctx,
            region=namespace.region,
            summary=bool(namespace.summary),
            max_cells=int(namespace.max_cells),
            z=int(namespace.z),
        )
    if command == "progress":
        return command_progress(ctx, include_locked=bool(namespace.include_locked))
    if command == "rules":
        return command_rules(
            ctx,
            section=str(namespace.section),
            include_locked=bool(namespace.include_locked),
            include_dlc=bool(namespace.include_dlc),
        )
    if command == "files":
        if namespace.files_command == "list":
            return command_files_list(ctx)
        if namespace.files_command == "read":
            return command_files_read(
                ctx,
                str(namespace.name),
                deployed=bool(namespace.deployed),
                live=bool(namespace.live),
            )
    if command == "unlock":
        return command_unlock(
            ctx,
            str(namespace.name),
            count=int(namespace.count),
            dry_run=bool(namespace.dry_run),
        )
    if command == "backup":
        return command_backup(ctx, include_save=bool(namespace.include_save))
    if command == "deploy":
        return command_deploy(
            ctx,
            dry_run=bool(namespace.dry_run),
            overwrite=bool(namespace.overwrite),
        )
    if command == "refresh":
        return command_refresh(ctx)
    if command == "restore":
        return command_restore(
            ctx,
            force=bool(namespace.force),
            include_save=bool(namespace.include_save),
        )
    if command == "clean":
        return command_clean(
            ctx,
            orphans=bool(namespace.orphans),
            dry_run=bool(namespace.dry_run),
            keep=namespace.keep,
        )
    if command == "docs":
        if namespace.docs_command == "search":
            return command_docs_search(ctx, str(namespace.query), limit=int(namespace.limit))
        if namespace.docs_command == "read":
            return command_docs_read(
                ctx,
                str(namespace.id),
                spoilers=bool(namespace.spoilers),
                include_locked=bool(namespace.include_locked),
            )
        if namespace.docs_command == "api":
            return command_docs_api(ctx, str(namespace.function))
    if command == "hint":
        return command_hint(
            ctx,
            topic=namespace.topic,
            error=namespace.error,
            limit=int(namespace.limit),
        )
    if command == "run":
        return command_run(
            ctx,
            no_deploy=bool(namespace.no_deploy),
            replace=bool(namespace.replace),
            wait_seconds=namespace.wait,
            timeout=namespace.timeout,
            speed=namespace.speed,
            stop_on_error=bool(namespace.stop_on_error),
            until_done=bool(namespace.until_done),
            max_wait=namespace.max_wait,
            game_time=namespace.game_time,
            tail=int(namespace.tail),
            fail_on=str(namespace.fail_on),
        )
    if command == "wait":
        if namespace.job and namespace.job_option:
            raise TfwrError("invalid_argument", "Provide JOB or --job, not both.")
        return command_wait(
            ctx,
            job=namespace.job or namespace.job_option,
            max_wait=namespace.max_wait,
            tail=int(namespace.tail),
            fail_on=str(namespace.fail_on),
        )
    if command == "rate":
        return command_rate(
            ctx,
            window=float(namespace.window),
            clock=str(namespace.clock),
            interval=float(namespace.interval),
            items=namespace.items,
            include_unchanged=bool(namespace.include_unchanged),
            stall_timeout=float(namespace.stall_timeout),
        )
    if command == "stop":
        return command_stop(ctx, keep=bool(namespace.keep))
    if command == "output":
        return command_output(
            ctx,
            job=namespace.job,
            since=int(namespace.since),
            follow=bool(namespace.follow),
        )
    if command == "jobs":
        return command_jobs(ctx)
    if command == "validate":
        return command_validate(
            ctx,
            file=namespace.file,
            all_files=bool(namespace.all_files),
        )
    if command == "pause":
        return command_pause(ctx)
    if command == "resume":
        return command_resume(ctx)
    if command == "step":
        return command_step(ctx, count=int(namespace.count))
    if command == "speed":
        return command_speed(ctx, value=float(namespace.value))
    if command == "screenshot":
        return command_screenshot(
            ctx,
            out=namespace.out,
            base64_data=bool(namespace.base64),
        )
    if command == "simulate":
        return command_simulate(ctx)
    raise TfwrError("invalid_argument", f"Unknown command: {command}")


def _configure_logging(settings: Settings) -> None:
    logger.setLevel(logging.DEBUG if settings.verbose else logging.WARNING)
    logger.propagate = False
    logger.handlers.clear()
    handler = logging.StreamHandler(sys.stderr)
    handler.setFormatter(logging.Formatter("tfwr: %(levelname)s: %(message)s"))
    logger.addHandler(handler)


def _elapsed_ms(started_at: float) -> int:
    return max(0, int((time.perf_counter() - started_at) * 1000))


def _meta(
    ctx: CliContext,
    *,
    started_at: float,
    extra: Mapping[str, Any] | None = None,
) -> dict[str, Any]:
    meta = ctx.meta_fields()
    meta["elapsed_ms"] = _elapsed_ms(started_at)
    if extra:
        meta.update(extra)
    return meta


def _print_error(error: TfwrError) -> None:
    print(f"error: {error.code}: {error.message}", file=sys.stderr)
    if error.hint:
        print(f"hint: {error.hint}", file=sys.stderr)


def _emit_failure(
    command: str,
    error: TfwrError,
    *,
    json_output: bool,
    warnings: Sequence[WarningInfo],
    meta: Mapping[str, Any],
    human: str = "",
    quiet: bool = False,
) -> int:
    if json_output:
        failure_envelope(command, error, warnings=warnings, meta=meta).write(sys.stdout)
    else:
        if human and not quiet:
            print(human)
        _print_error(error)
    return error.exit_code


def run(
    argv: Sequence[str] | None = None,
    *,
    environ: Mapping[str, str] | None = None,
    transport: httpx.BaseTransport | None = None,
    ping: PingFunc | None = None,
    port_file: Path | None = None,
) -> int:
    """Run one CLI invocation and return its exit code."""
    raw_args = list(sys.argv[1:] if argv is None else argv)
    started_at = time.perf_counter()
    json_requested = "--json" in raw_args
    parser = build_parser()
    try:
        namespace = parser.parse_args(raw_args)
    except SystemExit as exc:
        return int(exc.code) if isinstance(exc.code, int) else 0
    except TfwrError as exc:
        meta = {"cli_version": __version__, "elapsed_ms": _elapsed_ms(started_at)}
        return _emit_failure(
            _guess_command(raw_args),
            exc,
            json_output=json_requested,
            warnings=[],
            meta=meta,
        )

    command = _command_name(namespace)
    if command == "mcp":
        from .mcp import main as mcp_main

        return mcp_main()
    resolved_environ = os.environ if environ is None else environ
    try:
        settings = _settings_from_namespace(namespace, resolved_environ)
    except TfwrError as exc:
        meta = {"cli_version": __version__, "elapsed_ms": _elapsed_ms(started_at)}
        return _emit_failure(
            command,
            exc,
            json_output=bool(getattr(namespace, "json", False)),
            warnings=[],
            meta=meta,
            quiet=bool(getattr(namespace, "quiet", False)),
        )

    _configure_logging(settings)
    ctx = CliContext(
        settings,
        environ=environ,
        transport=transport,
        ping=ping,
        port_file=port_file,
    )
    try:
        result = _dispatch(namespace, ctx)
    except TfwrError as exc:
        return _emit_failure(
            command,
            exc,
            json_output=settings.json_output,
            warnings=ctx.all_warnings(),
            meta=_meta(ctx, started_at=started_at),
            quiet=settings.quiet,
        )
    except Exception as exc:
        logger.error("unexpected %s", type(exc).__name__)
        error = TfwrError(
            "internal_error",
            "Unexpected internal error.",
            hint="Re-run with --verbose, or report the command and error type.",
            details={"type": type(exc).__name__},
        )
        return _emit_failure(
            command,
            error,
            json_output=settings.json_output,
            warnings=ctx.all_warnings(),
            meta=_meta(ctx, started_at=started_at),
            quiet=settings.quiet,
        )

    warnings = dedupe_warnings([*ctx.all_warnings(), *result.warnings])
    meta = _meta(ctx, started_at=started_at, extra=result.meta)
    if result.error is not None:
        return _emit_failure(
            command,
            result.error,
            json_output=settings.json_output,
            warnings=warnings,
            meta=meta,
            human=result.human,
            quiet=settings.quiet,
        )

    if settings.json_output:
        success_envelope(
            command,
            result.data,
            warnings=warnings,
            meta=meta,
        ).write(sys.stdout)
    elif not settings.quiet and result.human:
        print(result.human)
    return 0


def main(argv: Sequence[str] | None = None) -> int:
    """Console-script entry point."""
    return run(argv)
