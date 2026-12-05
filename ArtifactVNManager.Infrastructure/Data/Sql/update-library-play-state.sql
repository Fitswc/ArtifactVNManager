UPDATE games
SET status     = COALESCE($status, status),
    rating     = COALESCE($rating, rating),
    updated_at = $now
WHERE id = $id
  AND ($vndb_id IS NULL OR vndb_id = $vndb_id);
