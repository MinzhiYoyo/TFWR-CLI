"""HTTP bridge to ``GameRunTime`` with error normalization."""

from __future__ import annotations

import socket
from collections.abc import Mapping
from dataclasses import dataclass
from types import TracebackType
from typing import Any
from urllib.parse import urlsplit

import httpx

from .envelope import WarningInfo, warnings_from_wire
from .errors import EXIT_CODES, TfwrError, game_not_running_error, normalize_error_code

API_VERSION = 1
DEFAULT_TIMEOUT_SECONDS = 5.0

QueryParams = Mapping[str, str | int | float | bool | None]

_STATUS_ERROR_CODES: Mapping[int, str] = {
    400: "invalid_argument",
    401: "unauthorized",
    403: "unauthorized",
    404: "internal_error",
    405: "internal_error",
    413: "invalid_argument",
    500: "internal_error",
    502: "internal_error",
    503: "game_not_running",
    504: "bridge_timeout",
}

_DEFAULT_MESSAGES: Mapping[str, str] = {
    "invalid_argument": "GameRunTime rejected the request as invalid.",
    "unauthorized": "GameRunTime rejected the request. Check --token / TFWR_TOKEN.",
    "game_not_running": "GameRunTime is not reachable.",
    "internal_error": "GameRunTime returned an internal error.",
    "bridge_timeout": "GameRunTime did not respond before its internal deadline.",
}

_DEFAULT_HINTS: Mapping[str, str] = {
    "unauthorized": "Pass the token with --token or set TFWR_TOKEN.",
    "game_not_running": "Start the game with the TFWR-cli mod installed, then retry.",
    "bridge_timeout": (
        "The game may be busy; retry the command, or raise --request-timeout "
        "if the CLI itself timed out."
    ),
    "internal_error": "Run `tfwr doctor` and check the GameRunTime log.",
}


@dataclass(frozen=True)
class BridgeResponse:
    """A successful bridge response."""

    data: Any
    warnings: tuple[WarningInfo, ...]
    meta: dict[str, Any]
    status_code: int


@dataclass(frozen=True)
class BridgeBytes:
    """A non-JSON bridge response, used by screenshot."""

    data: bytes
    content_type: str | None
    status_code: int


def _error_fields(
    raw: object,
) -> tuple[str | None, str | None, str | None, dict[str, Any] | None]:
    if not isinstance(raw, Mapping):
        return None, None, None, None
    raw_code = raw.get("code")
    raw_message = raw.get("message")
    raw_hint = raw.get("hint")
    raw_details = raw.get("details")
    code = raw_code if isinstance(raw_code, str) and raw_code.strip() else None
    message = raw_message if isinstance(raw_message, str) and raw_message.strip() else None
    hint = raw_hint if isinstance(raw_hint, str) and raw_hint.strip() else None
    details = (
        {str(key): value for key, value in raw_details.items()}
        if isinstance(raw_details, Mapping)
        else None
    )
    return code, message, hint, details


def _with_remote_code(details: dict[str, Any] | None, remote_code: str) -> dict[str, Any]:
    result = dict(details) if details is not None else {}
    result["remote_code"] = remote_code
    return result


def _business_error(raw: object) -> TfwrError:
    code, message, hint, details = _error_fields(raw)
    if code is None:
        return TfwrError(
            "internal_error",
            "GameRunTime returned an error without a code.",
            hint=_DEFAULT_HINTS["internal_error"],
        )
    normalized = normalize_error_code(code)
    if normalized not in EXIT_CODES:
        return TfwrError(
            "internal_error",
            message or f"GameRunTime returned unknown error code {code!r}.",
            hint=hint or _DEFAULT_HINTS["internal_error"],
            details=_with_remote_code(details, code),
        )
    if normalized != code:
        details = _with_remote_code(details, code)
    return TfwrError(
        normalized,
        message or _DEFAULT_MESSAGES.get(normalized, f"GameRunTime returned {code}."),
        hint=hint or _DEFAULT_HINTS.get(normalized),
        details=details,
    )


def _status_error(status_code: int, body: object) -> TfwrError:
    forced_code = _STATUS_ERROR_CODES.get(status_code, "internal_error")
    remote_code, remote_message, remote_hint, remote_details = _error_fields(
        body.get("error") if isinstance(body, Mapping) else None
    )
    details = dict(remote_details) if remote_details is not None else {}
    details["status"] = status_code
    if remote_code is not None and normalize_error_code(remote_code) != forced_code:
        details["remote_code"] = remote_code
    return TfwrError(
        forced_code,
        remote_message
        or _DEFAULT_MESSAGES.get(forced_code, f"GameRunTime returned HTTP {status_code}."),
        hint=remote_hint or _DEFAULT_HINTS.get(forced_code),
        details=details,
    )


class Bridge:
    """Synchronous ``httpx`` client scoped to one CLI command."""

    def __init__(
        self,
        base_url: str,
        *,
        token: str | None = None,
        timeout: float = DEFAULT_TIMEOUT_SECONDS,
        transport: httpx.BaseTransport | None = None,
    ) -> None:
        headers = {"Accept": "application/json"}
        if token:
            headers["X-TFWR-Token"] = token
        self.base_url = base_url.rstrip("/")
        self.timeout = timeout
        self.warnings: list[WarningInfo] = []
        self.meta: dict[str, Any] = {}
        self._client = httpx.Client(
            base_url=self.base_url,
            headers=headers,
            timeout=httpx.Timeout(timeout),
            transport=transport,
        )

    def __enter__(self) -> Bridge:
        return self

    def __exit__(
        self,
        exc_type: type[BaseException] | None,
        exc: BaseException | None,
        tb: TracebackType | None,
    ) -> None:
        self.close()

    def close(self) -> None:
        self._client.close()

    def get(self, path: str, *, params: QueryParams | None = None) -> BridgeResponse:
        return self._request("GET", path, params=params)

    def post(self, path: str, *, json_body: Mapping[str, Any] | None = None) -> BridgeResponse:
        return self._request("POST", path, json_body=json_body)

    def get_bytes(
        self,
        path: str,
        *,
        params: QueryParams | None = None,
    ) -> BridgeBytes:
        try:
            response = self._client.get(path, params=params)
        except httpx.TimeoutException as exc:
            raise TfwrError(
                "timeout",
                f"Request timed out after {self.timeout:g}s.",
                hint="Check that the game is responsive, or raise --request-timeout.",
            ) from exc
        except httpx.ConnectError as exc:
            raise game_not_running_error(
                message=f"GameRunTime is not reachable at {self.base_url}.",
            ) from exc
        except httpx.HTTPError as exc:
            raise TfwrError(
                "internal_error",
                f"HTTP request failed: {type(exc).__name__}.",
                hint="Run `tfwr doctor` and check the GameRunTime log.",
            ) from exc

        content_type = response.headers.get("content-type")
        if response.status_code != 200:
            body: object
            try:
                body = response.json()
            except ValueError:
                body = {}
            raise _status_error(response.status_code, body)
        if content_type and "application/json" in content_type.lower():
            try:
                body = response.json()
            except ValueError as exc:
                raise TfwrError("internal_error", "GameRunTime returned invalid JSON.") from exc
            raise _business_error(body.get("error") if isinstance(body, Mapping) else None)
        return BridgeBytes(
            data=response.content,
            content_type=content_type,
            status_code=response.status_code,
        )

    def _request(
        self,
        method: str,
        path: str,
        *,
        params: QueryParams | None = None,
        json_body: Mapping[str, Any] | None = None,
    ) -> BridgeResponse:
        try:
            response = self._client.request(method, path, params=params, json=json_body)
        except httpx.TimeoutException as exc:
            raise TfwrError(
                "timeout",
                f"Request timed out after {self.timeout:g}s.",
                hint="Check that the game is responsive, or raise --request-timeout.",
                details={"method": method, "path": path},
            ) from exc
        except httpx.ConnectError as exc:
            raise game_not_running_error(
                message=f"GameRunTime is not reachable at {self.base_url}.",
                details={"method": method, "path": path},
            ) from exc
        except httpx.HTTPError as exc:
            raise TfwrError(
                "internal_error",
                "HTTP transport error while contacting GameRunTime.",
                hint=_DEFAULT_HINTS["internal_error"],
                details={"method": method, "path": path, "type": type(exc).__name__},
            ) from exc

        try:
            body: object = response.json()
        except ValueError as exc:
            if not 200 <= response.status_code < 300:
                raise _status_error(response.status_code, None) from exc
            raise TfwrError(
                "internal_error",
                "GameRunTime returned invalid JSON.",
                hint=_DEFAULT_HINTS["internal_error"],
                details={"status": response.status_code},
            ) from exc

        if not isinstance(body, Mapping):
            if not 200 <= response.status_code < 300:
                raise _status_error(response.status_code, None)
            raise TfwrError(
                "internal_error",
                "GameRunTime returned a JSON value that is not an object.",
                hint=_DEFAULT_HINTS["internal_error"],
                details={"status": response.status_code},
            )

        self._record_diagnostics(body)

        if not 200 <= response.status_code < 300:
            raise _status_error(response.status_code, body)

        if body.get("ok") is not True:
            raise _business_error(body.get("error"))

        raw_meta = body.get("meta")
        response_meta = (
            {str(key): value for key, value in raw_meta.items()}
            if isinstance(raw_meta, Mapping)
            else {}
        )
        return BridgeResponse(
            data=body.get("data"),
            warnings=tuple(warnings_from_wire(body.get("warnings"))),
            meta=response_meta,
            status_code=response.status_code,
        )

    def _record_diagnostics(self, body: Mapping[Any, Any]) -> None:
        self.warnings.extend(warnings_from_wire(body.get("warnings")))
        raw_meta = body.get("meta")
        if isinstance(raw_meta, Mapping):
            self.meta.update({str(key): value for key, value in raw_meta.items()})


def _tcp_reachable(base_url: str, timeout: float) -> bool:
    """Fast localhost liveness check before an HTTP ping.

    Windows can make an HTTP connect to a closed loopback port wait for the
    full timeout. A raw TCP connect is refused immediately in that case, which
    keeps offline ``tfwr status`` fast while preserving the HTTP /ping check
    for a listening process.
    """
    try:
        parts = urlsplit(base_url)
        host = parts.hostname
        port = parts.port
        if host is None:
            return False
        if port is None:
            port = 443 if parts.scheme == "https" else 80
        with socket.create_connection((host, port), timeout=min(timeout, 0.2)):
            return True
    except OSError:
        return False


def ping_url(
    base_url: str,
    *,
    timeout: float = 0.5,
    transport: httpx.BaseTransport | None = None,
) -> bool:
    """Return whether ``GET /ping`` succeeds; never raises."""
    if transport is None and not _tcp_reachable(base_url, timeout):
        return False
    try:
        with httpx.Client(timeout=httpx.Timeout(timeout), transport=transport) as client:
            response = client.get(f"{base_url.rstrip('/')}/ping")
            if response.status_code != 200:
                return False
            body: object = response.json()
    except (httpx.HTTPError, ValueError):
        return False
    return isinstance(body, Mapping) and body.get("ok") is True
