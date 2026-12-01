SELECT id
FROM games
WHERE cover_path = 'cache/covers/' || id || '.img';
