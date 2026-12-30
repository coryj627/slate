-- Migration 046: links, citations and block ids come from `note_syntax` too.
--
-- None begins in HTML, or in the address or title of a link, and a citation
-- owns no wikilink. A backtick, `$` or bracket in a comment pairs with nothing
-- after the comment. No table changes.
--
-- Force the scanner's slow path, so that notes that have not changed get their
-- links anew. The old rows stay readable until then.
UPDATE files SET size_bytes = -1;
