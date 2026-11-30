UPDATE games
SET total_playtime_sec     = 123,
    monitored_process_name = 'custom'
WHERE id = $id;
