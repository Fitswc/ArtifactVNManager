INSERT INTO games (id, vndb_id, external_source, external_id, title, original_title, translated_title, developer,
                   release_date, rating,
                   cover_path, banner_path, install_dir, executable_path, launch_args, status, local_status,
                   walkthrough_path, monitored_process_name, metadata_language, notes_file_path, created_at, updated_at)
VALUES ($id, $vndb_id, $external_source, $external_id, $title, $original, $translation, $developer, $release_date,
        $rating,
        $cover, $banner, $directory, $executable, $arguments, $status, $local_status,
        $walkthrough, $process_name, $metadata_language, $notes, $now, $now);
