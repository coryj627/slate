-- Migration 043: nothing in code or a formula is a link, a citation or a
-- block id, and a heading can hold a block id (#2308, #2309).
--
-- `kind` takes 'heading' too. SQLite can't change a CHECK in place, so the
-- table is built again. Two rules of 011 change with it, both to match
-- Obsidian: of two equal ids in a file, the last one counts, not the first,
-- and an id in code or a formula is no id.
CREATE TABLE blocks_new (
    file_id      INTEGER NOT NULL REFERENCES files(id) ON DELETE CASCADE,
    ordinal      INTEGER NOT NULL,
    block_id     TEXT NOT NULL,
    kind         TEXT NOT NULL
                 CHECK (kind IN ('paragraph', 'list_item', 'blockquote', 'heading')),
    line_start   INTEGER NOT NULL,
    line_end     INTEGER NOT NULL,
    byte_start   INTEGER NOT NULL,
    byte_end     INTEGER NOT NULL,
    text_preview TEXT NOT NULL DEFAULT '',
    PRIMARY KEY (file_id, ordinal)
);
INSERT INTO blocks_new
    (file_id, ordinal, block_id, kind, line_start, line_end, byte_start, byte_end, text_preview)
    SELECT file_id, ordinal, block_id, kind, line_start, line_end, byte_start, byte_end, text_preview
    FROM blocks;
DROP TABLE blocks;
ALTER TABLE blocks_new RENAME TO blocks;
-- One row for an id in a file, as in 011.
CREATE UNIQUE INDEX idx_blocks_lookup ON blocks(file_id, block_id);

-- Force the scanner's slow path, so that the false links, citations and block
-- ids of unchanged notes go. The old rows stay readable until then.
UPDATE files SET size_bytes = -1;
