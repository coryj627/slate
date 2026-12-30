-- Migration 044: comments and tags follow one rule (#2313).
--
-- A `%%` in inline code or a formula opens no comment any more, so a tag that
-- was taken for hidden is one. And the address of a link, HTML and a formula
-- hold no tag. No table changes.
--
-- Force the scanner's slow path, so that notes that have not changed get their
-- tags anew. The old rows stay readable until then.
UPDATE files SET size_bytes = -1;
