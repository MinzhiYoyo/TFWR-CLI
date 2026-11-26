"""In-memory index over the game's official documentation.

The documentation lives in the game installation at
``StreamingAssets/Languages/<LANG>/docs``.  This module never writes document
text to disk: it scans the Markdown files once per process and keeps the index
(and, for the in-memory SQLite path, the searchable text) in memory only.

Search uses SQLite FTS5 when available and falls back to a pure Python
inverted-index scan.  Both backends share the same tokenizer and scoring, so
result order and reasons are identical.
"""

from __future__ import annotations

import re
import sqlite3
from collections import Counter
from collections.abc import Collection, Mapping
from dataclasses import dataclass
from pathlib import Path
from typing import Any, Literal

from .errors import TfwrError

DocReason = Literal["title", "body", "unlock", "path"]
ApiStatus = Literal["ok", "not_found"]

_CJK = "\u3400-\u4dbf\u4e00-\u9fff\uf900-\ufaff"
_TOKEN_RE = re.compile(rf"[0-9a-z_]+|[{_CJK}]+")
_HEADING_RE = re.compile(r"^(#{1,6})[ \t]+(.+?)[ \t]*#*[ \t]*$", re.MULTILINE)
_SPOILER_BLOCK_RE = re.compile(r"<spoiler(?:=[^>]*)?>(.*?)</spoiler\s*>", re.DOTALL | re.IGNORECASE)
_SPOILER_OPEN_RE = re.compile(r"<spoiler(?:=[^>]*)?>", re.IGNORECASE)
_SPOILER_CLOSE_RE = re.compile(r"</spoiler\s*>", re.IGNORECASE)
_UNLOCK_TAG_RE = re.compile(r"<unlock=([^>\s]+)>", re.IGNORECASE)
_UNLOCK_REMOVE_RE = re.compile(r"</?unlock(?:=[^>]*)?>", re.IGNORECASE)
_COLUMNS_RE = re.compile(r"</?columns\s*>", re.IGNORECASE)
_DLC_RE = re.compile(r"</?dlc\s*>", re.IGNORECASE)
_RIGHT_RE = re.compile(r"</?right\s*>", re.IGNORECASE)
_CODE_EXAMPLE_RE = re.compile(r"\{\{codeexample(.*?)\}\}", re.DOTALL | re.IGNORECASE)
_MULTI_BLANK_RE = re.compile(r"\n{3,}")

_SPOILER_PLACEHOLDER = "[spoiler hidden]"
_LOCKED_TEXT = "未解锁"

_SECTION_PREFIXES: Mapping[str, str] = {
    "unlocks": "unlocks",
    "items": "items",
    "entities": "objects",
    "grounds": "grounds",
}

_FTS_SCHEMA = """
CREATE VIRTUAL TABLE docs_fts USING fts5(
    doc_id UNINDEXED,
    title,
    body,
    path,
    unlock_tags,
    dlc UNINDEXED,
    lang UNINDEXED,
    title_tokens,
    body_tokens,
    path_tokens,
    unlock_tokens,
    tokenize='unicode61'
)
"""


def normalize_doc_id(value: str) -> str:
    """Normalize a docs id or link target to ``unlocks/carrots`` form."""
    text = value.strip().replace("\\", "/")
    text = text.split("#", 1)[0].split("?", 1)[0]
    while text.startswith("./"):
        text = text[2:]
    text = text.strip("/")
    if text.casefold().startswith("docs/"):
        text = text[5:]
    if text.casefold().endswith(".md"):
        text = text[:-3]
    while "//" in text:
        text = text.replace("//", "/")
    return text.strip("/")


def tokenize(text: str) -> tuple[str, ...]:
    """Tokenize English words plus Chinese characters and bigrams."""
    lowered = text.casefold()
    tokens: list[str] = []
    for match in _TOKEN_RE.finditer(lowered):
        chunk = match.group(0)
        if chunk and _is_cjk(chunk[0]):
            characters = list(chunk)
            tokens.extend(characters)
            tokens.extend(
                characters[index] + characters[index + 1] for index in range(len(characters) - 1)
            )
            continue
        tokens.append(chunk)
        if "_" in chunk:
            tokens.extend(part for part in chunk.split("_") if part)
    return tuple(tokens)


def _is_cjk(character: str) -> bool:
    codepoint = ord(character)
    return (
        0x3400 <= codepoint <= 0x4DBF
        or 0x4E00 <= codepoint <= 0x9FFF
        or 0xF900 <= codepoint <= 0xFAFF
    )


def _query_tokens(query: str) -> tuple[str, ...]:
    seen: dict[str, None] = {}
    for token in tokenize(query):
        seen.setdefault(token, None)
    return tuple(seen)


def _read_text(path: Path) -> str:
    try:
        return path.read_text(encoding="utf-8-sig")
    except UnicodeDecodeError:
        return path.read_text(encoding="utf-8-sig", errors="replace")


def _parse_title(cleaned: str, path: Path) -> str:
    in_fence = False
    for line in cleaned.splitlines():
        stripped = line.strip()
        if stripped.startswith("```") or stripped.startswith("~~~"):
            in_fence = not in_fence
            continue
        if in_fence:
            continue
        match = _HEADING_RE.match(line)
        if match is not None:
            title = match.group(2).strip()
            if title:
                return title
    return path.stem


def clean_markdown(
    raw: str,
    *,
    spoilers: bool = False,
) -> tuple[str, tuple[str, ...], bool]:
    """Clean game-specific markup from a document body.

    Returns ``(markdown, unlock_tags, spoilers_hidden)``.  ``<columns>``,
    ``<unlock>``, ``<dlc>`` and ``<right>`` layout tags are removed.  Unknown
    tags are left untouched so their text is never lost.
    """
    text = raw.replace("\r\n", "\n").replace("\r", "\n")
    unlock_tags = tuple(
        sorted({match.group(1).strip().strip('"') for match in _UNLOCK_TAG_RE.finditer(text)})
    )
    spoilers_hidden = False

    if not spoilers:

        def hide(match: re.Match[str]) -> str:
            nonlocal spoilers_hidden
            spoilers_hidden = True
            return f"\n{_SPOILER_PLACEHOLDER}\n"

        text = _SPOILER_BLOCK_RE.sub(hide, text)
        if _SPOILER_OPEN_RE.search(text):
            spoilers_hidden = True
            text = _SPOILER_OPEN_RE.sub(f"\n{_SPOILER_PLACEHOLDER}\n", text)
        text = _SPOILER_CLOSE_RE.sub("", text)
    else:
        text = _SPOILER_OPEN_RE.sub("", text)
        text = _SPOILER_CLOSE_RE.sub("", text)

    text = _UNLOCK_REMOVE_RE.sub("", text)
    text = _COLUMNS_RE.sub("", text)
    text = _DLC_RE.sub("", text)
    text = _RIGHT_RE.sub("", text)
    text = _CODE_EXAMPLE_RE.sub(_render_code_example, text)
    text = _MULTI_BLANK_RE.sub("\n\n", text)
    return text.strip(), unlock_tags, spoilers_hidden


def _render_code_example(match: re.Match[str]) -> str:
    """Turn the game's ``{{codeexample ...}}`` block into a fenced code block."""
    inner = match.group(1)
    marker = "#CODE"
    if marker in inner:
        inner = inner.split(marker, 1)[1]
    lines = [line for line in inner.splitlines() if line.strip() not in {"#SETUP", "#CODE"}]
    code = "\n".join(lines).strip("\n")
    if not code:
        return ""
    return f"\n```python\n{code}\n```\n"


@dataclass(frozen=True)
class DocEntry:
    """One indexed document file."""

    id: str
    title: str
    body: str
    path: Path
    unlock_tags: tuple[str, ...]
    lang: str
    lang_fallback: bool


@dataclass(frozen=True)
class DocSearchResult:
    """One ``docs search`` result; field names follow the CLI contract."""

    id: str
    title: str
    snippet: str
    score: float
    locked: bool
    dlc: bool
    lang: str
    lang_fallback: bool
    reason: DocReason

    def to_dict(self) -> dict[str, Any]:
        return {
            "id": self.id,
            "title": self.title,
            "snippet": self.snippet,
            "score": self.score,
            "locked": self.locked,
            "dlc": self.dlc,
            "lang": self.lang,
            "lang_fallback": self.lang_fallback,
            "reason": self.reason,
        }


@dataclass(frozen=True)
class DocSearchData:
    """The ``DocSearchData`` payload."""

    query: str
    results: tuple[DocSearchResult, ...]

    def to_dict(self) -> dict[str, Any]:
        return {
            "query": self.query,
            "results": [result.to_dict() for result in self.results],
        }


@dataclass(frozen=True)
class DocReadData:
    """The ``DocReadData`` payload."""

    id: str
    title: str
    lang: str
    lang_fallback: bool
    locked: bool
    spoilers_hidden: bool
    markdown: str

    def to_dict(self) -> dict[str, Any]:
        return {
            "id": self.id,
            "title": self.title,
            "lang": self.lang,
            "lang_fallback": self.lang_fallback,
            "locked": self.locked,
            "spoilers_hidden": self.spoilers_hidden,
            "markdown": self.markdown,
        }


@dataclass(frozen=True)
class DocApiParam:
    """A function parameter from ``/rules.functions``."""

    name: str
    type: str | None
    optional: bool

    def to_dict(self) -> dict[str, Any]:
        return {"name": self.name, "type": self.type, "optional": self.optional}


@dataclass(frozen=True)
class DocApiData:
    """Result of ``docs api``.

    ``status`` is ``not_found`` when neither ``/rules.functions`` nor the
    ``functions/<name>`` virtual page contains the requested function.
    """

    name: str
    found: bool
    status: ApiStatus
    params: tuple[DocApiParam, ...]
    returns: str | None
    docs_id: str | None
    title: str | None
    lang: str | None
    lang_fallback: bool
    locked: bool
    markdown: str | None

    def to_dict(self) -> dict[str, Any]:
        return {
            "name": self.name,
            "found": self.found,
            "status": self.status,
            "params": [param.to_dict() for param in self.params],
            "returns": self.returns,
            "docs_id": self.docs_id,
            "title": self.title,
            "lang": self.lang,
            "lang_fallback": self.lang_fallback,
            "locked": self.locked,
            "markdown": self.markdown,
        }


@dataclass(frozen=True)
class _TermCounts:
    title: Counter[str]
    body: Counter[str]
    path: Counter[str]
    unlock: Counter[str]


@dataclass(frozen=True)
class _IndexedDoc:
    entry: DocEntry
    terms: _TermCounts


def _counts(text: str) -> Counter[str]:
    return Counter(tokenize(text))


def _indexed_doc(entry: DocEntry) -> _IndexedDoc:
    return _IndexedDoc(
        entry=entry,
        terms=_TermCounts(
            title=_counts(entry.title),
            body=_counts(entry.body),
            path=_counts(entry.id),
            unlock=_counts(" ".join(entry.unlock_tags)),
        ),
    )


def _scan_docs(root: Path, language: str, *, fallback: bool) -> dict[str, DocEntry]:
    entries: dict[str, DocEntry] = {}
    for path in sorted(root.rglob("*.md"), key=lambda item: item.as_posix().casefold()):
        if not path.is_file():
            continue
        try:
            raw = _read_text(path)
        except OSError:
            continue
        cleaned, unlock_tags, _ = clean_markdown(raw, spoilers=False)
        relative = path.relative_to(root).as_posix()
        doc_id = relative[:-3] if relative.casefold().endswith(".md") else relative
        doc_id = normalize_doc_id(doc_id)
        if not doc_id:
            continue
        title = _parse_title(cleaned, path)
        entries[doc_id] = DocEntry(
            id=doc_id,
            title=title,
            body=cleaned,
            path=path,
            unlock_tags=unlock_tags,
            lang=language,
            lang_fallback=fallback,
        )
    return entries


def _resolve_docs_dir(raw: Path | str, language: str) -> Path:
    path = Path(raw).expanduser().resolve()
    if not path.is_dir():
        raise TfwrError(
            "invalid_argument",
            f"Documentation directory not found: {path}",
            hint="Check /health.docs_dir, or open the game once so GameRunTime reports it.",
        )
    wanted = language.strip().upper()
    if wanted and path.parent.name.upper() != wanted:
        candidate = path.parent.parent / wanted / "docs"
        if candidate.is_dir():
            return candidate.resolve()
    return path


def _fallback_docs_dir(primary: Path, language: str) -> Path | None:
    if language.strip().upper() == "EN":
        return None
    candidate = primary.parent.parent / "EN" / "docs"
    if candidate.is_dir() and candidate.resolve() != primary.resolve():
        return candidate.resolve()
    return None


def _dlc_map_for(rules: Mapping[str, Any]) -> dict[str, bool]:
    mapping: dict[str, bool] = {}
    for section, prefix in _SECTION_PREFIXES.items():
        raw_entries = rules.get(section)
        if not isinstance(raw_entries, list):
            continue
        for raw_entry in raw_entries:
            if not isinstance(raw_entry, Mapping):
                continue
            is_dlc = raw_entry.get("dlc") is True
            docs_id = raw_entry.get("docs_id")
            identifier = raw_entry.get("id")
            if not isinstance(identifier, str) or not identifier.strip():
                identifier = raw_entry.get("name")
            candidates: list[str] = []
            if isinstance(docs_id, str) and docs_id.strip():
                candidates.append(normalize_doc_id(docs_id))
            if isinstance(identifier, str) and identifier.strip():
                candidates.append(normalize_doc_id(f"{prefix}/{identifier}"))
                candidates.append(normalize_doc_id(identifier))
            for candidate in candidates:
                if candidate:
                    mapping.setdefault(candidate, is_dlc)
    return mapping


def _as_str(value: object) -> str | None:
    return value if isinstance(value, str) and value.strip() else None


def _as_int(value: object) -> int | None:
    if isinstance(value, bool) or not isinstance(value, int):
        return None
    return value


def _normalize_cost(value: object) -> dict[str, int] | None:
    if not isinstance(value, Mapping):
        return None
    cost: dict[str, int] = {}
    for key, amount in value.items():
        if not isinstance(key, str) or not key:
            continue
        parsed = _as_int(amount)
        if parsed is None or parsed < 0:
            continue
        cost[key] = parsed
    return cost


class DocsIndex:
    """Process-local index of the official documentation.

    Parameters
    ----------
    docs_dir:
        Path reported by ``/health.docs_dir``.
    language:
        Language code for the directory (for example ``ZH``).
    lang_override:
        Optional ``--lang`` override.  The matching sibling language
        directory is used when it exists.
    en_docs_dir:
        Optional explicit English fallback directory.  By default the sibling
        ``<Languages>/EN/docs`` directory is used.
    rules_data:
        Optional ``/rules`` payload used for DLC detection.
    unlocks:
        Optional ``/state.unlocks`` mapping used for lock detection.
    dlc_ids:
        Optional explicit DLC ids when ``/rules`` cannot decide.
    use_fts5:
        Set to ``False`` to force the pure Python fallback (tests and hosts
        without FTS5).
    """

    def __init__(
        self,
        docs_dir: Path | str,
        language: str = "EN",
        *,
        lang_override: str | None = None,
        en_docs_dir: Path | str | None = None,
        rules_data: Mapping[str, Any] | None = None,
        unlocks: Mapping[str, Any] | None = None,
        dlc_ids: Collection[str] | None = None,
        use_fts5: bool = True,
    ) -> None:
        self.language = (lang_override or language or "EN").strip().upper() or "EN"
        self.docs_dir = _resolve_docs_dir(docs_dir, self.language)
        self._entries: dict[str, DocEntry] = _scan_docs(
            self.docs_dir, self.language, fallback=False
        )
        self._ids_casefold: dict[str, str] = {}
        self._reindex_ids()

        fallback_root: Path | None
        if en_docs_dir is not None:
            fallback_root = Path(en_docs_dir).expanduser().resolve()
            if not fallback_root.is_dir():
                raise TfwrError(
                    "invalid_argument",
                    f"English fallback documentation directory not found: {fallback_root}",
                )
        else:
            fallback_root = _fallback_docs_dir(self.docs_dir, self.language)
        if fallback_root is not None:
            for doc_id, entry in _scan_docs(fallback_root, "EN", fallback=True).items():
                if doc_id not in self._entries:
                    self._entries[doc_id] = entry
            self._reindex_ids()

        self._indexed: dict[str, _IndexedDoc] = {
            doc_id: _indexed_doc(entry) for doc_id, entry in self._entries.items()
        }
        self._postings: dict[str, set[str]] = {}
        for doc_id, indexed in self._indexed.items():
            for counts in (
                indexed.terms.title,
                indexed.terms.body,
                indexed.terms.path,
                indexed.terms.unlock,
            ):
                for token in counts:
                    self._postings.setdefault(token, set()).add(doc_id)
        self._rules: dict[str, Any] = dict(rules_data) if isinstance(rules_data, Mapping) else {}
        self._dlc_ids: frozenset[str] = frozenset(
            normalize_doc_id(item) for item in (dlc_ids or ()) if item.strip()
        )
        self._dlc_map: dict[str, bool] = _dlc_map_for(self._rules)
        self._unlock_levels: dict[str, int] | None = None
        self.set_unlocks(unlocks)
        self._conn: sqlite3.Connection | None = None
        self._fts_ok = False
        if use_fts5:
            self._build_fts()

    def __enter__(self) -> DocsIndex:
        return self

    def __exit__(self, *_: object) -> None:
        self.close()

    def __len__(self) -> int:
        return len(self._entries)

    def __contains__(self, doc_id: object) -> bool:
        return self._lookup(str(doc_id)) is not None

    @property
    def backend(self) -> str:
        """``fts5`` when the SQLite index is usable, otherwise ``python``."""
        return "fts5" if self._conn is not None and self._fts_ok else "python"

    @property
    def doc_ids(self) -> tuple[str, ...]:
        return tuple(sorted(self._entries))

    def entry(self, doc_id: str) -> DocEntry | None:
        """Return metadata for *doc_id* without reading the file again."""
        normalized = self._lookup(doc_id)
        return self._entries.get(normalized) if normalized is not None else None

    def set_unlocks(self, unlocks: Mapping[str, Any] | None) -> None:
        """Apply ``/state.unlocks`` for lock detection."""
        if unlocks is None:
            self._unlock_levels = None
            return
        levels: dict[str, int] = {}
        for key, value in unlocks.items():
            if not isinstance(key, str):
                continue
            level = _as_int(value)
            if level is None:
                continue
            levels[key.casefold()] = level
        self._unlock_levels = levels

    def set_rules(
        self,
        rules_data: Mapping[str, Any] | None,
        *,
        dlc_ids: Collection[str] | None = None,
    ) -> None:
        """Apply ``/rules`` for DLC detection."""
        self._rules = dict(rules_data) if isinstance(rules_data, Mapping) else {}
        if dlc_ids is not None:
            self._dlc_ids = frozenset(normalize_doc_id(item) for item in dlc_ids if item.strip())
        self._dlc_map = _dlc_map_for(self._rules)

    def close(self) -> None:
        """Close the in-memory SQLite connection (if any)."""
        if self._conn is not None:
            self._conn.close()
            self._conn = None
            self._fts_ok = False

    def _reindex_ids(self) -> None:
        self._ids_casefold = {}
        for doc_id in sorted(self._entries):
            self._ids_casefold.setdefault(doc_id.casefold(), doc_id)

    def _lookup(self, doc_id: str) -> str | None:
        normalized = normalize_doc_id(doc_id)
        if normalized in self._entries:
            return normalized
        return self._ids_casefold.get(normalized.casefold())

    def _level(self, unlock_id: str) -> int:
        if self._unlock_levels is None:
            return 1
        return self._unlock_levels.get(unlock_id.casefold(), 0)

    def _is_locked(self, entry: DocEntry) -> bool:
        if self._unlock_levels is None:
            return False
        if any(self._level(tag) <= 0 for tag in entry.unlock_tags):
            return True
        page_unlock = _unlock_page_id(entry.id)
        return page_unlock is not None and self._level(page_unlock) <= 0

    def _is_dlc(self, doc_id: str) -> bool:
        normalized = normalize_doc_id(doc_id)
        candidates = (normalized, normalized.rsplit("/", 1)[-1])
        for candidate in candidates:
            if candidate in self._dlc_map:
                return self._dlc_map[candidate]
        return any(candidate in self._dlc_ids for candidate in candidates)

    def _build_fts(self) -> None:
        connection: sqlite3.Connection | None = None
        try:
            connection = sqlite3.connect(":memory:")
            connection.execute(_FTS_SCHEMA)
            rows = [
                (
                    doc_id,
                    indexed.entry.title,
                    indexed.entry.body,
                    indexed.entry.path.as_posix(),
                    " ".join(indexed.entry.unlock_tags),
                    int(self._is_dlc(doc_id)),
                    indexed.entry.lang,
                    " ".join(indexed.terms.title),
                    " ".join(indexed.terms.body),
                    " ".join(indexed.terms.path),
                    " ".join(indexed.terms.unlock),
                )
                for doc_id, indexed in sorted(self._indexed.items())
            ]
            connection.executemany(
                "INSERT INTO docs_fts (doc_id, title, body, path, unlock_tags, dlc, lang, "
                "title_tokens, body_tokens, path_tokens, unlock_tokens) "
                "VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)",
                rows,
            )
            connection.commit()
        except (sqlite3.Error, OSError):
            if connection is not None:
                connection.close()
            self._conn = None
            self._fts_ok = False
            return
        self._conn = connection
        self._fts_ok = True

    def _fts_candidates(self, tokens: tuple[str, ...]) -> set[str] | None:
        if self._conn is None or not self._fts_ok:
            return None
        clauses: list[str] = []
        for token in tokens:
            escaped = token.replace('"', '""')
            clauses.append(
                f'(title_tokens:"{escaped}" OR body_tokens:"{escaped}" '
                f'OR path_tokens:"{escaped}" OR unlock_tokens:"{escaped}")'
            )
        query = " AND ".join(clauses)
        try:
            rows = self._conn.execute(
                "SELECT doc_id FROM docs_fts WHERE docs_fts MATCH ?",
                (query,),
            ).fetchall()
        except sqlite3.Error:
            self._fts_ok = False
            return None
        return {str(row[0]) for row in rows}

    def _python_candidates(self, tokens: tuple[str, ...]) -> set[str]:
        candidates: set[str] | None = None
        for token in tokens:
            posting = self._postings.get(token, set())
            if candidates is None:
                candidates = set(posting)
            else:
                candidates &= posting
            if not candidates:
                return set()
        return candidates if candidates is not None else set()

    def search(
        self,
        query: str,
        *,
        limit: int = 5,
        include_locked: bool = True,
        include_dlc: bool = False,
    ) -> DocSearchData:
        """Search titles, bodies, paths and unlock tags.

        Locked pages are returned by default with ``locked=True`` and a
        title-only snippet.  DLC pages are filtered unless ``include_dlc`` is
        set.
        """
        if isinstance(limit, bool) or limit < 1:
            raise TfwrError("invalid_argument", "--limit must be an integer >= 1.")
        tokens = _query_tokens(query)
        if not tokens:
            return DocSearchData(query=query, results=())
        candidates = self._fts_candidates(tokens)
        if candidates is None:
            candidates = self._python_candidates(tokens)
        scored: list[tuple[float, DocReason, _IndexedDoc, bool, bool]] = []
        query_folded = query.strip().casefold()
        for doc_id in candidates:
            indexed = self._indexed.get(doc_id)
            if indexed is None:
                continue
            entry = indexed.entry
            dlc = self._is_dlc(doc_id)
            if dlc and not include_dlc:
                continue
            locked = self._is_locked(entry)
            if locked and not include_locked:
                continue
            score = 0.0
            matched = True
            for token in tokens:
                title_hits = indexed.terms.title.get(token, 0)
                body_hits = indexed.terms.body.get(token, 0)
                path_hits = indexed.terms.path.get(token, 0)
                unlock_hits = indexed.terms.unlock.get(token, 0)
                if title_hits + body_hits + path_hits + unlock_hits == 0:
                    matched = False
                    break
                score += (
                    8.0 * min(title_hits, 3)
                    + 5.0 * min(path_hits, 3)
                    + 4.0 * min(unlock_hits, 3)
                    + 1.0 * min(body_hits, 5)
                )
            if not matched:
                continue
            if query_folded and query_folded == entry.title.casefold():
                score += 12.0
            elif query_folded and query_folded in entry.title.casefold():
                score += 6.0
            if any(token in indexed.terms.title for token in tokens):
                reason: DocReason = "title"
            elif any(token in indexed.terms.path for token in tokens):
                reason = "path"
            elif any(token in indexed.terms.unlock for token in tokens):
                reason = "unlock"
            else:
                reason = "body"
            scored.append((score, reason, indexed, locked, dlc))
        scored.sort(key=lambda item: (-item[0], item[2].entry.id))
        results = tuple(
            DocSearchResult(
                id=indexed.entry.id,
                title=indexed.entry.title,
                snippet=(indexed.entry.title if locked else _snippet(indexed.entry.body, tokens)),
                score=score,
                locked=locked,
                dlc=dlc,
                lang=indexed.entry.lang,
                lang_fallback=indexed.entry.lang_fallback,
                reason=reason,
            )
            for score, reason, indexed, locked, dlc in scored[:limit]
        )
        return DocSearchData(query=query, results=results)

    def read(
        self,
        doc_id: str,
        spoilers: bool = False,
        include_locked: bool = False,
    ) -> DocReadData:
        """Read one document, hiding spoilers and locked bodies by default."""
        normalized = self._lookup(doc_id)
        if normalized is None:
            raise TfwrError(
                "invalid_argument",
                f"Document not found: {doc_id}",
                hint="Use `tfwr docs search <query>` to find a document id.",
                details={"id": doc_id},
            )
        entry = self._entries[normalized]
        locked = self._is_locked(entry)
        if locked and not include_locked:
            return DocReadData(
                id=entry.id,
                title=entry.title,
                lang=entry.lang,
                lang_fallback=entry.lang_fallback,
                locked=True,
                spoilers_hidden=False,
                markdown=f"# {entry.title}\n\n{_LOCKED_TEXT}\n",
            )
        try:
            raw = _read_text(entry.path)
        except OSError as exc:
            raise TfwrError(
                "invalid_argument",
                f"Document file is no longer readable: {entry.id}",
                hint="Rebuild the docs index after updating the game installation.",
                details={"path": str(entry.path)},
            ) from exc
        markdown, _, spoilers_hidden = clean_markdown(raw, spoilers=spoilers)
        title = _parse_title(markdown, entry.path)
        return DocReadData(
            id=entry.id,
            title=title,
            lang=entry.lang,
            lang_fallback=entry.lang_fallback,
            locked=locked,
            spoilers_hidden=spoilers_hidden,
            markdown=markdown,
        )

    def api(
        self,
        function_name: str,
        rules_data: Mapping[str, Any] | None = None,
    ) -> DocApiData:
        """Resolve a built-in function from ``/rules.functions`` plus docs."""
        requested = function_name.strip()
        if not requested:
            raise TfwrError("invalid_argument", "Function name must not be empty.")
        rules = rules_data if isinstance(rules_data, Mapping) else self._rules
        function = _find_function(rules, requested)
        canonical_name = requested
        params: tuple[DocApiParam, ...] = ()
        returns: str | None = None
        docs_id: str | None = None
        if function is not None:
            raw_name = function.get("name")
            if isinstance(raw_name, str) and raw_name.strip():
                canonical_name = raw_name.strip()
            params = _function_params(function.get("params"))
            returns = _as_str(function.get("returns"))
            raw_docs_id = function.get("docs_id")
            if isinstance(raw_docs_id, str) and raw_docs_id.strip():
                docs_id = normalize_doc_id(raw_docs_id)

        page_ids: list[str] = []
        if docs_id:
            page_ids.append(docs_id)
        page_ids.append(normalize_doc_id(f"functions/{canonical_name}"))
        read_data: DocReadData | None = None
        for page_id in page_ids:
            if self._lookup(page_id) is None:
                continue
            try:
                read_data = self.read(page_id, include_locked=True)
            except TfwrError:
                continue
            docs_id = read_data.id
            break

        if function is None and read_data is None:
            return DocApiData(
                name=requested,
                found=False,
                status="not_found",
                params=(),
                returns=None,
                docs_id=None,
                title=None,
                lang=None,
                lang_fallback=False,
                locked=False,
                markdown=None,
            )
        return DocApiData(
            name=canonical_name,
            found=True,
            status="ok",
            params=params,
            returns=returns,
            docs_id=docs_id,
            title=read_data.title if read_data is not None else None,
            lang=read_data.lang if read_data is not None else None,
            lang_fallback=read_data.lang_fallback if read_data is not None else False,
            locked=read_data.locked if read_data is not None else False,
            markdown=read_data.markdown if read_data is not None else None,
        )


def _unlock_page_id(doc_id: str) -> str | None:
    if not doc_id.startswith("unlocks/"):
        return None
    tail = doc_id[len("unlocks/") :]
    return tail if tail and "/" not in tail else None


def _snippet(body: str, tokens: tuple[str, ...], *, length: int = 160) -> str:
    flat = re.sub(r"\s+", " ", body).strip()
    if not flat:
        return ""
    folded = flat.casefold()
    positions = [
        folded.find(token.casefold()) for token in tokens if folded.find(token.casefold()) >= 0
    ]
    position = min(positions) if positions else 0
    start = max(0, position - 48)
    end = min(len(flat), start + length)
    start = max(0, end - length)
    text = flat[start:end].strip()
    if start > 0:
        text = f"…{text}"
    if end < len(flat):
        text = f"{text}…"
    return text


def _find_function(rules: Mapping[str, Any], name: str) -> Mapping[str, Any] | None:
    raw_functions = rules.get("functions")
    if not isinstance(raw_functions, list):
        return None
    key = name.casefold()
    for raw_function in raw_functions:
        if not isinstance(raw_function, Mapping):
            continue
        raw_name = raw_function.get("name")
        if isinstance(raw_name, str) and raw_name.strip().casefold() == key:
            return raw_function
    return None


def _function_params(value: object) -> tuple[DocApiParam, ...]:
    if not isinstance(value, list):
        return ()
    params: list[DocApiParam] = []
    for raw_param in value:
        if not isinstance(raw_param, Mapping):
            continue
        raw_name = raw_param.get("name")
        if not isinstance(raw_name, str) or not raw_name.strip():
            continue
        params.append(
            DocApiParam(
                name=raw_name.strip(),
                type=_as_str(raw_param.get("type")),
                optional=raw_param.get("optional") is True,
            )
        )
    return tuple(params)


def build_docs_index(
    docs_dir: Path | str,
    language: str = "EN",
    *,
    lang_override: str | None = None,
    en_docs_dir: Path | str | None = None,
    rules_data: Mapping[str, Any] | None = None,
    unlocks: Mapping[str, Any] | None = None,
    dlc_ids: Collection[str] | None = None,
    use_fts5: bool = True,
) -> DocsIndex:
    """Build a :class:`DocsIndex`; the command layer's convenience entry point."""
    return DocsIndex(
        docs_dir,
        language,
        lang_override=lang_override,
        en_docs_dir=en_docs_dir,
        rules_data=rules_data,
        unlocks=unlocks,
        dlc_ids=dlc_ids,
        use_fts5=use_fts5,
    )


__all__ = [
    "DocApiData",
    "DocApiParam",
    "DocEntry",
    "DocReadData",
    "DocSearchData",
    "DocSearchResult",
    "DocsIndex",
    "build_docs_index",
    "clean_markdown",
    "normalize_doc_id",
    "tokenize",
]
