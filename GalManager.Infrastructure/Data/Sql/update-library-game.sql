UPDATE games
SET title            = $title,
    original_title   = $original,
    translated_title = $translation,
    developer        = $developer,
    release_date     = $release_date,
    rating           = $rating,
    cover_path       = $cover,
    banner_path      = $banner,
    install_dir      = $directory,
    executable_path  = $executable,
    launch_args      = $arguments,
    status           = $status,
    local_status     = $local_status,
    updated_at       = $now
WHERE id = $id;
