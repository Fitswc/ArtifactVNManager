INSERT INTO games (id, title, original_title, translated_title, developer, release_date, rating,
                   cover_path, banner_path, install_dir, executable_path, launch_args, local_status,
                   total_playtime_sec, last_played_at, notes_file_path, created_at, updated_at)
VALUES ('played', '海风经过的站台', '潮風の駅', '海风站台', '白潮工作室', '2023-09-14', 8.5,
        'art/cover.webp', $banner, $installDir, $executable, '--windowed', 'installed',
        3605, '2026-11-29T18:00:00Z', 'notes/played.md', '2026-10-01', '2026-11-29');

INSERT INTO games (id, title, cover_path, banner_path, notes_file_path, created_at, updated_at)
VALUES ('older', '黄昏车票', NULL, NULL, 'notes/older.md', '2026-11-20', '2026-11-20'),
       ('newer', '四月来信', '   ', '../outside.webp', 'notes/newer.md', '2026-11-30', '2026-11-30');

INSERT INTO tags (id, name, translated_name)
VALUES (2, '日常', NULL),
       (1, 'Seaside', '海边');

INSERT INTO game_tags (game_id, tag_id)
VALUES ('played', 2),
       ('played', 1);
