SELECT title,
       original_title,
       translated_title,
       developer,
       release_date,
       rating,
       cover_path,
       banner_path,
       install_dir,
       executable_path,
       launch_args,
       status,
       local_status,
       walkthrough_path,
       monitored_process_name,
       metadata_language
FROM games
WHERE id = $id;
