from __future__ import annotations

import sqlite3
from datetime import datetime
from pathlib import Path
from typing import Any


class GameMemory:
    def __init__(self, db_path: Path, session_id: str):
        self.db_path = db_path
        self.session_id = session_id
        db_path.parent.mkdir(parents=True, exist_ok=True)
        self._init_db()

    def _conn(self) -> sqlite3.Connection:
        c = sqlite3.connect(self.db_path)
        c.row_factory = sqlite3.Row
        return c

    def _init_db(self) -> None:
        with self._conn() as conn:
            conn.executescript(
                """
                CREATE TABLE IF NOT EXISTS events (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    session_id TEXT NOT NULL,
                    ts TEXT NOT NULL,
                    text TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS facts (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    text TEXT UNIQUE NOT NULL
                );
                CREATE TABLE IF NOT EXISTS session_summary (
                    session_id TEXT PRIMARY KEY,
                    summary TEXT NOT NULL,
                    updated_at TEXT NOT NULL
                );
                """
            )

    def append_events(self, items: list[str]) -> None:
        if not items:
            return
        ts = datetime.now().isoformat(timespec="seconds")
        with self._conn() as conn:
            conn.executemany(
                "INSERT INTO events (session_id, ts, text) VALUES (?, ?, ?)",
                [(self.session_id, ts, t.strip()) for t in items if t and t.strip()],
            )

    def merge_facts(self, facts: list[str]) -> None:
        if not facts:
            return
        with self._conn() as conn:
            for f in facts:
                f = f.strip()
                if f:
                    conn.execute(
                        "INSERT OR IGNORE INTO facts (text) VALUES (?)",
                        (f,),
                    )

    def update_session_summary(self, delta: str) -> None:
        if not delta or not delta.strip():
            return
        now = datetime.now().isoformat(timespec="seconds")
        with self._conn() as conn:
            row = conn.execute(
                "SELECT summary FROM session_summary WHERE session_id = ?",
                (self.session_id,),
            ).fetchone()
            if row:
                summary = row["summary"].rstrip() + "\n" + delta.strip()
            else:
                summary = delta.strip()
            conn.execute(
                """
                INSERT INTO session_summary (session_id, summary, updated_at)
                VALUES (?, ?, ?)
                ON CONFLICT(session_id) DO UPDATE SET
                    summary = excluded.summary,
                    updated_at = excluded.updated_at
                """,
                (self.session_id, summary, now),
            )

    def recent_events(self, limit: int = 20) -> list[str]:
        with self._conn() as conn:
            rows = conn.execute(
                """
                SELECT ts, text FROM events
                WHERE session_id = ?
                ORDER BY id DESC LIMIT ?
                """,
                (self.session_id, limit),
            ).fetchall()
        rows = list(reversed(rows))
        return [f"[{r['ts']}] {r['text']}" for r in rows]

    def all_facts(self, limit: int = 30) -> list[str]:
        with self._conn() as conn:
            rows = conn.execute(
                "SELECT text FROM facts ORDER BY id DESC LIMIT ?",
                (limit,),
            ).fetchall()
        return [r["text"] for r in reversed(rows)]

    def session_summary_text(self) -> str:
        with self._conn() as conn:
            row = conn.execute(
                "SELECT summary FROM session_summary WHERE session_id = ?",
                (self.session_id,),
            ).fetchone()
        return row["summary"] if row else ""

    def build_context_block(self, *, scope: str = "full") -> str:
        """scope: full=长期事实+会话摘要+最近事件；recent=仅最近事件。"""
        if scope == "recent":
            events = self.recent_events()
            if events:
                return "【最近事件】\n" + "\n".join(events)
            return ""
        parts: list[str] = []
        facts = self.all_facts()
        if facts:
            parts.append("【长期事实】\n" + "\n".join(f"- {f}" for f in facts))
        summary = self.session_summary_text()
        if summary:
            parts.append("【本会话摘要】\n" + summary)
        events = self.recent_events()
        if events:
            parts.append("【最近事件】\n" + "\n".join(events))
        return "\n\n".join(parts)
