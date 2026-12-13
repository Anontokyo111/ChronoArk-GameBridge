"""Per-user, cross-process action reservations. No credentials or request bodies."""
from contextlib import closing, contextmanager
from dataclasses import asdict
import json
import os
from pathlib import Path
import sqlite3

from bridge_control.requests import PendingUnknownCommand


class ActionJournal:
    def __init__(self, session, slot):
        self.scope = (session, slot)
        root = Path(os.getenv("LOCALAPPDATA") or Path.home() / ".local" / "state")
        self.path = root / "ChronoArkGameBridge" / "actions.sqlite3"
        self.path.parent.mkdir(parents=True, exist_ok=True)
        with self.connection() as db:
            db.execute("""CREATE TABLE IF NOT EXISTS actions (
                session TEXT NOT NULL, slot TEXT NOT NULL, id TEXT NOT NULL, pending TEXT,
                PRIMARY KEY(session, slot, id))""")
            db.execute("""CREATE UNIQUE INDEX IF NOT EXISTS one_writer
                ON actions(session, slot) WHERE pending IS NOT NULL""")
            # Older journals can already contain collisions. Preserve those rows
            # and atomically reject new reuse, including inserts by older adapters.
            db.execute("CREATE INDEX IF NOT EXISTS history_id ON actions(session, id)")
            db.execute("""CREATE TRIGGER IF NOT EXISTS unique_history_id BEFORE INSERT ON actions
                WHEN EXISTS (SELECT 1 FROM actions WHERE session=NEW.session AND id=NEW.id)
                BEGIN SELECT RAISE(IGNORE); END""")

    @contextmanager
    def connection(self):
        try:
            with closing(sqlite3.connect(self.path)) as db, db:
                yield db
        except sqlite3.Error as exc:
            raise RuntimeError("Cannot verify shared action journal") from exc

    def pending(self):
        with self.connection() as db:
            row = db.execute("SELECT id, pending FROM actions WHERE session=? AND slot=? AND pending IS NOT NULL",
                             self.scope).fetchone()
        if not row:
            return {}
        fields = json.loads(row[1])
        if fields.get("draw_binding") is not None:
            fields["draw_binding"] = tuple(fields["draw_binding"])
        record = PendingUnknownCommand(**fields)
        if (record.session_id, record.grant_slot) != self.scope or record.command_id != row[0]:
            raise ValueError("Invalid action journal identity")
        return {record.command_id: record}

    def used(self, cid):
        with self.connection() as db:
            return db.execute("SELECT 1 FROM actions WHERE session=? AND id=?",
                              (self.scope[0], cid)).fetchone() is not None

    def ambiguous(self, cid):
        with self.connection() as db:
            return db.execute("SELECT 1 FROM actions WHERE session=? AND slot<>? AND id=?",
                              (*self.scope, cid)).fetchone() is not None

    def reserve(self, record):
        # Commit BEFORE sending. A process dying anywhere after this point leaves
        # precisely the evidence needed for another adapter's read-only recovery.
        with self.connection() as db:
            cursor = db.execute("INSERT OR IGNORE INTO actions VALUES (?,?,?,?)",
                                (*self.scope, record.command_id, json.dumps(asdict(record))))
            return cursor.rowcount == 1

    def finish(self, cid):
        # Retain only the spent ID. A late response cannot clear a newer reservation.
        with self.connection() as db:
            db.execute("UPDATE actions SET pending=NULL WHERE session=? AND slot=? AND id=?",
                       (*self.scope, cid))
