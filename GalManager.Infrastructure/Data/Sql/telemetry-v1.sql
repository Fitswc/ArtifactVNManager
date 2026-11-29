CREATE TABLE IF NOT EXISTS play_sessions (
    id TEXT NOT NULL PRIMARY KEY,
    game_id TEXT NOT NULL,
    started_at TEXT NOT NULL,
    ended_at TEXT NOT NULL,
    duration_sec INTEGER NOT NULL,
    source TEXT NOT NULL DEFAULT 'launcher'
);
CREATE TABLE IF NOT EXISTS save_backups (
    id TEXT NOT NULL PRIMARY KEY,
    game_id TEXT NOT NULL,
    backup_file_path TEXT NOT NULL,
    file_size_bytes INTEGER,
    note TEXT,
    created_at TEXT NOT NULL
);

PRAGMA user_version = 1;
