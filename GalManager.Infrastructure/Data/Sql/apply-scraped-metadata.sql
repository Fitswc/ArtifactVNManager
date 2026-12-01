UPDATE games
SET vndb_id          = $vndb_id,
    external_source  = $external_source,
    external_id      = $external_id,
    title            = $title,
    original_title   = $original,
    translated_title = $translation,
    developer        = $developer,
    release_date     = $release_date,
    rating           = $rating,
    cover_path       = $cover,
    updated_at       = $now
WHERE id = $id;
