CREATE TABLE IF NOT EXISTS saves (name TEXT PRIMARY KEY, data TEXT NOT NULL, modified INTEGER NOT NULL);
CREATE TABLE IF NOT EXISTS backups (id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL, data TEXT NOT NULL, created INTEGER NOT NULL);
CREATE INDEX IF NOT EXISTS backups_by_name ON backups (name, created);
CREATE TABLE IF NOT EXISTS meta (key TEXT PRIMARY KEY, value TEXT NOT NULL);

-- the 2nd, 3rd... part of a save too big for one value even shrunk
-- (11 Dec 2026); the saves row holds "parts:<n>:<first part>". Backups of a
-- split save point at the newest parts.
CREATE TABLE IF NOT EXISTS save_parts (
  name TEXT NOT NULL,
  idx INTEGER NOT NULL,
  data TEXT NOT NULL,
  PRIMARY KEY (name, idx)
);
