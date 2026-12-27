// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

//! Diagram pipeline for Milestone K (#219).
//!
//! Walks a Markdown source for fenced `mermaid` blocks. For each
//! block, attempts to render to SVG via `mermaid-rs-renderer` and
//! generates a structured natural-language description for AT (the
//! sighted-user fallback is the rendered SVG; the AT description is
//! what makes the diagram intelligible at all).
//!
//! The renderer is "early-stage but viable" per the locked
//! architecture decisions (`05` §2.4); failure surfaces as a typed
//! `DiagramRenderStatus::RenderFailed` plus the source text so AT
//! users at least hear the raw Mermaid syntax. We never panic on
//! malformed source.

use std::time::{Duration, Instant};

/// Which diagramming dialect a block uses.
///
/// V1 supports Mermaid only. PlantUML / D2 / Graphviz are V1.x.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum DiagramDialect {
    Mermaid,
}

/// Render outcome.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum DiagramRenderStatus {
    /// `svg` is populated and renders correctly.
    Ok,
    /// The dialect is one we understand but this specific diagram
    /// kind isn't yet supported by the renderer. `reason` gives the
    /// renderer's explanation for surfacing to the user.
    UnsupportedDialect { reason: String },
    /// The renderer threw an error mid-render. Source is preserved
    /// so AT users can still read the raw text.
    RenderFailed { message: String },
}

/// Raw fenced ` ```mermaid ` block before rendering.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct RawDiagramBlock {
    pub source: String,
    pub dialect: DiagramDialect,
    /// 1-based line number of the fence opener.
    pub line: u32,
    /// Byte offset of the fence opener in the host source.
    pub byte_offset: u32,
}

/// Rendered diagram block.
///
/// `structured_description` is non-empty even on render failure so
/// AT users always get something to read.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct DiagramBlock {
    pub source: String,
    pub dialect: DiagramDialect,
    pub svg: Option<Vec<u8>>,
    /// Reserved for future PNG fallback path (V1.x). Always `None`
    /// in the current build since the Mac SVG path is well-supported.
    pub png_fallback: Option<Vec<u8>>,
    pub structured_description: String,
    pub render_status: DiagramRenderStatus,
    pub line: u32,
    pub byte_offset: u32,
}

/// Walk `source` and return every Mermaid block in document order.
///
/// Recognises fenced code blocks whose language tag is exactly
/// `mermaid` (case-insensitive). Other code blocks fall through to
/// the code pipeline.
pub fn extract_diagram_blocks(source: &str) -> Vec<RawDiagramBlock> {
    use pulldown_cmark::{CodeBlockKind, Event, Options, Parser as MdParser, Tag, TagEnd};

    let mut out: Vec<RawDiagramBlock> = Vec::new();
    let mut in_mermaid = false;
    let mut current_buffer = String::new();
    let mut current_start: Option<usize> = None;
    // #387: O(n) incremental line numbering — mermaid block starts arrive
    // in document order, so count newlines once over the source.
    let mut lines = crate::line_index::LineTracker::new(source);

    let parser = MdParser::new_ext(source, Options::ENABLE_STRIKETHROUGH).into_offset_iter();
    for (event, range) in parser {
        match event {
            Event::Start(Tag::CodeBlock(CodeBlockKind::Fenced(tag)))
                if tag.trim().eq_ignore_ascii_case("mermaid") =>
            {
                in_mermaid = true;
                current_buffer.clear();
                current_start = Some(range.start);
            }
            Event::End(TagEnd::CodeBlock) if in_mermaid => {
                let start = current_start.take().unwrap_or(0);
                out.push(RawDiagramBlock {
                    source: std::mem::take(&mut current_buffer),
                    dialect: DiagramDialect::Mermaid,
                    line: lines.line_at(start),
                    byte_offset: start as u32,
                });
                in_mermaid = false;
            }
            Event::Text(s) if in_mermaid => {
                current_buffer.push_str(&s);
            }
            _ => {}
        }
    }
    out
}

/// Render a raw block to its full `DiagramBlock` shape.
///
/// SVG rendering is via `mermaid-rs-renderer`; failures surface as
/// `RenderFailed` (never as panics). The structured description is
/// always populated, derived from the source itself even on render
/// failure — that's the AT-facing contract.
pub fn render_diagram(raw: &RawDiagramBlock) -> DiagramBlock {
    render_diagram_within(raw, DiagramBudgets::default())
}

/// [`render_diagram`] under `budgets`: the per-diagram time budget and the
/// abandoned-render cap bound the render itself.
fn render_diagram_within(raw: &RawDiagramBlock, budgets: DiagramBudgets) -> DiagramBlock {
    render_diagram_attempt(raw, budgets, None).block
}

/// One render's block, and whether its outcome is transient: a render
/// refused while earlier renders run on (#1580), or stopped or refused by a
/// time budget (#2152), says nothing final about the note, so the session
/// does not cache it.
struct DiagramAttempt {
    block: DiagramBlock,
    transient: bool,
}

/// The render under `budgets` and, inside a note, before the note's render
/// deadline.
fn render_diagram_attempt(
    raw: &RawDiagramBlock,
    budgets: DiagramBudgets,
    note_deadline: Option<Instant>,
) -> DiagramAttempt {
    let description = structured_description(&raw.source, raw.dialect);
    let (svg, status, transient) = match raw.dialect {
        DiagramDialect::Mermaid => {
            render_mermaid_with_validation(&raw.source, budgets, note_deadline)
        }
    };
    DiagramAttempt {
        block: DiagramBlock {
            source: raw.source.clone(),
            dialect: raw.dialect,
            svg,
            png_fallback: None,
            structured_description: description,
            render_status: status,
            line: raw.line,
            byte_offset: raw.byte_offset,
        },
        transient,
    }
}

/// Per-note render budget (W3-3, the W3-2 round-5 precedent applied
/// at design time): reading projections cap at 2,000 blocks, so
/// diagrams past that count can never all be displayed — rendering
/// them through mermaid-rs-renderer is unbounded work a dense
/// adversarial note can weaponize. Over-budget blocks keep source,
/// position, and a real structured description with a typed
/// `RenderFailed` status, so hosts render source-in-range fallbacks —
/// never silently absent.
pub const MAX_RENDERED_DIAGRAMS_PER_NOTE: usize = 2_000;

/// Per-diagram source cap, checked BEFORE the renderer runs. Real
/// Mermaid sources are hundreds of bytes; no legitimate authored
/// diagram approaches 64 KiB.
pub const MAX_DIAGRAM_SOURCE_BYTES: usize = 64 * 1024;

/// Per-diagram OUTPUT cap, checked after the renderer returns
/// (round 1: the source cap does not bound the EXPANSION — a small
/// source can legally render a large SVG, and 2,000 of them would
/// cross the FFI as gigabytes). Real Mermaid SVGs are tens of
/// kilobytes; over-cap output is dropped and the block degrades to
/// the typed shape with description and source intact.
pub const MAX_DIAGRAM_SVG_BYTES: usize = 2 * 1024 * 1024;

/// Aggregate retained-SVG cap per call: the total artifact payload a
/// single `get_diagram_blocks` may marshal. Once drained, later
/// blocks keep description and source but carry no SVG.
pub const MAX_RETAINED_SVG_BYTES_PER_NOTE: usize = 8 * 1024 * 1024;

/// Longest one diagram's render is waited on (#1580, XD3). The render
/// is super-linear in its input with mermaid-rs-renderer 0.3.1 (release,
/// Linux, the issue's measurements): a 500-step chain takes about 1 s,
/// 1,000 steps 3.6 s, 2,000 steps 7.6 s and a 64 KiB chain 17 s. An
/// authored diagram stays far under it; a note built to stall the
/// reading view cannot hold a refresh past it.
pub const MAX_RENDER_TIME_PER_DIAGRAM: Duration = Duration::from_secs(5);

/// Longest one note's renders are waited on in all: four diagrams at the
/// per-diagram budget. A render's wait is cut to what is left of it, and
/// past it the remaining diagrams degrade without rendering.
pub const MAX_RENDER_TIME_PER_NOTE: Duration = Duration::from_secs(20);

/// Most renders abandoned past their budget that may still run in the
/// background. An abandoned render keeps its thread, a core and its
/// memory until it ends, and it shares mermaid-rs-renderer's
/// process-global text measurer (locked per measurement) with every
/// render after it; while this many are still running, a new render is
/// refused instead of adding to them. The check precedes the spawn, so
/// callers rendering at the same moment can each start one more.
pub const MAX_ABANDONED_RENDERS: usize = 2;

/// Longest the renderer's one-time warm-up is waited on (#2131). The
/// first measurement of a font family that mermaid-rs-renderer 0.3.1 has
/// not cached on disk makes it read the system fonts while it holds its
/// process-wide text measurer, and every render waits on that lock. The
/// warm-up measures a family no disk cache holds, so every process on
/// every OS reads them once, here. The cost is the
/// machine's (its fonts, its disk, its load), never a note's, so the
/// warm-up draws a fixed one-node diagram once, before any diagram's or
/// note's clock starts.
///
/// The first call in a process that renders a diagram may wait this long
/// on the warm-up and then `MAX_RENDER_TIME_PER_NOTE` on the note: 50 s
/// at most, once. Calls that arrive while the warm-up runs wait for what
/// is left of it.
pub const MAX_RENDERER_WARM_UP_TIME: Duration = Duration::from_secs(30);

/// Most `url(` references one attribute value or `<style>` declaration
/// of a rendered diagram may carry. Mermaid style values (`style`,
/// `classDef`, `linkStyle`) reach the SVG verbatim and every host's SVG
/// decoder parses them. A paint takes one reference and a fallback, so
/// no diagram needs more.
const MAX_STYLE_URL_REFERENCES: usize = 8;

/// Deepest bracket nesting one attribute value or `<style>` block of a
/// rendered diagram may carry, for the same reason.
const MAX_STYLE_VALUE_NESTING: usize = 16;

/// The per-call budget set, injectable for tests.
#[derive(Debug, Clone, Copy)]
struct DiagramBudgets {
    max_rendered: usize,
    max_source_bytes: usize,
    max_svg_bytes: usize,
    max_retained_svg_bytes: usize,
    max_render_time_per_diagram: Duration,
    max_render_time_per_note: Duration,
    max_abandoned_renders: usize,
    max_warm_up_time: Duration,
    /// The process's warm-up; a fact gives its own, still cold.
    warm_up: &'static RendererWarmUp,
}

impl Default for DiagramBudgets {
    fn default() -> Self {
        Self {
            max_rendered: MAX_RENDERED_DIAGRAMS_PER_NOTE,
            max_source_bytes: MAX_DIAGRAM_SOURCE_BYTES,
            max_svg_bytes: MAX_DIAGRAM_SVG_BYTES,
            max_retained_svg_bytes: MAX_RETAINED_SVG_BYTES_PER_NOTE,
            max_render_time_per_diagram: MAX_RENDER_TIME_PER_DIAGRAM,
            max_render_time_per_note: MAX_RENDER_TIME_PER_NOTE,
            max_abandoned_renders: MAX_ABANDONED_RENDERS,
            max_warm_up_time: MAX_RENDERER_WARM_UP_TIME,
            warm_up: &RENDERER_WARM_UP,
        }
    }
}

/// The diagram the warm-up draws: one node, so one text measurement.
const RENDERER_WARM_UP_SOURCE: &str = "flowchart LR\nA";

/// A font family no machine has. Its measurement misses the renderer's
/// disk font cache, which keeps only faces it found, so it reads the
/// system fonts on every machine, cache or not. Measuring only the
/// default family could be served from that cache and leave the scan to
/// the first diagram that needs a family the cache lacks (an
/// entity-relationship badge's, say), inside that diagram's budget.
const RENDERER_WARM_UP_FONT_FAMILY: &str = "slate-renderer-warm-up";

/// The warm-up's renders, drawn by mermaid-rs-renderer.
fn warm_the_renderer() {
    warm_the_renderer_with(&mut |source, options| {
        let _ = mermaid_rs_renderer::render_with_options(source, options);
    });
}

/// The warm-up's renders: the unknown family's, which reads the system
/// fonts, then the default family's, which loads its face. What they
/// return is not needed.
fn warm_the_renderer_with(render: &mut dyn FnMut(&str, mermaid_rs_renderer::RenderOptions)) {
    let mut options = mermaid_rs_renderer::RenderOptions::default();
    options.theme.font_family = RENDERER_WARM_UP_FONT_FAMILY.to_owned();
    render(RENDERER_WARM_UP_SOURCE, options);
    render(
        RENDERER_WARM_UP_SOURCE,
        mermaid_rs_renderer::RenderOptions::default(),
    );
}

/// The renderer's one-time warm-up in this process (#2131).
static RENDERER_WARM_UP: RendererWarmUp = RendererWarmUp::new();

#[derive(Debug, Clone, Copy)]
enum WarmUpState {
    Cold,
    Running { started: Instant },
    Warm,
}

/// One warm-up render, shared by every caller that arrives while it runs.
/// It ends warm whatever its render returned, as a render that measured
/// its label has paid for the fonts. Nothing makes a warm renderer cold
/// again. Fonts the warm-up's family did not need (an entity-relationship
/// diagram's badge has a family of its own) are still read by the first
/// diagram that needs them, inside its own budget; the system scan they
/// would start has already run here, on every OS.
#[derive(Debug)]
struct RendererWarmUp {
    state: std::sync::Mutex<WarmUpState>,
    finished: std::sync::Condvar,
}

impl RendererWarmUp {
    const fn new() -> Self {
        RendererWarmUp {
            state: std::sync::Mutex::new(WarmUpState::Cold),
            finished: std::sync::Condvar::new(),
        }
    }

    /// Whether the renderer may be used: `true` once the warm-up ended,
    /// `false` while it still runs past `bound` from its start. The first
    /// caller starts it; every caller waits on it for what is left of
    /// `bound`. A warm-up that could not start leaves the renderer cold for
    /// the next caller, and this one renders: its own render says why it
    /// could not run.
    fn ensure(&'static self, bound: Duration) -> bool {
        let mut state = self
            .state
            .lock()
            .unwrap_or_else(std::sync::PoisonError::into_inner);
        let started = match *state {
            WarmUpState::Warm => return true,
            WarmUpState::Running { started } => started,
            WarmUpState::Cold => {
                if !self.start() {
                    return true;
                }
                let started = Instant::now();
                *state = WarmUpState::Running { started };
                started
            }
        };
        let deadline = started.checked_add(bound);
        loop {
            if matches!(*state, WarmUpState::Warm) {
                return true;
            }
            let left = deadline.map_or(Duration::MAX, |deadline| {
                deadline.saturating_duration_since(Instant::now())
            });
            if left.is_zero() {
                return false;
            }
            state = self
                .finished
                .wait_timeout(state, left)
                .unwrap_or_else(std::sync::PoisonError::into_inner)
                .0;
        }
    }

    /// Starts the warm-up render on a thread of its own, as a render's.
    /// Called with `state` held, so the thread's end waits for it.
    fn start(&'static self) -> bool {
        #[cfg(test)]
        let seam = this_threads_render_seam();
        std::thread::Builder::new()
            .name("slate-diagram-warm-up".into())
            .stack_size(MERMAID_RENDER_STACK_BYTES)
            .spawn(move || {
                // Warm on every way out, panic included.
                let _warm = WarmOnDrop(self);
                let _ = std::panic::catch_unwind(std::panic::AssertUnwindSafe(|| {
                    #[cfg(test)]
                    if let Some(seam) = &seam {
                        let _ = seam(RENDERER_WARM_UP_SOURCE);
                        return;
                    }
                    warm_the_renderer();
                }));
            })
            .is_ok()
    }
}

/// Marks its warm-up ended when the warm-up thread ends.
struct WarmOnDrop(&'static RendererWarmUp);

impl Drop for WarmOnDrop {
    fn drop(&mut self) {
        *self
            .0
            .state
            .lock()
            .unwrap_or_else(std::sync::PoisonError::into_inner) = WarmUpState::Warm;
        self.0.finished.notify_all();
    }
}

/// The sentence a block shows when a time budget stopped its render
/// (#1580): `what` is `"diagram"` (this render ran past its budget),
/// `"note"` (the note's diagrams used theirs), `"busy"` (earlier renders
/// are still running past theirs, so this one was not started),
/// `"image"` (an SVG preview's decode ran past its budget, #1581),
/// `"image-busy"` (earlier decodes are still running past theirs, so this
/// one was not started), `"note-images"` (the SVG decodes of one view of
/// a note used their shared deadline, so this one was cut short or never
/// started, #1635) or `"image-cost"` (an SVG preview's guard estimated its
/// decode past the host's limit, so it was not started, #1610; `seconds`
/// is not used) or `"starting"` (the renderer's one-time warm-up ran past
/// its budget and is still running, so this render was not started,
/// #2131). Both hosts show it verbatim as the failed state's reason.
/// An unknown `what` reads as `"diagram"`.
pub fn render_time_exceeded_message(what: &str, seconds: u64) -> String {
    let unit = if seconds == 1 { "second" } else { "seconds" };
    match what {
        "starting" => format!(
            "Diagram not drawn: the diagram renderer took longer than {seconds} {unit} to start. \
             The source follows."
        ),
        "note" => format!(
            "Diagram not drawn: this note's diagrams used their {seconds}-second render budget. \
             The source follows."
        ),
        "busy" => format!(
            "Diagram not drawn: earlier diagrams are still rendering past their \
             {seconds}-second budget. The source follows."
        ),
        "image" => format!("Image not shown: decoding took longer than {seconds} {unit}."),
        "image-busy" => format!(
            "Image not shown: earlier images are still decoding past their \
             {seconds}-second budget."
        ),
        "note-images" => format!(
            "Image not shown: this note's images used their {seconds}-second decoding budget."
        ),
        "image-cost" => "Image not shown: it would take too long to decode.".to_owned(),
        _ => format!(
            "Diagram not drawn: rendering took longer than {seconds} {unit}. The source follows."
        ),
    }
}

/// A budget in the whole seconds its sentence names, rounded up so a
/// budget under a second is never called zero.
fn budget_seconds(budget: Duration) -> u64 {
    budget.as_secs() + u64::from(budget.subsec_nanos() > 0)
}

/// Render every extracted block under the per-note budgets — the
/// bounded entry `VaultSession::get_diagram_blocks` uses.
pub fn render_diagram_blocks(raws: &[RawDiagramBlock]) -> Vec<DiagramBlock> {
    render_diagram_blocks_bounded(raws, DiagramBudgets::default())
}

/// A note's rendered blocks, and whether any outcome among them is
/// transient (a render refused while earlier renders ran on, #1580, or
/// stopped or refused by a time budget, #2152).
pub(crate) struct RenderedDiagrams {
    pub(crate) blocks: Vec<DiagramBlock>,
    pub(crate) transient: bool,
}

/// [`render_diagram_blocks`] for `VaultSession::get_diagram_blocks`, which
/// caches a note's blocks only when nothing among them is transient.
pub(crate) fn render_diagram_blocks_for_cache(raws: &[RawDiagramBlock]) -> RenderedDiagrams {
    render_diagram_blocks_reporting(raws, DiagramBudgets::default())
}

/// Budget mechanism, injectable so the caps are testable without
/// pushing thousands of renders (or megabytes of output) through the
/// renderer. A pathological single render still allocates inside
/// `mermaid-rs-renderer` for its own call — that library exposes no
/// bounded sink — but nothing over-cap is RETAINED or marshalled.
fn render_diagram_blocks_bounded(
    raws: &[RawDiagramBlock],
    budgets: DiagramBudgets,
) -> Vec<DiagramBlock> {
    render_diagram_blocks_reporting(raws, budgets).blocks
}

fn render_diagram_blocks_reporting(
    raws: &[RawDiagramBlock],
    budgets: DiagramBudgets,
) -> RenderedDiagrams {
    let mut retained: usize = 0;
    let mut transient = false;
    // #2131: the renderer's one-time warm-up is not the note's time. Its
    // outcome is read again where each render would start.
    if raws
        .iter()
        .take(budgets.max_rendered)
        .any(|raw| raw.source.len() <= budgets.max_source_bytes && would_render(raw))
    {
        budgets.warm_up.ensure(budgets.max_warm_up_time);
    }
    // #1580: no render of this note is waited on past its deadline. Each
    // render's wait is the per-diagram budget or what is left of the
    // note's, whichever is shorter, and a render due past the deadline is
    // not started.
    let note_deadline = Instant::now().checked_add(budgets.max_render_time_per_note);
    let blocks = raws
        .iter()
        .enumerate()
        .map(|(index, raw)| {
            if raw.source.len() > budgets.max_source_bytes {
                return budget_degraded(raw, "diagram source exceeds the render budget");
            }
            if index >= budgets.max_rendered {
                return budget_degraded(raw, "diagram count exceeds the per-note render budget");
            }
            let attempt = render_diagram_attempt(raw, budgets, note_deadline);
            transient |= attempt.transient;
            let mut block = attempt.block;
            if let Some(svg) = &block.svg {
                if svg.len() > budgets.max_svg_bytes {
                    return budget_degraded(raw, "diagram output exceeds the render budget");
                }
                if retained + svg.len() > budgets.max_retained_svg_bytes {
                    block.svg = None;
                    block.render_status = DiagramRenderStatus::RenderFailed {
                        message: "diagram output exceeds the per-note retention budget".into(),
                    };
                    return block;
                }
                retained += svg.len();
            }
            block
        })
        .collect();
    RenderedDiagrams { blocks, transient }
}

/// The budget-degradation shape: a typed `RenderFailed` with the
/// description still computed from source (bounded by the Unknown
/// dump cap), so the host fallback contract stays uniform.
fn budget_degraded(raw: &RawDiagramBlock, message: &str) -> DiagramBlock {
    DiagramBlock {
        source: raw.source.clone(),
        dialect: raw.dialect,
        svg: None,
        png_fallback: None,
        structured_description: structured_description(&raw.source, raw.dialect),
        render_status: DiagramRenderStatus::RenderFailed {
            message: message.into(),
        },
        line: raw.line,
        byte_offset: raw.byte_offset,
    }
}

/// AT-facing description for a Mermaid source.
///
/// Reads the source's first non-blank line to classify the diagram
/// kind and the body to count steps / nodes. Doesn't aim for full
/// fidelity (that's a V1.x effort, possibly an upstream contribution
/// to mermaid-rs-renderer per the issue scope note) — the goal is
/// "AT user knows what they're looking at" instead of "image."
pub fn structured_description(source: &str, dialect: DiagramDialect) -> String {
    match dialect {
        DiagramDialect::Mermaid => mermaid_structured_description(source),
    }
}

/// How many messages, the interactions its name counts, a sequence
/// diagram's body holds, read as Mermaid's lexer reads the source the
/// author wrote, in one pass so its state carries across lines:
///
/// - `;` separates statements as a line break does, except the `;` that
///   ends an entity code (`#9829;`), which its docs offer for text;
/// - a `%%` comment, outside quotes, runs to the end of its line;
/// - an `accTitle:` or `accDescr:` value runs to the end of its line, and
///   an `accDescr { … }` block's text to its `}`, comments and all; a
///   block that never closes hides nothing.
///
/// Participants, actors, notes, blocks and activations are not
/// interactions (#1955 comment 6932916826). The pinned renderer draws a
/// little differently (no cross or async arrows; a description's arrows
/// drawn), which is its own gap: the name says what the diagram holds.
fn sequence_message_count(body: &str) -> usize {
    let mut count = 0;
    let mut at = 0;
    while at < body.len() {
        let rest = &body[at..];
        let lead = rest.len()
            - rest
                .trim_start_matches(|c: char| c.is_whitespace() || c == ';')
                .len();
        at += lead;
        let rest = &body[at..];
        if rest.is_empty() {
            break;
        }
        let line_end_from =
            |from: usize| body[from..].find('\n').map_or(body.len(), |end| from + end);
        let line_end = line_end_from(at);
        if let Some(open) = accessibility_field(rest, '{') {
            // The block's text runs to its `}`, on any later line.
            at = match rest[open..].find('}') {
                Some(close) => at + open + close + 1,
                None => line_end,
            };
            continue;
        }
        if let Some(value) = accessibility_field(rest, ':') {
            // White space after the `:`, line breaks included, is taken
            // (`\s*`); the value is the rest of the line it reaches.
            let after = &rest[value..];
            at = line_end_from(at + value + after.len() - after.trim_start().len());
            continue;
        }
        // After a keyword that opens Mermaid's ID or LINE state (a
        // participant, an activation, a block's heading), `%%` is text.
        let keyword = leading_word(rest).to_ascii_lowercase();
        if ID_KEYWORDS.contains(&keyword.as_str()) {
            // A participant's `@{ … }` configuration runs to its `}`,
            // across lines and `;`, and its alias follows it.
            let (end, _) = statement_end(body, at, line_end, true);
            if let Some(open) = body[at..end].find("@{") {
                let after = match body[at + open..].find('}') {
                    Some(close) => at + open + close + 1,
                    None => body.len(),
                };
                at = statement_end(body, after, line_end_from(after), true).1;
                continue;
            }
        }
        let percent_is_text =
            ID_KEYWORDS.contains(&keyword.as_str()) || LINE_KEYWORDS.contains(&keyword.as_str());
        let (end, next) = statement_end(body, at, line_end, percent_is_text);
        count += usize::from(is_sequence_message(body[at..end].trim()));
        at = next;
    }
    count
}

/// The keywords after which Mermaid's lexer reads an actor (its ID state).
const ID_KEYWORDS: &[&str] = &["participant", "actor", "destroy", "activate", "deactivate"];

/// The keywords whose heading Mermaid's lexer reads to the line's end, a
/// `;` or a `#` (its LINE state).
const LINE_KEYWORDS: &[&str] = &[
    "box", "loop", "rect", "opt", "alt", "else", "par", "par_over", "and", "critical", "option",
    "break",
];

/// The word a statement starts with, as Mermaid's keywords end: at the
/// first character that is not a letter, a digit or `_`.
fn leading_word(statement: &str) -> &str {
    let end = statement
        .find(|c: char| !(c.is_ascii_alphanumeric() || c == '_'))
        .unwrap_or(statement.len());
    &statement[..end]
}

/// Where an `accTitle` or `accDescr` field's value starts, when `rest`
/// opens one with `mark` (`:` for a one-line value, `{` for a block; only
/// `accDescr` has blocks): the keyword, any white space, line breaks
/// included as Mermaid's `\s*` takes them, then the mark.
fn accessibility_field(rest: &str, mark: char) -> Option<usize> {
    let fields: &[&str] = if mark == '{' {
        &["accdescr"]
    } else {
        &["acctitle", "accdescr"]
    };
    fields.iter().find_map(|field| {
        let head = rest.get(..field.len())?;
        if !head.eq_ignore_ascii_case(field) {
            return None;
        }
        let after = &rest[field.len()..];
        let spaces = after.len() - after.trim_start().len();
        after[spaces..]
            .starts_with(mark)
            .then_some(field.len() + spaces + mark.len_utf8())
    })
}

/// The end of the statement starting at `at`, and where reading goes on,
/// by the rules of Mermaid's sequence lexer (`sequenceDiagram.jison`):
///
/// - a `;` ends a statement, except the `;` closing an entity code
///   (`#\w+;`, which Mermaid encodes before it lexes);
/// - any other `#` starts a comment that runs to the line's end, in a
///   message's text too, whose rule (`TXT`) stops at `#`;
/// - a `%%` starts a comment to the line's end only before the
///   statement's first `:`, and not at all after a keyword that opens the
///   lexer's ID or LINE state (`percent_is_text`); after a `:`, `TXT`
///   takes it as text;
/// - otherwise the statement ends with its line.
fn statement_end(body: &str, at: usize, line_end: usize, percent_is_text: bool) -> (usize, usize) {
    let line = &body[at..line_end];
    let bytes = line.as_bytes();
    let mut in_text = percent_is_text;
    let mut offset = 0;
    while offset < bytes.len() {
        match bytes[offset] {
            b':' => in_text = true,
            b'%' if !in_text && bytes.get(offset + 1) == Some(&b'%') => {
                return (at + offset, line_end);
            }
            b'#' => {
                let name = bytes[offset + 1..]
                    .iter()
                    .take_while(|b| b.is_ascii_alphanumeric() || **b == b'_')
                    .count();
                if name > 0 && bytes.get(offset + 1 + name) == Some(&b';') {
                    // An entity code: its `;` is part of it.
                    offset += name + 2;
                    continue;
                }
                return (at + offset, line_end);
            }
            b';' => return (at + offset, at + offset + 1),
            _ => {}
        }
        offset += 1;
    }
    (line_end, line_end)
}

/// Whether a sequence diagram's statement is a message: an arrow before
/// its text, on a statement no declaration keyword starts. Mermaid's lexer
/// tries its keywords before its actor rule, each ending at a word
/// boundary (jison adds `\b` to a literal that ends in a letter), so a
/// keyword starts a declaration whatever follows it (`link ->> B` does not
/// parse), and `endpoint` or `Andrew` is an actor. Only `title` needs
/// white space or a `:` after it to be one (`title\s`, `title:\s`);
/// `title->>B: hi` is a message from an actor named `title`. The arrows are
/// Mermaid's (`->`, `-x`, `-)`, the half arrows `-|`, `-/`, `-\` and their
/// mirrors, with any `>`, `-` or `<` around them) and the renderer's
/// left-pointing `<-`.
fn is_sequence_message(statement: &str) -> bool {
    const NOT_MESSAGES: &[&str] = &[
        "participant",
        "actor",
        "note",
        "loop",
        "alt",
        "else",
        "opt",
        "par",
        "par_over",
        "and",
        "critical",
        "option",
        "break",
        "rect",
        "end",
        "activate",
        "deactivate",
        "autonumber",
        "box",
        "create",
        "destroy",
        "link",
        "links",
        "properties",
        "details",
        "over",
    ];
    const ARROWS: &[&str] = &[
        "->", "<-", "-x", "-X", "-)", "-|", "|-", "-/", "/-", "-\\", "\\-",
    ];
    let first = leading_word(statement);
    let after = statement[first.len()..].chars().next();
    if first.eq_ignore_ascii_case("title") {
        if after.is_none_or(|c| c.is_whitespace() || c == ':') {
            return false;
        }
    } else if NOT_MESSAGES
        .iter()
        .any(|keyword| first.eq_ignore_ascii_case(keyword))
    {
        return false;
    }
    let head = statement.split(':').next().unwrap_or(statement);
    ARROWS.iter().any(|arrow| head.contains(arrow))
}

fn mermaid_structured_description(source: &str) -> String {
    let trimmed = source.trim();
    if trimmed.is_empty() {
        return "Mermaid diagram, empty source.".into();
    }
    // Skip %% directive/comment lines when classifying — the SAME
    // skip render validation applies (Codoki PR #245). Without it a
    // theme-directive diagram rendered fine (status Ok) while its
    // description degraded to the raw source dump, and the body count
    // charged the kind line (W3-3 catch).
    let kind_line_index = trimmed
        .lines()
        .position(|l| !l.trim().is_empty() && !l.trim().starts_with("%%"));
    let kind = match kind_line_index {
        Some(index) => classify_mermaid_kind(
            &trimmed
                .lines()
                .nth(index)
                .unwrap_or("")
                .trim()
                .to_ascii_lowercase(),
        ),
        None => MermaidKind::Unknown,
    };
    let body_lines = || {
        trimmed
            .lines()
            .skip(kind_line_index.map_or(0, |index| index + 1))
    };
    let count = if matches!(kind, MermaidKind::SequenceDiagram) {
        // Whole, comments and all: a description block's text runs across
        // lines and comment marks to its `}`.
        sequence_message_count(&body_lines().collect::<Vec<_>>().join("\n"))
    } else {
        body_lines()
            .map(str::trim)
            .filter(|l| !l.is_empty() && !l.starts_with("%%"))
            .count()
    };
    match kind {
        MermaidKind::Flowchart => format!(
            "Flowchart with {count} {}.",
            if count == 1 { "step" } else { "steps" }
        ),
        MermaidKind::SequenceDiagram => format!(
            "Sequence diagram with {count} {}.",
            if count == 1 {
                "interaction"
            } else {
                "interactions"
            }
        ),
        MermaidKind::ClassDiagram => format!(
            "Class diagram with {count} {}.",
            if count == 1 {
                "declaration"
            } else {
                "declarations"
            }
        ),
        MermaidKind::StateDiagram => format!(
            "State diagram with {count} {}.",
            if count == 1 {
                "transition"
            } else {
                "transitions"
            }
        ),
        MermaidKind::EntityRelationshipDiagram => format!(
            "Entity-relationship diagram with {count} {}.",
            if count == 1 { "entity" } else { "entities" }
        ),
        MermaidKind::Unknown => {
            // Bounded dump (W3-3): the description crosses the FFI
            // into every AT read as the accessible name; embedding an
            // unbounded source is the defect class the render budgets
            // close. 160 chars keeps "what is this fence" readable.
            const DUMP_CAP: usize = 160;
            let mut dump: String = trimmed.chars().take(DUMP_CAP).collect();
            if trimmed.chars().count() > DUMP_CAP {
                dump.push('…');
            }
            format!("Mermaid diagram, source:\n{dump}")
        }
    }
}

#[derive(Debug, Clone, Copy)]
enum MermaidKind {
    Flowchart,
    SequenceDiagram,
    ClassDiagram,
    StateDiagram,
    EntityRelationshipDiagram,
    Unknown,
}

fn classify_mermaid_kind(first_line_lower: &str) -> MermaidKind {
    if first_line_lower.starts_with("flowchart") || first_line_lower.starts_with("graph") {
        return MermaidKind::Flowchart;
    }
    if first_line_lower.starts_with("sequencediagram") {
        return MermaidKind::SequenceDiagram;
    }
    if first_line_lower.starts_with("classdiagram") {
        return MermaidKind::ClassDiagram;
    }
    if first_line_lower.starts_with("statediagram") {
        return MermaidKind::StateDiagram;
    }
    if first_line_lower.starts_with("erdiagram") {
        return MermaidKind::EntityRelationshipDiagram;
    }
    MermaidKind::Unknown
}

#[derive(Debug)]
enum RenderError {
    Unsupported(String),
    Failed(String),
    /// Stopped or refused by a time budget (#2152), or refused while earlier
    /// renders ran on past theirs (#1580): transient.
    Transient(String),
}

use std::sync::atomic::{AtomicBool, AtomicU8, AtomicUsize, Ordering};

/// Renders abandoned past their budget that are still running (#1580).
static ABANDONED_RENDERS: AtomicUsize = AtomicUsize::new(0);

/// Set only by a renderer error that names a poisoned lock and is not the
/// renderer's parse diagnosis (`UpstreamError::reports_a_poisoned_lock`),
/// and never cleared in production. Nothing in the renderer clears a
/// poisoned lock, so an error that reports one will be reported by every
/// later render that takes that lock; they are refused at once with one
/// sentence that says so. A panic never sets it (#1631).
///
/// mermaid-rs-renderer 0.3.1 has one lock, its text measurer's, taken per
/// measurement. When that lock is poisoned each measurement falls back to
/// an estimated width or is skipped, and the render still succeeds: after
/// a panic inside a measurement, later labels are laid out from estimated
/// widths. Every error 0.3.1 returns is a parse diagnosis, so with it
/// only a seam reaches this flag: the test-fault seam, and in core's test
/// build the `#[cfg(test)]` render seam.
static RENDERER_POISONED: AtomicBool = AtomicBool::new(false);

/// What a diagram whose render panicked says (#1631). Both hosts show it
/// verbatim as the failed state's reason, above the diagram's source, as
/// they show [`render_time_exceeded_message`]'s sentences.
const RENDER_PANICKED_MESSAGE: &str =
    "Diagram not drawn: the renderer failed on this diagram. The source follows.";

/// Whether an upstream error's text names a poisoned lock, in std's own
/// words: `PoisonError`, as its `Debug` prints it (`PoisonError { .. }`),
/// or `poisoned lock`, as its `Display` does (`poisoned lock: another
/// task failed inside`). Case-sensitive, and nothing looser: the word
/// "poison" alone is a diagram's own text more often than a lock's.
fn names_a_poisoned_lock(text: &str) -> bool {
    text.contains("PoisonError") || text.contains("poisoned lock")
}

/// Wrap the renderer call with structural validation of the input
/// (audit #245 M1). `mermaid-rs-renderer` 0.2 returns `Ok(svg)` for
/// any input — including garbage like `@@@ random @@@` — producing
/// small-but-meaningless SVGs. We pre-check that the source's first
/// non-blank line classifies as a known Mermaid diagram kind; if
/// not, route to `UnsupportedDialect` immediately so the user
/// hears "diagram couldn't render" instead of seeing a fake
/// rectangle.
fn render_mermaid_with_validation(
    source: &str,
    budgets: DiagramBudgets,
    note_deadline: Option<Instant>,
) -> (Option<Vec<u8>>, DiagramRenderStatus, bool) {
    if let Some(status) = refused_before_rendering(source) {
        return (None, status, false);
    }
    match try_render_mermaid(source, budgets, note_deadline) {
        Ok(svg) => (Some(svg), DiagramRenderStatus::Ok, false),
        Err(RenderError::Unsupported(reason)) => (
            None,
            DiagramRenderStatus::UnsupportedDialect { reason },
            false,
        ),
        Err(RenderError::Failed(message)) => {
            (None, DiagramRenderStatus::RenderFailed { message }, false)
        }
        Err(RenderError::Transient(message)) => {
            (None, DiagramRenderStatus::RenderFailed { message }, true)
        }
    }
}

/// Whether `raw` reaches the renderer: no check before it refuses it.
fn would_render(raw: &RawDiagramBlock) -> bool {
    match raw.dialect {
        DiagramDialect::Mermaid => refused_before_rendering(&raw.source).is_none(),
    }
}

/// The status of a source refused before the renderer is asked: over the
/// cap, empty, or of no Mermaid kind this module knows.
fn refused_before_rendering(source: &str) -> Option<DiagramRenderStatus> {
    // The render stack (`MERMAID_RENDER_STACK_BYTES`) is sized for capped
    // sources, so the cap holds here too, not only in the per-note budget.
    if source.len() > MAX_DIAGRAM_SOURCE_BYTES {
        return Some(DiagramRenderStatus::RenderFailed {
            message: "diagram source exceeds the render budget".into(),
        });
    }
    let trimmed = source.trim();
    if trimmed.is_empty() {
        return Some(DiagramRenderStatus::RenderFailed {
            message: "empty diagram source".into(),
        });
    }
    // Skip Mermaid directive / comment lines (e.g.
    // `%%{ init: {'theme': 'dark'} }%%` config blocks at the top
    // of a diagram, or `%% standalone comments`) when looking for
    // the kind-declaring first line — Codoki PR #245 catch. Without
    // this skip, every theme-using diagram in the wild reported as
    // UnsupportedDialect.
    let first_line = trimmed
        .lines()
        .map(str::trim)
        .find(|l| !l.is_empty() && !l.starts_with("%%"))
        .unwrap_or("")
        .to_ascii_lowercase();
    if matches!(classify_mermaid_kind(&first_line), MermaidKind::Unknown) {
        return Some(DiagramRenderStatus::UnsupportedDialect {
            reason: format!("unrecognized Mermaid diagram type (first line: {first_line:?})"),
        });
    }
    None
}

/// Render a Mermaid source string to SVG bytes.
///
/// Wraps the renderer in `catch_unwind` because early-stage Mermaid
/// renderers have a history of panicking on edge-case input; the
/// pipeline's contract is that bad input becomes a typed
/// `RenderFailed`, not a crashed scanner thread.
///
/// A panic fails its own diagram and nothing else: the next render is
/// attempted (#1631). Audit #246 refused every later render after a
/// panic, on the premise that a panic under the renderer's process-global
/// `Mutex` left it unusable. That is not true of mermaid-rs-renderer
/// 0.3.1 (see `RENDERER_POISONED`), so the refusal is kept for one case:
/// an upstream error that is not a parse diagnosis and names a poisoned
/// lock.
fn try_render_mermaid(
    source: &str,
    budgets: DiagramBudgets,
    note_deadline: Option<Instant>,
) -> Result<Vec<u8>, RenderError> {
    if RENDERER_POISONED.load(Ordering::Relaxed) {
        return Err(RenderError::Failed(
            "mermaid renderer is unavailable for the rest of this session \
             (a previous render caused a panic that poisoned the renderer's \
             internal state)"
                .into(),
        ));
    }

    use std::panic::AssertUnwindSafe;
    let result = std::panic::catch_unwind(AssertUnwindSafe(|| {
        mermaid_renderer_render(source, budgets, note_deadline)
    }));
    match result {
        Ok(Ok(svg)) => check_rendered_style_values(&svg)
            .map(|()| svg.into_bytes())
            .map_err(RenderError::Failed),
        // Our own outcome (a budget, the cap, the thread): its message is
        // final, never classified as the renderer's.
        Ok(Err(RendererError::Bounded(message))) => Err(RenderError::Failed(message)),
        Ok(Err(RendererError::Transient(message))) => Err(RenderError::Transient(message)),
        Ok(Err(RendererError::Upstream(error))) => Err(classify_upstream_error(error)),
        // The payload is dropped: the panic hook has already been given the
        // panic's own message and place, and the default one prints them.
        Err(_panic) => Err(RenderError::Failed(RENDER_PANICKED_MESSAGE.into())),
    }
}

/// What the renderer's own error means for its diagram, and the one place
/// `RENDERER_POISONED` is set.
fn classify_upstream_error(error: UpstreamError) -> RenderError {
    if error.reports_a_poisoned_lock() {
        RENDERER_POISONED.store(true, Ordering::Relaxed);
        return RenderError::Failed(
            "mermaid renderer's internal state was poisoned by a previous \
             render failure; rendering is unavailable for the rest of this \
             session"
                .into(),
        );
    }
    // A parse diagnosis is about this diagram's source, which its text may
    // quote ("unknown participant 'Unsupported'"): it is a failed render,
    // whatever words it holds (#1955 comment 6930470821).
    let lower = error.text.to_ascii_lowercase();
    if !error.parse_diagnosis
        && (lower.contains("unsupported") || lower.contains("not implemented"))
    {
        RenderError::Unsupported(error.text)
    } else {
        RenderError::Failed(error.text)
    }
}

/// Stack reserved for each render's own thread. The renderer recurses
/// in proportion to its input, and a host calls in on whatever thread
/// it has: a Swift concurrency worker has 512 KiB. The deepest sources
/// measured under `MAX_DIAGRAM_SOURCE_BYTES` need under 16 MiB with
/// mermaid-rs-renderer 0.3.1. The reservation is address space; pages
/// are committed only as a render touches them.
const MERMAID_RENDER_STACK_BYTES: usize = 256 * 1024 * 1024;

/// The renderer's own error, as the render thread hands it on.
#[derive(Debug)]
struct UpstreamError {
    /// The error's own text, its outermost message: the reason a reader
    /// is shown.
    text: String,
    /// Whether any link of its chain is the renderer's parse diagnosis
    /// (`mermaid_rs_renderer::ParseError`): about this diagram's source,
    /// which it may quote.
    parse_diagnosis: bool,
    /// Whether any link of its chain names a poisoned lock
    /// (`names_a_poisoned_lock`). The outermost message alone is not
    /// enough: under a context it is the context's words, and the lock's
    /// error is a link below it.
    names_poisoned_lock: bool,
}

impl UpstreamError {
    /// Reads a renderer error where its typed chain still exists, on the
    /// render thread. `E` is `anyhow::Error`, which this crate does not
    /// name: its `Display` is its own, outermost message, and its links
    /// are walked here by `source`, outermost first, which is the walk
    /// `anyhow::Error::chain` makes. Every link is read, so the facts and
    /// the render thread share one walk.
    fn read<E>(error: &E) -> Self
    where
        E: std::fmt::Display + AsRef<dyn std::error::Error + 'static>,
    {
        let mut read = UpstreamError::from_text(error.to_string());
        let outermost: &(dyn std::error::Error + 'static) = error.as_ref();
        for link in std::iter::successors(Some(outermost), |link| link.source()) {
            read.parse_diagnosis |= link.is::<mermaid_rs_renderer::ParseError>();
            read.names_poisoned_lock |= names_a_poisoned_lock(&link.to_string());
        }
        read
    }

    /// An error that is only text, never a parse diagnosis: a
    /// `#[cfg(test)]` seam's, or the test-fault seam's.
    fn from_text(text: String) -> Self {
        UpstreamError {
            names_poisoned_lock: names_a_poisoned_lock(&text),
            parse_diagnosis: false,
            text,
        }
    }

    /// The one error that disables diagrams for the process: it names a
    /// poisoned lock and is not a parse diagnosis. A parse diagnosis is
    /// about this diagram's source and may quote it, so its text is never
    /// read as a report of a poisoned lock.
    fn reports_a_poisoned_lock(&self) -> bool {
        !self.parse_diagnosis && self.names_poisoned_lock
    }
}

/// How a render ended without an SVG.
#[derive(Debug)]
enum RendererError {
    /// The renderer's own error: `try_render_mermaid` classifies it.
    Upstream(UpstreamError),
    /// Ours: the render's thread could not run, or ended without a result.
    /// The message is final.
    Bounded(String),
    /// Ours: a time budget stopped the render or left no time to start it
    /// (#2152), or the abandoned-render cap or the warm-up refused it. The
    /// message is final, and the outcome transient: the next view renders
    /// again.
    Transient(String),
}

/// A render for the facts to stand in for mermaid-rs-renderer: it runs on
/// the render thread, through the channel and the counters, as the real
/// one does. Only renders the setting thread asks for take it, so a test
/// elsewhere in the process renders for real.
#[cfg(test)]
type RenderSeamFn = std::sync::Arc<dyn Fn(&str) -> Result<String, String> + Send + Sync>;

#[cfg(test)]
type RenderSeam = (std::thread::ThreadId, RenderSeamFn);

#[cfg(test)]
static RENDER_SEAM: std::sync::Mutex<Option<RenderSeam>> = std::sync::Mutex::new(None);

/// The seam this thread set, if any: what its renders, and a warm-up it
/// starts, take.
#[cfg(test)]
fn this_threads_render_seam() -> Option<RenderSeamFn> {
    RENDER_SEAM
        .lock()
        .unwrap_or_else(std::sync::PoisonError::into_inner)
        .as_ref()
        .filter(|(owner, _)| *owner == std::thread::current().id())
        .map(|(_, seam)| std::sync::Arc::clone(seam))
}

/// The test-fault seam's two environment variables (#1631). Each holds a
/// substring of a diagram's source: a render whose source contains the
/// value takes the fault, and every other render is left alone. Unset or
/// empty, a variable does nothing.
///
/// - The seam is for field passes and tests. It is compiled into every
///   build, as core's other `SLATE_TEST_*` seams are, and read on the
///   render thread, so a forced fault takes the channel, the counters and
///   the `catch_unwind` a real one would.
/// - A fact sets a value no other fixture's source contains, because the
///   variable is the whole process's.
/// - No hosted Windows or Mac fact may set
///   `SLATE_TEST_FAULT_DIAGRAM_POISON`: `RENDERER_POISONED` is
///   process-wide and has no reset outside core's test build, so every
///   diagram fact after it in the same test host would fail.
///
/// This one makes the render it names panic.
const FAULT_DIAGRAM_PANIC_ENV: &str = "SLATE_TEST_FAULT_DIAGRAM_PANIC";

/// The seam's other variable, under the rules written on
/// [`FAULT_DIAGRAM_PANIC_ENV`]: the render it names returns an upstream
/// error that names a poisoned lock.
const FAULT_DIAGRAM_POISON_ENV: &str = "SLATE_TEST_FAULT_DIAGRAM_POISON";

/// The panic `SLATE_TEST_FAULT_DIAGRAM_PANIC` raises.
const FAULT_DIAGRAM_PANIC_MESSAGE: &str = "test fault: injected diagram render panic";

/// The upstream error `SLATE_TEST_FAULT_DIAGRAM_POISON` returns: std's
/// own words for a poisoned lock, as a renderer that reported one would
/// carry them.
const FAULT_DIAGRAM_POISON_MESSAGE: &str = "test fault: poisoned lock: another task failed inside";

/// What the test-fault seam asks of one render.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
enum DiagramFault {
    None,
    Panic,
    PoisonedLock,
}

/// The seam's decision, from the two variables' values and the diagram's
/// source. A value names a diagram when it is not empty and the source
/// contains it. When both name the same diagram, the panic wins.
fn diagram_fault(
    panic_trigger: Option<&str>,
    poison_trigger: Option<&str>,
    source: &str,
) -> DiagramFault {
    let names = |trigger: Option<&str>| {
        trigger.is_some_and(|value| !value.is_empty() && source.contains(value))
    };
    if names(panic_trigger) {
        DiagramFault::Panic
    } else if names(poison_trigger) {
        DiagramFault::PoisonedLock
    } else {
        DiagramFault::None
    }
}

/// [`diagram_fault`] over the process's environment.
fn diagram_fault_from_environment(source: &str) -> DiagramFault {
    let panic_trigger = std::env::var_os(FAULT_DIAGRAM_PANIC_ENV);
    let poison_trigger = std::env::var_os(FAULT_DIAGRAM_POISON_ENV);
    let text = |value: &Option<std::ffi::OsString>| {
        value
            .as_deref()
            .map(|value| value.to_string_lossy().into_owned())
    };
    diagram_fault(
        text(&panic_trigger).as_deref(),
        text(&poison_trigger).as_deref(),
        source,
    )
}

/// A render thread's state, shared with the call that waits on it.
const RENDER_RUNNING: u8 = 0;
const RENDER_FINISHED: u8 = 1;
const RENDER_ABANDONED: u8 = 2;

/// Held by a render thread for its whole run, panic included: when the
/// thread ends, a render its caller abandoned releases its slot in
/// `ABANDONED_RENDERS`.
struct RenderSlot(std::sync::Arc<AtomicU8>);

impl Drop for RenderSlot {
    fn drop(&mut self) {
        if self.0.swap(RENDER_FINISHED, Ordering::AcqRel) == RENDER_ABANDONED {
            ABANDONED_RENDERS.fetch_sub(1, Ordering::SeqCst);
        }
    }
}

/// What a render thread sends: the renderer's result, or the payload of
/// its panic.
type RenderThreadOutcome = std::thread::Result<Result<String, UpstreamError>>;

/// Thin shim around the actual mermaid-rs-renderer call, run on a
/// thread of its own with `MERMAID_RENDER_STACK_BYTES` of stack. The
/// upstream returns an `anyhow::Error`, which we don't depend on
/// directly: the render thread keeps its text, whether it is a parse
/// diagnosis and whether its chain names a poisoned lock
/// (`UpstreamError`), so the rest of the module deals with plain values.
///
/// #1580: the render is waited on for at most the per-diagram budget, or
/// what is left of the note's when that is shorter. Past it the call
/// returns the sentence of the budget that ran out and the thread is
/// abandoned: it runs on, holding a slot in `ABANDONED_RENDERS` until it
/// ends. A render due past the note's deadline, or asked for while
/// `max_abandoned_renders` are still running, is not started. Each of these
/// outcomes is transient (#2152): a slow machine can stop a trivial diagram,
/// so nothing caches it and the next view renders it again.
fn mermaid_renderer_render(
    source: &str,
    budgets: DiagramBudgets,
    note_deadline: Option<Instant>,
) -> Result<String, RendererError> {
    // #2131: no clock of this render runs while the renderer warms up. A
    // warm-up still running past its own budget refuses the render, and
    // the refusal is transient: the next view renders once it has ended.
    if !budgets.warm_up.ensure(budgets.max_warm_up_time) {
        return Err(RendererError::Transient(render_time_exceeded_message(
            "starting",
            budget_seconds(budgets.max_warm_up_time),
        )));
    }
    let per_diagram = budgets.max_render_time_per_diagram;
    let note_sentence =
        || render_time_exceeded_message("note", budget_seconds(budgets.max_render_time_per_note));
    let (wait, timed_out) =
        match note_deadline.map(|deadline| deadline.saturating_duration_since(Instant::now())) {
            Some(left) if left.is_zero() => return Err(RendererError::Transient(note_sentence())),
            Some(left) if left < per_diagram => (left, note_sentence()),
            _ => (
                per_diagram,
                render_time_exceeded_message("diagram", budget_seconds(per_diagram)),
            ),
        };
    if ABANDONED_RENDERS.load(Ordering::SeqCst) >= budgets.max_abandoned_renders {
        return Err(RendererError::Transient(render_time_exceeded_message(
            "busy",
            budget_seconds(per_diagram),
        )));
    }
    let source = source.to_owned();
    #[cfg(test)]
    let seam = this_threads_render_seam();
    let state = std::sync::Arc::new(AtomicU8::new(RENDER_RUNNING));
    let slot = RenderSlot(std::sync::Arc::clone(&state));
    let (sender, receiver) = std::sync::mpsc::sync_channel::<RenderThreadOutcome>(1);
    std::thread::Builder::new()
        .name("slate-diagram-render".into())
        .stack_size(MERMAID_RENDER_STACK_BYTES)
        .spawn(move || {
            // Dropped last, after the send: a caller that sees the render
            // finished finds its outcome already sent.
            let _slot = slot;
            let outcome = std::panic::catch_unwind(std::panic::AssertUnwindSafe(|| {
                #[cfg(test)]
                if let Some(seam) = &seam {
                    return seam(&source).map_err(UpstreamError::from_text);
                }
                match diagram_fault_from_environment(&source) {
                    DiagramFault::Panic => panic!("{FAULT_DIAGRAM_PANIC_MESSAGE}"),
                    DiagramFault::PoisonedLock => {
                        return Err(UpstreamError::from_text(
                            FAULT_DIAGRAM_POISON_MESSAGE.to_string(),
                        ));
                    }
                    DiagramFault::None => {}
                }
                // The chain is read here, where the typed error still exists.
                mermaid_rs_renderer::render(&source).map_err(|e| UpstreamError::read(&e))
            }));
            // A panic sets nothing (#1631): a waited-on render's is raised
            // again by its caller, and an abandoned render's has no caller and
            // says nothing. A caller that abandoned the render has dropped
            // the receiver.
            let _ = sender.send(outcome);
        })
        .map_err(|e| {
            RendererError::Bounded(format!("could not start the diagram renderer: {e}"))
        })?;
    let received = match receiver.recv_timeout(wait) {
        Err(std::sync::mpsc::RecvTimeoutError::Timeout) => {
            // The slot is taken before the render is marked abandoned, so the
            // thread can never release it first.
            ABANDONED_RENDERS.fetch_add(1, Ordering::SeqCst);
            if state
                .compare_exchange(
                    RENDER_RUNNING,
                    RENDER_ABANDONED,
                    Ordering::AcqRel,
                    Ordering::Acquire,
                )
                .is_ok()
            {
                return Err(RendererError::Transient(timed_out));
            }
            // It finished as the budget ran out: its outcome is already sent.
            ABANDONED_RENDERS.fetch_sub(1, Ordering::SeqCst);
            receiver.recv().ok()
        }
        Err(std::sync::mpsc::RecvTimeoutError::Disconnected) => None,
        Ok(outcome) => Some(outcome),
    };
    match received {
        Some(Ok(result)) => result.map_err(RendererError::Upstream),
        // Raised again here so `try_render_mermaid`'s `catch_unwind` treats a
        // panic on the render thread exactly as one on the caller's.
        Some(Err(panic)) => std::panic::resume_unwind(panic),
        None => Err(RendererError::Bounded(
            "the diagram renderer stopped without a result".into(),
        )),
    }
}

/// Checks every attribute value and every `<style>` declaration of a
/// rendered SVG against `MAX_STYLE_URL_REFERENCES` and
/// `MAX_STYLE_VALUE_NESTING`. The renderer XML-escapes what it writes,
/// so a quoted value never holds its own quote character, and text
/// content (which no decoder parses as paint or CSS) is skipped.
fn check_rendered_style_values(svg: &str) -> Result<(), String> {
    #[derive(Clone, Copy)]
    enum State {
        Text,
        Tag { style: bool },
        Value { quote: u8, style: bool },
        Style,
    }
    let bytes = svg.as_bytes();
    let mut state = State::Text;
    let mut urls = 0;
    let mut depth = 0;
    for (index, &byte) in bytes.iter().enumerate() {
        state = match state {
            State::Text if byte == b'<' => State::Tag {
                style: is_style_open_tag(&bytes[index + 1..]),
            },
            State::Text => State::Text,
            State::Tag { style } => match byte {
                b'"' | b'\'' => {
                    urls = 0;
                    depth = 0;
                    State::Value { quote: byte, style }
                }
                b'>' if style && bytes[index - 1] != b'/' => {
                    urls = 0;
                    depth = 0;
                    State::Style
                }
                b'>' => State::Text,
                _ => State::Tag { style },
            },
            State::Value { quote, style } if byte == quote => State::Tag { style },
            State::Value { .. } => {
                count_style_byte(&bytes[index..], &mut urls, &mut depth)?;
                state
            }
            // Only `</style>` can end the stylesheet: its text is escaped.
            State::Style if byte == b'<' => State::Tag { style: false },
            State::Style => {
                if matches!(byte, b';' | b'{' | b'}') {
                    urls = 0;
                }
                count_style_byte(&bytes[index..], &mut urls, &mut depth)?;
                State::Style
            }
        };
    }
    Ok(())
}

fn is_style_open_tag(after_lt: &[u8]) -> bool {
    after_lt.len() > 5
        && after_lt[..5].eq_ignore_ascii_case(b"style")
        && matches!(after_lt[5], b'>' | b' ' | b'\t' | b'\r' | b'\n' | b'/')
}

/// Counts the byte at the head of `rest` against the two caps.
fn count_style_byte(rest: &[u8], urls: &mut usize, depth: &mut usize) -> Result<(), String> {
    match rest[0] {
        b'(' | b'[' | b'{' => {
            *depth += 1;
            if *depth > MAX_STYLE_VALUE_NESTING {
                return Err(format!(
                    "a style value in this diagram nests brackets more than \
                     {MAX_STYLE_VALUE_NESTING} deep"
                ));
            }
        }
        b')' | b']' | b'}' => *depth = depth.saturating_sub(1),
        b'u' | b'U' if rest.len() >= 4 && rest[..4].eq_ignore_ascii_case(b"url(") => {
            *urls += 1;
            if *urls > MAX_STYLE_URL_REFERENCES {
                return Err(format!(
                    "a style value in this diagram has more than \
                     {MAX_STYLE_URL_REFERENCES} url() references"
                ));
            }
        }
        _ => {}
    }
    Ok(())
}

// --- Tests -------------------------------------------------------------

#[cfg(test)]
fn reset_renderer_poisoned() {
    RENDERER_POISONED.store(false, Ordering::Relaxed);
}

#[cfg(test)]
mod tests {
    use super::*;

    /// Tests that force the process-global poison flag must not overlap with
    /// successful render tests. Production only moves the flag from false to
    /// true; the test-only reset seam is what makes parallel test execution a
    /// potential race.
    static RENDERER_TEST_LOCK: std::sync::Mutex<()> = std::sync::Mutex::new(());

    struct RendererTestGuard {
        _lock: std::sync::MutexGuard<'static, ()>,
    }

    impl Drop for RendererTestGuard {
        fn drop(&mut self) {
            reset_renderer_poisoned();
        }
    }

    fn renderer_test_guard() -> RendererTestGuard {
        let lock = RENDERER_TEST_LOCK
            .lock()
            .unwrap_or_else(|poisoned| poisoned.into_inner());
        // The process's warm-up ends before a fact sets a seam, so it never
        // runs a fact's seam, and no fact's clock carries it (#2131).
        assert!(
            RENDERER_WARM_UP.ensure(MAX_RENDERER_WARM_UP_TIME),
            "the renderer's warm-up ran past its budget"
        );
        reset_renderer_poisoned();
        RendererTestGuard { _lock: lock }
    }

    #[test]
    fn extracts_single_mermaid_block() {
        let src = "intro\n\n```mermaid\nflowchart LR\nA --> B\n```\n\nafter";
        let blocks = extract_diagram_blocks(src);
        assert_eq!(blocks.len(), 1);
        assert!(blocks[0].source.contains("flowchart"));
        assert_eq!(blocks[0].dialect, DiagramDialect::Mermaid);
    }

    #[test]
    fn other_fenced_blocks_are_not_diagram_blocks() {
        let src = "```rust\nfn foo() {}\n```";
        let blocks = extract_diagram_blocks(src);
        assert!(blocks.is_empty());
    }

    #[test]
    fn structured_description_for_flowchart() {
        let src = "flowchart LR\nA --> B\nB --> C\n";
        let desc = structured_description(src, DiagramDialect::Mermaid);
        assert!(desc.starts_with("Flowchart with"), "got {desc:?}");
        assert!(desc.contains("2"));
    }

    #[test]
    fn structured_description_for_sequence_diagram() {
        let src = "sequenceDiagram\nA->>B: Hi\nB->>A: Hello\n";
        let desc = structured_description(src, DiagramDialect::Mermaid);
        assert!(desc.starts_with("Sequence diagram"), "got {desc:?}");
    }

    /// A sequence diagram's interactions are its messages: `participant`,
    /// `actor`, notes and blocks are not (#1955 comment 6932916826).
    #[test]
    fn a_sequence_diagram_counts_its_messages_as_interactions() {
        let cases = [
            (
                "sequenceDiagram\nparticipant Alice\nparticipant Bob\nAlice->>Bob: hi\n",
                1,
            ),
            (
                "sequenceDiagram\nactor A as Ann\nparticipant B\nautonumber\nA->>B: hi\n\
                 loop Every minute\nB-->>A: ok\nend\nNote right of B: a->b\nA-xB: lost\n\
                 A-)B: async\nactivate B\n",
                4,
            ),
            // Codex round 1: the renderer parses left-pointing messages.
            ("sequenceDiagram\nAlice<--Bob: reply\n", 1),
            (
                "sequenceDiagram\nAlice->>Bob: hi\nAlice<-Bob: back\nAlice<--+Bob: on\n",
                3,
            ),
            // The red team's arrows: an upper-case cross, and half arrows.
            (
                "sequenceDiagram\nA-XB: lost\nA-|\\B: half\nA-//B: half\nA/|-B: half\nA\\\\-B: half\n",
                5,
            ),
            // Lines that are not messages though they hold an arrow: a
            // parallel block's head and a multi-line description.
            (
                "sequenceDiagram\npar_over A->B together\nA->>B: hi\nend\n\
                 accDescr {\nA->B is how\nit reads\n}\nB->>A: ok\n",
                2,
            ),
            // Mermaid separates statements with `;` as with line breaks
            // (its docs: "semicolons can be used instead of line breaks").
            ("sequenceDiagram\nAlice->>Bob: hi; Bob->>Alice: ok\n", 2),
            ("sequenceDiagram\nA->>B: I #9829; you!\n", 1),
            // Codex round 4: an entity's `;` in text, a block opened after a
            // `;`, and a keyword used as an actor's name.
            (
                "sequenceDiagram\nA->>B: I #9829; A->B\nA->>B: #infin; A->B\n",
                2,
            ),
            (
                "sequenceDiagram\nparticipant A; accDescr {\nA->>B: description only\n}\nA->>B: real\n",
                1,
            ),
            // Codex round 4 read `link ->> B` as a message; Mermaid's lexer
            // takes `link` as its keyword there, so neither line is one
            // (round 8: keywords end at a word boundary, `title` needs a
            // space or `:`).
            (
                "sequenceDiagram\nparticipant link\nparticipant B\nlink ->> B: hi\nlink->>B: hi\n",
                0,
            ),
            (
                "sequenceDiagram\ntitle ->> versus -->>\nloop -> retry\nA->>B: ping\nend\n",
                1,
            ),
            (
                "sequenceDiagram\ntitle->>B: hi\nendpoint->>B: hi\nAndrew->>B: hi\n",
                3,
            ),
            // Round 9: a field's name alone is an actor's; `%%` after a
            // participant or a block's heading is text; a participant's
            // `@{ … }` configuration is no statement of its own.
            ("sequenceDiagram\naccTitle->>B: hi\naccDescr->>B: hi\n", 2),
            (
                "sequenceDiagram\nparticipant A as 100%%; A->>B: hi\nloop 50%% done; A->>B: again\nend\n",
                2,
            ),
            (
                "sequenceDiagram\nparticipant A@{\n \"alias\": \"worker; A->B\"\n}\nA->>B: hi\n",
                1,
            ),
            (
                "sequenceDiagram\nparticipant A@{ \"type\": \"actor\" } as Worker; A->>B: hi\n",
                1,
            ),
            // Round 8: white space after a field's `:`, line breaks included.
            (
                "sequenceDiagram\naccDescr:\n  A->>B: describes the request\nB->>A: actual reply\n",
                1,
            ),
            (
                "sequenceDiagram\naccTitle:\nA->>B: the title\nB->>A: actual reply\n",
                1,
            ),
            // Codex round 7: an apostrophe is text, and a block's `{` may
            // follow a line break.
            (
                "sequenceDiagram\nA->>B: It's ready; B->>A: acknowledged\n",
                2,
            ),
            ("sequenceDiagram\nparticipant A as Bob's; A->>B: one\n", 1),
            (
                "sequenceDiagram\naccDescr\n{\nA->>B describes the request\n\
                 B->>A describes the response\n}\nA->>B: real\n",
                1,
            ),
            // A `%%` in a message's text is text; its `;` still separates.
            ("sequenceDiagram\nA->>B: 50%% done; B->>A: ok\n", 2),
            // Codex round 6: a field after a `;`, and a comment mark inside a
            // description block, which runs to its `}` whatever it holds.
            (
                "sequenceDiagram\nparticipant A; accDescr: Round trip; A->>B sends\n\
                 participant B; accTitle: T; A->>B\nA->>B: real\n",
                1,
            ),
            (
                "sequenceDiagram\naccDescr {\nA->>B is a request.\nUse %% for comments. }\nA->>B: real\n",
                1,
            ),
            // Codex round 5: an accessibility field's value runs to the end
            // of its line, semicolons and arrows included.
            (
                "sequenceDiagram\naccDescr: Round trip; A->>B sends; B->>A returns\n\
                 accTitle: Ping; A->>B\nA->>B: ping\nB->>A: pong\n",
                2,
            ),
            // A `%%` after a message's `:` is its text, which still stops at
            // a `;` (Mermaid's TXT rule; Codex round 2 read it as a comment).
            (
                "sequenceDiagram\nAlice->>Bob: hi %% example; Bob->>Alice: counted\n",
                2,
            ),
            // A `#` that opens no entity code starts a comment, in text too.
            (
                "sequenceDiagram\nA->>B: issue #5; B->>A: hidden\nA->>B: next\n",
                2,
            ),
            (
                "sequenceDiagram\nA->>B: I #9829; you; B->>A: #my_code; back\n",
                2,
            ),
            // A description block opens only on `accDescr {`, and one that
            // never closes hides nothing (Codex round 2, the red team).
            (
                "sequenceDiagram\naccDescr: Sends an opening { delimiter\nAlice->>Bob: hi\nBob->>Alice: ok\n",
                2,
            ),
            (
                "sequenceDiagram\naccDescr {\nThe flow\nA->>B: hi\nB->>A: ok\n",
                2,
            ),
            (
                "sequenceDiagram\naccDescr { A->B in one line }\nA->>B: hi\n",
                1,
            ),
            (
                "sequenceDiagram\naccDescr {\nA->B is how\n}; A->>B: hi\n",
                1,
            ),
        ];
        for (src, interactions) in cases {
            let desc = structured_description(src, DiagramDialect::Mermaid);
            let noun = if interactions == 1 {
                "interaction"
            } else {
                "interactions"
            };
            assert_eq!(
                desc,
                format!("Sequence diagram with {interactions} {noun}."),
                "{src:?}"
            );
        }
    }

    #[test]
    fn structured_description_for_class_diagram() {
        let src = "classDiagram\nclass Animal\nclass Dog\n";
        let desc = structured_description(src, DiagramDialect::Mermaid);
        assert!(desc.starts_with("Class diagram"), "got {desc:?}");
    }

    #[test]
    fn structured_description_for_state_diagram() {
        let src = "stateDiagram\n[*] --> Idle\nIdle --> Running\n";
        let desc = structured_description(src, DiagramDialect::Mermaid);
        assert!(desc.starts_with("State diagram"), "got {desc:?}");
    }

    #[test]
    fn structured_description_for_er_diagram() {
        let src = "erDiagram\nCUSTOMER ||--o{ ORDER : places\n";
        let desc = structured_description(src, DiagramDialect::Mermaid);
        assert!(
            desc.starts_with("Entity-relationship diagram"),
            "got {desc:?}"
        );
    }

    #[test]
    fn structured_description_for_unknown_kind_falls_back_to_source() {
        let src = "weirdDiagram\nstuff\n";
        let desc = structured_description(src, DiagramDialect::Mermaid);
        assert!(desc.starts_with("Mermaid diagram, source:"), "got {desc:?}");
        assert!(desc.contains("weirdDiagram"));
    }

    #[test]
    fn structured_description_for_empty_source() {
        let desc = structured_description("", DiagramDialect::Mermaid);
        assert_eq!(desc, "Mermaid diagram, empty source.");
    }

    /// W3-3 catch: render validation skips `%%` directive lines when
    /// classifying, but the description generator did not — a
    /// theme-directive diagram rendered with status Ok while its
    /// AT-facing description degraded to the raw source dump, and the
    /// body count charged the kind line. Both walks now share the
    /// same skip.
    #[test]
    fn structured_description_skips_directive_lines_like_render_validation() {
        let src = "%%{ init: { 'theme': 'dark' } }%%\nflowchart LR\nA --> B\nB --> C\n";
        let desc = structured_description(src, DiagramDialect::Mermaid);
        assert_eq!(desc, "Flowchart with 2 steps.");
    }

    /// The Unknown-kind dump is bounded: the description is the
    /// accessible NAME on both hosts, and an unbounded source embed
    /// is the defect class the render budgets close.
    #[test]
    fn structured_description_unknown_dump_is_bounded() {
        let src = format!("weirdDiagram\n{}", "x".repeat(10_000));
        let desc = structured_description(&src, DiagramDialect::Mermaid);
        assert!(
            desc.starts_with("Mermaid diagram, source:"),
            "got prefix {:?}",
            &desc[..40]
        );
        assert!(desc.ends_with('…'), "over-cap dump must show truncation");
        assert!(
            desc.chars().count() < 220,
            "got {} chars",
            desc.chars().count()
        );
    }

    /// W3-3 render budgets (the W3-2 round-5 precedent applied at
    /// design time): blocks past the count cap degrade to a typed
    /// RenderFailed with source, position, and description intact —
    /// never dropped, never rendered. Injectable budget keeps the
    /// test off the real renderer; the production cap is pinned.
    #[test]
    fn render_budget_degrades_past_the_diagram_count_cap() {
        let _guard = renderer_test_guard();
        let raws: Vec<RawDiagramBlock> = (0..4)
            .map(|i| RawDiagramBlock {
                source: "flowchart LR\nA --> B".to_string(),
                dialect: DiagramDialect::Mermaid,
                line: i as u32 + 1,
                byte_offset: i as u32 * 32,
            })
            .collect();
        let blocks = render_diagram_blocks_bounded(
            &raws,
            DiagramBudgets {
                max_rendered: 2,
                ..DiagramBudgets::default()
            },
        );
        assert_eq!(blocks.len(), 4, "over-budget blocks degrade, never drop");
        assert!(matches!(blocks[1].render_status, DiagramRenderStatus::Ok));
        assert!(blocks[1].svg.is_some());
        for block in &blocks[2..] {
            assert!(matches!(
                block.render_status,
                DiagramRenderStatus::RenderFailed { .. }
            ));
            assert!(block.svg.is_none());
            assert_eq!(block.structured_description, "Flowchart with 1 step.");
            assert_eq!(block.source, "flowchart LR\nA --> B");
        }
        assert_eq!(blocks[3].byte_offset, 96);
        assert_eq!(MAX_RENDERED_DIAGRAMS_PER_NOTE, 2_000);
    }

    /// Round 1 [high]: the source cap does not bound the EXPANSION —
    /// per-SVG output and aggregate retention caps stop unbounded
    /// artifact bytes from being retained or marshalled. Injectable
    /// budgets keep the fixture small; production values are pinned.
    #[test]
    fn render_budget_bounds_svg_output_and_retention() {
        let _guard = renderer_test_guard();
        let raws: Vec<RawDiagramBlock> = (0..3)
            .map(|i| RawDiagramBlock {
                source: "flowchart LR\nA --> B".to_string(),
                dialect: DiagramDialect::Mermaid,
                line: i as u32 + 1,
                byte_offset: i as u32 * 32,
            })
            .collect();
        let probe = render_diagram(&raws[0]);
        let svg_len = probe.svg.as_ref().expect("probe renders").len();

        // Per-SVG cap below the real output: every block degrades to
        // the typed shape and nothing is retained.
        let capped = render_diagram_blocks_bounded(
            &raws,
            DiagramBudgets {
                max_svg_bytes: svg_len - 1,
                ..DiagramBudgets::default()
            },
        );
        for block in &capped {
            assert!(block.svg.is_none());
            assert!(matches!(
                block.render_status,
                DiagramRenderStatus::RenderFailed { .. }
            ));
            assert_eq!(block.structured_description, "Flowchart with 1 step.");
        }

        // Aggregate retention sized for exactly two: the third keeps
        // description and source but marshals no SVG.
        let retained = render_diagram_blocks_bounded(
            &raws,
            DiagramBudgets {
                max_retained_svg_bytes: (svg_len * 2) + (svg_len / 2),
                ..DiagramBudgets::default()
            },
        );
        assert!(retained[0].svg.is_some());
        assert!(retained[1].svg.is_some());
        assert!(retained[2].svg.is_none());
        assert!(matches!(
            retained[2].render_status,
            DiagramRenderStatus::RenderFailed { .. }
        ));
        assert_eq!(retained[2].structured_description, "Flowchart with 1 step.");
        assert_eq!(retained[2].source, "flowchart LR\nA --> B");

        // Production caps stay coherent: one SVG can never exceed the
        // note-wide retention pool. (assert_eq keeps clippy's
        // assertions-on-constants lint quiet — these are deliberate
        // constant pins.)
        assert_eq!(MAX_DIAGRAM_SVG_BYTES, 2 * 1024 * 1024);
        assert_eq!(MAX_RETAINED_SVG_BYTES_PER_NOTE, 8 * 1024 * 1024);
        assert_eq!(
            MAX_RETAINED_SVG_BYTES_PER_NOTE / MAX_DIAGRAM_SVG_BYTES,
            4,
            "one SVG must never exceed the note-wide retention pool"
        );
    }

    /// An oversized source degrades BEFORE the renderer runs — and
    /// only that block: neighbors render normally.
    #[test]
    fn render_budget_degrades_oversized_diagrams_individually() {
        let _guard = renderer_test_guard();
        let oversized = RawDiagramBlock {
            source: format!("flowchart LR\n{}", "A --> B\n".repeat(9_000)),
            dialect: DiagramDialect::Mermaid,
            line: 1,
            byte_offset: 0,
        };
        assert!(oversized.source.len() > MAX_DIAGRAM_SOURCE_BYTES);
        let small = RawDiagramBlock {
            source: "flowchart LR\nA --> B".to_string(),
            dialect: DiagramDialect::Mermaid,
            line: 100,
            byte_offset: 80_000,
        };
        let blocks = render_diagram_blocks(&[oversized, small]);
        assert!(matches!(
            blocks[0].render_status,
            DiagramRenderStatus::RenderFailed { .. }
        ));
        assert!(blocks[0].svg.is_none());
        assert!(matches!(blocks[1].render_status, DiagramRenderStatus::Ok));
        assert!(blocks[1].svg.is_some(), "neighbor must render normally");
    }

    #[test]
    fn render_diagram_populates_description_even_on_malformed_source() {
        let raw = RawDiagramBlock {
            source: "@@@ garbage @@@".to_string(),
            dialect: DiagramDialect::Mermaid,
            line: 1,
            byte_offset: 0,
        };
        let block = render_diagram(&raw);
        // Whichever way the renderer reacted, the structured
        // description has to be non-empty so AT users have content.
        assert!(!block.structured_description.is_empty());
    }

    /// A parse failure whose text quotes the diagram's own words
    /// ("Unsupported" as a participant) is a failed render, not an
    /// unsupported dialect (#1955 comment 6930470821).
    #[test]
    fn a_parse_failure_that_quotes_unsupported_is_a_failed_render() {
        let _guard = renderer_test_guard();
        let raw = RawDiagramBlock {
            source: "sequenceDiagram\nparticipant Alice\nAlice->>Unsupported: hi\n".to_string(),
            dialect: DiagramDialect::Mermaid,
            line: 1,
            byte_offset: 0,
        };
        let block = render_diagram(&raw);
        // The renderer's own diagnosis, quoting the participant, not the
        // poisoned-renderer sentence a concurrent fact could leave.
        assert!(
            matches!(
                &block.render_status,
                DiagramRenderStatus::RenderFailed { message } if message.contains("'Unsupported'")
            ),
            "{:?}",
            block.render_status
        );
    }

    /// Audit #245 M1: mermaid-rs-renderer 0.2 accepts ANY input
    /// (returns `Ok(svg)` even for garbage). Pre-validate that the
    /// source's first non-blank line classifies as a known Mermaid
    /// kind before accepting the renderer's output — otherwise route
    /// to `UnsupportedDialect`.
    #[test]
    fn render_garbage_routes_to_unsupported_dialect_not_ok() {
        let raw = RawDiagramBlock {
            source: "@@@ garbage @@@".to_string(),
            dialect: DiagramDialect::Mermaid,
            line: 1,
            byte_offset: 0,
        };
        let block = render_diagram(&raw);
        match block.render_status {
            DiagramRenderStatus::UnsupportedDialect { .. } => {}
            other => panic!("expected UnsupportedDialect for unknown first-line; got {other:?}"),
        }
        assert!(block.svg.is_none(), "garbage input must not produce SVG");
    }

    #[test]
    fn render_empty_source_routes_to_render_failed() {
        let raw = RawDiagramBlock {
            source: "".to_string(),
            dialect: DiagramDialect::Mermaid,
            line: 1,
            byte_offset: 0,
        };
        let block = render_diagram(&raw);
        match block.render_status {
            DiagramRenderStatus::RenderFailed { .. } => {}
            other => panic!("expected RenderFailed for empty source; got {other:?}"),
        }
    }

    #[test]
    fn render_valid_flowchart_yields_ok_status() {
        let _guard = renderer_test_guard();
        let raw = RawDiagramBlock {
            source: "flowchart LR\nA --> B\n".to_string(),
            dialect: DiagramDialect::Mermaid,
            line: 1,
            byte_offset: 0,
        };
        let block = render_diagram(&raw);
        match block.render_status {
            DiagramRenderStatus::Ok => {}
            other => panic!("expected Ok for valid flowchart; got {other:?}"),
        }
        assert!(block.svg.is_some());
    }

    /// Codoki polish on M1: Mermaid theme/init directives at the
    /// top of a diagram look like `%%{ init: {...} }%%`. The
    /// validation must skip them and find the actual kind-
    /// declaring line below — otherwise every themed diagram
    /// in the wild reports as UnsupportedDialect.
    #[test]
    fn render_skips_init_directive_when_classifying() {
        let _guard = renderer_test_guard();
        let raw = RawDiagramBlock {
            source: "%%{ init: { 'theme': 'dark' } }%%\nflowchart LR\nA --> B\n".to_string(),
            dialect: DiagramDialect::Mermaid,
            line: 1,
            byte_offset: 0,
        };
        let block = render_diagram(&raw);
        match block.render_status {
            DiagramRenderStatus::Ok => {}
            other => panic!("themed flowchart should classify as Ok; got {other:?}"),
        }
    }

    #[test]
    fn render_skips_comment_lines_when_classifying() {
        let _guard = renderer_test_guard();
        let raw = RawDiagramBlock {
            source: "%% top-level comment\n%% another\nclassDiagram\nclass Foo\n".to_string(),
            dialect: DiagramDialect::Mermaid,
            line: 1,
            byte_offset: 0,
        };
        let block = render_diagram(&raw);
        match block.render_status {
            DiagramRenderStatus::Ok => {}
            other => {
                panic!("leading comment-only lines should not block kind detection; got {other:?}")
            }
        }
    }

    /// Once the flag is set, later renders are refused at once with one
    /// clear sentence. Since #1631 only a renderer error that names a
    /// poisoned lock sets it; this fact sets it by hand.
    #[test]
    fn poisoned_renderer_short_circuits_with_clear_message() {
        let _guard = renderer_test_guard();
        RENDERER_POISONED.store(true, Ordering::Relaxed);
        let result = try_render_mermaid("flowchart LR\nA --> B\n", DiagramBudgets::default(), None);
        match result {
            Err(RenderError::Failed(msg)) => {
                assert!(
                    msg.contains("unavailable for the rest of this session"),
                    "expected clear poison message; got {msg:?}"
                );
            }
            other => panic!("expected RenderError::Failed for poisoned renderer; got {other:?}"),
        }
    }

    /// The flag, set here by hand, reaches `render_diagram`: a valid
    /// flowchart still gets a structured description when its render is
    /// refused. Since #1631 only a renderer error that names a poisoned
    /// lock sets the flag.
    #[test]
    fn poisoned_renderer_still_produces_structured_description() {
        let _guard = renderer_test_guard();
        RENDERER_POISONED.store(true, Ordering::Relaxed);
        let raw = RawDiagramBlock {
            source: "flowchart LR\nA --> B\nB --> C\n".to_string(),
            dialect: DiagramDialect::Mermaid,
            line: 1,
            byte_offset: 0,
        };
        let block = render_diagram(&raw);
        assert!(
            !block.structured_description.is_empty(),
            "AT users must still get a description even when rendering is poisoned"
        );
        assert!(block.svg.is_none());
        match block.render_status {
            DiagramRenderStatus::RenderFailed { ref message } => {
                assert!(message.contains("unavailable"), "got {message:?}");
            }
            other => panic!("expected RenderFailed; got {other:?}"),
        }
    }

    fn mermaid(source: String) -> RawDiagramBlock {
        RawDiagramBlock {
            source,
            dialect: DiagramDialect::Mermaid,
            line: 1,
            byte_offset: 0,
        }
    }

    /// The renderer recurses in proportion to its input: in
    /// mermaid-rs-renderer 0.3.1 a 300-step chain overflows a 64 KiB
    /// stack. A host calls in on whatever thread it has, so the render
    /// must run on a stack of its own.
    #[test]
    fn render_runs_on_its_own_stack_whatever_the_caller_has() {
        let _guard = renderer_test_guard();
        let source: String = std::iter::once("flowchart TD\n".to_string())
            .chain((0..300).map(|i| format!("n{i}-->n{}\n", i + 1)))
            .collect();
        let raw = mermaid(source);
        // A generous time budget: this fact is about the stack, and an
        // unoptimised build renders slowly.
        let block = std::thread::Builder::new()
            .stack_size(64 * 1024)
            .spawn(move || render_diagram_within(&raw, budgets_with(Duration::from_secs(120))))
            .expect("spawn a caller with a 64 KiB stack")
            .join()
            .expect("the caller finished");
        assert_eq!(block.render_status, DiagramRenderStatus::Ok);
        assert!(block.svg.is_some());
    }

    /// The source cap holds inside the render itself, not only in the
    /// per-note budget: the render stack is sized for capped sources.
    #[test]
    fn render_diagram_refuses_a_source_over_the_cap_itself() {
        let _guard = renderer_test_guard();
        let mut source = String::from("flowchart TD\nA --> B\n");
        while source.len() <= MAX_DIAGRAM_SOURCE_BYTES {
            source.push_str("%% padding past the source cap\n");
        }
        let block = render_diagram(&mermaid(source));
        assert!(block.svg.is_none());
        assert_eq!(
            block.render_status,
            DiagramRenderStatus::RenderFailed {
                message: "diagram source exceeds the render budget".into()
            }
        );
    }

    /// `style`, `classDef` and `linkStyle` values reach the SVG
    /// verbatim. One past the cap is refused, with a message that says
    /// why; the cap itself still renders.
    #[test]
    fn render_refuses_a_style_value_past_the_url_reference_cap() {
        let _guard = renderer_test_guard();
        let templates = [
            "flowchart TD\nA\nstyle A fill:{value}\n",
            "flowchart TD\nA:::hot\nclassDef hot fill:{value}\n",
            "flowchart TD\nA-->B\nlinkStyle 0 stroke:{value}\n",
        ];
        for template in templates {
            let at_cap = template.replace("{value}", &"url(#a)".repeat(MAX_STYLE_URL_REFERENCES));
            let block = render_diagram(&mermaid(at_cap));
            assert_eq!(block.render_status, DiagramRenderStatus::Ok, "{template}");

            let over = template.replace("{value}", &"url(#a)".repeat(MAX_STYLE_URL_REFERENCES + 1));
            let block = render_diagram(&mermaid(over));
            assert!(block.svg.is_none(), "{template}");
            assert_eq!(
                block.render_status,
                DiagramRenderStatus::RenderFailed {
                    message: format!(
                        "a style value in this diagram has more than \
                         {MAX_STYLE_URL_REFERENCES} url() references"
                    )
                },
                "{template}"
            );
        }
    }

    #[test]
    fn render_refuses_a_style_value_nested_past_the_cap() {
        let _guard = renderer_test_guard();
        // `fill` reaches the SVG verbatim up to its first comma (Mermaid
        // separates style properties with commas); `stroke-width` is
        // parsed into a number and never would.
        let nested = |depth: usize| {
            format!(
                "flowchart TD\nA\nstyle A fill:{}red{}\n",
                "calc(".repeat(depth),
                ")".repeat(depth)
            )
        };
        let block = render_diagram(&mermaid(nested(MAX_STYLE_VALUE_NESTING)));
        assert_eq!(block.render_status, DiagramRenderStatus::Ok);

        let block = render_diagram(&mermaid(nested(MAX_STYLE_VALUE_NESTING + 1)));
        assert!(block.svg.is_none());
        assert_eq!(
            block.render_status,
            DiagramRenderStatus::RenderFailed {
                message: format!(
                    "a style value in this diagram nests brackets more than \
                     {MAX_STYLE_VALUE_NESTING} deep"
                )
            }
        );
    }

    /// The check reads attribute values and `<style>` declarations, the
    /// places a decoder parses as paint or CSS. Text content is not one
    /// of them, and each declaration is counted on its own.
    #[test]
    fn style_value_check_reads_values_and_declarations_not_text() {
        let passes =
            |body: String| check_rendered_style_values(&format!("<svg>{body}</svg>")).is_ok();
        let urls = |n: usize| "url(#a)".repeat(n);
        let brackets = |n: usize| format!("{}{}", "(".repeat(n), ")".repeat(n));
        let over = MAX_STYLE_URL_REFERENCES + 1;

        assert!(!passes(format!("<rect fill=\"{}\"/>", urls(over))));
        assert!(!passes(format!("<rect fill='{}'/>", urls(over))));
        assert!(!passes(format!("<style>a{{fill:{}}}</style>", urls(over))));
        // Each declaration counts on its own.
        let declarations = vec![format!("fill:{}", urls(MAX_STYLE_URL_REFERENCES)); 4].join(";");
        assert!(passes(format!("<style>a{{{declarations}}}</style>")));

        assert!(passes(format!(
            "<rect fill=\"{}\"/>",
            brackets(MAX_STYLE_VALUE_NESTING)
        )));
        assert!(!passes(format!(
            "<rect fill=\"{}\"/>",
            brackets(MAX_STYLE_VALUE_NESTING + 1)
        )));
        // Blocks nest like brackets.
        let blocks = format!(
            "{}a{{fill:red}}{}",
            "@media all{".repeat(MAX_STYLE_VALUE_NESTING),
            "}".repeat(MAX_STYLE_VALUE_NESTING)
        );
        assert!(!passes(format!("<style>{blocks}</style>")));

        // Text content is neither.
        assert!(passes(format!(
            "<text>{}{}</text>",
            urls(over * 10),
            brackets(100)
        )));
    }

    // --- Render time budgets (#1580) ---------------------------------------

    /// The render seam for one fact, cleared when the fact ends.
    struct SeamGuard;

    impl Drop for SeamGuard {
        fn drop(&mut self) {
            *RENDER_SEAM
                .lock()
                .unwrap_or_else(std::sync::PoisonError::into_inner) = None;
        }
    }

    /// Sets the seam for renders this thread asks for.
    fn render_seam(
        seam: impl Fn(&str) -> Result<String, String> + Send + Sync + 'static,
    ) -> SeamGuard {
        *RENDER_SEAM
            .lock()
            .unwrap_or_else(std::sync::PoisonError::into_inner) =
            Some((std::thread::current().id(), std::sync::Arc::new(seam)));
        SeamGuard
    }

    /// Opens a parked seam's gate when the fact ends, so a failed assertion
    /// cannot leave its renders parked, and abandoned, for every later fact.
    struct GateGuard(std::sync::Arc<AtomicBool>);

    impl Drop for GateGuard {
        fn drop(&mut self) {
            self.0.store(true, Ordering::SeqCst);
        }
    }

    /// Waits up to 10 s for `count` to reach `target`.
    fn reaches(count: &AtomicUsize, target: usize) -> bool {
        let deadline = Instant::now() + Duration::from_secs(10);
        while count.load(Ordering::SeqCst) < target {
            if Instant::now() >= deadline {
                return false;
            }
            std::thread::sleep(Duration::from_millis(5));
        }
        true
    }

    /// What a seam render returns: a small SVG with no style values.
    const SEAM_SVG: &str = "<svg xmlns=\"http://www.w3.org/2000/svg\"></svg>";

    fn flowchart() -> RawDiagramBlock {
        mermaid("flowchart LR\nA --> B".to_string())
    }

    fn budgets_with(per_diagram: Duration) -> DiagramBudgets {
        DiagramBudgets {
            max_render_time_per_diagram: per_diagram,
            ..DiagramBudgets::default()
        }
    }

    /// Every abandoned render finished and released its slot, within 10 s.
    fn abandoned_renders_settle() -> bool {
        let deadline = Instant::now() + Duration::from_secs(10);
        while ABANDONED_RENDERS.load(Ordering::SeqCst) != 0 {
            if Instant::now() >= deadline {
                return false;
            }
            std::thread::sleep(Duration::from_millis(5));
        }
        true
    }

    /// #1580: a render past the per-diagram budget stops being waited on.
    /// The block degrades with core's sentence while the render runs on,
    /// abandoned, and the render releases its slot when it ends.
    #[test]
    fn a_render_past_the_per_diagram_budget_degrades_with_the_budget_sentence() {
        let _guard = renderer_test_guard();
        let _seam = render_seam(|_| {
            std::thread::sleep(Duration::from_secs(1));
            Ok(SEAM_SVG.to_string())
        });
        let started = Instant::now();
        let block = render_diagram_within(&flowchart(), budgets_with(Duration::from_millis(100)));
        let waited = started.elapsed();
        assert!(
            waited < Duration::from_millis(800),
            "the render was waited on for {waited:?}"
        );
        assert!(block.svg.is_none());
        assert_eq!(
            block.render_status,
            DiagramRenderStatus::RenderFailed {
                message: render_time_exceeded_message("diagram", 1)
            }
        );
        assert_eq!(block.structured_description, "Flowchart with 1 step.");
        assert_eq!(block.source, "flowchart LR\nA --> B");
        assert_eq!(
            ABANDONED_RENDERS.load(Ordering::SeqCst),
            1,
            "the render runs on, abandoned"
        );
        assert!(
            abandoned_renders_settle(),
            "the abandoned render never released its slot"
        );
    }

    #[test]
    fn a_render_within_the_budget_is_unchanged() {
        let _guard = renderer_test_guard();
        let _seam = render_seam(|_| Ok(SEAM_SVG.to_string()));
        let block = render_diagram_within(&flowchart(), budgets_with(Duration::from_secs(5)));
        assert_eq!(block.render_status, DiagramRenderStatus::Ok);
        assert_eq!(block.svg.as_deref(), Some(SEAM_SVG.as_bytes()));
        assert_eq!(ABANDONED_RENDERS.load(Ordering::SeqCst), 0);
    }

    /// Budgets for a process whose renderer has not drawn anything yet: a
    /// warm-up of the fact's own, which runs the fact's seam.
    fn cold_budgets(per_diagram: Duration) -> DiagramBudgets {
        DiagramBudgets {
            warm_up: Box::leak(Box::new(RendererWarmUp::new())),
            ..budgets_with(per_diagram)
        }
    }

    /// Waits up to 10 s for `warm_up` to end.
    fn warms_up(warm_up: &RendererWarmUp) -> bool {
        let deadline = Instant::now() + Duration::from_secs(10);
        while !matches!(
            *warm_up
                .state
                .lock()
                .unwrap_or_else(std::sync::PoisonError::into_inner),
            WarmUpState::Warm
        ) {
            if Instant::now() >= deadline {
                return false;
            }
            std::thread::sleep(Duration::from_millis(5));
        }
        true
    }

    /// A seam whose first render is slow, as mermaid-rs-renderer's is: its
    /// first text measurement in a process scans the system fonts under a
    /// process-wide lock (#2131). Later renders return at once.
    fn slow_first_render(first: Duration) -> (SeamGuard, std::sync::Arc<AtomicUsize>) {
        let calls = std::sync::Arc::new(AtomicUsize::new(0));
        let counted = std::sync::Arc::clone(&calls);
        let seam = render_seam(move |_| {
            if counted.fetch_add(1, Ordering::SeqCst) == 0 {
                std::thread::sleep(first);
            }
            Ok(SEAM_SVG.to_string())
        });
        (seam, calls)
    }

    /// #2131: the renderer's one-time set-up is not charged to the first
    /// diagram. A two-node flowchart is drawn, and nothing is refused.
    #[test]
    fn a_slow_first_render_is_not_charged_to_the_first_diagram() {
        let _guard = renderer_test_guard();
        let (_seam, calls) = slow_first_render(Duration::from_secs(4));
        let rendered = render_diagram_blocks_reporting(
            &[flowchart(), flowchart()],
            cold_budgets(Duration::from_secs(3)),
        );
        let statuses: Vec<DiagramRenderStatus> = rendered
            .blocks
            .iter()
            .map(|block| block.render_status.clone())
            .collect();
        assert_eq!(
            statuses,
            [DiagramRenderStatus::Ok, DiagramRenderStatus::Ok],
            "the first diagram paid the renderer's set-up"
        );
        assert!(!rendered.transient);
        assert_eq!(
            calls.load(Ordering::SeqCst),
            3,
            "one warm-up, then one render per diagram"
        );
        assert!(abandoned_renders_settle());
    }

    /// #2131: a warm-up still running past its own budget refuses the
    /// render at once with its own sentence, transient so nothing caches
    /// it, and the next render after it ends is drawn.
    #[test]
    fn a_warm_up_past_its_budget_refuses_the_render_without_caching_it() {
        let _guard = renderer_test_guard();
        let (_seam, calls) = slow_first_render(Duration::from_secs(4));
        let budgets = DiagramBudgets {
            max_warm_up_time: Duration::from_millis(200),
            ..cold_budgets(MAX_RENDER_TIME_PER_DIAGRAM)
        };
        let started = Instant::now();
        let refused = render_diagram_blocks_reporting(&[flowchart(), flowchart()], budgets);
        let waited = started.elapsed();
        assert!(
            waited < Duration::from_secs(3),
            "the note waited {waited:?} on a warm-up past its budget"
        );
        let starting = DiagramRenderStatus::RenderFailed {
            message: render_time_exceeded_message("starting", 1),
        };
        assert_eq!(refused.blocks[0].render_status, starting);
        assert_eq!(refused.blocks[1].render_status, starting);
        assert!(refused.blocks[0].svg.is_none());
        assert_eq!(refused.blocks[0].source, "flowchart LR\nA --> B");
        assert!(
            refused.transient,
            "a refusal while the renderer starts must not be cached"
        );
        assert!(reaches(&calls, 1), "the warm-up never started its render");
        assert_eq!(calls.load(Ordering::SeqCst), 1, "only the warm-up ran");
        assert!(warms_up(budgets.warm_up), "the warm-up never ended");
        let after = render_diagram_blocks_reporting(&[flowchart()], budgets);
        assert_eq!(after.blocks[0].render_status, DiagramRenderStatus::Ok);
        assert!(!after.transient);
    }

    /// #2131: the warm-up's diagram reaches the real renderer's layout,
    /// where its label is measured, in the default family and in the
    /// unknown one. A source the renderer refused at parse would measure
    /// nothing and leave the renderer cold; a family the renderer did not
    /// take would leave the system fonts to the disk cache.
    #[test]
    fn the_warm_up_diagram_is_drawn_with_its_label() {
        let svg = mermaid_rs_renderer::render(RENDERER_WARM_UP_SOURCE)
            .expect("the warm-up diagram renders");
        assert!(
            svg.contains(">A<"),
            "the warm-up diagram's label is not in its drawing"
        );
        let mut options = mermaid_rs_renderer::RenderOptions::default();
        options.theme.font_family = RENDERER_WARM_UP_FONT_FAMILY.to_owned();
        let svg = mermaid_rs_renderer::render_with_options(RENDERER_WARM_UP_SOURCE, options)
            .expect("the warm-up diagram renders in the unknown family");
        assert!(svg.contains(">A<"));
        assert!(
            svg.contains(RENDERER_WARM_UP_FONT_FAMILY),
            "the renderer did not take the warm-up's family"
        );
    }

    /// #2131: the warm-up draws its diagram in the unknown family, which
    /// reads the system fonts whatever the disk cache holds, and then in the
    /// default one. A warm-up that drew nothing would leave the scan to a
    /// note's first diagram.
    #[test]
    fn the_warm_up_draws_its_diagram_in_the_unknown_family_then_the_default() {
        let mut drawn = Vec::new();
        warm_the_renderer_with(&mut |source, options| {
            drawn.push((source.to_owned(), options.theme.font_family));
        });
        let default_family = mermaid_rs_renderer::RenderOptions::default()
            .theme
            .font_family;
        assert_ne!(default_family, RENDERER_WARM_UP_FONT_FAMILY);
        assert_eq!(
            drawn,
            [
                (
                    RENDERER_WARM_UP_SOURCE.to_owned(),
                    RENDERER_WARM_UP_FONT_FAMILY.to_owned()
                ),
                (RENDERER_WARM_UP_SOURCE.to_owned(), default_family),
            ]
        );
    }

    /// #2131: the renderer's one-time set-up is not charged to the note's
    /// budget either.
    #[test]
    fn a_slow_first_render_is_not_charged_to_the_note() {
        let _guard = renderer_test_guard();
        let (_seam, _calls) = slow_first_render(Duration::from_secs(4));
        let blocks = render_diagram_blocks_bounded(
            &[flowchart(), flowchart()],
            DiagramBudgets {
                max_render_time_per_note: Duration::from_secs(3),
                ..cold_budgets(Duration::from_secs(3))
            },
        );
        assert_eq!(blocks[0].render_status, DiagramRenderStatus::Ok);
        assert_eq!(blocks[1].render_status, DiagramRenderStatus::Ok);
        assert!(abandoned_renders_settle());
    }

    /// Once a note's renders have used its budget, the remaining diagrams
    /// degrade with the note's sentence and are never handed to the renderer.
    #[test]
    fn a_note_past_its_render_budget_degrades_the_rest_without_rendering() {
        let _guard = renderer_test_guard();
        let calls = std::sync::Arc::new(AtomicUsize::new(0));
        let counted = std::sync::Arc::clone(&calls);
        let _seam = render_seam(move |_| {
            counted.fetch_add(1, Ordering::SeqCst);
            std::thread::sleep(Duration::from_millis(400));
            Ok(SEAM_SVG.to_string())
        });
        let raws = vec![flowchart(); 3];
        let blocks = render_diagram_blocks_bounded(
            &raws,
            DiagramBudgets {
                max_render_time_per_note: Duration::from_millis(600),
                ..DiagramBudgets::default()
            },
        );
        let note = DiagramRenderStatus::RenderFailed {
            message: render_time_exceeded_message("note", 1),
        };
        assert_eq!(blocks.len(), 3, "a degraded block is never dropped");
        assert_eq!(blocks[0].render_status, DiagramRenderStatus::Ok);
        // The second render starts before the deadline and is waited on
        // only for what is left of it; the third is due past it.
        assert_eq!(blocks[1].render_status, note);
        assert_eq!(blocks[2].render_status, note);
        assert!(blocks[2].svg.is_none());
        assert_eq!(blocks[2].structured_description, "Flowchart with 1 step.");
        assert_eq!(
            calls.load(Ordering::SeqCst),
            2,
            "a block past the note's deadline was handed to the renderer"
        );
        assert!(abandoned_renders_settle());
    }

    /// A render that starts close to the note's deadline is waited on only
    /// for what is left of it, and says so with the note's sentence: no
    /// note holds a refresh past its budget.
    #[test]
    fn a_render_near_the_note_deadline_waits_only_for_what_is_left() {
        let _guard = renderer_test_guard();
        let _seam = render_seam(|_| {
            std::thread::sleep(Duration::from_secs(1));
            Ok(SEAM_SVG.to_string())
        });
        let started = Instant::now();
        let blocks = render_diagram_blocks_bounded(
            &[flowchart()],
            DiagramBudgets {
                max_render_time_per_note: Duration::from_millis(150),
                ..DiagramBudgets::default()
            },
        );
        let waited = started.elapsed();
        assert!(
            waited < Duration::from_millis(800),
            "the note's render was waited on for {waited:?}"
        );
        assert_eq!(
            blocks[0].render_status,
            DiagramRenderStatus::RenderFailed {
                message: render_time_exceeded_message("note", 1)
            }
        );
        assert!(abandoned_renders_settle());
    }

    /// Past its deadline a note's unsupported or empty block keeps its own
    /// reason: the deadline is checked where a render would start.
    #[test]
    fn a_block_past_the_note_deadline_keeps_a_reason_of_its_own() {
        let _guard = renderer_test_guard();
        let blocks = render_diagram_blocks_bounded(
            &[
                mermaid("weirdDiagram\nstuff".to_string()),
                mermaid(String::new()),
            ],
            DiagramBudgets {
                max_render_time_per_note: Duration::ZERO,
                ..DiagramBudgets::default()
            },
        );
        assert!(matches!(
            blocks[0].render_status,
            DiagramRenderStatus::UnsupportedDialect { .. }
        ));
        assert_eq!(
            blocks[1].render_status,
            DiagramRenderStatus::RenderFailed {
                message: "empty diagram source".into()
            }
        );
    }

    /// While `max_abandoned_renders` abandoned renders are still running, a
    /// new render is refused without starting; once they end, rendering
    /// works again.
    #[test]
    fn abandoned_renders_are_capped_and_new_renders_are_refused_while_the_cap_holds() {
        let _guard = renderer_test_guard();
        let released = std::sync::Arc::new(AtomicBool::new(false));
        let calls = std::sync::Arc::new(AtomicUsize::new(0));
        let (gate, counted) = (
            std::sync::Arc::clone(&released),
            std::sync::Arc::clone(&calls),
        );
        let _seam = render_seam(move |_| {
            counted.fetch_add(1, Ordering::SeqCst);
            while !gate.load(Ordering::SeqCst) {
                std::thread::sleep(Duration::from_millis(5));
            }
            Ok(SEAM_SVG.to_string())
        });
        let _gate = GateGuard(std::sync::Arc::clone(&released));
        let budgets = budgets_with(Duration::from_millis(50));
        let timed_out = DiagramRenderStatus::RenderFailed {
            message: render_time_exceeded_message("diagram", 1),
        };
        for _ in 0..MAX_ABANDONED_RENDERS {
            assert_eq!(
                render_diagram_within(&flowchart(), budgets).render_status,
                timed_out
            );
        }
        assert_eq!(
            ABANDONED_RENDERS.load(Ordering::SeqCst),
            MAX_ABANDONED_RENDERS
        );
        assert!(
            reaches(&calls, MAX_ABANDONED_RENDERS),
            "the abandoned renders never started"
        );

        let refused = render_diagram_blocks_reporting(&[flowchart()], budgets);
        assert_eq!(
            refused.blocks[0].render_status,
            DiagramRenderStatus::RenderFailed {
                message: render_time_exceeded_message("busy", 1)
            }
        );
        assert!(refused.transient, "a refusal at the cap must not be cached");
        assert_eq!(
            calls.load(Ordering::SeqCst),
            MAX_ABANDONED_RENDERS,
            "a render was started past the cap"
        );

        released.store(true, Ordering::SeqCst);
        assert!(
            abandoned_renders_settle(),
            "the abandoned renders never released their slots"
        );
        let after =
            render_diagram_blocks_reporting(&[flowchart()], budgets_with(Duration::from_secs(5)));
        assert_eq!(after.blocks[0].render_status, DiagramRenderStatus::Ok);
        assert!(!after.transient);
    }

    /// The session caches a note's blocks, but not a refusal at the cap: once
    /// the earlier renders end, the same note renders.
    #[test]
    fn a_refusal_at_the_cap_is_not_cached_by_the_session() {
        let _guard = renderer_test_guard();
        let released = std::sync::Arc::new(AtomicBool::new(false));
        let calls = std::sync::Arc::new(AtomicUsize::new(0));
        let (gate, counted) = (
            std::sync::Arc::clone(&released),
            std::sync::Arc::clone(&calls),
        );
        let _seam = render_seam(move |_| {
            counted.fetch_add(1, Ordering::SeqCst);
            while !gate.load(Ordering::SeqCst) {
                std::thread::sleep(Duration::from_millis(5));
            }
            Ok(SEAM_SVG.to_string())
        });
        let _gate = GateGuard(std::sync::Arc::clone(&released));
        for _ in 0..MAX_ABANDONED_RENDERS {
            let _ = render_diagram_within(&flowchart(), budgets_with(Duration::from_millis(50)));
        }
        assert!(reaches(&calls, MAX_ABANDONED_RENDERS));

        let tmp = tempfile::tempdir().unwrap();
        std::fs::write(
            tmp.path().join("note.md"),
            "```mermaid\nflowchart LR\nA --> B\n```\n",
        )
        .unwrap();
        let session =
            crate::session::VaultSession::from_filesystem(tmp.path().to_path_buf()).unwrap();
        session
            .scan_initial(&crate::session::CancelToken::new())
            .unwrap();
        let busy = DiagramRenderStatus::RenderFailed {
            message: render_time_exceeded_message(
                "busy",
                budget_seconds(MAX_RENDER_TIME_PER_DIAGRAM),
            ),
        };
        assert_eq!(
            session.get_diagram_blocks("note.md").unwrap()[0].render_status,
            busy
        );

        released.store(true, Ordering::SeqCst);
        assert!(abandoned_renders_settle());
        assert_eq!(
            session.get_diagram_blocks("note.md").unwrap()[0].render_status,
            DiagramRenderStatus::Ok,
            "the refusal was cached"
        );
    }

    /// Opens a parked seam's gate once `bound` has passed if the call waiting on
    /// it has not returned, so a fact whose budget wait never ends fails within
    /// the bound instead of holding the renderer's lock for every later fact.
    /// Answers whether it fired, and a guard that stops it when dropped, on an
    /// assertion's unwind too.
    fn seam_watchdog(
        gate: &std::sync::Arc<AtomicBool>,
        bound: Duration,
    ) -> (std::sync::Arc<AtomicBool>, GateGuard) {
        let fired = std::sync::Arc::new(AtomicBool::new(false));
        let stopped = std::sync::Arc::new(AtomicBool::new(false));
        let (gate, fired_here, stop) = (
            std::sync::Arc::clone(gate),
            std::sync::Arc::clone(&fired),
            std::sync::Arc::clone(&stopped),
        );
        std::thread::spawn(move || {
            let deadline = Instant::now() + bound;
            while !stop.load(Ordering::SeqCst) {
                if Instant::now() >= deadline {
                    fired_here.store(true, Ordering::SeqCst);
                    gate.store(true, Ordering::SeqCst);
                    return;
                }
                std::thread::sleep(Duration::from_millis(10));
            }
        });
        (fired, GateGuard(stopped))
    }

    /// #2152: a render past its time budget says nothing final about the
    /// diagram (on a slow machine a two-node flowchart passes it), so it is
    /// transient, and once the render ends the same diagram is drawn.
    #[test]
    fn a_render_past_its_budget_is_transient() {
        let _guard = renderer_test_guard();
        let released = std::sync::Arc::new(AtomicBool::new(false));
        let gate = std::sync::Arc::clone(&released);
        let _seam = render_seam(move |_| {
            while !gate.load(Ordering::SeqCst) {
                std::thread::sleep(Duration::from_millis(5));
            }
            Ok(SEAM_SVG.to_string())
        });
        let _gate = GateGuard(std::sync::Arc::clone(&released));
        let (watchdog_fired, watchdog) = seam_watchdog(&released, Duration::from_secs(30));
        let budgets = budgets_with(Duration::from_millis(50));
        let timed_out = render_diagram_blocks_reporting(&[flowchart()], budgets);
        drop(watchdog);
        assert!(
            !watchdog_fired.load(Ordering::SeqCst),
            "the render's budget never ended the wait; the watchdog opened the seam"
        );
        assert_eq!(
            timed_out.blocks[0].render_status,
            DiagramRenderStatus::RenderFailed {
                message: render_time_exceeded_message("diagram", 1)
            }
        );
        assert!(
            timed_out.transient,
            "a render past its budget must not be cached"
        );

        released.store(true, Ordering::SeqCst);
        assert!(
            abandoned_renders_settle(),
            "the abandoned render never released its slot"
        );
        let after =
            render_diagram_blocks_reporting(&[flowchart()], budgets_with(Duration::from_secs(5)));
        assert_eq!(after.blocks[0].render_status, DiagramRenderStatus::Ok);
        assert!(!after.transient);
    }

    /// #2152: a render the note's time budget left no time to start is
    /// transient too, so the next view renders the note again.
    #[test]
    fn a_render_past_the_note_deadline_is_transient() {
        let _guard = renderer_test_guard();
        let refused = render_diagram_blocks_reporting(
            &[flowchart()],
            DiagramBudgets {
                max_render_time_per_note: Duration::ZERO,
                ..DiagramBudgets::default()
            },
        );
        assert_eq!(
            refused.blocks[0].render_status,
            DiagramRenderStatus::RenderFailed {
                message: render_time_exceeded_message("note", budget_seconds(Duration::ZERO))
            }
        );
        assert!(
            refused.transient,
            "a render past the note's deadline must not be cached"
        );
    }

    /// #2152: the session does not cache a render past its time budget. Once
    /// the render ends, the same note's next view draws the diagram. This
    /// fact waits out the real per-diagram budget once, under a watchdog.
    #[test]
    fn a_render_past_its_budget_is_not_cached_by_the_session() {
        let _guard = renderer_test_guard();
        let released = std::sync::Arc::new(AtomicBool::new(false));
        let gate = std::sync::Arc::clone(&released);
        let _seam = render_seam(move |_| {
            while !gate.load(Ordering::SeqCst) {
                std::thread::sleep(Duration::from_millis(5));
            }
            Ok(SEAM_SVG.to_string())
        });
        let _gate = GateGuard(std::sync::Arc::clone(&released));

        let tmp = tempfile::tempdir().unwrap();
        std::fs::write(
            tmp.path().join("note.md"),
            "```mermaid\nflowchart LR\nA --> B\n```\n",
        )
        .unwrap();
        let session =
            crate::session::VaultSession::from_filesystem(tmp.path().to_path_buf()).unwrap();
        session
            .scan_initial(&crate::session::CancelToken::new())
            .unwrap();
        let timed_out = DiagramRenderStatus::RenderFailed {
            message: render_time_exceeded_message(
                "diagram",
                budget_seconds(MAX_RENDER_TIME_PER_DIAGRAM),
            ),
        };
        let (watchdog_fired, watchdog) = seam_watchdog(&released, Duration::from_secs(30));
        let first = session.get_diagram_blocks("note.md").unwrap()[0]
            .render_status
            .clone();
        drop(watchdog);
        assert!(
            !watchdog_fired.load(Ordering::SeqCst),
            "the session's render budget never ended the wait; the watchdog opened the seam"
        );
        assert_eq!(first, timed_out);

        released.store(true, Ordering::SeqCst);
        assert!(abandoned_renders_settle());
        assert_eq!(
            session.get_diagram_blocks("note.md").unwrap()[0].render_status,
            DiagramRenderStatus::Ok,
            "the time-out was cached"
        );
    }

    /// An abandoned render that panics releases its slot all the same, and
    /// its panic disables nothing: the next render is attempted (#1631).
    #[test]
    fn an_abandoned_render_that_panics_still_releases_its_slot() {
        let _guard = renderer_test_guard();
        let seam = render_seam(|_| {
            std::thread::sleep(Duration::from_secs(1));
            panic!("slate-1580: an abandoned render panics");
        });
        let block = render_diagram_within(&flowchart(), budgets_with(Duration::from_millis(50)));
        assert_eq!(
            block.render_status,
            DiagramRenderStatus::RenderFailed {
                message: render_time_exceeded_message("diagram", 1)
            }
        );
        assert!(
            abandoned_renders_settle(),
            "the panicking render never released its slot"
        );
        assert!(
            !RENDERER_POISONED.load(Ordering::SeqCst),
            "an abandoned render's panic set the session-long flag"
        );
        drop(seam);
        let _seam = render_seam(|_| Ok(SEAM_SVG.to_string()));
        assert_eq!(
            render_diagram(&flowchart()).render_status,
            DiagramRenderStatus::Ok,
            "the render after an abandoned render panicked"
        );
    }

    // --- A panicked render fails alone (#1631) -----------------------------

    /// What a diagram whose render panicked says. Written out here, not read
    /// from the product's copy, so a change to the sentence fails these facts.
    const PANICKED_RENDER_SENTENCE: &str =
        "Diagram not drawn: the renderer failed on this diagram. The source follows.";

    /// A diagram whose render panics fails alone, with core's sentence, and
    /// the next diagram is rendered.
    #[test]
    fn a_render_after_a_panicked_render_still_renders() {
        let _guard = renderer_test_guard();
        let seam = render_seam(|_| panic!("slate-1631: a render panics"));
        let panicked = render_diagram(&flowchart());
        drop(seam);
        assert_eq!(
            panicked.render_status,
            DiagramRenderStatus::RenderFailed {
                message: PANICKED_RENDER_SENTENCE.into()
            }
        );
        assert!(panicked.svg.is_none());
        assert_eq!(panicked.structured_description, "Flowchart with 1 step.");
        assert_eq!(panicked.source, "flowchart LR\nA --> B");

        // The real renderer, in the same process.
        let next = render_diagram(&flowchart());
        assert_eq!(
            next.render_status,
            DiagramRenderStatus::Ok,
            "the render after a panicked render"
        );
        assert!(
            next.svg.as_deref().is_some_and(|svg| !svg.is_empty()),
            "the render after a panicked render has no SVG"
        );
        assert!(
            !RENDERER_POISONED.load(Ordering::SeqCst),
            "a panic set the session-long flag"
        );
    }

    /// In one note, the diagram whose render panics is the only one that
    /// fails, and its failure is final: it is not a refusal to retry.
    #[test]
    fn one_panicking_diagram_in_a_note_leaves_the_others_rendering() {
        let _guard = renderer_test_guard();
        let _seam = render_seam(|source| {
            if source.contains("slate1631panics") {
                panic!("slate-1631: this diagram's render panics");
            }
            Ok(SEAM_SVG.to_string())
        });
        let raws = [
            mermaid("flowchart LR\nslate1631panics --> B".to_string()),
            flowchart(),
            flowchart(),
        ];
        let rendered = render_diagram_blocks_reporting(&raws, DiagramBudgets::default());
        let statuses: Vec<DiagramRenderStatus> = rendered
            .blocks
            .iter()
            .map(|block| block.render_status.clone())
            .collect();
        assert_eq!(
            statuses,
            [
                DiagramRenderStatus::RenderFailed {
                    message: PANICKED_RENDER_SENTENCE.into()
                },
                DiagramRenderStatus::Ok,
                DiagramRenderStatus::Ok,
            ]
        );
        assert!(
            !rendered.transient,
            "a panicked render is this diagram's failure, not a refusal to retry"
        );
    }

    /// The renderer's parse diagnosis quotes the diagram's own source. A
    /// name in it is the note's text, never a report of a poisoned lock.
    #[test]
    fn a_diagram_that_quotes_poison_in_its_error_does_not_disable_diagrams() {
        let _guard = renderer_test_guard();
        let block = render_diagram(&mermaid(
            "sequenceDiagram\nparticipant Alice\nparticipant Bob\nAlice->>PoisonError: hi\n"
                .to_string(),
        ));
        let DiagramRenderStatus::RenderFailed { message } = &block.render_status else {
            panic!("expected RenderFailed; got {:?}", block.render_status);
        };
        assert!(
            !message.contains("unavailable") && !message.contains("internal state was poisoned"),
            "a parse diagnosis was read as a poisoned lock: {message:?}"
        );
        assert!(
            message.contains("PoisonError"),
            "premise: the renderer no longer quotes the undeclared participant's name: {message:?}"
        );
        assert!(
            !RENDERER_POISONED.load(Ordering::SeqCst),
            "a parse diagnosis set the session-long flag"
        );
        assert_eq!(
            render_diagram(&flowchart()).render_status,
            DiagramRenderStatus::Ok,
            "the render after a diagram whose error quotes its source"
        );
    }

    /// What the diagram whose render returned the lock error says, and what
    /// every later diagram in the process says. Written out: both are kept
    /// byte for byte.
    const LOCK_ERROR_SENTENCE: &str = "mermaid renderer's internal state was poisoned by a \
         previous render failure; rendering is unavailable for the rest of this session";
    const UNAVAILABLE_SENTENCE: &str = "mermaid renderer is unavailable for the rest of this \
         session (a previous render caused a panic that poisoned the renderer's internal state)";

    /// The one case that still disables diagrams for the process: a renderer
    /// error, not a parse diagnosis, that names a poisoned lock in either of
    /// std's wordings. A seam's `Err` stands in for it.
    #[test]
    fn an_upstream_error_that_names_a_poisoned_lock_disables_diagrams_for_the_session() {
        let _guard = renderer_test_guard();
        for text in [
            "poisoned lock: another task failed inside",
            "PoisonError { .. }",
        ] {
            reset_renderer_poisoned();
            let seam = render_seam(move |_| Err(text.to_string()));
            assert_eq!(
                render_diagram(&flowchart()).render_status,
                DiagramRenderStatus::RenderFailed {
                    message: LOCK_ERROR_SENTENCE.into()
                },
                "the render whose error was {text:?}"
            );
            assert!(
                RENDERER_POISONED.load(Ordering::SeqCst),
                "an error that names a poisoned lock ({text:?}) did not set the flag"
            );
            drop(seam);

            let calls = std::sync::Arc::new(AtomicUsize::new(0));
            let counted = std::sync::Arc::clone(&calls);
            let _seam = render_seam(move |_| {
                counted.fetch_add(1, Ordering::SeqCst);
                Ok(SEAM_SVG.to_string())
            });
            assert_eq!(
                render_diagram(&flowchart()).render_status,
                DiagramRenderStatus::RenderFailed {
                    message: UNAVAILABLE_SENTENCE.into()
                },
                "the render after the error {text:?}"
            );
            assert_eq!(
                calls.load(Ordering::SeqCst),
                0,
                "a render was started after the lock error {text:?}"
            );
        }
    }

    /// `names_a_poisoned_lock` matches what std prints for a lock that
    /// really is poisoned, and not a diagram's own words.
    #[test]
    fn the_poisoned_lock_texts_are_what_std_prints() {
        let lock = std::sync::Arc::new(std::sync::Mutex::new(()));
        let held = std::sync::Arc::clone(&lock);
        let holder = std::thread::spawn(move || {
            let _held = held.lock().unwrap();
            panic!("slate-1631: poison the lock");
        });
        assert!(holder.join().is_err(), "premise: the holder did not panic");
        let error = lock.lock().expect_err("premise: the lock is not poisoned");
        let (display, debug) = (format!("{error}"), format!("{error:?}"));
        assert!(
            names_a_poisoned_lock(&display),
            "std's Display for a poisoned lock is not matched: {display:?}"
        );
        assert!(
            names_a_poisoned_lock(&debug),
            "std's Debug for a poisoned lock is not matched: {debug:?}"
        );
        // Each wording is matched by its own literal.
        assert!(!display.contains("PoisonError"), "{display:?}");
        assert!(!debug.contains("poisoned lock"), "{debug:?}");

        assert!(!names_a_poisoned_lock(
            "unknown participant 'Poison' at line 4"
        ));
        assert!(!names_a_poisoned_lock("food poisoning"));
        assert!(!names_a_poisoned_lock(""));
    }

    /// An error under a context, as `anyhow`'s `.context(..)` chains one:
    /// the outer link's text is the context alone, and the wrapped error
    /// is its source.
    #[derive(Debug)]
    struct UnderContext {
        context: &'static str,
        source: Box<dyn std::error::Error + 'static>,
    }

    impl std::fmt::Display for UnderContext {
        fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
            f.write_str(self.context)
        }
    }

    impl std::error::Error for UnderContext {
        fn source(&self) -> Option<&(dyn std::error::Error + 'static)> {
            Some(self.source.as_ref())
        }
    }

    /// As `anyhow::Error` gives its outermost link, so `UpstreamError::read`
    /// takes this error the way it takes the renderer's.
    impl AsRef<dyn std::error::Error + 'static> for UnderContext {
        fn as_ref(&self) -> &(dyn std::error::Error + 'static) {
            self
        }
    }

    /// A lock's error under a context shows only the context as its own
    /// text. The whole chain is read, so it still disables diagrams.
    #[test]
    fn a_poisoned_lock_error_under_a_context_still_disables_diagrams() {
        let _guard = renderer_test_guard();
        let lock: &'static std::sync::Mutex<()> = Box::leak(Box::new(std::sync::Mutex::new(())));
        let holder = std::thread::spawn(move || {
            let _held = lock.lock().unwrap();
            panic!("slate-1631: poison the lock");
        });
        assert!(holder.join().is_err(), "premise: the holder did not panic");
        let wrapped = UnderContext {
            context: "measuring label text",
            source: Box::new(lock.lock().expect_err("premise: the lock is not poisoned")),
        };
        let shown = wrapped.to_string();
        assert!(
            !names_a_poisoned_lock(&shown),
            "premise: the error's own text names the lock: {shown:?}"
        );

        let error = UpstreamError::read(&wrapped);
        assert_eq!(
            error.text, shown,
            "the reason shown is the error's own text"
        );
        assert!(!error.parse_diagnosis);
        assert!(
            error.names_poisoned_lock,
            "a link below the context was not read"
        );
        match classify_upstream_error(error) {
            RenderError::Failed(message) => assert_eq!(message, LOCK_ERROR_SENTENCE),
            other => panic!("expected the lock error's sentence; got {other:?}"),
        }
        assert!(
            RENDERER_POISONED.load(Ordering::SeqCst),
            "a lock error under a context did not set the flag"
        );
    }

    /// A parse diagnosis under a context is still a parse diagnosis: it
    /// quotes the diagram, here a participant named `PoisonError`, and
    /// sets nothing.
    #[test]
    fn a_parse_diagnosis_under_a_context_still_sets_nothing() {
        let _guard = renderer_test_guard();
        let Err(diagnosis) = mermaid_rs_renderer::parse_mermaid_strict(
            "sequenceDiagram\nparticipant Alice\nparticipant Bob\nAlice->>PoisonError: hi\n",
        ) else {
            panic!("premise: the renderer accepts an undeclared participant");
        };
        let wrapped = UnderContext {
            context: "parsing the diagram",
            source: Box::new(diagnosis),
        };

        let error = UpstreamError::read(&wrapped);
        assert!(
            error.names_poisoned_lock,
            "premise: the diagnosis no longer quotes the participant's name"
        );
        assert!(
            error.parse_diagnosis,
            "a parse diagnosis below the context was not read"
        );
        match classify_upstream_error(error) {
            RenderError::Failed(message) => assert_eq!(message, "parsing the diagram"),
            other => panic!("expected the error's own text; got {other:?}"),
        }
        assert!(
            !RENDERER_POISONED.load(Ordering::SeqCst),
            "a parse diagnosis under a context set the session-long flag"
        );
    }

    // --- The test-fault seam (#1631) ---------------------------------------

    /// The seam's variables, set for one fact and removed when it ends, on
    /// return and while unwinding. The census at
    /// `session/tests/fault_guard.rs` reads literal names only, and the fault
    /// guard it points to is private to the session's facts. These two are
    /// written by their constants, only while the renderer test lock is held
    /// (the borrow is the proof), and removed on drop. They are not in
    /// `FAULT_VARIABLES`: no session fact sets them, so the fault guard has
    /// nothing of theirs to clear.
    struct FaultSeamGuard<'a> {
        _renderer: &'a RendererTestGuard,
    }

    impl<'a> FaultSeamGuard<'a> {
        fn set(renderer: &'a RendererTestGuard, name: &'static str, value: &str) -> Self {
            assert!(
                name == FAULT_DIAGRAM_PANIC_ENV || name == FAULT_DIAGRAM_POISON_ENV,
                "{name} is not one of the diagram seam's variables"
            );
            let guard = FaultSeamGuard {
                _renderer: renderer,
            };
            // SAFETY: `set_var` is sound when no other thread reads or writes
            // the environment at the same time except through std, whose
            // own readers and writers take its lock (on Windows the call is
            // always sound). Under `cargo test` other facts run on other
            // threads, and a C library's `getenv` on one of them does not
            // take std's lock: that is the exposure the fault guard in
            // `session/tests/common.rs` has for the same calls, and
            // nextest's process per fact removes it in CI. The renderer
            // test lock keeps other writers of these two variables out; it
            // is not what makes the call sound.
            unsafe { std::env::set_var(name, value) };
            guard
        }
    }

    impl Drop for FaultSeamGuard<'_> {
        fn drop(&mut self) {
            for name in [FAULT_DIAGRAM_PANIC_ENV, FAULT_DIAGRAM_POISON_ENV] {
                // SAFETY: as for `set_var` in `set`. The borrow outlives this
                // guard, so the renderer test lock still keeps other writers
                // of these two variables out, on return and while unwinding.
                unsafe { std::env::remove_var(name) };
            }
        }
    }

    /// The names a field pass and the Windows fact write out.
    #[test]
    fn the_fault_seam_reads_the_names_a_field_pass_sets() {
        assert_eq!(FAULT_DIAGRAM_PANIC_ENV, "SLATE_TEST_FAULT_DIAGRAM_PANIC");
        assert_eq!(FAULT_DIAGRAM_POISON_ENV, "SLATE_TEST_FAULT_DIAGRAM_POISON");
    }

    /// Through the environment and the real render path: the diagram the
    /// panic variable names fails alone, and the next one is drawn.
    #[test]
    fn the_fault_seam_panics_only_the_diagram_it_names() {
        let guard = renderer_test_guard();
        let _env = FaultSeamGuard::set(&guard, FAULT_DIAGRAM_PANIC_ENV, "cb27seampanic");
        let named = render_diagram(&mermaid("flowchart LR\ncb27seampanic --> B".to_string()));
        assert_eq!(
            named.render_status,
            DiagramRenderStatus::RenderFailed {
                message: PANICKED_RENDER_SENTENCE.into()
            }
        );
        assert!(named.svg.is_none());
        let next = render_diagram(&flowchart());
        assert_eq!(
            next.render_status,
            DiagramRenderStatus::Ok,
            "a diagram the seam does not name"
        );
        assert!(next.svg.as_deref().is_some_and(|svg| !svg.is_empty()));
        assert!(
            !RENDERER_POISONED.load(Ordering::SeqCst),
            "the seam's panic set the session-long flag"
        );
    }

    /// Through the environment: the diagram the poison variable names
    /// returns the lock error, and diagrams are disabled after it.
    #[test]
    fn the_fault_seam_can_name_a_poisoned_lock() {
        let guard = renderer_test_guard();
        let _env = FaultSeamGuard::set(&guard, FAULT_DIAGRAM_POISON_ENV, "cb27seamlock");
        assert_eq!(
            render_diagram(&mermaid("flowchart LR\ncb27seamlock --> B".to_string())).render_status,
            DiagramRenderStatus::RenderFailed {
                message: LOCK_ERROR_SENTENCE.into()
            }
        );
        assert_eq!(
            render_diagram(&flowchart()).render_status,
            DiagramRenderStatus::RenderFailed {
                message: UNAVAILABLE_SENTENCE.into()
            }
        );
    }

    /// The seam's decision reads no environment here: unset, empty, or
    /// naming another diagram, a variable asks nothing of this render.
    #[test]
    fn the_fault_seam_is_inert_when_unset_or_empty() {
        let source = "flowchart LR\nA --> B";
        assert_eq!(diagram_fault(None, None, source), DiagramFault::None);
        assert_eq!(
            diagram_fault(Some(""), Some(""), source),
            DiagramFault::None
        );
        assert_eq!(
            diagram_fault(Some("slate1631elsewhere"), Some("slate1631other"), source),
            DiagramFault::None
        );
        // A value the source holds names it, one variable at a time.
        assert_eq!(
            diagram_fault(Some("A --> B"), None, source),
            DiagramFault::Panic
        );
        assert_eq!(
            diagram_fault(Some(""), Some("A --> B"), source),
            DiagramFault::PoisonedLock
        );
        assert_eq!(
            diagram_fault(Some("A --> B"), Some("A --> B"), source),
            DiagramFault::Panic
        );
    }

    /// The sentences both hosts show verbatim as the failed state's reason.
    #[test]
    fn render_time_exceeded_message_has_its_forms() {
        assert_eq!(
            render_time_exceeded_message("diagram", 5),
            "Diagram not drawn: rendering took longer than 5 seconds. The source follows."
        );
        assert_eq!(
            render_time_exceeded_message("note", 20),
            "Diagram not drawn: this note's diagrams used their 20-second render budget. \
             The source follows."
        );
        assert_eq!(
            render_time_exceeded_message("busy", 5),
            "Diagram not drawn: earlier diagrams are still rendering past their 5-second \
             budget. The source follows."
        );
        assert_eq!(
            render_time_exceeded_message("image", 3),
            "Image not shown: decoding took longer than 3 seconds."
        );
        assert_eq!(
            render_time_exceeded_message("image-busy", 5),
            "Image not shown: earlier images are still decoding past their 5-second budget."
        );
        assert_eq!(
            render_time_exceeded_message("note-images", 20),
            "Image not shown: this note's images used their 20-second decoding budget."
        );
        // #1610: nothing was decoded, so the sentence names no budget.
        for seconds in [5, 1] {
            assert_eq!(
                render_time_exceeded_message("image-cost", seconds),
                "Image not shown: it would take too long to decode."
            );
        }
        assert_eq!(
            render_time_exceeded_message("diagram", 1),
            "Diagram not drawn: rendering took longer than 1 second. The source follows."
        );
        assert_eq!(
            render_time_exceeded_message("starting", 30),
            "Diagram not drawn: the diagram renderer took longer than 30 seconds to start. \
             The source follows."
        );
        assert_eq!(
            render_time_exceeded_message("starting", 1),
            "Diagram not drawn: the diagram renderer took longer than 1 second to start. \
             The source follows."
        );
        assert_eq!(
            render_time_exceeded_message("something else", 5),
            render_time_exceeded_message("diagram", 5)
        );
        assert_eq!(budget_seconds(Duration::from_millis(100)), 1);
        assert_eq!(budget_seconds(Duration::from_secs(5)), 5);
    }

    /// XD3's settled values, and the defaults every render uses.
    #[test]
    fn the_render_time_budgets_are_the_settled_values() {
        assert_eq!(MAX_RENDER_TIME_PER_DIAGRAM, Duration::from_secs(5));
        assert_eq!(MAX_RENDER_TIME_PER_NOTE, Duration::from_secs(20));
        assert_eq!(MAX_ABANDONED_RENDERS, 2);
        let budgets = DiagramBudgets::default();
        assert_eq!(
            budgets.max_render_time_per_diagram,
            MAX_RENDER_TIME_PER_DIAGRAM
        );
        assert_eq!(budgets.max_render_time_per_note, MAX_RENDER_TIME_PER_NOTE);
        assert_eq!(budgets.max_abandoned_renders, MAX_ABANDONED_RENDERS);
        assert_eq!(MAX_RENDERER_WARM_UP_TIME, Duration::from_secs(30));
        assert_eq!(budgets.max_warm_up_time, MAX_RENDERER_WARM_UP_TIME);
        assert!(std::ptr::eq(budgets.warm_up, &RENDERER_WARM_UP));
    }

    /// `BENCHMARKS.md`'s "diagram render budget" sample: a 500-step chain
    /// through the real renderer, which must stay under half the
    /// per-diagram budget. Run in release:
    /// `cargo test --release -p slate-core --lib -- --ignored --nocapture
    /// diagram::tests::render_budget_sample`.
    #[test]
    #[ignore = "a release-build timing sample, recorded in BENCHMARKS.md"]
    #[allow(
        clippy::disallowed_macros,
        reason = "the sample prints its own timing to the test's stdout; no note text"
    )]
    fn render_budget_sample_a_500_step_chain() {
        let _guard = renderer_test_guard();
        let source: String = std::iter::once("flowchart TD\n".to_string())
            .chain((0..500).map(|i| format!("n{i}-->n{}\n", i + 1)))
            .collect();
        let raw = mermaid(source);
        let mut samples: Vec<Duration> = (0..5)
            .map(|_| {
                let started = Instant::now();
                let block = render_diagram(&raw);
                assert_eq!(block.render_status, DiagramRenderStatus::Ok);
                started.elapsed()
            })
            .collect();
        samples.sort();
        let median = samples[samples.len() / 2];
        println!("diagram render budget sample: 500-step chain, median {median:?} of {samples:?}");
        assert!(
            median < MAX_RENDER_TIME_PER_DIAGRAM / 2,
            "a 500-step chain took {median:?}, over half the per-diagram budget"
        );
    }
}
