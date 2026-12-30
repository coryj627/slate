-- Migration 047: a note that starts with two `---` lines has an empty
-- properties block, and all below them is its text. A table with `---` under it
-- is no heading, and a comment holds none. No table changes.
--
-- Force the scanner's slow path, so that notes that have not changed get their
-- rows anew. The old rows stay readable until then.
UPDATE files SET size_bytes = -1;
