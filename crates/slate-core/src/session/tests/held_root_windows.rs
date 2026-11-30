// Copyright (C) 2026 Cory Joseph
// SPDX-License-Identifier: AGPL-3.0-or-later

//! Plan 44 WB-28 (22W; spec
//! `docs/plans/44_windows_backlog/specs/wb28_descriptor_relative_session_on_windows.md`):
//! a Windows filesystem session holds its vault root and `.slate` for its
//! lifetime, reads their identity from the held handles, and opens its
//! SQLite cache through the held `.slate`.
//!
//! #940's A→B→A race cannot be driven here: with the root held without
//! sharing deletion, Windows refuses to rename it or any folder above it
//! while the session lives (design item 5). So these facts pin the hold
//! itself, the identity decision and its seams, and what the open refuses.

#![cfg(windows)]

use super::common::*;
use super::*;
use std::path::Path;

fn session_at(root: &Path) -> Result<VaultSession, VaultError> {
    VaultSession::from_filesystem(root.to_path_buf())
}

/// A full scan that saw every entry: a scan reports a listing it could not
/// make as an error sample, not a failure, so a fact that relies on the
/// index checks it (a root listing that failed once passed silently).
fn scanned(session: &VaultSession) {
    let report = session.scan_initial(&CancelToken::new()).unwrap();
    assert!(
        report.complete && report.error_count == 0,
        "the scan saw everything: {report:?}"
    );
}

/// The error an open that must refuse gives.
fn refused_open(root: &Path, why: &str) -> VaultError {
    match session_at(root) {
        Ok(_) => panic!("the open succeeded: {why}"),
        Err(error) => error,
    }
}

/// A junction at `link` pointing at the folder `target` (no privilege
/// needed, unlike a symbolic link).
fn junction(link: &Path, target: &Path) {
    let status = std::process::Command::new("cmd")
        .args(["/C", "mklink", "/J"])
        .arg(link)
        .arg(target)
        .output()
        .unwrap();
    assert!(status.status.success(), "mklink /J: {status:?}");
}

/// Design item 5, the handle-pinning family: while the session lives the
/// held root, the folder above it and the held `.slate` cannot be renamed;
/// once it closes they can, and nothing is made again at the old path.
#[test]
fn the_held_root_its_ancestors_and_slate_stay_put_while_the_session_lives() {
    let tmp = tempfile::tempdir().unwrap();
    let outer = tmp.path().join("outer");
    let vault = outer.join("vault");
    std::fs::create_dir_all(&vault).unwrap();
    let session = session_at(&vault).unwrap();
    assert!(
        vault.join(".slate").is_dir(),
        "the open made .slate beneath the held root"
    );

    for (from, to) in [
        (vault.clone(), outer.join("renamed")),
        (outer.clone(), tmp.path().join("outer-renamed")),
        (vault.join(".slate"), vault.join(".slate-renamed")),
    ] {
        let error = std::fs::rename(&from, &to).expect_err("held: the rename is refused");
        assert!(
            matches!(error.raw_os_error(), Some(5) | Some(32)),
            "{} refused with a sharing or access error, not {error:?}",
            from.display()
        );
    }

    // What the hold itself guarantees, apart from the open cache inside:
    // nobody else can open the root or `.slate` for deletion (a rename
    // needs that access), because neither handle shares it.
    for held in [vault.clone(), vault.join(".slate")] {
        use std::os::windows::fs::OpenOptionsExt as _;
        let error = std::fs::OpenOptions::new()
            .access_mode(0x0001_0000) // DELETE
            .share_mode(7)
            .custom_flags(0x0200_0000) // FILE_FLAG_BACKUP_SEMANTICS
            .open(&held)
            .expect_err("held without sharing deletion");
        assert_eq!(
            error.raw_os_error(),
            Some(32),
            "{}: {error:?}",
            held.display()
        );
    }

    drop(session);
    std::fs::rename(&vault, outer.join("renamed")).unwrap();
    assert!(!vault.exists(), "nothing is made again at the old path");
}

/// The root's own reparse point is followed (a vault opened through a
/// junction keeps working, as `PinnedRoot::open` follows it): the session's
/// identity is the target folder's, persistent on NTFS.
#[test]
fn a_root_opened_through_a_junction_holds_the_target_folder() {
    let tmp = tempfile::tempdir().unwrap();
    let target = tmp.path().join("target");
    std::fs::create_dir(&target).unwrap();
    let link = tmp.path().join("link");
    junction(&link, &target);

    let through_link = session_at(&link).unwrap();
    let identity = through_link
        .root_identity()
        .expect("Windows reads the held root");
    assert!(identity.persistent, "NTFS answers FileIdInfo");
    assert!(
        target.join(".slate").is_dir(),
        ".slate is made in the target"
    );
    drop(through_link);

    let direct = session_at(&target).unwrap();
    assert_eq!(
        direct.root_identity(),
        Some(identity),
        "two spellings of one folder read one identity"
    );
}

/// Design item 6's decision, as a table: `FileIdInfo` when it answers; the
/// file index only after a `FileIdInfo` failure on a volume named `FAT`,
/// `FAT32` or `exFAT` (ASCII, any case); every other failure refuses with
/// the `FileIdInfo` error and never reads the index.
#[test]
fn the_identity_takes_the_file_index_only_on_a_fat_volume() {
    use crate::vault::fs_root::sys::identity_from_reads;
    use std::cell::Cell;
    let persistent = VaultRootIdentity {
        volume: 1,
        id_high: 2,
        id_low: 3,
        persistent: true,
    };
    let weak = VaultRootIdentity {
        volume: 4,
        id_high: 0,
        id_low: 5,
        persistent: false,
    };
    let unsupported = || std::io::Error::from_raw_os_error(87);

    let index_read = Cell::new(false);
    let answer = identity_from_reads(
        Ok(persistent),
        || panic!("the name is never read when FileIdInfo answers"),
        || panic!("the index is never read when FileIdInfo answers"),
    );
    assert_eq!(answer.unwrap(), persistent);

    for name in ["FAT", "FAT32", "exFAT", "fat32", "EXFAT"] {
        let answer = identity_from_reads(Err(unsupported()), || Ok(name.to_string()), || Ok(weak));
        assert_eq!(answer.unwrap(), weak, "{name}: the fallback answers");
    }

    let answer = identity_from_reads(
        Err(unsupported()),
        || Ok("FAT32".to_string()),
        || Err(std::io::Error::from_raw_os_error(5)),
    );
    assert_eq!(
        answer.unwrap_err().raw_os_error(),
        Some(5),
        "a FAT volume whose index fails too refuses with that error"
    );

    let name_unreadable: fn() -> std::io::Result<String> =
        || Err(std::io::Error::from_raw_os_error(1));
    for name in [
        Box::new(|| Ok("NTFS".to_string())) as Box<dyn FnOnce() -> std::io::Result<String>>,
        Box::new(|| Ok("ReFS".to_string())),
        Box::new(|| Ok("FAT32 ".to_string())),
        Box::new(|| Ok(String::new())),
        Box::new(name_unreadable),
    ] {
        let answer = identity_from_reads(Err(unsupported()), name, || {
            index_read.set(true);
            Ok(weak)
        });
        assert_eq!(
            answer.unwrap_err().raw_os_error(),
            Some(87),
            "the FileIdInfo error stands"
        );
        assert!(
            !index_read.get(),
            "the index is never read off a FAT volume"
        );
    }
}

/// `SLATE_TEST_ROOT_FILE_ID_INFO_UNSUPPORTED` presents a FAT32 volume: the
/// fallback answers and the session opens on a weak identity, its `.slate`
/// held and its cache working.
#[test]
fn a_root_whose_file_id_info_is_unsupported_opens_with_a_weak_file_index_identity() {
    let tmp = tempfile::tempdir().unwrap();
    let vault = tmp.path().join("wb28-weak-open");
    std::fs::create_dir(&vault).unwrap();
    std::fs::write(vault.join("note.md"), "# Note\n").unwrap();
    let mut env = fault_guard();
    env.set("SLATE_TEST_ROOT_FILE_ID_INFO_UNSUPPORTED", "wb28-weak-open");

    let session = session_at(&vault).unwrap();
    let identity = session.root_identity().expect("the fallback answers");
    assert!(!identity.persistent, "a FAT32 profile's identity is weak");
    assert_eq!(identity.id_high, 0);
    scanned(&session);
    session.rename_file("note.md", "renamed.md").unwrap();
    assert!(vault.join("renamed.md").is_file(), "the session works");
}

/// `SLATE_TEST_ROOT_FILE_ID_UNAVAILABLE`: neither read answers, so the open
/// refuses with core's sentence, and no `.slate` is made.
#[test]
fn a_root_whose_volume_gives_no_identity_refuses_the_open_and_makes_nothing() {
    let tmp = tempfile::tempdir().unwrap();
    let vault = tmp.path().join("wb28-no-identity");
    std::fs::create_dir(&vault).unwrap();
    let mut env = fault_guard();
    env.set("SLATE_TEST_ROOT_FILE_ID_UNAVAILABLE", "wb28-no-identity");

    let error = refused_open(&vault, "no identity, no session");
    assert_eq!(
        crate::a11y::vault_error_detail(&error),
        crate::a11y::VAULT_ROOT_IDENTITY_UNAVAILABLE
    );
    assert!(!vault.join(".slate").exists(), "no .slate is made");
}

/// `SLATE_TEST_ROOT_FILE_ID_INFO_FAILS`: `FileIdInfo` fails under the
/// volume's real name (NTFS here), so the open refuses rather than falling
/// back (the table above proves the index is never read).
#[test]
fn a_file_id_info_failure_off_a_fat_volume_refuses_the_open() {
    let tmp = tempfile::tempdir().unwrap();
    let vault = tmp.path().join("wb28-info-fails");
    std::fs::create_dir(&vault).unwrap();
    let mut env = fault_guard();
    env.set("SLATE_TEST_ROOT_FILE_ID_INFO_FAILS", "wb28-info-fails");

    let error = refused_open(&vault, "a transient failure refuses");
    assert_eq!(
        crate::a11y::vault_error_detail(&error),
        crate::a11y::VAULT_ROOT_IDENTITY_UNAVAILABLE
    );
    assert!(!vault.join(".slate").exists());
}

/// Design item 4: weak identities can collide (two cloned FAT volumes), and
/// a collision only makes two sessions take turns at the in-process gate:
/// each still locks `structural.lock` beneath its own held `.slate`, so a
/// structural change in each lands in its own vault.
#[test]
fn colliding_weak_identities_take_turns_and_reach_only_their_own_vault() {
    let tmp = tempfile::tempdir().unwrap();
    let first = tmp.path().join("wb28-collide-a");
    let second = tmp.path().join("wb28-collide-b");
    for vault in [&first, &second] {
        std::fs::create_dir(vault).unwrap();
        std::fs::write(vault.join("note.md"), "# Note\n").unwrap();
    }
    let mut env = fault_guard();
    env.set("SLATE_TEST_ROOT_FILE_ID_INFO_UNSUPPORTED", "wb28-collide-");
    env.set("SLATE_TEST_ROOT_FILE_INDEX_COLLIDES", "wb28-collide-");

    let a = session_at(&first).unwrap();
    let b = session_at(&second).unwrap();
    assert_eq!(
        a.root_identity(),
        b.root_identity(),
        "premise: the two weak identities collide"
    );
    scanned(&a);
    scanned(&b);
    a.rename_file("note.md", "from-a.md").unwrap();
    b.rename_file("note.md", "from-b.md").unwrap();
    assert!(first.join("from-a.md").is_file() && !first.join("from-b.md").exists());
    assert!(second.join("from-b.md").is_file() && !second.join("from-a.md").exists());
}

/// A `.slate` that is a junction is refused with core's typed sentence, in
/// the vault walk's words; nothing is followed.
#[test]
fn a_slate_that_is_a_junction_refuses_the_open() {
    let tmp = tempfile::tempdir().unwrap();
    let vault = tmp.path().join("vault");
    let elsewhere = tmp.path().join("elsewhere");
    std::fs::create_dir(&vault).unwrap();
    std::fs::create_dir(&elsewhere).unwrap();
    junction(&vault.join(".slate"), &elsewhere);

    let error = refused_open(&vault, "a linked .slate is refused");
    let VaultError::InvalidPath { reason, .. } = &error else {
        panic!("the typed refusal, not {error:?}");
    };
    assert_eq!(
        reason,
        "\".slate\" is a junction, not a folder in this vault, so the vault was not opened"
    );
    assert_eq!(
        std::fs::read_dir(&elsewhere).unwrap().count(),
        0,
        "nothing is written through the junction"
    );
}

/// A `.slate` that is a file is refused with core's typed sentence.
#[test]
fn a_slate_that_is_a_file_refuses_the_open() {
    let tmp = tempfile::tempdir().unwrap();
    std::fs::write(tmp.path().join(".slate"), b"not a folder").unwrap();
    let error = refused_open(tmp.path(), "a .slate file is refused");
    let VaultError::InvalidPath { reason, .. } = &error else {
        panic!("the typed refusal, not {error:?}");
    };
    assert_eq!(
        reason,
        "\".slate\" is not a folder, so the vault was not opened"
    );
}

/// The hook's own evidence (design item 5): the session's connection opened
/// the synthetic path, which the hook resolves through the held `.slate`;
/// the cache, its WAL and its shared memory are in the vault's `.slate`.
#[test]
fn the_session_cache_opens_through_the_held_slate() {
    let tmp = tempfile::tempdir().unwrap();
    std::fs::write(tmp.path().join("note.md"), "# Note\n").unwrap();
    let session = session_at(tmp.path()).unwrap();
    scanned(&session);
    let opened = session
        .conn
        .lock()
        .unwrap()
        .path()
        .map(str::to_string)
        .unwrap();
    assert!(
        opened.starts_with(r"C:\|slate-fd\") && opened.ends_with(r"\cache.sqlite"),
        "{opened}"
    );
    for leaf in ["cache.sqlite", "cache.sqlite-wal", "cache.sqlite-shm"] {
        assert!(tmp.path().join(".slate").join(leaf).is_file(), "{leaf}");
    }
}

/// The open's pathname re-verification reads the held root on Windows too
/// (C3): a plain open succeeds. The watch's arm check compares the watch
/// with the held root in the watch's own terms (C9), so it has an anchor.
#[test]
fn a_plain_open_passes_its_reverification_and_has_a_watch_anchor() {
    let tmp = tempfile::tempdir().unwrap();
    let session = session_at(tmp.path()).unwrap();
    assert!(session.root_identity().is_some());
    assert!(
        session.watch_anchor.is_some(),
        "the watch anchor is the held root's"
    );
}

/// Every entry below `root`, by its root-relative path: a file with its
/// bytes, a folder (its path ending in `/`) with none, so a folder made in
/// the decoy (a staging `.slate\tmp`) changes the tree too.
fn tree(root: &Path) -> std::collections::BTreeMap<String, Vec<u8>> {
    let mut files = std::collections::BTreeMap::new();
    let mut folders = vec![root.to_path_buf()];
    while let Some(folder) = folders.pop() {
        for entry in std::fs::read_dir(&folder).unwrap() {
            let entry = entry.unwrap();
            let path = entry.path();
            if entry.file_type().unwrap().is_dir() {
                let relative = path
                    .strip_prefix(root)
                    .unwrap()
                    .to_string_lossy()
                    .into_owned();
                files.insert(format!("{relative}/"), Vec::new());
                folders.push(path);
            } else {
                let relative = path
                    .strip_prefix(root)
                    .unwrap()
                    .to_string_lossy()
                    .into_owned();
                files.insert(relative, std::fs::read(&path).unwrap());
            }
        }
    }
    files
}

/// Design item 5's interior-resolution family, the Windows stand-in for
/// every Unix live rename: the vault is opened through a junction
/// `outer\vault` → `outer\A`, then, with the session live, the junction is
/// remade to point at a decoy `outer\B` with its own `.slate`, `slate.json`
/// and notes. Every interior writer and reader must still reach `A` — the
/// staged save and its publish, an exclusive create, a structural rename
/// (the structural lock), the op-log, the cache with its WAL and shared
/// memory, the provider's reads, `canonical_path` and `root_display_path()`
/// — and `B`'s tree stays byte-identical. A by-path implementation writes
/// into, or reads from, `B`.
#[test]
fn no_interior_writer_or_reader_follows_a_retargeted_spelling() {
    let tmp = tempfile::tempdir().unwrap();
    let outer = tmp.path().join("outer");
    let a = outer.join("A");
    let b = outer.join("B");
    std::fs::create_dir_all(&a).unwrap();
    std::fs::write(a.join("note.md"), "# A\n").unwrap();
    std::fs::create_dir_all(b.join(".slate")).unwrap();
    std::fs::write(b.join("note.md"), "# B, the decoy\n").unwrap();
    std::fs::write(
        b.join("slate.json"),
        r#"{ "templates": { "directory": "T" } }"#,
    )
    .unwrap();
    std::fs::write(b.join(".slate").join("prefs.json"), "{}").unwrap();
    let spelling = outer.join("vault");
    junction(&spelling, &a);

    let session = session_at(&spelling).unwrap();
    scanned(&session);
    let decoy = tree(&b);

    std::fs::remove_dir(&spelling).unwrap();
    junction(&spelling, &b);
    assert_eq!(
        std::fs::read_to_string(spelling.join("note.md")).unwrap(),
        "# B, the decoy\n",
        "premise: the spelling now names the decoy"
    );

    let read = session.read_note_parts("note.md").unwrap();
    assert_eq!(read.body.trim(), "# A", "the provider reads A");
    session
        .save_text("note.md", "# A, saved\n", Some(read.content_hash.as_str()))
        .unwrap();
    session.create_exclusive("new.md", "# New\n").unwrap();
    session.rename_file("new.md", "moved.md").unwrap();
    assert_eq!(session.read_text("note.md").unwrap(), "# A, saved\n");
    assert_eq!(
        session.canonical_path("moved.md").unwrap().as_deref(),
        Some("moved.md"),
        "canonical_path resolves beneath A"
    );
    let shown = session.root_display_path().unwrap();
    assert!(
        shown.ends_with(Path::new("outer").join("A")),
        "the display path names the held folder: {}",
        shown.display()
    );

    assert_eq!(
        std::fs::read_to_string(a.join("note.md")).unwrap(),
        "# A, saved\n"
    );
    assert!(a.join("moved.md").is_file() && !a.join("new.md").exists());
    for leaf in [
        "cache.sqlite",
        "cache.sqlite-wal",
        "cache.sqlite-shm",
        "structural.lock",
    ] {
        assert!(a.join(".slate").join(leaf).is_file(), "A holds {leaf}");
    }
    drop(session);
    assert_eq!(tree(&b), decoy, "the decoy is byte-identical");
}

/// The open's pathname re-verification reads the held root (C3): a spelling
/// retargeted at another folder after the interior opened, and left so at
/// the end of the open, refuses it, as on Unix.
#[test]
fn a_spelling_retargeted_during_the_open_refuses_it() {
    let tmp = tempfile::tempdir().unwrap();
    let a = tmp.path().join("A");
    let b = tmp.path().join("B");
    std::fs::create_dir_all(&a).unwrap();
    std::fs::create_dir_all(&b).unwrap();
    let spelling = tmp.path().join("vault");
    junction(&spelling, &a);
    let (seam_spelling, seam_b) = (spelling.clone(), b.clone());
    let _seam = install_open_swap_seam(move |point| {
        if point == OpenSwapPoint::InteriorOpened {
            std::fs::remove_dir(&seam_spelling).unwrap();
            junction(&seam_spelling, &seam_b);
        }
    });
    let error = refused_open(&spelling, "a retargeted spelling refuses the open");
    let VaultError::InvalidPath { reason, .. } = &error else {
        panic!("the re-verification's refusal, not {error:?}");
    };
    assert_eq!(reason, "vault root changed while the session was opening");
}

/// A read that must stay in the vault (templates, `read_in_vault_with_cap`)
/// follows a link only to an entry beneath the held root: a templates folder
/// that is a junction to a folder outside the vault is refused.
#[test]
fn an_in_vault_read_through_a_link_that_leaves_the_vault_is_refused() {
    let tmp = tempfile::tempdir().unwrap();
    let vault = tmp.path().join("vault");
    let outside = tmp.path().join("outside");
    std::fs::create_dir_all(vault.join("inside")).unwrap();
    std::fs::create_dir_all(&outside).unwrap();
    std::fs::write(outside.join("secret.md"), "outside").unwrap();
    std::fs::write(vault.join("inside").join("ok.md"), "inside").unwrap();
    junction(&vault.join("Templates"), &outside);
    junction(&vault.join("Linked"), &vault.join("inside"));
    let session = session_at(&vault).unwrap();

    let error = session
        .provider
        .read_in_vault_with_cap("Templates/secret.md", 1024)
        .unwrap_err();
    assert!(matches!(error, VaultError::InvalidPath { .. }), "{error:?}");
    assert_eq!(
        session
            .provider
            .read_in_vault_with_cap("Linked/ok.md", 1024)
            .unwrap(),
        b"inside",
        "a link that stays in the vault is followed"
    );
}

/// The identity is `FileIdInfo` itself: the 64-bit volume serial and the
/// 128-bit file id, its low half first (the host's `UInt128(high, low)`),
/// compared with an independent read, not with core's own.
#[test]
fn the_identity_is_the_volume_serial_and_the_whole_128_bit_file_id() {
    use std::os::windows::fs::OpenOptionsExt as _;
    use std::os::windows::io::AsRawHandle as _;
    use windows_sys::Win32::Storage::FileSystem::{
        FILE_ID_INFO, FileIdInfo, GetFileInformationByHandleEx,
    };
    let tmp = tempfile::tempdir().unwrap();
    let session = session_at(tmp.path()).unwrap();
    let identity = session.root_identity().unwrap();

    let dir = std::fs::OpenOptions::new()
        .read(true)
        .custom_flags(0x0200_0000) // FILE_FLAG_BACKUP_SEMANTICS
        .open(tmp.path())
        .unwrap();
    // SAFETY: zeroed storage of the type the call fills.
    let mut info: FILE_ID_INFO = unsafe { std::mem::zeroed() };
    // SAFETY: a live handle and a buffer of exactly FILE_ID_INFO's size.
    let ok = unsafe {
        GetFileInformationByHandleEx(
            dir.as_raw_handle(),
            FileIdInfo,
            (&mut info as *mut FILE_ID_INFO).cast(),
            std::mem::size_of::<FILE_ID_INFO>() as u32,
        )
    };
    assert_ne!(ok, 0, "NTFS answers FileIdInfo");
    let id = u128::from_le_bytes(info.FileId.Identifier);
    assert_eq!(identity.volume, info.VolumeSerialNumber);
    assert_eq!(identity.id_high, (id >> 64) as u64);
    assert_eq!(identity.id_low, id as u64);
    assert!(identity.persistent);
}

/// Design item 4: the structural-lock registry is keyed by the held
/// `.slate`'s identity, so two spellings of one vault (a junction and the
/// folder itself) share one slot, and two vaults do not.
#[test]
fn two_spellings_of_one_vault_share_one_structural_lock_slot() {
    let tmp = tempfile::tempdir().unwrap();
    let vault = tmp.path().join("vault");
    let other = tmp.path().join("other");
    std::fs::create_dir_all(&vault).unwrap();
    std::fs::create_dir_all(&other).unwrap();
    let link = tmp.path().join("link");
    junction(&link, &vault);
    let key = |session: &VaultSession| {
        StructuralLockKey::of(session.held_root.as_ref().unwrap().cache_dir()).unwrap()
    };
    let direct = session_at(&vault).unwrap();
    let through_link = session_at(&link).unwrap();
    let elsewhere = session_at(&other).unwrap();
    assert!(matches!(key(&direct), StructuralLockKey::Identity(_)));
    assert_eq!(key(&direct), key(&through_link), "one vault, one slot");
    assert_ne!(key(&direct), key(&elsewhere), "two vaults, two slots");
}

/// An interior folder that is a junction is refused, never written through:
/// a save stages beneath the held `.slate`, and `.slate\tmp` planted as a
/// junction to a folder outside the vault fails the save.
#[test]
fn a_junctioned_interior_folder_is_refused() {
    let tmp = tempfile::tempdir().unwrap();
    let vault = tmp.path().join("vault");
    let outside = tmp.path().join("outside");
    std::fs::create_dir_all(&vault).unwrap();
    std::fs::create_dir_all(&outside).unwrap();
    std::fs::write(vault.join("note.md"), "# Note\n").unwrap();
    let session = session_at(&vault).unwrap();
    scanned(&session);
    let _ = std::fs::remove_dir(vault.join(".slate").join("tmp"));
    junction(&vault.join(".slate").join("tmp"), &outside);

    let hash = session.read_note_parts("note.md").unwrap().content_hash;
    session
        .save_text("note.md", "# Saved\n", Some(hash.as_str()))
        .expect_err("a junctioned staging folder refuses the save");
    assert_eq!(
        std::fs::read_dir(&outside).unwrap().count(),
        0,
        "nothing staged outside"
    );
    assert_eq!(
        std::fs::read_to_string(vault.join("note.md")).unwrap(),
        "# Note\n"
    );
}

/// Design item 5's seam: a `.slate` planted as a junction after the root is
/// held and before `.slate` is, is refused, and nothing reaches its target.
#[test]
fn a_slate_junction_planted_before_the_hold_never_receives_the_interior() {
    let tmp = tempfile::tempdir().unwrap();
    let vault = tmp.path().join("vault");
    let outside = tmp.path().join("outside");
    std::fs::create_dir_all(&vault).unwrap();
    std::fs::create_dir_all(&outside).unwrap();
    let (seam_slate, seam_outside) = (vault.join(".slate"), outside.clone());
    let _seam = install_open_swap_seam(move |point| {
        if point == OpenSwapPoint::BeforeSlateHeld {
            junction(&seam_slate, &seam_outside);
        }
    });
    let error = refused_open(&vault, "a planted .slate junction refuses the open");
    assert!(matches!(error, VaultError::InvalidPath { .. }), "{error:?}");
    assert_eq!(
        std::fs::read_dir(&outside).unwrap().count(),
        0,
        "the target got nothing"
    );
}

/// The duplicate the host's stores will use names the held folder after the
/// spelling is retargeted, and is a file object of its own (it lists while
/// the session's root is untouched).
#[test]
fn the_duplicated_root_handle_names_the_held_root_after_its_spelling_is_retargeted() {
    let tmp = tempfile::tempdir().unwrap();
    let a = tmp.path().join("A");
    let b = tmp.path().join("B");
    std::fs::create_dir_all(&a).unwrap();
    std::fs::create_dir_all(&b).unwrap();
    std::fs::write(a.join("only-in-a.md"), "a").unwrap();
    let spelling = tmp.path().join("vault");
    junction(&spelling, &a);
    let session = session_at(&spelling).unwrap();
    std::fs::remove_dir(&spelling).unwrap();
    junction(&spelling, &b);

    let duplicate = std::fs::File::from(session.duplicate_root_handle().unwrap());
    let named = crate::vault::trash_handoff_final_path_for_tests(&duplicate).unwrap();
    assert!(named.ends_with("A"), "{}", named.display());
    // A file object of its own: list the session's held handle to its end,
    // then a CONTINUING listing on the duplicate still starts at the
    // beginning (a duplicated handle would share the position and be done).
    use std::os::windows::io::AsRawHandle as _;
    use windows_sys::Win32::Storage::FileSystem::{
        FileFullDirectoryInfo, FileFullDirectoryRestartInfo, GetFileInformationByHandleEx,
    };
    let held = session.held_root.as_ref().unwrap().descriptor();
    let mut buffer = vec![0u64; 1024];
    let list = |file: &std::fs::File, class, buffer: &mut Vec<u64>| {
        // SAFETY: a live handle and a writable, aligned buffer of its size.
        unsafe {
            GetFileInformationByHandleEx(
                file.as_raw_handle(),
                class,
                buffer.as_mut_ptr().cast(),
                (buffer.len() * 8) as u32,
            )
        }
    };
    let mut class = FileFullDirectoryRestartInfo;
    while list(held, class, &mut buffer) != 0 {
        class = FileFullDirectoryInfo;
    }
    assert_ne!(
        list(&duplicate, FileFullDirectoryInfo, &mut buffer),
        0,
        "the duplicate keeps its own listing position"
    );
    let names = crate::vault::fs_root::sys::read_dir_names(&duplicate).unwrap();
    assert!(names.iter().any(|name| name == "only-in-a.md"), "{names:?}");
}

/// A move onto a hard link of the source is not a case-only rename: the
/// two names are two entries, so the provider refuses the destination and
/// both stay (the file-id compare alone would have replaced `b.md`).
#[test]
fn a_move_onto_a_hard_link_of_the_source_is_refused() {
    let tmp = tempfile::tempdir().unwrap();
    std::fs::write(tmp.path().join("a.md"), "# A\n").unwrap();
    std::fs::hard_link(tmp.path().join("a.md"), tmp.path().join("b.md")).unwrap();
    let session = session_at(tmp.path()).unwrap();
    // The provider's own rename, where the case-only rule lives (the
    // session refuses an indexed destination before it gets there).
    let error = session
        .provider
        .rename("a.md", "b.md")
        .expect_err("b.md is occupied");
    assert!(
        matches!(error, VaultError::DestinationExists { .. }),
        "{error:?}"
    );
    assert!(tmp.path().join("a.md").is_file() && tmp.path().join("b.md").is_file());
}

/// The stored spelling through a junction ancestor that stays in the vault
/// is the target's (main's Windows rule, kept; recorded in the spec's PR 1
/// record): `Linked/x.md` → `inside/x.md`.
#[test]
fn canonical_path_through_an_in_vault_junction_ancestor_is_the_targets_spelling() {
    let tmp = tempfile::tempdir().unwrap();
    std::fs::create_dir_all(tmp.path().join("inside")).unwrap();
    std::fs::write(tmp.path().join("inside").join("x.md"), "x").unwrap();
    junction(&tmp.path().join("Linked"), &tmp.path().join("inside"));
    let session = session_at(tmp.path()).unwrap();
    assert_eq!(
        session.canonical_path("Linked/x.md").unwrap().as_deref(),
        Some("inside/x.md")
    );
}

/// The interior's replacing rename keeps `std::fs::rename`'s POSIX
/// semantics: a target another handle holds open, sharing deletion (as an
/// indexer or another reader does), is still replaced.
#[test]
fn an_interior_rename_replaces_a_target_another_handle_holds_open() {
    use crate::vault::fs_root::{FileOptions, InteriorDir as _};
    let tmp = tempfile::tempdir().unwrap();
    let session = session_at(tmp.path()).unwrap();
    let cache = session.held_root.as_ref().unwrap().cache_dir().clone();
    std::fs::write(tmp.path().join(".slate").join("prefs.json"), "old").unwrap();
    let held_open = std::fs::File::open(tmp.path().join(".slate").join("prefs.json")).unwrap();
    {
        use std::io::Write as _;
        let mut staged = cache
            .open_file(
                "prefs.json.tmp",
                FileOptions::new().write(true).create(true),
            )
            .unwrap();
        staged.write_all(b"new").unwrap();
    }
    cache.rename_file("prefs.json.tmp", "prefs.json").unwrap();
    drop(held_open);
    assert_eq!(
        std::fs::read_to_string(tmp.path().join(".slate").join("prefs.json")).unwrap(),
        "new"
    );
}
/// The Trash confirmation counts the tree the Trash handoff sends (red
/// team, WB-28): both walk from the held root. A vault opened through a
/// junction stages its Trash (main refused: "through a symbolic link"),
/// and after the spelling is retargeted at a decoy the stage still counts
/// the held vault's folder, not the decoy's.
#[test]
fn a_retargeted_spelling_stages_the_trash_of_the_held_vault() {
    use crate::{BatchTrashRequest, StructuralBatchItem};
    let tmp = tempfile::tempdir().unwrap();
    let a = tmp.path().join("A");
    let b = tmp.path().join("B");
    std::fs::create_dir_all(a.join("Folder")).unwrap();
    std::fs::create_dir_all(b.join("Folder")).unwrap();
    for name in ["one.md", "two.md"] {
        std::fs::write(a.join("Folder").join(name), "a").unwrap();
    }
    for name in ["1.md", "2.md", "3.md", "4.md", "5.md"] {
        std::fs::write(b.join("Folder").join(name), "b").unwrap();
    }
    let spelling = tmp.path().join("vault");
    junction(&spelling, &a);
    let session = session_at(&spelling).unwrap();
    scanned(&session);
    std::fs::remove_dir(&spelling).unwrap();
    junction(&spelling, &b);

    let staged = session
        .stage_trash(BatchTrashRequest {
            items: vec![StructuralBatchItem {
                path: "Folder".into(),
                is_directory: true,
            }],
        })
        .unwrap();
    assert_eq!(staged.items[0].item_count, 2, "the held vault's Folder");
}

/// The session's path-based readers (bibliography, CSL styles, sync
/// detection, the LiveSync config) read the held folder after the spelling
/// is retargeted (codex round 1): `fs_root()` is the held root's own final
/// path on Windows.
#[test]
fn the_session_path_readers_read_the_held_folder_after_a_retarget() {
    use crate::citations::bibliography::{BibFormat, BibliographySource};
    let tmp = tempfile::tempdir().unwrap();
    let a = tmp.path().join("A");
    let b = tmp.path().join("B");
    std::fs::create_dir_all(&a).unwrap();
    std::fs::create_dir_all(b.join(".obsidian/plugins/obsidian-livesync")).unwrap();
    std::fs::write(
        a.join("refs.bib"),
        "@book{inA, title = {In A}, year = {2001}}\n",
    )
    .unwrap();
    std::fs::write(
        b.join("refs.bib"),
        "@book{inB, title = {In B}, year = {2002}}\n",
    )
    .unwrap();
    std::fs::write(
        b.join(".obsidian/plugins/obsidian-livesync/data.json"),
        "{}",
    )
    .unwrap();
    let spelling = tmp.path().join("vault");
    junction(&spelling, &a);
    let session = session_at(&spelling).unwrap();
    std::fs::remove_dir(&spelling).unwrap();
    junction(&spelling, &b);

    session
        .set_bibliography_sources(vec![BibliographySource {
            path: "refs.bib".into(),
            format: BibFormat::BibTeX,
            watch: false,
        }])
        .unwrap();
    let keys: Vec<String> = session
        .get_bibliography_entries()
        .unwrap()
        .into_iter()
        .map(|entry| entry.key)
        .collect();
    assert_eq!(keys, ["inA"], "the held vault's refs.bib");
    let report = session.detect_sync().unwrap();
    assert!(
        report.providers.is_empty(),
        "B's LiveSync marker is not ours: {report:?}"
    );
    assert!(matches!(
        session.livesync_config().unwrap(),
        crate::sync_detect::LiveSyncConfigStatus::NotPresent
    ));
}
/// Removes the deny entries `deny` added, before the temp folder goes.
struct DenyGuard(Vec<std::path::PathBuf>);

impl Drop for DenyGuard {
    fn drop(&mut self) {
        for path in &self.0 {
            let _ = std::process::Command::new("icacls")
                .arg(path)
                .args(["/remove:d", "*S-1-1-0"])
                .output();
        }
    }
}

/// Deny Everyone `rights` (icacls abbreviations) on `path` itself, not
/// inherited.
fn deny(guard: &mut DenyGuard, path: &Path, rights: &str) {
    let out = std::process::Command::new("icacls")
        .arg(path)
        .arg("/deny")
        .arg(format!("*S-1-1-0:({rights})"))
        .output()
        .unwrap();
    assert!(out.status.success(), "icacls /deny: {out:?}");
    guard.0.push(path.to_path_buf());
}

/// A folder on the way that the reader may only traverse (no list, no
/// attribute rights) still lets a read and a stat beneath it through, as a
/// path open does (codex round 1): the walk asks no rights of the folders
/// it passes.
#[test]
fn a_traverse_only_folder_on_the_way_still_lets_reads_through() {
    // Two levels: Windows grants read-attributes on a folder to whoever may
    // list its parent, so only a folder below a denied one is truly
    // traverse-only.
    let tmp = tempfile::tempdir().unwrap();
    let inner = tmp.path().join("locked").join("inner");
    std::fs::create_dir_all(&inner).unwrap();
    std::fs::write(inner.join("note.md"), "# Note\n").unwrap();
    let session = session_at(tmp.path()).unwrap();
    let mut guard = DenyGuard(Vec::new());
    // SYNCHRONIZE too (codex round 2): a folder passed on the way is never
    // waited on, so its walk handle asks only to traverse it.
    deny(&mut guard, &tmp.path().join("locked"), "RD,RA,S");
    deny(&mut guard, &inner, "RD,RA,S");

    // The control: a pathname read passes these folders.
    assert_eq!(
        std::fs::read_to_string(inner.join("note.md")).unwrap(),
        "# Note\n"
    );
    assert_eq!(
        session.read_text("locked/inner/note.md").unwrap(),
        "# Note\n"
    );
    assert!(session.provider.stat("locked/inner/note.md").is_ok());
    drop(guard);
}

/// An entry the reader may rename but not read keeps its stored spelling
/// and can still be renamed (codex round 1): the spelling lookup asks only
/// for attribute access.
#[test]
fn an_unreadable_entry_keeps_its_spelling_and_can_be_renamed() {
    let tmp = tempfile::tempdir().unwrap();
    std::fs::write(tmp.path().join("Secret.md"), "x").unwrap();
    let session = session_at(tmp.path()).unwrap();
    let mut guard = DenyGuard(Vec::new());
    deny(&mut guard, &tmp.path().join("Secret.md"), "RD");

    assert_eq!(
        session.canonical_path("secret.md").unwrap().as_deref(),
        Some("Secret.md")
    );
    session.provider.rename("Secret.md", "Renamed.md").unwrap();
    drop(guard);
    assert!(tmp.path().join("Renamed.md").is_file());
}

/// A folder on the way that denies traverse itself still lets a read, a
/// stat and the templates detection through, as a path open does (codex
/// round 3): the whole relative name is one `NtCreateFile`, so the system's
/// traverse-check bypass applies as it does for a path.
#[test]
fn a_folder_that_denies_traverse_still_lets_reads_and_template_detection_through() {
    let tmp = tempfile::tempdir().unwrap();
    let locked = tmp.path().join("locked");
    std::fs::create_dir_all(locked.join("Templates")).unwrap();
    std::fs::write(locked.join("note.md"), "# Note\n").unwrap();
    std::fs::write(
        tmp.path().join("slate.json"),
        r#"{ "templates": { "directory": "locked/Templates" } }"#,
    )
    .unwrap();
    let mut guard = DenyGuard(Vec::new());
    deny(&mut guard, &locked, "X");
    // The control: a pathname read passes the folder.
    assert_eq!(
        std::fs::read_to_string(locked.join("note.md")).unwrap(),
        "# Note\n"
    );

    let session = session_at(tmp.path()).unwrap();
    assert_eq!(
        session.config.templates_dir.as_deref(),
        Some("locked/Templates"),
        "the templates folder is detected beneath the traverse-denied folder"
    );
    assert_eq!(session.read_text("locked/note.md").unwrap(), "# Note\n");
    assert!(session.provider.stat("locked/note.md").is_ok());
    drop(session);
    drop(guard);
}

/// A leaf that denies `SYNCHRONIZE` still answers the looks (codex round
/// 3): a stat and the mutation probes open it with attribute access alone,
/// no synchronous I/O.
#[test]
fn a_leaf_that_denies_synchronize_still_answers_stats_and_probes() {
    let tmp = tempfile::tempdir().unwrap();
    std::fs::write(tmp.path().join("note.md"), "# Note\n").unwrap();
    let session = session_at(tmp.path()).unwrap();
    let mut guard = DenyGuard(Vec::new());
    deny(&mut guard, &tmp.path().join("note.md"), "S");

    assert!(session.provider.stat("note.md").is_ok());
    assert_eq!(
        session.provider.mutation_path_kind("note.md").unwrap(),
        Some(crate::vault::EntryKind::File)
    );
    assert_eq!(
        session.canonical_path("NOTE.md").unwrap().as_deref(),
        Some("note.md")
    );
    drop(guard);
}

/// A listing asks the listed folder for list access alone (codex round 4):
/// a folder that denies traverse lists, and so does one that denies
/// attribute reads beneath a parent that denies listing; a pathname
/// listing is the control for each.
#[test]
fn listings_ask_only_for_list_access() {
    let tmp = tempfile::tempdir().unwrap();
    let no_traverse = tmp.path().join("no-traverse");
    let outer = tmp.path().join("outer");
    let inner = outer.join("inner");
    std::fs::create_dir_all(&no_traverse).unwrap();
    std::fs::create_dir_all(&inner).unwrap();
    std::fs::write(no_traverse.join("a.md"), "a").unwrap();
    std::fs::write(inner.join("b.md"), "b").unwrap();
    let session = session_at(tmp.path()).unwrap();
    let mut guard = DenyGuard(Vec::new());
    deny(&mut guard, &no_traverse, "X");
    deny(&mut guard, &outer, "RD");
    deny(&mut guard, &inner, "RA");

    for (relative, path, name) in [
        ("no-traverse", &no_traverse, "a.md"),
        ("outer/inner", &inner, "b.md"),
    ] {
        let control: Vec<String> = std::fs::read_dir(path)
            .unwrap()
            .map(|entry| entry.unwrap().file_name().to_string_lossy().into_owned())
            .collect();
        assert_eq!(control, [name], "the pathname listing works");
        let listed: Vec<String> = session
            .provider
            .list_dir(relative)
            .unwrap()
            .into_iter()
            .map(|entry| entry.name)
            .collect();
        assert_eq!(listed, [name], "{relative}");
    }
    drop(guard);
}

/// The held root asks what main's per-operation root open asked (codex
/// round 4): a vault whose root denies traverse still opens and reads.
#[test]
fn a_vault_root_that_denies_traverse_still_opens() {
    let tmp = tempfile::tempdir().unwrap();
    let vault = tmp.path().join("vault");
    std::fs::create_dir_all(vault.join(".slate")).unwrap();
    std::fs::write(vault.join("note.md"), "# Note\n").unwrap();
    let mut guard = DenyGuard(Vec::new());
    deny(&mut guard, &vault, "X");
    deny(&mut guard, &vault.join(".slate"), "X");
    assert_eq!(
        std::fs::read_to_string(vault.join("note.md")).unwrap(),
        "# Note\n"
    );

    let session = session_at(&vault).unwrap();
    scanned(&session);
    assert_eq!(session.read_text("note.md").unwrap(), "# Note\n");
    drop(session);
    drop(guard);
}

/// A templates folder configured with Windows separators (`\`, a trailing
/// one) is detected, as the open's own path validation accepts it (codex
/// round 4).
#[test]
fn a_templates_folder_with_windows_separators_is_detected() {
    for configured in [
        r"Notes\\Templates",
        "Notes/Templates/",
        r"Notes\\\\Templates",
    ] {
        let tmp = tempfile::tempdir().unwrap();
        std::fs::create_dir_all(tmp.path().join("Notes").join("Templates")).unwrap();
        std::fs::write(
            tmp.path().join("slate.json"),
            format!(r#"{{ "templates": {{ "directory": "{configured}" }} }}"#),
        )
        .unwrap();
        let session = session_at(tmp.path()).unwrap();
        assert!(
            session.config.templates_dir.is_some(),
            "{configured}: the templates folder is detected"
        );
    }
}

/// The held path falls back to the volume-GUID form, for a volume mounted
/// without a drive letter (codex round 4): that form names the held folder,
/// passes the identity check, and the file APIs read through it.
#[test]
fn the_held_paths_volume_guid_form_names_the_held_folder() {
    let tmp = tempfile::tempdir().unwrap();
    std::fs::write(tmp.path().join("note.md"), "# Note\n").unwrap();
    let session = session_at(tmp.path()).unwrap();
    let held = session.held_root.as_ref().unwrap();
    let guid = crate::vault::final_path_guid_for_tests(held.descriptor()).unwrap();
    assert!(
        guid.to_string_lossy().starts_with(r"\\?\Volume{"),
        "{}",
        guid.display()
    );
    assert!(held.names_held_for_tests(&guid));
    assert_eq!(
        std::fs::read_to_string(guid.join("note.md")).unwrap(),
        "# Note\n"
    );
}

/// WD24 amended, on real volumes: a vault on FAT32 or exFAT opens on the
/// identity its file system answers. Step 0 recorded both answering no
/// `FileIdInfo` (error 87), so the session takes the weak file index; the
/// seam facts above cover the same path on NTFS. The volumes are WB-27's
/// scratch folders, which CI's `rust-weak-volumes` job makes on VHDs.
#[test]
#[ignore = "needs SLATE_WEAK_VOLUME_FAT32 or SLATE_WEAK_VOLUME_EXFAT (WB-27's volume procedure)"]
fn a_vault_on_a_fat32_or_exfat_volume_opens_with_the_identity_its_file_system_answers() {
    use crate::vault::fs_root::sys::identity_reads_for_tests;
    let mut ran = Vec::new();
    for (variable, file_system) in [
        ("SLATE_WEAK_VOLUME_FAT32", "FAT32"),
        ("SLATE_WEAK_VOLUME_EXFAT", "exFAT"),
    ] {
        let Some(scratch) = std::env::var_os(variable) else {
            continue;
        };
        let scratch = std::path::PathBuf::from(scratch);
        let vault = tempfile::tempdir_in(&scratch).unwrap();
        let (file_id_info, name, index) = identity_reads_for_tests(vault.path()).unwrap();
        assert_eq!(
            name.as_deref().ok(),
            Some(file_system),
            "{variable}: {} is on a volume that names itself {file_system}",
            scratch.display()
        );
        std::fs::write(vault.path().join("note.md"), "# Note\n").unwrap();

        let session = session_at(vault.path()).unwrap();
        let identity = session
            .root_identity()
            .unwrap_or_else(|| panic!("{variable}: the open reads an identity"));
        assert_eq!(
            identity.persistent,
            file_id_info.is_ok(),
            "{variable}: persistent exactly when the volume answers FileIdInfo ({file_id_info:?})"
        );
        if !identity.persistent {
            let index = index.unwrap();
            assert_eq!(
                (identity.volume, identity.id_low),
                (index.volume, index.id_low),
                "{variable}: the weak identity is the file index, the watcher's pair"
            );
        }
        assert!(
            vault.path().join(".slate").is_dir(),
            "{variable}: the open made .slate beneath the held root"
        );
        scanned(&session);
        session.create_exclusive("saved.md", "# Saved\n").unwrap();
        assert_eq!(session.read_text("saved.md").unwrap(), "# Saved\n");
        assert_eq!(
            std::fs::read_to_string(vault.path().join("saved.md")).unwrap(),
            "# Saved\n",
            "{variable}: the note saved through the session is on the volume"
        );
        drop(session);
        ran.push(variable);
    }
    assert!(
        !ran.is_empty(),
        "neither SLATE_WEAK_VOLUME_FAT32 nor SLATE_WEAK_VOLUME_EXFAT is set: a named run never passes without a volume"
    );
}

/// Plan 47 CB-45b fact 12, on real volumes: Quick Open's rank on a FAT32 or
/// exFAT vault, issued while a rescan holds the session's connection. The
/// branch is decided before any rank by the journal mode the session's own
/// connection reads, which the code under test does not decide. In WAL the
/// rank answers within a second, served by the read connection, from the
/// index as it stood before the scan; out of WAL the session has no read
/// connection, never tries to open one again, and the rank answers once
/// the scan is released. Its name holds no `weak_volume`, so the job's
/// provider step, which counts those, is unmoved; the job's session step
/// runs it by name. Each volume runs to its end and prints its outcome
/// before the fact fails, so a red run shows both volumes (on the
/// throwaway draft #2112, FAT32's panic kept exFAT's case from running).
#[test]
#[ignore = "needs SLATE_WEAK_VOLUME_FAT32 or SLATE_WEAK_VOLUME_EXFAT (WB-27's volume procedure)"]
#[allow(clippy::disallowed_macros)]
fn a_quick_open_rank_on_a_fat32_or_exfat_vault_answers_behind_a_held_scan_where_the_cache_reads_wal()
 {
    let mut ran = Vec::new();
    let mut failures = Vec::new();
    for (variable, file_system) in [
        ("SLATE_WEAK_VOLUME_FAT32", "FAT32"),
        ("SLATE_WEAK_VOLUME_EXFAT", "exFAT"),
    ] {
        let Some(scratch) = std::env::var_os(variable) else {
            continue;
        };
        ran.push(variable);
        let outcome = std::panic::catch_unwind(std::panic::AssertUnwindSafe(|| {
            a_quick_open_rank_on_one_weak_volume(variable, file_system, scratch)
        }));
        match outcome {
            Ok(()) => println!("{variable} ({file_system}): passed"),
            Err(payload) => {
                let message = payload
                    .downcast_ref::<String>()
                    .cloned()
                    .or_else(|| payload.downcast_ref::<&str>().map(|text| text.to_string()))
                    .unwrap_or_else(|| "a panic without a message".to_owned());
                println!("{variable} ({file_system}): FAILED: {message}");
                failures.push(format!("{variable} ({file_system}): {message}"));
            }
        }
    }
    assert!(
        !ran.is_empty(),
        "neither SLATE_WEAK_VOLUME_FAT32 nor SLATE_WEAK_VOLUME_EXFAT is set: a named run never passes without a volume"
    );
    assert!(failures.is_empty(), "{}", failures.join("\n"));
}

/// Fact 12 on one volume: `variable` names a scratch folder on a volume
/// that names itself `file_system`.
#[allow(clippy::disallowed_macros)]
fn a_quick_open_rank_on_one_weak_volume(
    variable: &str,
    file_system: &str,
    scratch: std::ffi::OsString,
) {
    use super::read_connection::{ANSWER_DEADLINE, rank_while_a_rescan_is_parked};
    use crate::vault::fs_root::sys::identity_reads_for_tests;
    let vault = tempfile::tempdir_in(std::path::PathBuf::from(scratch)).unwrap();
    let (_, name, _) = identity_reads_for_tests(vault.path()).unwrap();
    assert_eq!(
        name.as_deref().ok(),
        Some(file_system),
        "{variable}: the vault is on a volume that names itself {file_system}"
    );
    for index in 0..20 {
        std::fs::write(
            vault.path().join(format!("note{index:02}.md")),
            format!("# Note {index}\n"),
        )
        .unwrap();
    }
    let session = session_at(vault.path()).unwrap();
    scanned(&session);
    for index in 0..5 {
        std::fs::write(
            vault.path().join(format!("outside{index}.md")),
            "# Outside\n",
        )
        .unwrap();
    }
    let mode: String = session
        .conn
        .lock()
        .unwrap()
        .pragma_query_value(None, "journal_mode", |row| row.get(0))
        .unwrap();
    session.take_read_log_for_tests();

    let ranked = rank_while_a_rescan_is_parked(&session, "file", "", ANSWER_DEADLINE);

    let log = session.take_read_log_for_tests();
    println!(
        "{variable} ({file_system}): the session's connection reads journal mode {mode}; \
             the rank answered while the scan was held: {}; {log:?}",
        ranked.answered_while_parked
    );
    let page = ranked.answer.expect("the rank");
    if mode.eq_ignore_ascii_case("wal") {
        assert!(
            ranked.answered_while_parked,
            "{variable}: in WAL the rank answers within {ANSWER_DEADLINE:?} while the scan holds the writer"
        );
        assert_eq!(page.total, 20, "{variable}: the index before the scan");
        assert_eq!(
            log,
            [
                ReadEvent::Opened { generation: 1 },
                ReadEvent::ServedByReader { generation: 1 },
            ],
            "{variable}: served by the read connection"
        );
    } else {
        assert!(
            !ranked.answered_while_parked,
            "{variable}: out of WAL the rank waits for the scan"
        );
        assert_eq!(page.total, 25, "{variable}: the scan's result");
        assert_eq!(
            log,
            [
                ReadEvent::NoReadConnection,
                ReadEvent::ServedByMain(crate::session::read_seat::Fallback::NoReadConnection),
            ],
            "{variable}: no read connection"
        );
        session
            .switcher_rank_top_indexed("", &[], 50, &CancelToken::new())
            .unwrap();
        assert_eq!(
            session.take_read_log_for_tests(),
            [ReadEvent::ServedByMain(
                crate::session::read_seat::Fallback::NoReadConnection
            )],
            "{variable}: no open is tried again"
        );
    }
    assert_eq!(
        ranked.report.files_seen, 25,
        "{variable}: the scan saw every note"
    );
    drop(session);
}

/// The owner's sentence for a case-only rename the volume did not apply
/// (plan 47 CB-13, CD7), written out here and not read from the product, so
/// this file is a golden against core's copy.
fn case_only_refusal(stored: &str, requested: &str) -> String {
    format!(
        "This drive keeps the capitalization a file was created with, so {stored} was not renamed to {requested}."
    )
}

/// Plan 47 CB-13 (#1727), on real volumes: after a case-only rename of a
/// note and of a folder with its note in a vault on FAT32 or exFAT, the
/// index and the volume agree. Either the rename landed and the rows and
/// the listings hold the new spelling, or it was refused in core's sentence
/// and all of them hold the old one. A row that moved while the volume kept
/// the old name is the breach. The folder goes through
/// `rename_folder_with_note`, the Files sidebar's one route.
///
/// The mixed outcome: a volume that applies a folder's case-only rename and
/// ignores a file's. The compound rename then moves the folder, is refused
/// at the note, and rolls the folder back, so everything holds the old
/// spelling and the error is "renaming the folder note failed and the folder
/// rename was rolled back: invalid argument: This drive keeps the
/// capitalization a file was created with, so Docs.md was not renamed to
/// docs.md." The fact accepts that sentence with the old spellings.
///
/// After each rename a vault-wide task query settles the markers it left
/// (#1975): the rows stay as the volume has them, one for each file, each
/// note's task is returned once, and no marker is left.
///
/// Each volume and rename is recorded before anything is asserted. The
/// volumes are WB-27's scratch folders, which CI's `rust-weak-volumes` job
/// makes on VHDs.
#[test]
#[ignore = "needs SLATE_WEAK_VOLUME_FAT32 or SLATE_WEAK_VOLUME_EXFAT (WB-27's volume procedure)"]
#[allow(clippy::disallowed_macros)]
fn a_case_only_rename_on_a_fat32_or_exfat_vault_leaves_the_index_and_the_volume_agreeing() {
    use crate::vault::fs_root::sys::identity_reads_for_tests;
    fn rows(session: &VaultSession, table: &str) -> Vec<String> {
        let conn = session.conn.lock().unwrap();
        let mut statement = conn
            .prepare(&format!("SELECT path FROM {table} ORDER BY path"))
            .unwrap();
        let rows = statement
            .query_map([], |row| row.get::<_, String>(0))
            .unwrap();
        rows.map(|row| row.unwrap()).collect()
    }
    fn listing(folder: &Path) -> Vec<String> {
        let mut names: Vec<String> = std::fs::read_dir(folder)
            .unwrap()
            .map(|entry| entry.unwrap().file_name().to_string_lossy().into_owned())
            .filter(|name| name != ".slate")
            .collect();
        names.sort();
        names
    }
    /// The spelling the listing holds for `name`, whatever its case.
    fn stored(listed: &[String], name: &str) -> String {
        listed
            .iter()
            .find(|listed| listed.eq_ignore_ascii_case(name))
            .cloned()
            .unwrap_or_default()
    }
    fn sorted(items: &[&str]) -> Vec<String> {
        let mut items: Vec<String> = items.iter().map(|item| item.to_string()).collect();
        items.sort();
        items
    }

    let mut ran = Vec::new();
    let mut breaches: Vec<String> = Vec::new();
    for (variable, file_system) in [
        ("SLATE_WEAK_VOLUME_FAT32", "FAT32"),
        ("SLATE_WEAK_VOLUME_EXFAT", "exFAT"),
    ] {
        let Some(scratch) = std::env::var_os(variable) else {
            continue;
        };
        let scratch = std::path::PathBuf::from(scratch);
        let vault = tempfile::tempdir_in(&scratch).unwrap();
        let (_, name, _) = identity_reads_for_tests(vault.path()).unwrap();
        assert_eq!(
            name.as_deref().ok(),
            Some(file_system),
            "{variable}: {} is on a volume that names itself {file_system}",
            scratch.display()
        );
        std::fs::write(vault.path().join("Note.md"), "- [ ] note\n").unwrap();
        std::fs::create_dir(vault.path().join("Docs")).unwrap();
        std::fs::write(vault.path().join("Docs").join("Docs.md"), "- [ ] docs\n").unwrap();
        std::fs::write(vault.path().join("Docs").join("Inner.md"), "- [ ] inner\n").unwrap();
        let session = session_at(vault.path()).unwrap();
        scanned(&session);
        assert_eq!(
            rows(&session, "files"),
            sorted(&["Docs/Docs.md", "Docs/Inner.md", "Note.md"]),
            "{variable}"
        );
        assert_eq!(rows(&session, "dirs"), sorted(&["Docs"]), "{variable}");

        // The note, then the folder with its note.
        for (from, to, is_folder) in [("Note.md", "note.md", false), ("Docs", "docs", true)] {
            let case = format!("{file_system} session case-only {from} -> {to}");
            let outcome = if is_folder {
                session.rename_folder_with_note(from, to)
            } else {
                session.rename_file(from, to)
            };
            // What the volume holds, read from its own listings.
            let root = listing(vault.path());
            let note = stored(&root, "note.md");
            let folder = stored(&root, "docs");
            let inside = listing(&vault.path().join(&folder));
            let folder_note = stored(&inside, "docs.md");
            let files = rows(&session, "files");
            let dirs = rows(&session, "dirs");
            let seen = format!(
                "listing {root:?}, in the folder {inside:?}, files {files:?}, dirs {dirs:?}"
            );
            let (kept, all_new, all_old) = if is_folder {
                (
                    format!("{folder}/{folder_note}"),
                    folder == "docs" && folder_note == "docs.md",
                    folder == "Docs" && folder_note == "Docs.md",
                )
            } else {
                (note.clone(), note == to, note == from)
            };
            let rolled_back = format!(
                "renaming the folder note failed and the folder rename was rolled back: \
                 invalid argument: {}",
                case_only_refusal("Docs.md", "docs.md")
            );
            match &outcome {
                Ok(_) if all_new => println!("OBSERVED {case}: renamed ({seen})"),
                Ok(_) => {
                    println!("OBSERVED {case}: REPORTED SUCCESS AND KEPT {kept} ({seen})");
                    breaches.push(format!("{case}: reported success and kept {kept}"));
                }
                Err(VaultError::InvalidArgument { message })
                    if all_old && *message == case_only_refusal(from, to) =>
                {
                    println!("OBSERVED {case}: refused: {message} ({seen})");
                }
                Err(VaultError::InvalidArgument { message })
                    if is_folder && all_old && *message == rolled_back =>
                {
                    println!(
                        "OBSERVED {case}: the folder renamed, the note was refused and the folder was rolled back: {message} ({seen})"
                    );
                }
                Err(error) => {
                    println!("OBSERVED {case}: failed: {error:?} ({seen})");
                    breaches.push(format!(
                        "{case}: neither renamed nor refused in core's sentence: {error:?}"
                    ));
                }
            }
            // What the volume holds decides what the index must hold.
            let expected_files = sorted(&[
                &format!("{folder}/{folder_note}"),
                &format!("{folder}/Inner.md"),
                &note,
            ]);
            if files != expected_files || dirs != sorted(&[&folder]) {
                breaches.push(format!("{case}: the index and the volume disagree: {seen}"));
            }

            // The rename left a marker under each spelling, whether it landed
            // or was refused. The next vault-wide task query settles them
            // under the spelling the volume stores (#1975): the rows stay as
            // the volume has them, one for each file, each note's task is
            // returned once, and no marker is left.
            let queried = session.tasks_in_vault(crate::TaskFilter::default(), Paging::first(10));
            let tasks = queried.as_ref().map(|page| page.items.len());
            let files = rows(&session, "files");
            let dirs = rows(&session, "dirs");
            let markers = rows(&session, "text_write_intents");
            let after =
                format!("files {files:?}, dirs {dirs:?}, markers {markers:?}, tasks {tasks:?}");
            println!("OBSERVED {case}: after the task query: {after}");
            if files != expected_files
                || dirs != sorted(&[&folder])
                || !markers.is_empty()
                || !matches!(tasks, Ok(3))
            {
                breaches.push(format!(
                    "{case}: after the task query the index is not as the volume has it: {after}"
                ));
            }
        }

        drop(session);
        ran.push(variable);
    }
    assert!(
        !ran.is_empty(),
        "neither SLATE_WEAK_VOLUME_FAT32 nor SLATE_WEAK_VOLUME_EXFAT is set: a named run never passes without a volume"
    );
    assert!(
        breaches.is_empty(),
        "case-only renames that left the index and the volume apart:\n  {}",
        breaches.join("\n  ")
    );
}

/// A vault on a volume with no drive letter and no mount folder, reached
/// only as `\\?\Volume{…}\…`: the held path's drive-letter form fails there,
/// so the open, the scan, a save, a rename and the display path all go
/// through the volume-GUID form (codex round 4's fallback, here on a real
/// volume). CI's `rust-weak-volumes` job makes the volume on a VHD.
#[test]
#[ignore = "needs SLATE_NO_LETTER_VOLUME, a scratch folder on a volume with no drive letter and no mount folder"]
fn a_vault_on_a_volume_without_a_drive_letter_opens_scans_saves_and_renames() {
    use std::os::windows::fs::OpenOptionsExt as _;
    let scratch = std::path::PathBuf::from(
        std::env::var_os("SLATE_NO_LETTER_VOLUME")
            .expect("SLATE_NO_LETTER_VOLUME is set: a named run never passes without the volume"),
    );
    assert!(
        scratch.to_string_lossy().starts_with(r"\\?\Volume{"),
        "{} is a volume-GUID path",
        scratch.display()
    );
    let vault = tempfile::tempdir_in(&scratch).unwrap();
    let folder = std::fs::OpenOptions::new()
        .access_mode(0x80) // FILE_READ_ATTRIBUTES
        .custom_flags(0x0200_0000) // FILE_FLAG_BACKUP_SEMANTICS
        .open(vault.path())
        .unwrap();
    assert!(
        crate::vault::final_path_dos_for_tests(&folder).is_err(),
        "{}: the volume has no drive-letter form, so the fallback is what runs",
        vault.path().display()
    );
    drop(folder);
    std::fs::write(vault.path().join("note.md"), "# Note\n").unwrap();

    let session = session_at(vault.path()).unwrap();
    let identity = session.root_identity().expect("the open reads an identity");
    assert!(identity.persistent, "an NTFS volume answers FileIdInfo");
    let display = session
        .root_display_path()
        .expect("the held root has a display path");
    assert!(
        display.to_string_lossy().starts_with(r"\\?\Volume{"),
        "the display path is the volume-GUID form: {}",
        display.display()
    );
    scanned(&session);
    session.create_exclusive("saved.md", "# Saved\n").unwrap();
    assert_eq!(session.read_text("saved.md").unwrap(), "# Saved\n");
    session.rename_file("note.md", "renamed.md").unwrap();
    assert_eq!(
        session.canonical_path("renamed.md").unwrap().as_deref(),
        Some("renamed.md")
    );
    assert_eq!(
        std::fs::read_to_string(vault.path().join("renamed.md")).unwrap(),
        "# Note\n",
        "the rename landed on the volume"
    );
    assert!(!vault.path().join("note.md").exists());
}

/// A followed stat of a reparse point that is no link (an AF_UNIX socket)
/// reports the entry itself, as `std::fs::metadata` does
/// (rust-lang/rust#109106; codex round 4).
#[test]
fn a_followed_stat_of_an_opaque_reparse_point_reports_the_entry() {
    use std::os::windows::fs::OpenOptionsExt as _;
    use std::os::windows::io::AsRawHandle as _;
    use windows_sys::Win32::System::IO::DeviceIoControl;
    const FSCTL_SET_REPARSE_POINT: u32 = 0x0009_00A4;
    const IO_REPARSE_TAG_AF_UNIX: u32 = 0x8000_0023;
    let tmp = tempfile::tempdir().unwrap();
    let socket = tmp.path().join("socket");
    let file = std::fs::OpenOptions::new()
        .write(true)
        .create_new(true)
        .custom_flags(0x0020_0000) // FILE_FLAG_OPEN_REPARSE_POINT
        .open(&socket)
        .unwrap();
    // The reparse header with no data: tag, data length 0, reserved.
    let mut header = [0u8; 8];
    header[..4].copy_from_slice(&IO_REPARSE_TAG_AF_UNIX.to_le_bytes());
    let mut returned = 0u32;
    // SAFETY: a live handle and an input buffer of the size passed.
    let ok = unsafe {
        DeviceIoControl(
            file.as_raw_handle(),
            FSCTL_SET_REPARSE_POINT,
            header.as_ptr().cast(),
            header.len() as u32,
            std::ptr::null_mut(),
            0,
            &mut returned,
            std::ptr::null_mut(),
        )
    };
    assert_ne!(
        ok,
        0,
        "set the AF_UNIX tag: {:?}",
        std::io::Error::last_os_error()
    );
    drop(file);
    assert!(
        std::fs::metadata(&socket).is_ok(),
        "the control: std's followed stat"
    );

    let session = session_at(tmp.path()).unwrap();
    assert!(session.provider.stat("socket").is_ok());
}

/// `.slate` and `.slate\tmp` that deny listing still open the vault and take
/// a save (codex round 5): the held `.slate` and the staging folder are held
/// with attribute access alone; only a listing asks to list. A pathname
/// write into the staging folder is the control.
#[test]
fn a_slate_and_staging_folder_that_deny_listing_still_open_and_save() {
    let tmp = tempfile::tempdir().unwrap();
    let staging = tmp.path().join(".slate").join("tmp");
    std::fs::create_dir_all(&staging).unwrap();
    std::fs::write(tmp.path().join("note.md"), "# Note\n").unwrap();
    let mut guard = DenyGuard(Vec::new());
    deny(&mut guard, &tmp.path().join(".slate"), "RD");
    deny(&mut guard, &staging, "RD");
    std::fs::write(staging.join("control"), "x").unwrap();
    std::fs::remove_file(staging.join("control")).unwrap();

    let session = session_at(tmp.path()).unwrap();
    scanned(&session);
    let hash = session.read_note_parts("note.md").unwrap().content_hash;
    session
        .save_text("note.md", "# Saved\n", Some(hash.as_str()))
        .unwrap();
    assert_eq!(
        std::fs::read_to_string(tmp.path().join("note.md")).unwrap(),
        "# Saved\n"
    );
    drop(session);
    drop(guard);
}
/// A vault root and `.slate` that deny listing are still held, through
/// traverse access, so the session opens, reads by name, and keeps its
/// pin: another opener's delete access is still a sharing violation
/// (codex round 5; a handle with attribute access alone pins nothing).
#[test]
fn a_root_and_slate_that_deny_listing_are_still_held_and_pinned() {
    use std::os::windows::fs::OpenOptionsExt as _;
    let tmp = tempfile::tempdir().unwrap();
    let vault = tmp.path().join("vault");
    std::fs::create_dir_all(vault.join(".slate")).unwrap();
    std::fs::write(vault.join("note.md"), "# Note\n").unwrap();
    let mut guard = DenyGuard(Vec::new());
    deny(&mut guard, &vault, "RD");
    deny(&mut guard, &vault.join(".slate"), "RD");

    let session = session_at(&vault).unwrap();
    assert_eq!(session.read_text("note.md").unwrap(), "# Note\n");
    for held in [vault.clone(), vault.join(".slate")] {
        let error = std::fs::OpenOptions::new()
            .access_mode(0x0001_0000) // DELETE
            .share_mode(7)
            .custom_flags(0x0200_0000) // FILE_FLAG_BACKUP_SEMANTICS
            .open(&held)
            .expect_err("still held without sharing deletion");
        assert_eq!(
            error.raw_os_error(),
            Some(32),
            "{}: {error:?}",
            held.display()
        );
    }
    drop(session);
    drop(guard);
}

/// A `.slate` that denies both listing and traverse (one deny entry) still
/// holds, through a creation right, and stays pinned, and the vault saves
/// (codex round 6); a pathname write into `.slate` is the control.
#[test]
fn a_slate_that_denies_listing_and_traverse_is_held_through_a_creation_right() {
    use std::os::windows::fs::OpenOptionsExt as _;
    let tmp = tempfile::tempdir().unwrap();
    std::fs::create_dir_all(tmp.path().join(".slate")).unwrap();
    std::fs::write(tmp.path().join("note.md"), "# Note\n").unwrap();
    let mut guard = DenyGuard(Vec::new());
    deny(&mut guard, &tmp.path().join(".slate"), "RD,X");
    std::fs::write(tmp.path().join(".slate").join("control"), "x").unwrap();
    std::fs::remove_file(tmp.path().join(".slate").join("control")).unwrap();

    let session = session_at(tmp.path()).unwrap();
    scanned(&session);
    let hash = session.read_note_parts("note.md").unwrap().content_hash;
    session
        .save_text("note.md", "# Saved\n", Some(hash.as_str()))
        .unwrap();
    let error = std::fs::OpenOptions::new()
        .access_mode(0x0001_0000) // DELETE
        .share_mode(7)
        .custom_flags(0x0200_0000) // FILE_FLAG_BACKUP_SEMANTICS
        .open(tmp.path().join(".slate"))
        .expect_err("still held without sharing deletion");
    assert_eq!(error.raw_os_error(), Some(32), "{error:?}");
    drop(session);
    drop(guard);
}

/// A vault root that denies `SYNCHRONIZE` still opens, reads, passes the
/// end-of-open check and stays pinned (codex round 7): the hold and the
/// spelling check open with `NtCreateFile` and ask no `SYNCHRONIZE`, which
/// `CreateFileW` adds to every open. A pathname read is the control.
#[test]
fn a_vault_root_that_denies_synchronize_still_opens_and_stays_pinned() {
    let tmp = tempfile::tempdir().unwrap();
    let vault = tmp.path().join("vault");
    std::fs::create_dir_all(&vault).unwrap();
    std::fs::write(vault.join("note.md"), "# Note\n").unwrap();
    let mut guard = DenyGuard(Vec::new());
    deny(&mut guard, &vault, "S");
    assert_eq!(
        std::fs::read_to_string(vault.join("note.md")).unwrap(),
        "# Note\n"
    );

    let session = session_at(&vault).unwrap();
    assert_eq!(session.read_text("note.md").unwrap(), "# Note\n");
    // The check's own open asks no SYNCHRONIZE either, so it reaches the
    // sharing check (CreateFileW would be refused by the ACL first).
    let error = crate::vault::open_absolute_for_tests(&vault, 0x0001_0000 /* DELETE */)
        .expect_err("still held without sharing deletion");
    assert_eq!(error.raw_os_error(), Some(32), "{error:?}");
    drop(session);
    drop(guard);
}

/// The interior removes a read-only file as `std::fs::remove_file` does
/// (codex round 7): a retired op-log someone marked read-only is still
/// reclaimed.
#[test]
fn an_interior_delete_removes_a_read_only_file() {
    use crate::vault::fs_root::InteriorDir as _;
    let tmp = tempfile::tempdir().unwrap();
    let session = session_at(tmp.path()).unwrap();
    let cache = session.held_root.as_ref().unwrap().cache_dir().clone();
    let retired = tmp.path().join(".slate").join("retired.oplog");
    std::fs::write(&retired, "x").unwrap();
    let mut permissions = std::fs::metadata(&retired).unwrap().permissions();
    permissions.set_readonly(true);
    std::fs::set_permissions(&retired, permissions).unwrap();

    cache.remove_file("retired.oplog").unwrap();
    assert!(!retired.exists(), "the read-only file is gone");
}

/// The spelling a vault is opened by is normalized as Win32 normalizes it
/// before it becomes an NT name (codex round 8): `A\.` and `A\..\A` open
/// the folder, and a relative spelling opens it too, even where the root
/// denies `SYNCHRONIZE`.
#[test]
fn a_root_spelled_with_dots_or_relatively_opens_the_folder() {
    let tmp = tempfile::tempdir().unwrap();
    let vault = tmp.path().join("A");
    std::fs::create_dir_all(&vault).unwrap();
    std::fs::write(vault.join("note.md"), "# Note\n").unwrap();
    for spelling in [vault.join("."), vault.join("..").join("A")] {
        let session = session_at(&spelling).unwrap();
        assert_eq!(
            session.read_text("note.md").unwrap(),
            "# Note\n",
            "{}",
            spelling.display()
        );
    }

    // A relative spelling, under an ACL that denies SYNCHRONIZE on the root:
    // a vault made beside the current folder, so the relative spelling
    // always exists, whatever drive the temporary folder is on.
    let beside = tempfile::Builder::new()
        .prefix("wb28-relative-")
        .tempdir_in(std::env::current_dir().unwrap())
        .unwrap();
    let relative_vault = beside.path().join("R");
    std::fs::create_dir_all(&relative_vault).unwrap();
    std::fs::write(relative_vault.join("note.md"), "# Note\n").unwrap();
    let mut guard = DenyGuard(Vec::new());
    deny(&mut guard, &relative_vault, "S");
    let relative = std::path::PathBuf::from(beside.path().file_name().unwrap()).join("R");
    assert!(relative.is_relative());
    let session = session_at(&relative).unwrap();
    assert_eq!(
        session.read_text("note.md").unwrap(),
        "# Note\n",
        "{}",
        relative.display()
    );
    drop(session);
    drop(guard);
}

/// The reparse tag of the entry at `path` itself (0 when it is not a reparse
/// point), and whether it is a folder.
fn reparse_tag(path: &Path) -> std::io::Result<(u32, bool)> {
    use std::os::windows::{fs::OpenOptionsExt as _, io::AsRawHandle as _};
    use windows_sys::Win32::Storage::FileSystem::{
        FILE_ATTRIBUTE_TAG_INFO, FILE_FLAG_BACKUP_SEMANTICS, FILE_FLAG_OPEN_REPARSE_POINT,
        FILE_READ_ATTRIBUTES, FILE_SHARE_DELETE, FILE_SHARE_READ, FILE_SHARE_WRITE,
        FileAttributeTagInfo, GetFileInformationByHandleEx,
    };
    let file = std::fs::OpenOptions::new()
        .access_mode(FILE_READ_ATTRIBUTES)
        .share_mode(FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE)
        .custom_flags(FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT)
        .open(path)?;
    let mut info: FILE_ATTRIBUTE_TAG_INFO = unsafe { std::mem::zeroed() };
    // SAFETY: the buffer matches FileAttributeTagInfo and the handle is live.
    if unsafe {
        GetFileInformationByHandleEx(
            file.as_raw_handle(),
            FileAttributeTagInfo,
            (&mut info as *mut FILE_ATTRIBUTE_TAG_INFO).cast(),
            std::mem::size_of::<FILE_ATTRIBUTE_TAG_INFO>() as u32,
        )
    } == 0
    {
        return Err(std::io::Error::last_os_error());
    }
    Ok((info.ReparseTag, file.metadata()?.is_dir()))
}

/// Plan 44 WB-24 (#1492): what undo and Move to Trash do in a OneDrive Files
/// On-Demand vault, whose folders are Cloud Files placeholders (a reparse
/// point whose tag is not a name surrogate). Runs only on the desktop of an
/// owner who named a folder in their OneDrive (`SLATE_ONEDRIVE_PROBE_FOLDER`),
/// through a real session's walks, and only into the scratch bin every test
/// provider trashes into, so nothing reaches the Recycle Bin. Prints one row
/// per step of #1492's three scenarios; fails only when the folder it made
/// never became a placeholder, which would make the record meaningless.
// The fact's output is its probe record; #507's no-stdout rule is for slate-core itself.
#[allow(clippy::disallowed_macros)]
#[test]
#[ignore = "needs a OneDrive Files On-Demand folder in SLATE_ONEDRIVE_PROBE_FOLDER"]
fn what_undo_and_the_trash_do_in_a_onedrive_placeholder_vault() {
    let folder =
        std::path::PathBuf::from(std::env::var_os("SLATE_ONEDRIVE_PROBE_FOLDER").expect(
            "set SLATE_ONEDRIVE_PROBE_FOLDER to a folder in a OneDrive with Files On-Demand",
        ));
    // Whether a process sees a placeholder as a reparse point is its own
    // setting (`RtlSetProcessPlaceholderCompatibilityMode`): a test binary
    // with no manifest sees them disguised as plain folders. The probe runs
    // the walks as a process that sees them exposed, and says which it was.
    #[link(name = "ntdll")]
    unsafe extern "system" {
        fn RtlQueryProcessPlaceholderCompatibilityMode() -> i8;
        fn RtlSetProcessPlaceholderCompatibilityMode(mode: i8) -> i8;
    }
    // SAFETY: both read or set this process's own mode and take no pointers.
    let (before, _) = unsafe {
        (
            RtlQueryProcessPlaceholderCompatibilityMode(),
            RtlSetProcessPlaceholderCompatibilityMode(2),
        )
    };
    // SAFETY: as above.
    let now = unsafe { RtlQueryProcessPlaceholderCompatibilityMode() };
    println!(
        "WB-24 ONEDRIVE MODE | placeholder compatibility mode {before} before, {now} now (1 disguised, 2 exposed)"
    );
    let root = folder.join(format!("vault-{}", std::process::id()));
    std::fs::create_dir_all(root.join("sub")).unwrap();
    std::fs::write(root.join("sub/a.md"), b"# A\n").unwrap();
    std::fs::write(root.join("sub/b.md"), b"# B\n").unwrap();
    std::fs::write(root.join("top.md"), b"# Top\n").unwrap();
    std::fs::create_dir_all(root.join("deep/inner")).unwrap();
    std::fs::write(root.join("deep/x.md"), b"# X\n").unwrap();
    std::fs::write(root.join("deep/inner/y.md"), b"# Y\n").unwrap();
    // OneDrive turns a new local folder into a placeholder once it syncs it.
    let deadline = std::time::Instant::now() + std::time::Duration::from_secs(600);
    loop {
        let tags = [
            &root,
            &root.join("sub"),
            &root.join("deep"),
            &root.join("deep/inner"),
        ]
        .map(|path| reparse_tag(path).map(|(tag, _)| tag));
        if tags
            .iter()
            .all(|tag| matches!(tag, Ok(tag) if *tag != 0 && tag & 0x2000_0000 == 0))
        {
            break;
        }
        assert!(
            std::time::Instant::now() < deadline,
            "the probe vault never became Cloud Files placeholders: {tags:?}"
        );
        std::thread::sleep(std::time::Duration::from_secs(2));
    }
    for item in [
        "",
        "sub",
        "sub/a.md",
        "sub/b.md",
        "top.md",
        "deep",
        "deep/inner",
    ] {
        println!(
            "WB-24 ONEDRIVE KIND | {item:<8} | {:?}",
            reparse_tag(&root.join(item))
                .map(|(tag, folder)| format!("tag {tag:#010x}, folder {folder}"))
        );
    }

    let session = session_at(&root).unwrap();
    scanned(&session);
    let row = |step: &str, outcome: Result<String, VaultError>| {
        println!(
            "WB-24 ONEDRIVE | {step} | {}",
            outcome.unwrap_or_else(|error| format!("refused: {error}"))
        );
    };
    // 1. Undo after a move: the identity capture, then the identity-checked
    //    rename undo and redo walk.
    let captured = session.capture_structural_identity("sub/a.md", false);
    row(
        "undo: the host's capture of sub/a.md",
        captured.map(|identity| format!("{identity:?}")),
    );
    let identity = session.provider.mutation_identity("sub/a.md");
    row(
        "undo: the walk's identity of sub/a.md",
        identity
            .as_ref()
            .map(Clone::clone)
            .map_err(|error| VaultError::InvalidArgument {
                message: error.to_string(),
            }),
    );
    if let Ok(identity) = &identity {
        row(
            "undo: the identity-checked rename sub/a.md -> moved.md",
            session
                .provider
                .rename_if_identity("sub/a.md", "moved.md", identity)
                .map(|()| "renamed".into()),
        );
    }
    // 2. A staged Trash of a note in a subfolder: the inventory, then the handoff.
    row(
        "trash sub/b.md: the inventory",
        session
            .provider
            .trash_snapshot("sub/b.md")
            .map(|snapshot| format!("{snapshot:?}")),
    );
    row(
        "trash sub/b.md: the handoff",
        session
            .provider
            .delete("sub/b.md")
            .map(|()| "handed to the scratch bin".into()),
    );
    // 3. A Trash of a top-level note.
    row(
        "trash top.md: the inventory",
        session
            .provider
            .trash_snapshot("top.md")
            .map(|snapshot| format!("{snapshot:?}")),
    );
    row(
        "trash top.md: the handoff",
        session
            .provider
            .delete("top.md")
            .map(|()| "handed to the scratch bin".into()),
    );
    // 4. A staged Trash of a placeholder folder that holds notes and a folder.
    row(
        "trash deep: the inventory",
        session
            .provider
            .trash_snapshot("deep")
            .map(|snapshot| format!("{snapshot:?}")),
    );
    drop(session);
    let _ = std::fs::remove_dir_all(&root);
}
