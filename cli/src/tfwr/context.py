"""Per-invocation CLI context: endpoint, bridge, project config, warnings."""

from __future__ import annotations

import logging
import os
from collections.abc import Iterator, Mapping
from contextlib import contextmanager
from dataclasses import dataclass
from pathlib import Path
from typing import Any

import httpx

from . import __version__
from .bridge import API_VERSION, Bridge, ping_url
from .config import ProjectConfig, load_config
from .envelope import WarningInfo, dedupe_warnings, warning_from_wire
from .errors import TfwrError, game_not_running_error
from .portfile import Endpoint, PingFunc, discover_endpoint

logger = logging.getLogger("tfwr")


@dataclass
class Settings:
    """Resolved global CLI settings."""

    config_path: Path
    json_output: bool = False
    url: str | None = None
    port: int | None = None
    request_timeout: float = 5.0
    token: str | None = None
    lang: str | None = None
    cache_dir: Path = Path()
    verbose: bool = False
    quiet: bool = False
    no_color: bool = False


class CliContext:
    """Lazily resolves the endpoint and project config for one command."""

    def __init__(
        self,
        settings: Settings,
        *,
        environ: Mapping[str, str] | None = None,
        transport: httpx.BaseTransport | None = None,
        ping: PingFunc | None = None,
        port_file: Path | None = None,
    ) -> None:
        self.settings = settings
        self._environ = dict(os.environ if environ is None else environ)
        self._transport = transport
        self._ping = ping
        self._port_file = port_file
        self._endpoint_resolved = False
        self._endpoint_value: Endpoint | None = None
        self._project_resolved = False
        self._project_value: ProjectConfig | None = None
        self._bridge_warnings: list[WarningInfo] = []
        self._compat_warnings: list[WarningInfo] = []
        self._bridge_meta: dict[str, Any] = {}
        self.health: dict[str, Any] | None = None

    def resolve_endpoint(self) -> Endpoint | None:
        if not self._endpoint_resolved:
            ping = self._ping
            if ping is None:
                probe_timeout = min(max(self.settings.request_timeout, 0.05), 0.25)

                def ping_with_timeout(candidate: str) -> bool:
                    return ping_url(candidate, timeout=probe_timeout)

                ping = ping_with_timeout
            self._endpoint_value = discover_endpoint(
                url=self.settings.url,
                port=self.settings.port,
                environ=self._environ,
                port_file=self._port_file,
                ping=ping,
            )
            self._endpoint_resolved = True
            if self._endpoint_value is not None:
                logger.debug(
                    "endpoint %s (source=%s)",
                    self._endpoint_value.base_url,
                    self._endpoint_value.source,
                )
        return self._endpoint_value

    def project(self, *, required: bool) -> ProjectConfig | None:
        """Load the config once. Missing config is ``None`` unless required."""
        if not self._project_resolved:
            self._project_value = load_config(self.settings.config_path, required=False)
            self._project_resolved = True
        if self._project_value is None and required:
            raise TfwrError(
                "invalid_config",
                f"Config file not found: {self.settings.config_path}",
                hint="Create config.json, or pass --config <path>.",
            )
        return self._project_value

    def open_bridge(self, endpoint: Endpoint) -> Bridge:
        return Bridge(
            endpoint.base_url,
            token=self.settings.token,
            timeout=self.settings.request_timeout,
            transport=self._transport,
        )

    @contextmanager
    def raw_bridge(self, endpoint: Endpoint) -> Iterator[Bridge]:
        """Open a bridge without validation; used by status/doctor."""
        bridge = self.open_bridge(endpoint)
        try:
            yield bridge
        finally:
            self._bridge_warnings.extend(bridge.warnings)
            self._bridge_meta.update(bridge.meta)
            bridge.close()

    @contextmanager
    def require_bridge(self, capability: str) -> Iterator[Bridge]:
        """Resolve, validate /health, check capability, then yield."""
        endpoint = self.resolve_endpoint()
        if endpoint is None:
            raise game_not_running_error()
        with self.raw_bridge(endpoint) as bridge:
            health = self._fetch_health(bridge)
            self._check_api_version(health)
            self._check_capability(health, capability)
            yield bridge

    def set_health(self, health: Mapping[str, Any]) -> None:
        self.health = {str(key): value for key, value in health.items()}
        raw_compat = self.health.get("compat_warnings")
        if not isinstance(raw_compat, list):
            return
        for item in raw_compat:
            warning: WarningInfo | None
            if isinstance(item, str):
                warning = (
                    WarningInfo(code="compat_warning", message=item.strip())
                    if item.strip()
                    else None
                )
            else:
                warning = warning_from_wire(item)
            if warning is not None:
                self._compat_warnings.append(warning)

    def all_warnings(self) -> list[WarningInfo]:
        return dedupe_warnings([*self._bridge_warnings, *self._compat_warnings])

    def meta_fields(self) -> dict[str, Any]:
        meta: dict[str, Any] = {"cli_version": __version__}
        source = self.health if self.health is not None else self._bridge_meta
        for key in ("plugin_version", "game_build", "api_version"):
            value = source.get(key)
            if value is not None:
                meta[key] = value
        meta["config"] = str(self.settings.config_path.expanduser().resolve())
        return meta

    def _fetch_health(self, bridge: Bridge) -> dict[str, Any]:
        try:
            response = bridge.get("/health")
        except TfwrError as exc:
            if exc.code == "game_not_running":
                raise game_not_running_error(
                    message=f"GameRunTime stopped responding at {bridge.base_url}.",
                ) from exc
            raise
        data = response.data
        if not isinstance(data, Mapping):
            raise TfwrError(
                "internal_error",
                "GameRunTime /health returned invalid data.",
                hint="Update GameRunTime and run `tfwr doctor`.",
            )
        health = {str(key): value for key, value in data.items()}
        self.set_health(health)
        return health

    @staticmethod
    def _check_api_version(health: Mapping[str, Any]) -> None:
        api_version = health.get("api_version")
        if isinstance(api_version, bool) or not isinstance(api_version, int):
            raise TfwrError(
                "version_mismatch",
                "GameRunTime did not report a valid api_version.",
                hint="Update the CLI or GameRunTime so api_version matches.",
            )
        if api_version != API_VERSION:
            raise TfwrError(
                "version_mismatch",
                f"GameRunTime api_version {api_version} is not supported; "
                f"this CLI supports {API_VERSION}.",
                hint="Update the CLI or GameRunTime so api_version matches.",
                details={"reported_api_version": api_version, "supported": API_VERSION},
            )

    @staticmethod
    def _check_capability(health: Mapping[str, Any], capability: str) -> None:
        capabilities = health.get("capabilities")
        if not isinstance(capabilities, Mapping) or capabilities.get(capability) is not True:
            raise TfwrError(
                "unsupported",
                f"GameRunTime does not support '{capability}' on this build.",
                hint="Update GameRunTime, or use a command supported by this build.",
                details={"capability": capability},
            )
