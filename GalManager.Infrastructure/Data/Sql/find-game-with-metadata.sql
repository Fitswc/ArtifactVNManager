SELECT title
FROM games
WHERE ((external_source = $source AND external_id = $id)
    OR ($source = 'vndb' AND vndb_id = $id))
  AND ($exclude IS NULL OR id <> $exclude)
LIMIT 1;
