UPDATE games
SET total_playtime_sec = total_playtime_sec + $seconds
WHERE id = $id RETURNING total_playtime_sec;
