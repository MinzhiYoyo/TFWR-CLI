"""GameRunTime endpoint discovery and the ``%LOCALAPPDATA%\\tfwr\\port`` file."""

from __future__ import annotations

import json
import os
from collections.abc import Callable, Mapping, Sequence
from dataclasses import dataclass
from pathlib import Path
from urllib.parse import urlsplit

from .errors import TfwrError

DEFAULT_PROBE_PORTS: tuple[int, ...] = tuple(range(8787, 8798))
PingFunc = Callable[[str], bool]


@dataclass(frozen=True)
class Endpoint:
    """A resolved GameRunTime HTTP endpoint."""

    base_url: str
    port: int | None
    source: str


@dataclass(frozen=True)
class PortFile:
    """Contents of ``%LOCALAPPDATA%\\tfwr\\port``."""

    port: int
    pid: int | None = None
    api_version: int | None = None
    updated_at: str | None = None


def default_cache_dir(environ: Mapping[str, str] | None = None) -> Path:
    """Return ``%LOCALAPPDATA%\\tfwr`` without creating it."""
    env = os.environ if environ is None else environ
    local_app_data = env.get("LOCALAPPDATA")
    if local_app_data:
        return Path(local_app_data) / "tfwr"
    return Path.home() / "AppData" / "Local" / "tfwr"


def default_port_file(environ: Mapping[str, str] | None = None) -> Path:
    return default_cache_dir(environ) / "port"


def _positive_int(value: object, *, maximum: int | None = None) -> int | None:
    if isinstance(value, bool) or not isinstance(value, int):
        return None
    if value <= 0 or (maximum is not None and value > maximum):
        return None
    return value


def load_port_file(path: Path) -> PortFile | None:
    """Read a port file, returning ``None`` when it is absent or malformed."""
    try:
        raw = json.loads(path.read_text(encoding="utf-8"))
    except (OSError, ValueError):
        return None
    if not isinstance(raw, Mapping):
        return None
    port = _positive_int(raw.get("port"), maximum=65535)
    if port is None:
        return None
    pid = _positive_int(raw.get("pid"))
    api_version = _positive_int(raw.get("api_version"))
    updated_at = raw.get("updated_at")
    return PortFile(
        port=port,
        pid=pid,
        api_version=api_version,
        updated_at=updated_at if isinstance(updated_at, str) else None,
    )


def normalize_base_url(url: str) -> str:
    """Normalize an HTTP base URL and validate its scheme and host."""
    candidate = url.strip()
    if not candidate:
        raise TfwrError("invalid_argument", "The GameRunTime URL is empty.")
    if "://" not in candidate:
        candidate = f"http://{candidate}"
    try:
        parts = urlsplit(candidate)
        port = parts.port
    except ValueError as exc:
        raise TfwrError(
            "invalid_argument",
            f"Invalid GameRunTime URL: {url!r}",
            hint="Use a loopback URL such as http://127.0.0.1:8787.",
        ) from exc
    if parts.scheme not in {"http", "https"} or not parts.hostname:
        raise TfwrError(
            "invalid_argument",
            f"Invalid GameRunTime URL: {url!r}",
            hint="Use a loopback URL such as http://127.0.0.1:8787.",
        )
    if port is not None and not 1 <= port <= 65535:
        raise TfwrError("invalid_argument", f"Invalid GameRunTime port: {port}.")
    return candidate.rstrip("/")


def endpoint_from_url(url: str, source: str) -> Endpoint:
    base_url = normalize_base_url(url)
    parts = urlsplit(base_url)
    port = parts.port
    if port is None:
        port = 443 if parts.scheme == "https" else 80
    return Endpoint(base_url=base_url, port=port, source=source)


def endpoint_from_port(port: int, source: str) -> Endpoint:
    if not 1 <= port <= 65535:
        raise TfwrError("invalid_argument", f"Invalid GameRunTime port: {port}.")
    return Endpoint(base_url=f"http://127.0.0.1:{port}", port=port, source=source)


def _environment_port(environ: Mapping[str, str]) -> int | None:
    raw = environ.get("TFWR_PORT")
    if raw is None or not raw.strip():
        return None
    try:
        port = int(raw.strip())
    except ValueError:
        return None
    return port if 1 <= port <= 65535 else None


def _probe_ports(
    ports: Sequence[int],
    ping_fn: PingFunc,
    parallel: bool,
) -> int | None:
    if not ports:
        return None
    if not parallel:
        for candidate_port in ports:
            if ping_fn(endpoint_from_port(candidate_port, "probe").base_url):
                return candidate_port
        return None

    from concurrent.futures import ThreadPoolExecutor

    def check(candidate_port: int) -> int | None:
        endpoint = endpoint_from_port(candidate_port, "probe")
        return candidate_port if ping_fn(endpoint.base_url) else None

    with ThreadPoolExecutor(max_workers=min(8, len(ports))) as pool:
        results = list(pool.map(check, ports))
    reachable = [port for port in results if port is not None]
    return min(reachable) if reachable else None


def discover_endpoint(
    *,
    url: str | None = None,
    port: int | None = None,
    environ: Mapping[str, str] | None = None,
    port_file: Path | None = None,
    ping: PingFunc | None = None,
    ports: Sequence[int] = DEFAULT_PROBE_PORTS,
) -> Endpoint | None:
    """Resolve an endpoint using the documented precedence.

    Order: ``--url`` > ``TFWR_URL`` > ``--port`` > ``TFWR_PORT`` > port file >
    probing 8787-8797. The port file is only accepted after ``/ping`` succeeds.
    """
    env = os.environ if environ is None else environ
    ping_fn = ping if ping is not None else _default_ping

    if url is not None:
        return endpoint_from_url(url, "argument")
    env_url = env.get("TFWR_URL")
    if env_url is not None and env_url.strip():
        return endpoint_from_url(env_url, "environment")

    if port is not None:
        return endpoint_from_port(port, "argument")
    env_port = _environment_port(env)
    if env_port is not None:
        return endpoint_from_port(env_port, "environment")

    resolved_port_file = port_file if port_file is not None else default_port_file(env)
    port_file_data = load_port_file(resolved_port_file)
    if port_file_data is not None:
        endpoint = endpoint_from_port(port_file_data.port, "port_file")
        if ping_fn(endpoint.base_url):
            return endpoint

    probed_port = _probe_ports(ports, ping_fn, parallel=ping is None)
    if probed_port is not None:
        return endpoint_from_port(probed_port, "probe")

    return None


def _default_ping(base_url: str) -> bool:
    from .bridge import ping_url

    return ping_url(base_url, timeout=0.5)
