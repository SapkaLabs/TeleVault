"""THROWAWAY decision experiment. Synthetic input; no Telegram client or app DB.

Run: python docs/prototypes/telegram-intake/sqlite-crash-probe.py
Creates new PROTOTYPE-WIPEME scratch databases under the OS temporary directory.
Prints observations as JSON. Does not remove scratch files or access other data.
"""
import json
import os
import platform
import sqlite3
import subprocess
import sys
import tempfile
from pathlib import Path

EVENTS = [(1, "abc", "photo-A"), (2, "abc123", "photo-B"), (3, None, None)]
SCOPE = ("workshop", "pine")


def connect(path):
    db = sqlite3.connect(path, isolation_level=None)
    db.execute("PRAGMA journal_mode=WAL")
    db.execute("PRAGMA synchronous=FULL")
    db.execute("PRAGMA foreign_keys=ON")
    db.execute("PRAGMA busy_timeout=2000")
    return db


def initialize(path):
    db = connect(path)
    db.executescript("""
    CREATE TABLE account (
      workspace TEXT, account TEXT, generation INTEGER NOT NULL,
      checkpoint INTEGER NOT NULL DEFAULT 0, client_position INTEGER NOT NULL DEFAULT 0,
      PRIMARY KEY(workspace, account));
    CREATE TABLE intake (
      workspace TEXT, account TEXT, transition INTEGER, text TEXT, media TEXT,
      observed_tick INTEGER NOT NULL,
      PRIMARY KEY(workspace, account, transition),
      FOREIGN KEY(workspace, account) REFERENCES account(workspace, account));
    CREATE TABLE observation (
      workspace TEXT, account TEXT, transition INTEGER, text TEXT, media TEXT,
      observed_tick INTEGER NOT NULL,
      PRIMARY KEY(workspace, account, transition),
      FOREIGN KEY(workspace, account, transition)
        REFERENCES intake(workspace, account, transition));
    """)
    db.executemany("INSERT INTO account(workspace, account, generation) VALUES(?,?,1)",
                   [("workshop", "pine"), ("workshop", "cedar"), ("studio", "pine")])
    db.close()


def save_intake(db, events, scope=SCOPE, generation=1, commit=True):
    """Single-writer transaction: owner check + intake + contiguous synthetic prefix."""
    db.execute("BEGIN IMMEDIATE")
    row = db.execute("SELECT generation,checkpoint FROM account WHERE workspace=? AND account=?", scope).fetchone()
    if row is None or row[0] != generation:
        db.execute("ROLLBACK")
        return False
    for pos, text, media in events:
        db.execute("INSERT OR IGNORE INTO intake VALUES(?,?,?,?,?,?)", (*scope, pos, text, media, pos + 100))
    prefix = row[1]
    while db.execute("SELECT 1 FROM intake WHERE workspace=? AND account=? AND transition=?", (*scope, prefix + 1)).fetchone():
        prefix += 1
    db.execute("UPDATE account SET checkpoint=?,client_position=MAX(client_position,?) WHERE workspace=? AND account=? AND generation=?",
               (prefix, prefix, *scope, generation))
    if commit:
        db.execute("COMMIT")
    return True


def project(db, commit=True):
    db.execute("BEGIN IMMEDIATE")
    db.execute("INSERT OR IGNORE INTO observation SELECT * FROM intake")
    if commit:
        db.execute("COMMIT")


def child(path, mode):
    db = connect(path)
    if mode == "receipt-before-journal":
        received = list(EVENTS)  # Volatile callback stand-in; not a real SDK callback.
    elif mode == "journal-before-commit":
        save_intake(db, EVENTS, commit=False)
    elif mode == "first-item-committed":
        save_intake(db, EVENTS[:1])
        save_intake(db, EVENTS[1:], commit=False)
    elif mode == "all-intake-committed":
        save_intake(db, EVENTS)
    elif mode == "projection-before-commit":
        save_intake(db, EVENTS)
        project(db, commit=False)
    elif mode == "projection-committed":
        save_intake(db, EVENTS)
        project(db)
    elif mode == "unsafe-bulk-position":
        save_intake(db, EVENTS[:1])
        db.execute("UPDATE account SET client_position=3 WHERE workspace=? AND account=?", SCOPE)
    else:
        raise ValueError(mode)
    os._exit(71)  # No close/finalizers/checkpoint; intentional abrupt process exit.


def snapshot(db):
    return {
        "accounts": [dict(zip(("workspace", "account", "generation", "checkpoint", "client_position"), r))
                     for r in db.execute("SELECT * FROM account ORDER BY workspace,account")],
        "intake": [list(r) for r in db.execute("SELECT * FROM intake ORDER BY workspace,account,transition")],
        "observations": [list(r) for r in db.execute("SELECT * FROM observation ORDER BY workspace,account,transition")],
        "integrity": db.execute("PRAGMA integrity_check").fetchone()[0],
        "foreign_key_violations": [list(r) for r in db.execute("PRAGMA foreign_key_check")],
    }


def run():
    scratch = Path(tempfile.mkdtemp(prefix="PROTOTYPE-WIPEME-televault-intake-"))
    observations = []
    for mode in ["receipt-before-journal", "journal-before-commit", "first-item-committed",
                 "all-intake-committed", "projection-before-commit", "projection-committed",
                 "unsafe-bulk-position"]:
        path = scratch / (mode + ".sqlite")
        initialize(path)
        result = subprocess.run([sys.executable, str(Path(__file__).resolve()), "--child", str(path), mode])
        db = connect(path)
        before = snapshot(db)
        project(db)  # Recovery replays durable intake only; never invents Telegram input.
        after = snapshot(db)
        observations.append({"case": mode, "child_exit": result.returncode,
                             "after_reopen": before, "after_projection_recovery": after})
        db.close()

    path = scratch / "ownership-and-scopes.sqlite"
    initialize(path)
    db = connect(path)
    db.execute("UPDATE account SET generation=2 WHERE workspace=? AND account=?", SCOPE)
    old_owner_accepted = save_intake(db, EVENTS, generation=1)
    wrong_scope_accepted = save_intake(db, EVENTS, scope=("foreign-workspace", "pine"), generation=2)
    new_owner_accepted = save_intake(db, EVENTS, generation=2)
    save_intake(db, EVENTS[1:2], generation=2)  # Same synthetic transition, not payload hashing.
    save_intake(db, [(1, "independent cedar", None)], scope=("workshop", "cedar"))
    save_intake(db, [(1, "independent studio", None)], scope=("studio", "pine"))
    project(db)
    observations.append({"case": "owner-fence-and-independent-scopes",
                         "old_owner_accepted": old_owner_accepted,
                         "unknown_workspace_accepted": wrong_scope_accepted,
                         "current_owner_accepted": new_owner_accepted,
                         "state": snapshot(db)})
    settings = {p: db.execute("PRAGMA " + p).fetchone()[0]
                for p in ["journal_mode", "synchronous", "foreign_keys", "busy_timeout"]}
    db.close()
    print(json.dumps({
        "purpose": "Throwaway local SQLite process-exit observations, not Telegram runtime evidence",
        "environment": {"python": platform.python_version(), "sqlite": sqlite3.sqlite_version,
                        "os": platform.system(), "os_release": platform.release(),
                        "os_version": platform.version(), "machine": platform.machine()},
        "settings_read_back": settings,
        "scratch_directory": scratch.name,
        "limitations": ["No power-loss, kernel, filesystem, hardware or volume-encryption test",
                        "No Grammers, TDLib, Telegram connection, source replay or media bytes",
                        "Synthetic contiguous counter and stable transition IDs; not MTProto state",
                        "SQL scope supplied by a trusted adapter; not an authorization middleware test",
                        "Python SQLite build is not a selected Rust package or release build"],
        "observations": observations}, indent=2))


if __name__ == "__main__":
    if len(sys.argv) > 1 and sys.argv[1] == "--child":
        child(Path(sys.argv[2]), sys.argv[3])
    else:
        run()
