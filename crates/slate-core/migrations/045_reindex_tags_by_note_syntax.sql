-- Migration 045: tags come from `note_syntax` (#2323).
--
-- A backtick or `$` in a comment pairs with nothing after the comment, and a
-- citation owns its text also when it holds code. In rare notes that gives other
-- tags. No table changes.
--
-- Force the scanner's slow path, so that notes that have not changed get their
-- tags anew. The old rows stay readable until then.
UPDATE files SET size_bytes = -1;
