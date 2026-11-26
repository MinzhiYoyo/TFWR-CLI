"""Run, stop, output, jobs and validate commands."""

from __future__ import annotations

import json
import time
from collections.abc import Mapping
from pathlib import Path
from typing import Any

from ..context import CliContext
from ..envelope import CommandResult, WarningInfo
from ..errors import TfwrError
from ..transaction import TransactionManager
from .metrics import duration_seconds, inventory_rates, mapping, number

_POLL_INTERVAL_SECONDS = 0.5
_DEFAULT_WAIT_SECONDS = 2.0
_TIMEOUT_WAIT_GRACE_SECONDS = 10.0


def _manager(ctx: CliContext, bridge: Any) -> TransactionManager:
    config = ctx.project(required=True)
    if config is None:
        raise TfwrError("invalid_config", "A project config is required.")
    return TransactionManager(config, bridge)


def _job_id(response: Any) -> str:
    data = mapping(getattr(response, "data", None))
    job_id = data.get("job_id")
    if not isinstance(job_id, str) or not job_id:
        raise TfwrError("internal_error", "GameRunTime /run did not return a job_id.")
    return job_id


def _latest_job_id(bridge: Any) -> str:
    response = bridge.get("/jobs")
    data = mapping(response.data)
    jobs = data.get("jobs")
    if isinstance(jobs, list) and jobs:
        first = jobs[0]
        if isinstance(first, Mapping) and isinstance(first.get("id"), str):
            return str(first["id"])
    raise TfwrError("not_running", "There is no job to read.")


def _output_path(ctx: CliContext, job_id: str) -> Path:
    return ctx.settings.cache_dir / "output" / f"{job_id}.jsonl"


def _append_cache(ctx: CliContext, job_id: str, lines: list[Any]) -> None:
    if not lines:
        return
    path = _output_path(ctx, job_id)
    path.parent.mkdir(parents=True, exist_ok=True)
    with path.open("a", encoding="utf-8", newline="\n") as handle:
        for line in lines:
            if isinstance(line, Mapping):
                handle.write(json.dumps(dict(line), ensure_ascii=False) + "\n")


def _read_cache(ctx: CliContext, job_id: str) -> list[dict[str, Any]]:
    path = _output_path(ctx, job_id)
    if not path.is_file():
        return []
    result: list[dict[str, Any]] = []
    try:
        for text in path.read_text(encoding="utf-8").splitlines():
            value = json.loads(text)
            if isinstance(value, Mapping):
                result.append(dict(value))
    except (OSError, ValueError):
        return []
    return result


def _output_lines(data: Mapping[str, Any]) -> list[Any]:
    lines = data.get("lines")
    return list(lines) if isinstance(lines, list) else []


def _read_output(
    ctx: CliContext,
    bridge: Any,
    job_id: str,
    *,
    since: int,
    limit: int,
) -> dict[str, Any]:
    try:
        response = bridge.get(
            f"/jobs/{job_id}/output",
            params={"since": since, "limit": limit},
        )
        data = mapping(response.data)
    except TfwrError as exc:
        if exc.code != "invalid_argument":
            raise
        data = {}
    cached = _read_cache(ctx, job_id)
    if not data:
        lines = [line for line in cached if int(line.get("seq", 0)) > since]
        next_cursor = max((int(line.get("seq", 0)) for line in cached), default=since)
        data = {
            "job_id": job_id,
            "lines": lines,
            "next_cursor": next_cursor,
            "done": False,
            "truncated": False,
        }
    return data


def _job_data(bridge: Any, job_id: str) -> dict[str, Any]:
    try:
        response = bridge.get(f"/jobs/{job_id}")
    except TfwrError as exc:
        if exc.code == "invalid_argument":
            raise TfwrError("not_running", f"No job matches {job_id}.") from exc
        raise
    data = mapping(response.data)
    if not data:
        raise TfwrError("internal_error", f"GameRunTime returned no data for job {job_id}.")
    return data


def _capture_state(bridge: Any) -> dict[str, Any] | None:
    try:
        response = bridge.get("/state")
    except TfwrError:
        return None
    data = mapping(response.data)
    return data or None


def _drain_output(
    ctx: CliContext,
    bridge: Any,
    job_id: str,
    cursor: int,
    *,
    limit: int = 1000,
) -> tuple[int, bool, list[Any]]:
    data = _read_output(ctx, bridge, job_id, since=cursor, limit=limit)
    lines = _output_lines(data)
    _append_cache(ctx, job_id, lines)
    next_cursor = data.get("next_cursor")
    if isinstance(next_cursor, int) and not isinstance(next_cursor, bool):
        cursor = max(cursor, next_cursor)
    return cursor, bool(data.get("truncated")), lines


def _tail_lines(ctx: CliContext, bridge: Any, job_id: str, cursor: int, tail: int) -> list[Any]:
    cached = _read_cache(ctx, job_id)
    if cached:
        return cached[-tail:] if tail > 0 else cached
    data = _read_output(
        ctx,
        bridge,
        job_id,
        since=max(0, cursor - tail),
        limit=max(1, tail),
    )
    return _output_lines(data)


def _wait_job(
    ctx: CliContext,
    bridge: Any,
    job_id: str,
    *,
    max_wait: float | None,
    tail: int = 100,
) -> dict[str, Any]:
    """Poll a job until it stops progressing or the optional wait cap is hit.

    ``max_wait=None`` means wait indefinitely. This is what the user asked for:
    no execution budget is added by the CLI; the caller must opt into a bound.
    """

    started = time.monotonic()
    deadline = started + max_wait if max_wait is not None else None
    cursor = 0
    output_truncated = False
    wait_timed_out = False
    job: dict[str, Any] = {}

    while True:
        job = _job_data(bridge, job_id)
        cursor, drained_truncated, _ = _drain_output(ctx, bridge, job_id, cursor)
        output_truncated = output_truncated or drained_truncated

        state = str(job.get("state") or "")
        if state in {"completed", "failed", "stopped", "paused"}:
            break
        if deadline is not None and time.monotonic() >= deadline:
            wait_timed_out = True
            break
        time.sleep(_POLL_INTERVAL_SECONDS)

    # Drain any output that arrived between the last status poll and the stop.
    for _ in range(20):
        new_cursor, drained_truncated, lines = _drain_output(ctx, bridge, job_id, cursor)
        output_truncated = output_truncated or drained_truncated
        if new_cursor == cursor and not lines:
            break
        cursor = new_cursor

    duration = duration_seconds(job.get("started_at"), job.get("ended_at"))
    if duration is None:
        duration = max(0.0, time.monotonic() - started)

    result = dict(job)
    result["job_id"] = job_id
    result["duration_s"] = duration
    result["output_tail"] = _tail_lines(ctx, bridge, job_id, cursor, tail)
    result["output_truncated"] = output_truncated
    result["wait_timed_out"] = wait_timed_out
    return result


def _outcome(job: Mapping[str, Any], wait_timed_out: bool) -> str:
    state = str(job.get("state") or "")
    if job.get("error") is not None and state in {"failed", "paused", "stopped"}:
        return "error"
    if state == "completed":
        return "completed"
    if state == "failed":
        return "error"
    if state == "paused":
        return "paused"
    if state == "stopped":
        reason = job.get("stop_reason")
        if reason in {"timeout", "game_timeout"}:
            return "timeout"
        configured = number(job.get("timeout_s")) or number(job.get("game_timeout_s"))
        duration = number(job.get("duration_s"))
        if configured is not None and duration is not None and duration + 1.0 >= configured:
            return "timeout"
        return "stopped"
    if wait_timed_out or state == "running":
        return "still_running"
    return "unknown"


def _build_run_report(
    job: dict[str, Any],
    baseline: dict[str, Any] | None,
    final: dict[str, Any] | None,
    *,
    wait_timed_out: bool,
) -> dict[str, Any]:
    report = dict(job)
    report["outcome"] = _outcome(report, wait_timed_out)
    report["wait_timed_out"] = wait_timed_out
    if report.get("stop_reason") is None and report["outcome"] == "timeout":
        report["stop_reason"] = "timeout"

    rates = inventory_rates(
        baseline,
        final,
        wall_seconds=number(report.get("duration_s")),
        partial=wait_timed_out,
    )
    report["inventory_delta"] = rates["inventory_delta"]
    report["rates"] = rates["rates"]
    report["game_duration_s"] = rates["game_seconds"]
    report["metrics_partial"] = rates["metrics_partial"]
    return report


def _fail_on(fail_on: str, report: Mapping[str, Any]) -> TfwrError | None:
    outcome = report.get("outcome")
    job_id = report.get("job_id")
    details = dict(report)
    if fail_on in {"error", "any"} and outcome == "error":
        return TfwrError(
            "job_failed",
            f"Job {job_id} ended with a runtime error.",
            hint="Inspect the returned job report and output tail.",
            details=details,
        )
    if fail_on in {"timeout", "any"} and outcome == "timeout":
        return TfwrError(
            "job_timeout",
            f"Job {job_id} was stopped by its execution budget.",
            hint="Inspect the returned job report and inventory rates.",
            details=details,
        )
    if fail_on in {"timeout", "any"} and report.get("wait_timed_out") is True:
        return TfwrError(
            "wait_timeout",
            f"Job {job_id} was still running when the CLI wait cap expired.",
            hint="Call `tfwr wait` again, or stop the job with `tfwr stop`.",
            details=details,
        )
    return None


def render_run(data: Mapping[str, Any]) -> str:
    lines = [
        f"job:   {data.get('job_id')}",
        f"state: {data.get('state')}",
    ]
    if data.get("entry") is not None:
        lines.append(f"entry: {data.get('entry')}")
    outcome = data.get("outcome")
    if outcome is not None:
        lines.append(f"outcome: {outcome}")
    stop_reason = data.get("stop_reason")
    if stop_reason is not None:
        lines.append(f"stop_reason: {stop_reason}")
    duration = data.get("duration_s")
    if isinstance(duration, int | float) and not isinstance(duration, bool):
        lines.append(f"duration: {float(duration):.3f}s")
    game_duration = data.get("game_duration_s")
    if isinstance(game_duration, int | float) and not isinstance(game_duration, bool):
        lines.append(f"game_duration: {float(game_duration):.3f}s")
    if data.get("wait_timed_out") is True:
        lines.append("wait: capped; the job is still running")
    if data.get("metrics_partial") is True:
        lines.append("metrics: partial")

    error = data.get("error")
    if isinstance(error, Mapping) and error.get("message"):
        lines.append(f"error: {error.get('message')}")
    for item in data.get("output_tail") or []:
        if isinstance(item, Mapping):
            lines.append(f"  [{item.get('level', '?')}] {item.get('text', '')}")

    rates = data.get("rates")
    if isinstance(rates, Mapping) and rates:
        lines.append("rates (net inventory):")
        for item_id in sorted(rates):
            entry = rates[item_id]
            if not isinstance(entry, Mapping):
                continue
            delta = entry.get("delta")
            per_game = entry.get("per_game_minute")
            per_real = entry.get("per_real_minute")
            game_text = "-" if per_game is None else f"{float(per_game):.2f}"
            real_text = "-" if per_real is None else f"{float(per_real):.2f}"
            lines.append(f"  {item_id}: {delta:+d}  {game_text}/game-min  {real_text}/real-min")
    return "\n".join(lines)


def render_jobs(data: Mapping[str, Any]) -> str:
    jobs = data.get("jobs")
    if not isinstance(jobs, list):
        return "jobs: 0"
    lines = [f"jobs: {len(jobs)}"]
    for item in jobs:
        if isinstance(item, Mapping):
            lines.append(
                f"  {item.get('id')}  {item.get('state')}  {item.get('file')}  "
                f"{item.get('started_at')}"
            )
    return "\n".join(lines)


def render_output(data: Mapping[str, Any]) -> str:
    lines = []
    for item in data.get("lines") or []:
        if isinstance(item, Mapping):
            lines.append(f"{item.get('seq')}: [{item.get('level')}] {item.get('text')}")
    return "\n".join(lines)


def render_validate(data: Mapping[str, Any]) -> str:
    files = data.get("files")
    if not isinstance(files, list):
        return "validate: no files"
    lines = []
    for item in files:
        if not isinstance(item, Mapping):
            continue
        state = "ok" if item.get("ok") else "error"
        lines.append(f"{state:<6} {item.get('name')}")
        for error in item.get("errors") or []:
            if isinstance(error, Mapping):
                position = ""
                if error.get("line") is not None:
                    position = f" ({error.get('line')}:{error.get('column')})"
                lines.append(f"  {error.get('message')}{position}")
    return "\n".join(lines)


def command_run(
    ctx: CliContext,
    *,
    no_deploy: bool,
    replace: bool,
    wait_seconds: float | None,
    timeout: float | None,
    speed: float | None,
    stop_on_error: bool,
    until_done: bool = False,
    max_wait: float | None = None,
    game_time: float | None = None,
    tail: int = 100,
    fail_on: str = "none",
) -> CommandResult:
    config = ctx.project(required=True)
    if config is None:
        raise TfwrError("invalid_config", "A project config is required.")
    if until_done and wait_seconds is not None:
        raise TfwrError(
            "invalid_argument",
            "--until-done and --wait cannot be used together.",
            hint="Use --max-wait to cap the CLI wait, or --timeout for an execution budget.",
        )
    if max_wait is not None and not until_done:
        raise TfwrError(
            "invalid_argument",
            "--max-wait requires --until-done.",
        )
    if fail_on != "none" and not until_done:
        raise TfwrError(
            "invalid_argument",
            "--fail-on requires --until-done.",
        )
    if game_time is not None and game_time <= 0.0:
        raise TfwrError("invalid_argument", "--game-time must be greater than 0.")
    if tail < 1:
        raise TfwrError("invalid_argument", "--tail must be at least 1.")

    warnings: list[WarningInfo] = []
    effective_wait = (
        None if until_done else (_DEFAULT_WAIT_SECONDS if wait_seconds is None else wait_seconds)
    )
    effective_max_wait = max_wait
    if until_done and effective_max_wait is None and timeout is not None:
        effective_max_wait = timeout + _TIMEOUT_WAIT_GRACE_SECONDS

    with ctx.require_bridge("run") as bridge:
        if game_time is not None:
            capabilities = (ctx.health or {}).get("capabilities")
            if (
                not isinstance(capabilities, Mapping)
                or capabilities.get("game_timeout") is not True
            ):
                raise TfwrError(
                    "unsupported",
                    "GameRunTime does not support game-time execution budgets.",
                    hint="Update GameRunTime, or use --timeout instead.",
                )

        manager = TransactionManager(config, bridge)
        latest = manager.latest_status()
        if latest is not None and latest.get("status") == "open":
            if not replace:
                raise TfwrError(
                    "transaction_open",
                    "The previous run has not been restored.",
                    hint=(
                        "Run `tfwr restore`, or use `tfwr run --replace` to stop and restore first."
                    ),
                )
            _stop_and_restore(ctx, bridge, manager)

        if replace:
            try:
                bridge.post("/stop", json_body={})
            except TfwrError as exc:
                if exc.code != "not_running":
                    raise

        transaction_id: str | None = None
        if no_deploy:
            if latest is not None and latest.get("status") == "open":
                raise TfwrError(
                    "transaction_open",
                    "The previous run has not been restored.",
                    hint="Run `tfwr restore` first.",
                )
        else:
            if latest is None or latest.get("status") != "prepared":
                manager.backup(reuse_prepared=True)
            deployed = manager.deploy()
            warnings.extend(deployed.warnings)
            bridge.post("/refresh", json_body={})

        baseline = _capture_state(bridge) if until_done else None
        if until_done and baseline is None:
            warnings.append(
                WarningInfo(
                    code="state_unavailable",
                    message=(
                        "Could not capture the inventory baseline; the run report has no rates."
                    ),
                )
            )

        body: dict[str, Any] = {"file": config.entry}
        if speed is not None:
            body["speed"] = speed
        if timeout is not None:
            body["timeout_s"] = timeout
        if game_time is not None:
            body["game_timeout_s"] = game_time
        if stop_on_error:
            body["stop_on_error"] = True
        run_response = bridge.post("/run", json_body=body)
        job_id = _job_id(run_response)
        if not no_deploy:
            transaction = manager.mark_open(job_id=job_id)
            transaction_id = transaction.transaction_id

        result = _wait_job(
            ctx,
            bridge,
            job_id,
            max_wait=effective_max_wait if until_done else effective_wait,
            tail=tail,
        )
        if until_done:
            final = _capture_state(bridge)
            if final is None:
                warnings.append(
                    WarningInfo(
                        code="state_unavailable",
                        message="Could not capture the final inventory state; rates are partial.",
                    )
                )
            result = _build_run_report(
                result,
                baseline,
                final,
                wait_timed_out=bool(result.get("wait_timed_out")),
            )
        else:
            result["outcome"] = _outcome(result, bool(result.get("wait_timed_out")))

        result.update(
            {
                "transaction_id": transaction_id,
                "entry": config.entry,
            }
        )
        error = _fail_on(fail_on, result) if until_done else None

    return CommandResult(
        data=result,
        human=render_run(result),
        warnings=warnings,
        error=error,
    )


def command_wait(
    ctx: CliContext,
    *,
    job: str | None,
    max_wait: float | None,
    tail: int = 100,
    fail_on: str = "none",
) -> CommandResult:
    if tail < 1:
        raise TfwrError("invalid_argument", "--tail must be at least 1.")
    with ctx.require_bridge("run") as bridge:
        job_id = job or _latest_job_id(bridge)
        result = _wait_job(ctx, bridge, job_id, max_wait=max_wait, tail=tail)
        result["outcome"] = _outcome(result, bool(result.get("wait_timed_out")))
        error = _fail_on(fail_on, result)
    return CommandResult(data=result, human=render_run(result), error=error)


def _stop_and_restore(ctx: CliContext, bridge: Any, manager: TransactionManager) -> None:
    try:
        bridge.post("/stop", json_body={})
    except TfwrError as exc:
        if exc.code != "not_running":
            raise
    latest = manager.latest_status()
    if latest is not None and latest.get("status") in {"open", "prepared"}:
        manager.restore(force=False)


def command_stop(ctx: CliContext, *, keep: bool) -> CommandResult:
    config = ctx.project(required=True)
    if config is None:
        raise TfwrError("invalid_config", "A project config is required.")
    with ctx.require_bridge("run") as bridge:
        state = "stopped"
        job_id = None
        try:
            response = bridge.post("/stop", json_body={})
            data = mapping(response.data)
            job_id = data.get("job_id")
            state = str(data.get("state") or "stopped")
        except TfwrError as exc:
            if exc.code != "not_running":
                raise
            state = "completed"
        restored = False
        transaction_id = None
        if not keep:
            manager = TransactionManager(config, bridge)
            latest = manager.latest_status()
            if latest is not None and latest.get("status") == "open":
                restored_result = manager.restore()
                restored = True
                transaction_id = restored_result.transaction_id
        result = {
            "job_id": job_id,
            "state": state,
            "restored": restored,
            "transaction_id": transaction_id,
        }
    human = f"stop: {result['state']} (restored={restored})"
    return CommandResult(data=result, human=human)


def command_output(
    ctx: CliContext,
    *,
    job: str | None,
    since: int,
    follow: bool,
) -> CommandResult:
    with ctx.require_bridge("run") as bridge:
        job_id = job or _latest_job_id(bridge)
        data = _read_output(ctx, bridge, job_id, since=since, limit=1000)
        _append_cache(ctx, job_id, _output_lines(data))
        if follow:
            cursor = int(data.get("next_cursor", since))
            while not data.get("done"):
                time.sleep(0.2)
                more = _read_output(ctx, bridge, job_id, since=cursor, limit=1000)
                lines = _output_lines(more)
                if lines:
                    _append_cache(ctx, job_id, lines)
                    data.setdefault("lines", []).extend(lines)
                cursor = int(more.get("next_cursor", cursor))
                data["done"] = bool(more.get("done"))
                job_state = str(_job_data(bridge, job_id).get("state") or "")
                if job_state in {"completed", "failed", "stopped", "paused"}:
                    break
    return CommandResult(data=data, human=render_output(data))


def command_jobs(ctx: CliContext) -> CommandResult:
    with ctx.require_bridge("run") as bridge:
        response = bridge.get("/jobs")
    data = mapping(response.data)
    return CommandResult(data=data, human=render_jobs(data))


def command_validate(
    ctx: CliContext,
    *,
    file: str | None,
    all_files: bool,
) -> CommandResult:
    config = ctx.project(required=True)
    if config is None:
        raise TfwrError("invalid_config", "A project config is required.")
    with ctx.require_bridge("validate") as bridge:
        body: dict[str, Any]
        if all_files:
            body = {"files": [item.deploy_name for item in config.files]}
        else:
            body = {"file": file or config.entry}
        response = bridge.post("/validate", json_body=body)
    data = mapping(response.data)
    return CommandResult(data=data, human=render_validate(data))
