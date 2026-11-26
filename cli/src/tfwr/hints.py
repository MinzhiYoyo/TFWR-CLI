"""Next-step hints computed only from official progress, state and docs data.

The hint engine deliberately contains no strategy tables or community advice.
It ranks unlock candidates by affordability, cost, level and parent, and emits
document ids that come from ``/progress`` (which is built from ``/rules``) or
from the official documentation index.
"""

from __future__ import annotations

import re
from collections.abc import Mapping
from dataclasses import dataclass
from typing import Any

from .docs_index import DocSearchResult, DocsIndex
from .envelope import WarningInfo
from .errors import TfwrError

_CJK = "\u3400-\u4dbf\u4e00-\u9fff\uf900-\ufaff"
_IDENTIFIER_RE = re.compile(r"[A-Za-z_][A-Za-z0-9_]{2,}")
_CJK_TERM_RE = re.compile(rf"[{_CJK}]{{2,}}")
_STOPWORDS = frozenset(
    {
        "and",
        "are",
        "but",
        "can",
        "error",
        "exception",
        "file",
        "for",
        "from",
        "has",
        "line",
        "name",
        "not",
        "the",
        "this",
        "was",
        "with",
        "you",
    }
)
_MAX_HINTS = 3
_CLOSING_QUERIES = ("simulation", "leaderboard", "hats")
_CLOSING_ADVICE = (
    "All surface unlocks are at max level. Official docs cover simulation, "
    "leaderboards and decorative goals."
)


@dataclass(frozen=True)
class HintItem:
    """One ``HintData.hints`` entry."""

    unlock_id: str
    name: str
    level: int
    max_level: int
    next_cost: dict[str, int] | None
    affordable: bool
    parent: str | None
    docs_id: str | None
    reason: str

    def to_dict(self) -> dict[str, Any]:
        return {
            "unlock_id": self.unlock_id,
            "name": self.name,
            "level": self.level,
            "max_level": self.max_level,
            "next_cost": dict(self.next_cost) if self.next_cost is not None else None,
            "affordable": self.affordable,
            "parent": self.parent,
            "docs_id": self.docs_id,
            "reason": self.reason,
        }


@dataclass(frozen=True)
class DocReference:
    """A docs result used for reading order or error mapping."""

    id: str
    title: str
    reason: str
    snippet: str

    def to_dict(self) -> dict[str, Any]:
        return {
            "id": self.id,
            "title": self.title,
            "reason": self.reason,
            "snippet": self.snippet,
        }


@dataclass(frozen=True)
class HintData:
    """Hint payload.

    ``hints`` and ``resource_gaps`` follow interface section 6.14.  The
    optional ``reading_order`` / ``related_docs`` fields carry ``--topic`` and
    ``--error`` results, which have no dedicated schema in that section.
    """

    hints: tuple[HintItem, ...] = ()
    resource_gaps: tuple[dict[str, int], ...] = ()
    reading_order: tuple[DocReference, ...] = ()
    related_docs: tuple[DocReference, ...] = ()
    closing_advice: str | None = None
    warnings: tuple[WarningInfo, ...] = ()

    def to_dict(self) -> dict[str, Any]:
        return {
            "hints": [hint.to_dict() for hint in self.hints],
            "resource_gaps": [dict(gap) for gap in self.resource_gaps],
            "reading_order": [document.to_dict() for document in self.reading_order],
            "related_docs": [document.to_dict() for document in self.related_docs],
            "closing_advice": self.closing_advice,
            "warnings": [warning.to_dict() for warning in self.warnings],
        }


@dataclass(frozen=True)
class _Candidate:
    hint: HintItem
    total_cost: int


def _mapping(value: object) -> Mapping[Any, Any]:
    return value if isinstance(value, Mapping) else {}


def _as_int(value: object) -> int | None:
    if isinstance(value, bool) or not isinstance(value, int):
        return None
    return value


def _as_str(value: object) -> str | None:
    return value if isinstance(value, str) and value.strip() else None


def _inventory(state_data: Mapping[str, Any]) -> dict[str, int]:
    inventory: dict[str, int] = {}
    for item_id, amount in _mapping(state_data.get("inventory")).items():
        if not isinstance(item_id, str) or not item_id:
            continue
        parsed = _as_int(amount)
        if parsed is not None:
            inventory[item_id.casefold()] = parsed
    return inventory


def _cost(value: object) -> dict[str, int] | None:
    if not isinstance(value, Mapping):
        return None
    cost: dict[str, int] = {}
    for item_id, amount in value.items():
        if not isinstance(item_id, str) or not item_id:
            continue
        parsed = _as_int(amount)
        if parsed is None or parsed < 0:
            continue
        cost[item_id] = parsed
    return cost


def _affordable(cost: dict[str, int] | None, inventory: Mapping[str, int]) -> bool:
    if cost is None:
        return False
    return all(inventory.get(item.casefold(), 0) >= amount for item, amount in cost.items())


def _gap(cost: dict[str, int], inventory: Mapping[str, int]) -> dict[str, int]:
    gap: dict[str, int] = {}
    for item, amount in cost.items():
        missing = amount - inventory.get(item.casefold(), 0)
        if missing > 0:
            gap[item] = missing
    return gap


def _cost_text(cost: Mapping[str, int]) -> str:
    return ", ".join(f"{item}={amount}" for item, amount in sorted(cost.items()))


def _reason(
    *,
    level: int,
    cost: dict[str, int] | None,
    affordable: bool,
    gap: Mapping[str, int],
    parent: str | None,
) -> str:
    if cost is None:
        text = "Next-level cost is unavailable from /progress."
    elif affordable:
        cost_text = _cost_text(cost) or "no item cost"
        text = f"Affordable with the current inventory ({cost_text})."
    else:
        gap_text = _cost_text(gap) or "unknown items"
        text = f"Not affordable; missing {gap_text}."
    if level == 0:
        text = f"Not unlocked yet. {text}"
    if parent:
        text = f"{text} Parent: {parent}."
    return text


def _candidates(
    progress_data: Mapping[str, Any],
    inventory: Mapping[str, int],
) -> tuple[list[_Candidate], list[Mapping[str, Any]], bool]:
    raw_unlocks = progress_data.get("unlocks")
    if not isinstance(raw_unlocks, list):
        return [], [], False
    entries = [entry for entry in raw_unlocks if isinstance(entry, Mapping)]
    non_dlc = [entry for entry in entries if entry.get("dlc") is not True]
    levels = [(_as_int(entry.get("level")), _as_int(entry.get("max_level"))) for entry in non_dlc]
    all_maxed = bool(non_dlc) and all(
        level is not None and max_level is not None and level >= max_level
        for level, max_level in levels
    )

    candidates: list[_Candidate] = []
    for entry in non_dlc:
        unlock_id = _as_str(entry.get("id"))
        level = _as_int(entry.get("level"))
        max_level = _as_int(entry.get("max_level"))
        if unlock_id is None or level is None or max_level is None:
            continue
        status = _as_str(entry.get("status"))
        if level >= max_level or status in {"maxed", "locked"}:
            continue
        cost = _cost(entry.get("next_cost"))
        can_afford = _affordable(cost, inventory)
        parent = _as_str(entry.get("parent"))
        docs_id = _as_str(entry.get("docs_id"))
        name = _as_str(entry.get("name")) or unlock_id
        missing = _gap(cost, inventory) if cost is not None and not can_afford else {}
        hint = HintItem(
            unlock_id=unlock_id,
            name=name,
            level=level,
            max_level=max_level,
            next_cost=cost,
            affordable=can_afford,
            parent=parent,
            docs_id=docs_id,
            reason=_reason(
                level=level,
                cost=cost,
                affordable=can_afford,
                gap=missing,
                parent=parent,
            ),
        )
        total_cost = sum(cost.values()) if cost is not None else 1_000_000_000
        candidates.append(_Candidate(hint=hint, total_cost=total_cost))
    candidates.sort(
        key=lambda item: (
            not item.hint.affordable,
            item.total_cost,
            item.hint.level,
            item.hint.parent or "",
            item.hint.unlock_id,
        )
    )
    return candidates, non_dlc, all_maxed


def _progress_hints(
    progress_data: Mapping[str, Any],
    state_data: Mapping[str, Any],
    docs_index: DocsIndex | None,
    limit: int,
) -> HintData:
    inventory = _inventory(state_data)
    candidates, non_dlc, all_maxed = _candidates(progress_data, inventory)
    if not non_dlc:
        return HintData(
            warnings=(
                WarningInfo(
                    code="no_progress_data",
                    message="No unlock progress was available; no hint was generated.",
                ),
            )
        )
    if not candidates:
        if all_maxed:
            reading_order = _closing_reading_order(docs_index)
            return HintData(
                reading_order=reading_order,
                closing_advice=_CLOSING_ADVICE,
            )
        return HintData(
            warnings=(
                WarningInfo(
                    code="no_available_unlocks",
                    message=(
                        "No surface unlock is currently available in the progress data "
                        "(all remaining entries are locked, DLC, or at max level)."
                    ),
                ),
            )
        )

    selected = candidates[:limit]
    resource_gaps: tuple[dict[str, int], ...] = ()
    if not any(candidate.hint.affordable for candidate in candidates):
        gaps: list[dict[str, int]] = []
        for candidate in candidates[:3]:
            cost = candidate.hint.next_cost
            if cost is None:
                continue
            gap = _gap(cost, inventory)
            if gap:
                gaps.append(gap)
        resource_gaps = tuple(gaps)
    return HintData(
        hints=tuple(candidate.hint for candidate in selected),
        resource_gaps=resource_gaps,
    )


def _closing_reading_order(docs_index: DocsIndex | None) -> tuple[DocReference, ...]:
    if docs_index is None:
        return ()
    references: list[DocReference] = []
    seen: set[str] = set()
    for query in _CLOSING_QUERIES:
        data = docs_index.search(query, limit=1, include_locked=False, include_dlc=False)
        if not data.results:
            continue
        result = data.results[0]
        if result.id in seen:
            continue
        seen.add(result.id)
        references.append(_reference(result))
    return tuple(references)


def _reference(result: DocSearchResult) -> DocReference:
    return DocReference(
        id=result.id,
        title=result.title,
        reason=result.reason,
        snippet=result.snippet,
    )


def _no_docs_warning(message: str) -> WarningInfo:
    return WarningInfo(code="no_official_docs", message=message)


def _topic_hints(topic: str, docs_index: DocsIndex | None, limit: int) -> HintData:
    if docs_index is None:
        return HintData(
            warnings=(
                _no_docs_warning(
                    "The documentation index is unavailable; no reading order was generated."
                ),
            )
        )
    data = docs_index.search(topic, limit=limit, include_locked=False, include_dlc=False)
    reading_order = tuple(_reference(result) for result in data.results)
    if not reading_order:
        return HintData(
            warnings=(
                _no_docs_warning(f"No unlocked official documentation matched topic {topic!r}."),
            )
        )
    return HintData(reading_order=reading_order)


def _error_terms(error: str) -> tuple[str, ...]:
    seen: dict[str, None] = {}
    for match in _IDENTIFIER_RE.finditer(error):
        term = match.group(0)
        folded = term.casefold()
        if folded in _STOPWORDS or folded.endswith(("error", "exception")):
            continue
        seen.setdefault(term, None)
    for match in _CJK_TERM_RE.finditer(error):
        seen.setdefault(match.group(0), None)
    return tuple(list(seen)[:8])


def _error_hints(error: str, docs_index: DocsIndex | None, limit: int) -> HintData:
    if docs_index is None:
        return HintData(
            warnings=(
                _no_docs_warning(
                    "The documentation index is unavailable; no error documentation was mapped."
                ),
            )
        )
    scores: dict[str, float] = {}
    hits: dict[str, int] = {}
    found: dict[str, DocSearchResult] = {}
    searched: set[str] = set()

    def collect(
        query: str,
        *,
        bonus: float = 0.0,
        max_results: int = 3,
    ) -> None:
        key = query.casefold()
        if key in searched:
            return
        searched.add(key)
        data = docs_index.search(
            query,
            limit=max_results,
            include_locked=False,
            include_dlc=False,
        )
        for result in data.results:
            scores[result.id] = max(scores.get(result.id, 0.0), result.score + bonus)
            hits[result.id] = hits.get(result.id, 0) + 1
            found.setdefault(result.id, result)

    collect(error, bonus=1.0)
    terms = _error_terms(error)
    for term in terms:
        collect(term)
    if not found and error.strip():
        collect(error.strip())
    ranked = sorted(
        found.values(),
        key=lambda result: (-scores[result.id], -hits[result.id], result.id),
    )
    references = tuple(_reference(result) for result in ranked[:limit])
    if not references:
        return HintData(
            warnings=(
                _no_docs_warning(
                    "No official documentation matched the error; no suggestion was generated."
                ),
            )
        )
    return HintData(related_docs=references)


def build_hints(
    progress_data: Mapping[str, Any],
    state_data: Mapping[str, Any],
    docs_index: DocsIndex | None,
    *,
    topic: str | None = None,
    error: str | None = None,
    limit: int = 3,
) -> HintData:
    """Build official-data hints, a topics reading order, or error docs.

    ``topic`` and ``error`` are mutually exclusive.  All document ids come
    from the index; when no official page matches, the result is empty and a
    ``no_official_docs`` warning is returned.
    """
    if isinstance(limit, bool) or limit < 1:
        raise TfwrError("invalid_argument", "--limit must be an integer >= 1.")
    effective_limit = min(limit, _MAX_HINTS)
    topic_text = topic.strip() if isinstance(topic, str) and topic.strip() else None
    error_text = error.strip() if isinstance(error, str) and error.strip() else None
    if topic_text is not None and error_text is not None:
        raise TfwrError(
            "invalid_argument",
            "--topic and --error are mutually exclusive.",
            hint="Pass only one of --topic or --error.",
        )
    if topic_text is not None:
        return _topic_hints(topic_text, docs_index, effective_limit)
    if error_text is not None:
        return _error_hints(error_text, docs_index, effective_limit)
    if not isinstance(progress_data, Mapping):
        return HintData(
            warnings=(
                WarningInfo(
                    code="no_progress_data",
                    message="Unlock progress is not a JSON object; no hint was generated.",
                ),
            )
        )
    return _progress_hints(
        progress_data,
        state_data if isinstance(state_data, Mapping) else {},
        docs_index,
        effective_limit,
    )


__all__ = [
    "DocReference",
    "HintData",
    "HintItem",
    "build_hints",
]
