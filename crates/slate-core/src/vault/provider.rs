// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

//! `VaultProvider` trait and its associated types.
//!
//! Hosts implement this trait to give the engine vault access without
//! coupling the engine to a specific filesystem story. The desktop
//! implementation `FsVaultProvider` lives in `super::fs`.

use std::sync::Arc;

use crate::VaultError;

/// What the watcher's echo test finds at a path
/// ([`VaultProvider::echo_test`]).
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum EchoTest {
    /// The path is as this provider's latest mutation left it.
    Own,
    /// A mutation of the path by this provider is under way, or ended during
    /// the test: ask again once it is recorded (#2082).
    Unfinished,
    /// Something else changed the path.
    Outside,
}

/// A pluggable vault file-system backend.
///
/// All path arguments are vault-relative. The provider is responsible
/// for resolving them against its own root and enforcing path safety
/// (no absolute paths, no parent-directory traversal).
pub trait VaultProvider: Send + Sync {
    /// List the immediate entries of a vault-relative directory.
    ///
    /// An empty `relative` (or `"."`) lists the vault root.
    fn list_dir(&self, relative: &str) -> Result<Vec<DirEntry>, VaultError>;

    /// Read a vault file's bytes.
    fn read_file(&self, relative: &str) -> Result<Vec<u8>, VaultError>;

    /// Read up to `max_bytes + 1` of a vault file's bytes.
    ///
    /// Returning more than `max_bytes` is the contract that signals
    /// "the file is larger than this cap." Callers check
    /// `returned.len() > max_bytes` to detect over-cap and avoid
    /// allocating arbitrary amounts of memory for a refuse-threshold
    /// check.
    ///
    /// Default implementation falls back to `read_file`, which is
    /// **not** memory-bounded. Providers that can do a true
    /// streaming read (filesystem-backed ones especially) should
    /// override this so the `read_text` refuse path is safe under
    /// TOCTOU growth.
    fn read_file_with_cap(&self, relative: &str, max_bytes: u64) -> Result<Vec<u8>, VaultError> {
        let _ = max_bytes;
        self.read_file(relative)
    }

    /// Read up to `max_bytes + 1` bytes starting at `offset`.
    ///
    /// The extra byte is the same over-cap sentinel used by
    /// [`Self::read_file_with_cap`]. Filesystem-backed providers should
    /// override this so a late anchored preview does not materialize the
    /// entire prefix before the requested section or block.
    fn read_file_range_with_cap(
        &self,
        relative: &str,
        offset: u64,
        max_bytes: u64,
    ) -> Result<Vec<u8>, VaultError> {
        let bytes = self.read_file(relative)?;
        let start = usize::try_from(offset)
            .unwrap_or(usize::MAX)
            .min(bytes.len());
        let cap = usize::try_from(max_bytes.saturating_add(1)).unwrap_or(usize::MAX);
        let end = start.saturating_add(cap).min(bytes.len());
        Ok(bytes[start..end].to_vec())
    }

    /// Write a vault file. Implementations should be atomic where
    /// possible (write to a temp file, then rename).
    ///
    /// A refusal of the path itself (an invalid spelling, or, in the
    /// filesystem provider, a folder on the path that is a symbolic link or
    /// not a folder on Unix, #1452, or a junction, a symbolic link or not a
    /// folder on Windows, #1451) is `VaultError::InvalidPath` and must
    /// change nothing: `save_text_locked` clears the save's write intent on
    /// it, as for any provable no-write (contract 21, register entry 13).
    fn write_file(&self, relative: &str, contents: &[u8]) -> Result<(), VaultError>;

    /// Create a vault file that must not already exist (O-3 #541 —
    /// `create_exclusive`/recovery must never clobber a concurrent
    /// writer, including one outside Slate). An occupied destination
    /// is `VaultError::DestinationExists`, nothing written.
    /// Implementations should use a filesystem no-replace primitive
    /// (the default is a weaker check-then-write for providers without
    /// one — documented TOCTOU against non-Slate writers only; Slate
    /// writers are serialized by the caller's cross-process SQLite
    /// lock).
    fn write_file_if_absent(&self, relative: &str, contents: &[u8]) -> Result<(), VaultError> {
        if self.stat(relative).is_ok() {
            return Err(VaultError::DestinationExists {
                path: relative.to_string(),
            });
        }
        self.write_file(relative, contents)
    }

    /// Delete a file or directory. Implementations should move-to-trash
    /// where the platform supports it. A refusal of the path itself (an
    /// invalid spelling, or a folder on it that is a link or a file, or that
    /// moved, since it was checked) is `VaultError::InvalidPath` and moves
    /// nothing; the batch Trash reports such an item untrashed (#1450).
    fn delete(&self, relative: &str) -> Result<(), VaultError>;

    /// Snapshot the entry and all descendants for later Trash confirmation.
    /// Include hidden entries and identities; never follow descendant links.
    /// Unsupported providers refuse rather than substitute a shallow count.
    /// Callers must validate again under the structural lock before mutation.
    fn trash_snapshot(&self, _relative: &str) -> Result<super::TrashSnapshot, VaultError> {
        Err(VaultError::InvalidArgument {
            message: "This vault provider cannot verify Trash confirmation".into(),
        })
    }

    /// Cancellable inventory. Providers with their own traversal should override
    /// this to check between entries; the compatibility default checks around
    /// the existing operation without weakening its inventory guarantees.
    fn trash_snapshot_cancellable(
        &self,
        relative: &str,
        cancel: &crate::CancelToken,
    ) -> Result<super::TrashSnapshot, VaultError> {
        cancel.check()?;
        let snapshot = self.trash_snapshot(relative)?;
        cancel.check()?;
        Ok(snapshot)
    }

    /// Rename or move a file within the vault.
    fn rename(&self, from: &str, to: &str) -> Result<(), VaultError>;

    /// File-system-issued identity for a later conditional inverse. Providers
    /// without a same-handle conditional rename must refuse this capability.
    fn mutation_identity(&self, _path: &str) -> Result<String, VaultError> {
        Err(VaultError::Unsupported {
            feature: "identity-conditional structural inverse".into(),
        })
    }

    /// Compare the expected identity and rename the same opened source object.
    /// Never implement this as stat/check followed by a path-addressed rename.
    fn rename_if_identity(
        &self,
        _from: &str,
        _to: &str,
        _expected: &str,
    ) -> Result<(), VaultError> {
        Err(VaultError::Unsupported {
            feature: "identity-conditional structural inverse".into(),
        })
    }

    /// Best-effort capability probe for a later rename. Batch structural
    /// operations call every probe before their first mutation. This cannot
    /// eliminate ACL/TOCTOU failures; runtime reporting remains authoritative.
    /// The default keeps host providers and test doubles source-compatible.
    fn preflight_rename(&self, from: &str, _to: &str) -> Result<(), VaultError> {
        self.stat(from).map(|_| ())
    }

    /// Best-effort capability probe for a later system-Trash operation.
    fn preflight_delete(&self, path: &str) -> Result<(), VaultError> {
        self.stat(path).map(|_| ())
    }

    /// Inspect the mutation entry itself after a provider call. Unlike a
    /// content read, this must treat a dangling symlink as present and must
    /// preserve the entry kind so callers can distinguish an original item
    /// that survived from an opposite-kind replacement at the same path.
    /// Providers with an lstat-style primitive should override the default.
    fn mutation_path_kind(&self, path: &str) -> Result<Option<EntryKind>, VaultError> {
        match self.stat(path) {
            Ok(stat) => Ok(Some(stat.kind)),
            Err(VaultError::Io(error)) if error.kind() == std::io::ErrorKind::NotFound => Ok(None),
            Err(error) => Err(error),
        }
    }

    fn mutation_path_exists(&self, path: &str) -> Result<bool, VaultError> {
        self.mutation_path_kind(path).map(|kind| kind.is_some())
    }

    /// The spelling the filesystem actually stores for an EXISTING entry
    /// at a vault-relative path, or `None` when nothing exists there
    /// (#1077, contract I1 — `docs/plans/32`). On volumes that alias
    /// distinct spellings — case-insensitive NTFS and APFS,
    /// normalization-insensitive APFS — `Notes/A.md` and `notes/a.md`
    /// name ONE physical file; the index, the write-intent markers, and
    /// the epoch rows must bind to one of those spellings, and only the
    /// filesystem knows which one it keeps. Never invents a
    /// normalization: a global lowercase rule would merge genuinely
    /// distinct files on case-sensitive volumes and make case-only
    /// renames unexpressible.
    ///
    /// The default is identity — the requested spelling when the entry
    /// exists — so case-sensitive volumes, in-memory test doubles, and
    /// any future provider behave exactly as before at no new cost
    /// (divergence ID-1). Filesystem-backed providers on aliasing volumes
    /// override it. A provider that cannot answer returns the requested
    /// spelling, never a guess; an IO failure is an error the caller
    /// must not proceed past (contract I7).
    fn canonical_path(&self, path: &str) -> Result<Option<String>, VaultError> {
        Ok(self.mutation_path_exists(path)?.then(|| path.to_string()))
    }

    /// Create a directory (and any missing parents) at a vault-relative
    /// path. Idempotent: an already-existing directory is Ok — the caller
    /// (U2-2 `create_folder`) enforces its own collision policy against
    /// the index, where case-insensitivity is decided; the provider only
    /// guarantees the directory exists afterwards. A symbolic link is not
    /// an existing directory: the filesystem provider on Unix refuses a link
    /// or a non-folder anywhere on the path, the final component included,
    /// with `VaultError::InvalidPath` and creates nothing through it (#1452).
    fn create_dir(&self, relative: &str) -> Result<(), VaultError>;

    /// Create a directory only when its final path component is absent.
    ///
    /// The compatibility default is a weaker check-then-create for host
    /// providers without an atomic primitive. It can lose a race to an
    /// external creator and merge the directory created in that window, and
    /// it inherits `create_dir`'s parent-creation behavior. Filesystem-backed
    /// providers must override this with an atomic final-component create that
    /// never merges an existing directory.
    fn create_dir_if_absent(&self, relative: &str) -> Result<(), VaultError> {
        if self.mutation_path_exists(relative)? {
            return Err(VaultError::DestinationExists {
                path: relative.to_string(),
            });
        }
        self.create_dir(relative)
    }

    /// Cheap metadata: size, mtime, kind.
    fn stat(&self, relative: &str) -> Result<FileStat, VaultError>;

    /// Plan 44 WB-29a §3: the file system's identity for the file at
    /// `relative`, opaque, or `None` where the provider gives none or
    /// nothing is there. Hot exit keeps it beside a buffer's baseline so
    /// a different file later put at the path is told apart.
    fn file_identity(&self, _relative: &str) -> Result<Option<String>, VaultError> {
        Ok(None)
    }

    /// Plan 44 WB-29 §7: [`Self::read_file_with_cap`] and the identity of
    /// the file those bytes came from, so a hash and an identity always
    /// describe one file version. The filesystem provider takes both from
    /// one handle. This default has no handle to ask, and a later
    /// [`Self::file_identity`] could name a file put there since, so it
    /// reports `None`: an unknown identity, never a wrong one.
    fn read_file_identified(
        &self,
        relative: &str,
        max_bytes: u64,
    ) -> Result<(Vec<u8>, Option<String>), VaultError> {
        Ok((self.read_file_with_cap(relative, max_bytes)?, None))
    }

    /// Plan 44 WB-29 §7: [`Self::write_file`] and the identity of the file
    /// it published (the filesystem provider takes it from the staged
    /// file's handle; this default has none to ask, and reports `None`).
    fn write_file_identified(
        &self,
        relative: &str,
        contents: &[u8],
    ) -> Result<Option<String>, VaultError> {
        self.write_file(relative, contents)?;
        Ok(None)
    }

    /// Plan 44 WB-29 §7: [`Self::write_file_if_absent`] and the identity of
    /// the file it created.
    fn write_file_if_absent_identified(
        &self,
        relative: &str,
        contents: &[u8],
    ) -> Result<Option<String>, VaultError> {
        self.write_file_if_absent(relative, contents)?;
        Ok(None)
    }

    /// Best-effort change subscription (plan 43 PR 20a, #1267). Returns
    /// `Ok(None)` if the platform or the provider has no filesystem events
    /// for this vault, and an error when the platform refuses the watch;
    /// either way the hosts' Refresh and foreground rescan stay the
    /// reconciliation, as they do while a watch is live (design
    /// `docs/plans/43_mac_backlog_delivery/20_vault_watcher_design.md`
    /// §4.6). Nothing calls this but `VaultSession::start_watching`.
    ///
    /// The sink is called on the platform's own thread and must only record:
    /// see [`FileEventSink`]. Dropping the returned handle stops delivery.
    fn watch(&self, sink: Arc<dyn FileEventSink>) -> Result<Option<WatchHandle>, VaultError>;

    /// Whether `relative`'s current state is the one this provider's own
    /// latest mutation of it left behind — the watcher's echo test (plan 43
    /// PR 20a, design §4.2), asked at burst close for each touched path so
    /// Slate's own writes start no rescan. Must be cheap, must never wait for
    /// a mutation, and must never take a session lock (it runs on the watch
    /// coalescer's thread).
    ///
    /// The default records nothing and claims nothing: every event such a
    /// provider reports calls back, which costs a silent rescan, never a
    /// wrong result.
    fn echo_test(&self, _relative: &str) -> EchoTest {
        EchoTest::Outside
    }

    /// Whether [`Self::echo_test`] finds `relative` to be Slate's own.
    fn is_own_echo(&self, relative: &str) -> bool {
        self.echo_test(relative) == EchoTest::Own
    }

    /// Atomically check + read a vault file: canonicalize-and-
    /// verify-in-scope as one indivisible step with the open that
    /// produces the bytes.
    ///
    /// Why this is one method, not separate verify + read:
    ///
    /// A naïve `verify(path); read(path);` pair has a TOCTOU race —
    /// between the verify (which says "the canonical target sits
    /// inside the vault root") and the subsequent open of the same
    /// vault-relative path, an attacker with filesystem write
    /// access can swap a symlink so the open follows OUT of the
    /// vault even though verify said it was safe (Codoki PR #153
    /// Medium). Doing both in one method, and opening the
    /// **canonical resolved path** rather than re-resolving the
    /// relative path through the kernel, closes that window: by
    /// the time we have a canonical absolute path with no symlink
    /// components left, `File::open` opens that exact inode and
    /// can't be redirected.
    ///
    /// Returns:
    ///   - `Ok(bytes)` — bytes read from the verified canonical
    ///     target. As with `read_file_with_cap`, returning more
    ///     than `max_bytes` is the "exceeded cap" sentinel.
    ///   - `Err(VaultError::InvalidPath { reason })` — the
    ///     canonical target sits outside the vault scope (a
    ///     symlink under the vault pointing out).
    ///   - `Err(VaultError::Io(...))` — couldn't canonicalize or
    ///     open (broken symlink, permission denied, etc.).
    ///
    /// Default impl forwards to `read_file_with_cap` — providers
    /// that route through OS-level security-scoped APIs (iOS,
    /// Android) already enforce scope and don't need the
    /// canonical-path dance. The default also keeps existing test
    /// doubles working without forcing every mock to implement
    /// canonicalization.
    fn read_in_vault_with_cap(
        &self,
        relative: &str,
        max_bytes: u64,
    ) -> Result<Vec<u8>, VaultError> {
        self.read_file_with_cap(relative, max_bytes)
    }
}

/// A single entry in a directory listing.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct DirEntry {
    /// File or directory name (the final path component). Vault-relative
    /// path is reconstructed by the caller from the directory and this
    /// name.
    pub name: String,
    pub kind: EntryKind,
}

/// Metadata about a single vault file.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct FileStat {
    pub size_bytes: u64,
    /// Last-modified time as Unix epoch milliseconds.
    pub mtime_ms: i64,
    /// Inode change time as Unix epoch milliseconds. Unix only; `0` on
    /// platforms where `std::fs::Metadata` doesn't expose ctime (e.g.
    /// Windows). Used by the scanner's fast-path to catch
    /// mtime-preserving copies (`cp -p`, `rsync -a`) that mtime alone
    /// can't see.
    pub ctime_ms: i64,
    /// File birth time as Unix epoch milliseconds; `0` where the
    /// filesystem/platform doesn't expose it (the ctime convention).
    /// macOS/APFS `st_birthtime`. Compaction- and rebuild-stable —
    /// `oplog.created_since` (#801) lowers onto it precisely because
    /// event rows shift with retention folds while birth doesn't.
    pub birthtime_ms: i64,
    pub kind: EntryKind,
}

/// What kind of entry a vault path refers to.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum EntryKind {
    File,
    Directory,
    Symlink,
}

/// Sink for filesystem-watch events. The `watch` API hands the engine
/// a stream of file-change events; the sink is how those events are
/// delivered.
///
/// Called on the platform watcher's own thread (FSEvents' run loop,
/// ReadDirectoryChangesW's completion routine, inotify's event loop). An
/// implementation only records the event — the session's sink takes the
/// watch coalescer's burst lock to insert into a bounded set and signals it —
/// and never waits on SQLite, the session or the host: a blocked platform
/// thread is what makes FSEvents drop events (plan 43 PR 20 design §4.3).
pub trait FileEventSink: Send + Sync {
    fn on_event(&self, event: FileEvent);
}

/// A single filesystem change event, vault-relative and already filtered by
/// the scanner's hidden-path rule. The kinds are informational: a watch's
/// events are hints that only ask the host to rescan, never content (plan 43
/// PR 20 design §4.1, §4.4).
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum FileEvent {
    Created {
        relative: String,
    },
    Modified {
        relative: String,
    },
    Deleted {
        relative: String,
    },
    Renamed {
        from: String,
        to: String,
    },
    /// The platform dropped events (beneath `relative`; anywhere when `None`)
    /// or named a path that cannot be spelled as UTF-8: the touched-path set
    /// is incomplete, so the burst calls back without an echo test.
    Rescan {
        relative: Option<String>,
    },
    /// The watch ended. `RootChanged` ends it without a callback; `Failed`
    /// makes one catch-up callback first (design §4.6).
    Ended {
        cause: WatchEnd,
    },
}

/// Why a watch ended (plan 43 PR 20 design §4.4, §4.6). A watch that ends is
/// not re-armed in PR 20; Refresh and the foreground rescan carry on until
/// the next open (PR 22 decides the re-arm after a legitimate root rename).
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum WatchEnd {
    /// The root was renamed, removed or replaced: no longer the session's.
    RootChanged,
    /// The platform watcher reported an error (a failed re-arm, a watch limit
    /// reached for a new folder): its path set can no longer be trusted.
    Failed,
}

/// Opaque handle returned by `watch`. Dropping the handle unsubscribes:
/// it owns the platform watch, and the root anchor the watch is verified
/// against (plan 43 PR 20a; design §4.4). Not constructible from outside the
/// crate, so a handle always comes from a provider's `watch` call.
pub struct WatchHandle {
    /// The platform watch (notify's watcher). Dropping it stops delivery.
    backend: Option<Box<dyn std::any::Any + Send>>,
    /// What this watch is anchored to: the session's held root descriptor on
    /// macOS and Linux (plan 43 PR 22a, `super::watch::RootAnchor`).
    anchor: super::watch::RootAnchor,
}

impl WatchHandle {
    pub(crate) fn new(
        backend: Box<dyn std::any::Any + Send>,
        anchor: super::watch::RootAnchor,
    ) -> Self {
        Self {
            backend: Some(backend),
            anchor,
        }
    }

    /// A handle with no platform watch behind it: a test provider's, whose
    /// events the fact injects through the sink it was given.
    #[cfg(test)]
    pub(crate) fn scripted(anchor: super::watch::RootAnchor) -> Self {
        Self {
            backend: None,
            anchor,
        }
    }

    /// The root identity observed right after arming (design §4.4 step 1),
    /// which the session compares with its own anchor.
    pub(crate) fn arm_identity(&self) -> Option<super::watch::RootIdentity> {
        self.anchor.identity()
    }

    /// Whether the root path still names the anchored directory (design §4.4
    /// step 2).
    #[cfg(test)]
    pub(crate) fn root_still_anchored(&self) -> bool {
        self.anchor.still_anchored()
    }

    /// Where the anchored root is against the watched path (plan 43 PR 22a,
    /// #940; design §4.3), asked before every callback and when the platform
    /// reports the root changed.
    pub(crate) fn relocation(&self) -> super::watch::Relocation {
        self.anchor.relocation()
    }

    /// A new watch on the same held root, armed at `at` (design §4.3: once,
    /// after a legitimate rename of the vault folder).
    pub(crate) fn rearm(
        &self,
        at: &std::path::Path,
        sink: Arc<dyn FileEventSink>,
    ) -> Result<WatchHandle, VaultError> {
        self.anchor.rearm(at, sink)
    }
}

impl std::fmt::Debug for WatchHandle {
    fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        f.debug_struct("WatchHandle")
            .field("platform_watch", &self.backend.is_some())
            .field("anchor", &self.anchor)
            .finish()
    }
}
