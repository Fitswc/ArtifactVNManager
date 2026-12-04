CREATE TABLE IF NOT EXISTS games (
    id TEXT NOT NULL PRIMARY KEY,
    vndb_id TEXT,
    external_source TEXT,
    external_id TEXT,
    title TEXT NOT NULL,
    original_title TEXT,
    translated_title TEXT,
    developer TEXT,
    release_date TEXT,
    metadata_language TEXT,
    cover_path TEXT,
    banner_path TEXT,
    install_dir TEXT,
    executable_path TEXT,
    local_status TEXT NOT NULL DEFAULT 'not_installed',
    launch_args TEXT,
    monitored_process_name TEXT,
    walkthrough_path TEXT,
    notes_file_path TEXT NOT NULL,
    use_locale_emulator INTEGER NOT NULL DEFAULT 0,
    run_as_admin INTEGER NOT NULL DEFAULT 0,
    high_dpi_override INTEGER NOT NULL DEFAULT 0,
    enable_magpie INTEGER NOT NULL DEFAULT 0,
    mute_in_background INTEGER NOT NULL DEFAULT 0,
    wine_runner_path TEXT,
    wine_prefix_path TEXT,
    wine_env_vars TEXT,
    save_dir TEXT,
    status TEXT NOT NULL DEFAULT 'want_to_play',
    rating REAL CHECK (rating BETWEEN 0 AND 10),
    total_playtime_sec INTEGER NOT NULL DEFAULT 0,
    last_played_at TEXT,
    created_at TEXT NOT NULL,
    updated_at TEXT NOT NULL
);
CREATE TABLE IF NOT EXISTS tags (
    id INTEGER PRIMARY KEY,
    name TEXT NOT NULL UNIQUE,
    translated_name TEXT,
    category TEXT
);
CREATE TABLE IF NOT EXISTS game_tags (
    game_id TEXT NOT NULL REFERENCES games(id) ON DELETE CASCADE,
    tag_id INTEGER NOT NULL REFERENCES tags(id) ON DELETE CASCADE,
    PRIMARY KEY (game_id, tag_id)
);
CREATE TABLE IF NOT EXISTS collections (
    id TEXT NOT NULL PRIMARY KEY,
    name TEXT NOT NULL,
    description TEXT,
    created_at TEXT NOT NULL
);
CREATE TABLE IF NOT EXISTS collection_games (
    collection_id TEXT NOT NULL REFERENCES collections(id) ON DELETE CASCADE,
    game_id TEXT NOT NULL REFERENCES games(id) ON DELETE CASCADE,
    PRIMARY KEY (collection_id, game_id)
);
CREATE TABLE IF NOT EXISTS showcase_media (
    id TEXT NOT NULL PRIMARY KEY,
    game_id TEXT REFERENCES games(id) ON DELETE SET NULL,
    title TEXT NOT NULL,
    media_type TEXT NOT NULL,
    file_path TEXT NOT NULL,
    thumbnail_path TEXT,
    description TEXT,
    is_featured INTEGER NOT NULL DEFAULT 1,
    sort_order INTEGER NOT NULL DEFAULT 0,
    created_at TEXT NOT NULL
);

CREATE TABLE IF NOT EXISTS pending_game_removals (
    game_id TEXT NOT NULL PRIMARY KEY
);
CREATE TABLE IF NOT EXISTS pending_backdrop_deletions (
    game_id TEXT NOT NULL REFERENCES games(id) ON DELETE CASCADE,
    path TEXT NOT NULL,
    PRIMARY KEY (game_id, path)
);
CREATE TABLE IF NOT EXISTS committed_library_file_writes (
    id TEXT NOT NULL PRIMARY KEY
);

PRAGMA user_version = 4;
