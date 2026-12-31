-- Migration 048: the backslash of `\|` is no part of a wikilink's target (#2359),
-- an id on a nested list item names that item, with all that is under it
-- (#2360), and a second `[[` ends a link that was left open (#2361). No table
-- changes.
--
-- Force the scanner's slow path, so that notes that have not changed get their
-- links and block ids anew. The old rows stay readable until then.
UPDATE files SET size_bytes = -1;
