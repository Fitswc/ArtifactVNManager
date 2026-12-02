INSERT INTO tags(name)
VALUES ($name)
ON CONFLICT(name) DO NOTHING;
INSERT INTO game_tags(game_id, tag_id)
SELECT $id, id
FROM tags
WHERE name = $name
ON CONFLICT(game_id, tag_id) DO NOTHING;
