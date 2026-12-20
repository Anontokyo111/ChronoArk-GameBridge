"""Local text only. No game client, control files or action journal."""
from contextlib import closing
import os
from pathlib import Path
import re
import sqlite3
import time
import uuid

MOTIONS = "idle tilt nod shake wave celebrate defeat surprise bow".split()
EXPRESSIONS = "idle thinking confident confused worried happy".split()


def path():
    root = Path(os.getenv("LOCALAPPDATA") or Path.home() / ".local" / "state")
    return root / "ChronoArkGameBridge" / "pet_chat.sqlite3"


def pending(session, slot):
    # Health probes never create, migrate or wait for a chat database.
    if not session or not slot or not path().is_file():
        return []
    with closing(sqlite3.connect(path().absolute().as_uri() + "?mode=ro", uri=True, timeout=0)) as db:
        return [dict(id=i, text=t) for i, t in db.execute(
            "SELECT id,text FROM questions WHERE sessionId=? AND slot=? AND status='pending' ORDER BY rowid LIMIT 4",
            (session, slot))]


def clean(text):
    # Preserve normal whitespace, but reject control codes and unpaired JSON surrogates.
    if (not isinstance(text, str) or not 0 < len(text.strip()) <= 320
            or re.search(r"[\x00-\x08\x0b\x0c\x0e-\x1f\x7f-\x9f\ud800-\udfff]", text)):
        raise ValueError("Expected 1 to 320 characters")
    return text.strip()


class PetChat:
    def __init__(self, session, slot, *, timeout=2):
        if not session or not slot:
            raise ValueError("Missing chat scope")
        self.scope = session, slot
        self.timeout = timeout
        self.path = path()
        self.path.parent.mkdir(parents=True, exist_ok=True)
        with self.connect() as db:
            db.executescript("""
                CREATE TABLE IF NOT EXISTS questions(
                    id TEXT PRIMARY KEY, sessionId TEXT NOT NULL, slot TEXT NOT NULL,
                    text TEXT NOT NULL, status TEXT NOT NULL DEFAULT 'pending', createdAt REAL NOT NULL);
                CREATE INDEX IF NOT EXISTS pending ON questions(sessionId,slot,status);
                CREATE TABLE IF NOT EXISTS replies(
                    id INTEGER PRIMARY KEY, sessionId TEXT NOT NULL, slot TEXT NOT NULL,
                    replyTo TEXT UNIQUE, text TEXT NOT NULL, motion TEXT NOT NULL,
                    expression TEXT NOT NULL, createdAt REAL NOT NULL);
                CREATE INDEX IF NOT EXISTS inbox ON replies(sessionId,slot,id);
                CREATE TABLE IF NOT EXISTS displayed_replies(
                    sessionId TEXT NOT NULL, slot TEXT NOT NULL, lastId INTEGER NOT NULL,
                    PRIMARY KEY(sessionId, slot));
            """)

    def connect(self):
        return closing(sqlite3.connect(self.path, timeout=self.timeout, isolation_level=None))

    def ask(self, text):
        mid = uuid.uuid4().hex
        with self.connect() as db:
            db.execute("INSERT INTO questions(id,sessionId,slot,text,createdAt) VALUES(?,?,?,?,?)",
                       (mid, *self.scope, clean(text), time.time()))
        return mid

    def pending(self):
        return pending(*self.scope)

    def reply(self, text, reply_to=None, motion="nod", expression="happy"):
        if motion not in MOTIONS or expression not in EXPRESSIONS:
            raise ValueError("Invalid avatar cue")
        with self.connect() as db:
            db.execute("BEGIN IMMEDIATE")
            if reply_to is not None and not db.execute(
                    "UPDATE questions SET status='answered' WHERE sessionId=? AND slot=? AND id=? AND status='pending'",
                    (*self.scope, reply_to)).rowcount:
                raise ValueError("No matching pending question")
            result = db.execute("INSERT INTO replies(sessionId,slot,replyTo,text,motion,expression,createdAt) VALUES(?,?,?,?,?,?,?)",
                                (*self.scope, reply_to, clean(text), motion, expression, time.time()))
            db.commit()
            return result.lastrowid

    def latest(self):
        with self.connect() as db:
            return db.execute("SELECT coalesce(max(id),0) FROM replies WHERE sessionId=? AND slot=?",
                              self.scope).fetchone()[0]

    def displayed(self):
        with self.connect() as db:
            row = db.execute("SELECT lastId FROM displayed_replies WHERE sessionId=? AND slot=?",
                             self.scope).fetchone()
            return row[0] if row else 0

    def mark_displayed(self, reply_id):
        # A delayed ACK must never rewind the cursor or consume another scope.
        with self.connect() as db:
            db.execute("""INSERT INTO displayed_replies(sessionId,slot,lastId)
                SELECT sessionId,slot,id FROM replies WHERE sessionId=? AND slot=? AND id=?
                ON CONFLICT(sessionId,slot) DO UPDATE SET lastId=max(lastId,excluded.lastId)""",
                       (*self.scope, reply_id))

    def replies(self, after):
        with self.connect() as db:
            db.row_factory = sqlite3.Row
            return [dict(row) for row in db.execute(
                "SELECT id,replyTo,text,motion,expression FROM replies WHERE sessionId=? AND slot=? AND id>? ORDER BY id LIMIT 16",
                (*self.scope, after))]
