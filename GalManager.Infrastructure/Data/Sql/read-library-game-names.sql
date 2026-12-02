SELECT title, original_title, translated_title
FROM games
WHERE $exclude IS NULL
   OR id <> $exclude;
