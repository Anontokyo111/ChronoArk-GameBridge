"""Per-user, cross-process action reservations. No credentials or request bodies."""
from contextlib import closing, contextmanager
from dataclasses import asdict
from datetime import datetime, timezone
import json
import os
from pathlib import Path
import sqlite3
import time

from bridge_control.requests import PendingUnknownCommand
from bridge_control.feedback import MESSAGES


RESOLUTIONS = ("HUMAN_CONFIRMED_APPLIED", "HUMAN_CONFIRMED_NOT_APPLIED", "HUMAN_ACCEPTED_CURRENT_STATE")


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
            # Companion metadata is separate so legacy readers and the resolution
            # compare-and-swap still see the exact immutable reservation.
            db.execute("""CREATE TABLE IF NOT EXISTS action_steps (
                session TEXT, slot TEXT, id TEXT, context TEXT, updated REAL,
                PRIMARY KEY(session, slot))""")
            db.execute("""CREATE TABLE IF NOT EXISTS human_resolutions (
                sessionId TEXT NOT NULL, slot TEXT NOT NULL, commandId TEXT NOT NULL,
                requestFingerprint TEXT NOT NULL, resolution TEXT NOT NULL,
                observedStateHash TEXT NOT NULL, operator TEXT NOT NULL CHECK(operator='human'),
                resolvedAt TEXT NOT NULL, epoch INTEGER PRIMARY KEY AUTOINCREMENT,
                UNIQUE(sessionId, slot, commandId))""")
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

    def resolution(self, cid=None):
        with self.connection() as db:
            db.row_factory = sqlite3.Row
            row = db.execute("""SELECT * FROM human_resolutions WHERE sessionId=? AND slot=?
                AND (? IS NULL OR commandId=?) ORDER BY epoch DESC LIMIT 1""",
                (*self.scope, cid, cid)).fetchone()
            return dict(row, status="HUMAN_RESOLVED") if row else None

    def record_human_resolution(self, pending, resolution, state_hash):
        if (resolution not in RESOLUTIONS or not pending.request_fingerprint or not state_hash
                or (pending.session_id, pending.grant_slot) != self.scope):
            raise ValueError("Invalid resolution binding")
        cid = pending.command_id
        with self.connection() as db:
            db.execute("BEGIN IMMEDIATE")
            rows = db.execute("SELECT slot,pending FROM actions WHERE session=? AND id=?",
                              (self.scope[0], cid)).fetchall()
            if (len(rows) != 1 or rows[0][0] != self.scope[1] or not rows[0][1]
                    or json.loads(rows[0][1]) != json.loads(json.dumps(asdict(pending)))):
                raise ValueError("Pending action changed or ambiguous")
            db.execute("""INSERT INTO human_resolutions
                (sessionId,slot,commandId,requestFingerprint,resolution,observedStateHash,operator,resolvedAt)
                VALUES (?,?,?,?,?,?,'human',?)""", (*self.scope, cid, pending.request_fingerprint,
                resolution, state_hash, datetime.now(timezone.utc).isoformat()))
            db.execute("UPDATE actions SET pending=NULL WHERE session=? AND slot=? AND id=?", (*self.scope, cid))
        return self.resolution(cid)

    def _step(self, db, cid, context):
        db.execute("INSERT OR REPLACE INTO action_steps VALUES (?,?,?,?,?)",
                   (*self.scope, cid, json.dumps(context), time.time()))

    def report_failure(self, cid, context, result, *, feedback_kind=None):
        with self.connection() as db:
            db.execute("BEGIN IMMEDIATE")
            row = db.execute("SELECT id FROM actions WHERE session=? AND slot=? AND pending IS NOT NULL",
                             self.scope).fetchone()
            if row and row[0] != cid:
                return  # Late receipt for an older step.
            code = result.get("errorCode") or result.get("status") or "BLOCKED"
            message = result.get("errorMessage") or result.get("message") or ""
            if feedback_kind in MESSAGES:
                # The existing WPF card renders only errorCode and errorMessage.
                # Use local copy, never advice or diagnostic text from the wire.
                message, step = MESSAGES[feedback_kind]
                context = dict(context, playerMessage=message, nextStep=step)
                if feedback_kind == "partial":
                    code = "REWARD_PARTIAL_INVENTORY_FULL"
            self._step(db, cid, dict(context, errorCode=code if isinstance(code, str) else "BLOCKED",
                                     errorMessage=message if isinstance(message, str) else ""))

    def step_failure(self, health=None):
        with self.connection() as db:
            db.execute("BEGIN")
            step = db.execute("SELECT id,context,updated FROM action_steps WHERE session=? AND slot=?",
                              self.scope).fetchone()
            row = db.execute("SELECT id,pending FROM actions WHERE session=? AND slot=? AND pending IS NOT NULL",
                             self.scope).fetchone()
            if row:
                record = json.loads(row[1])
                context = json.loads(step[1]) if step is not None and step[0] == row[0] else {}
                # A reservation precedes transmission. Show explicit failures immediately,
                # and recover orphaned reservations even if the submitting process died.
                if not context.get("errorCode"):
                    if (not health or health.get("ok") is not True or health.get("sessionId") != self.scope[0]
                            or health.get("actionInFlight") is not False or health.get("activeCommandId") == row[0]
                            or (step is not None and step[0] == row[0] and time.time() - step[2] < 3)):
                        return None
                context.setdefault("errorCode", "OUTCOME_UNKNOWN")
                context.setdefault("actionLabel", record.get("command_type") or row[0])
                return dict(context, commandId=row[0], unknown=True)
            if step and time.time() - step[2] < 60:
                context = json.loads(step[1])
                if (context.get("errorCode") and not db.execute(
                        "SELECT 1 FROM human_resolutions WHERE sessionId=? AND slot=? AND commandId=?",
                        (*self.scope, step[0])).fetchone()):
                    return dict(context, commandId=step[0], unknown=False)

    def reserve(self, record, expected_epoch=None, context=None):
        # Commit BEFORE sending. A process dying anywhere after this point leaves
        # precisely the evidence needed for another adapter's read-only recovery.
        if record.session_id not in (None, self.scope[0]) or record.grant_slot not in (None, self.scope[1]):
            return False
        fields = dict(asdict(record), session_id=self.scope[0], grant_slot=self.scope[1])
        with self.connection() as db:
            db.execute("BEGIN IMMEDIATE")
            if expected_epoch is not None:
                # MCP binds each write to an observation epoch. Switching slots
                # must not bypass its interlock. Direct regrants remain slot-local.
                if db.execute("SELECT 1 FROM actions WHERE session=? AND pending IS NOT NULL",
                              (self.scope[0],)).fetchone():
                    return False
                if expected_epoch != db.execute(
                        "SELECT coalesce(max(epoch),0) FROM human_resolutions WHERE sessionId=? AND slot=?",
                        self.scope).fetchone()[0]:
                    return False
            cursor = db.execute("INSERT OR IGNORE INTO actions VALUES (?,?,?,?)",
                                (*self.scope, record.command_id, json.dumps(fields)))
            if cursor.rowcount == 1:
                self._step(db, record.command_id, context or {})
                return True
            return False

    def finish(self, cid):
        # Only the transaction that consumed the reservation can claim recovery.
        with self.connection() as db:
            changed = db.execute("""UPDATE actions SET pending=NULL
                WHERE session=? AND slot=? AND id=? AND pending IS NOT NULL""", (*self.scope, cid))
            if not changed.rowcount:
                return False
            db.execute("DELETE FROM action_steps WHERE session=? AND slot=? AND id=?", (*self.scope, cid))
            return True
