SELECT g.id,
       g.title,
       g.original_title,
       g.translated_title,
       g.developer,
       g.release_date,
       g.rating,
       g.cover_path,
       g.banner_path,
       g.install_dir,
       g.executable_path,
       g.launch_args,
       g.created_at,
       g.total_playtime_sec,
       (SELECT json_group_array(names.name)
        FROM (SELECT COALESCE(t.translated_name, t.name) AS name
              FROM game_tags AS gt
                       JOIN tags AS t ON t.id = gt.tag_id
              WHERE gt.game_id = g.id
              ORDER BY t.id) AS names) AS tags,
       g.status,
       g.vndb_id,
       g.external_source,
       g.external_id
FROM games AS g
ORDER BY g.last_played_at DESC, g.created_at DESC, g.id;
