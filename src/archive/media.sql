CREATE TABLE media_store_state (
    id INTEGER PRIMARY KEY CHECK (id = 1)
) STRICT;

CREATE TABLE retained_original (
    media_id INTEGER PRIMARY KEY REFERENCES captured_media,
    job_id INTEGER NOT NULL UNIQUE REFERENCES archive_jobs,
    object_key TEXT NOT NULL UNIQUE CHECK (length(object_key) = 32),
    phase INTEGER NOT NULL DEFAULT 1 CHECK (phase BETWEEN 1 AND 5),
    received INTEGER NOT NULL DEFAULT 0 CHECK (received >= 0),
    checked INTEGER NOT NULL DEFAULT 0 CHECK (checked BETWEEN 0 AND received),
    reserved INTEGER NOT NULL DEFAULT 0 CHECK (reserved >= 0),
    manifest BLOB NOT NULL CHECK (length(manifest) = 32),
    source_variant BLOB CHECK (length(source_variant) = 32),
    refreshed_locator BLOB,
    damaged INTEGER NOT NULL DEFAULT 0 CHECK (damaged IN (0, 1)),
    safe_type INTEGER CHECK (safe_type BETWEEN 1 AND 5),
    CHECK (phase IN (1, 2, 4) OR checked = received),
    CHECK (phase = 1 OR reserved = 0)
) STRICT;

CREATE TABLE retained_chunk (
    media_id INTEGER NOT NULL REFERENCES retained_original,
    offset INTEGER NOT NULL CHECK (offset >= 0),
    len INTEGER NOT NULL CHECK (len BETWEEN 1 AND 524288),
    digest BLOB NOT NULL CHECK (length(digest) = 32),
    PRIMARY KEY (media_id, offset)
) STRICT;
