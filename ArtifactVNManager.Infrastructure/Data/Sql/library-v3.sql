CREATE TABLE pending_backdrop_deletions
(
    game_id TEXT NOT NULL REFERENCES games(id) ON DELETE CASCADE,
    path TEXT NOT NULL,
    PRIMARY KEY (game_id, path)
);

PRAGMA user_version = 3;
