PRAGMA journal_mode = WAL;
PRAGMA synchronous = NORMAL;
PRAGMA temp_store = MEMORY;
PRAGMA cache_size = -8000;
PRAGMA busy_timeout = 3000;
PRAGMA foreign_keys = ON;

CREATE TABLE IF NOT EXISTS systems (
  name        TEXT PRIMARY KEY,
  game_count  INTEGER NOT NULL DEFAULT 0,
  seen_at     INTEGER NOT NULL
);

CREATE TABLE IF NOT EXISTS games (
  id            TEXT PRIMARY KEY,
  system        TEXT NOT NULL,
  name          TEXT NOT NULL,
  title         TEXT NOT NULL,
  year          TEXT,
  manufacturer  TEXT,
  genre         TEXT,
  rating        TEXT,
  players       TEXT,
  wheel         TEXT,
  art           TEXT,
  video         TEXT,
  wheel_src     TEXT,
  art_src       TEXT,
  video_src     TEXT,
  search        TEXT NOT NULL,
  seen_at       INTEGER NOT NULL
);
CREATE INDEX IF NOT EXISTS ix_games_system ON games(system);
CREATE INDEX IF NOT EXISTS ix_games_title ON games(title COLLATE NOCASE);

CREATE TABLE IF NOT EXISTS guests (
  id          TEXT PRIMARY KEY,
  name        TEXT NOT NULL,
  token_hash  TEXT NOT NULL UNIQUE,
  remote      INTEGER NOT NULL DEFAULT 0,
  is_host     INTEGER NOT NULL DEFAULT 0,
  revoked     INTEGER NOT NULL DEFAULT 0,
  created_at  INTEGER NOT NULL,
  last_seen   INTEGER NOT NULL
);

CREATE TABLE IF NOT EXISTS queue (
  id          INTEGER PRIMARY KEY AUTOINCREMENT,
  session_id  TEXT NOT NULL,
  game_id     TEXT NOT NULL,
  guest_id    TEXT NOT NULL,
  status      TEXT NOT NULL,
  pos         REAL NOT NULL,
  added_at    INTEGER NOT NULL,
  started_at  INTEGER,
  ended_at    INTEGER
);
CREATE INDEX IF NOT EXISTS ix_queue_status ON queue(session_id, status);

CREATE TABLE IF NOT EXISTS queue_players (
  queue_id   INTEGER NOT NULL REFERENCES queue(id) ON DELETE CASCADE,
  guest_id   TEXT NOT NULL,
  joined_at  INTEGER NOT NULL,
  PRIMARY KEY (queue_id, guest_id)
);

CREATE TABLE IF NOT EXISTS votes (
  queue_id  INTEGER NOT NULL REFERENCES queue(id) ON DELETE CASCADE,
  guest_id  TEXT NOT NULL,
  PRIMARY KEY (queue_id, guest_id)
);

CREATE TABLE IF NOT EXISTS scores (
  id          INTEGER PRIMARY KEY AUTOINCREMENT,
  game_id     TEXT NOT NULL,
  initials    TEXT NOT NULL,
  score       INTEGER NOT NULL,
  guest_id    TEXT,
  session_id  TEXT NOT NULL,
  created_at  INTEGER NOT NULL
);
CREATE INDEX IF NOT EXISTS ix_scores_game ON scores(game_id, score DESC);

CREATE TABLE IF NOT EXISTS kv (
  key    TEXT PRIMARY KEY,
  value  TEXT NOT NULL
);
