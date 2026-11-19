//! Synthetic contract fixtures, not personal userdata or a full audio backup.
//! Expectations: docs/spec/06-user-data.md and DECISIONS "Synchronization".
//! v1.1.2 already uses schema 4. Older schemas are compatibility fixtures.
//! Known gaps remain assertions, not ignored tests or production changes.

use std::io::{Read, Write};
use std::path::Path;

use rusqlite::{Connection, params};
use serde_json::{Value, json};
use studybible_store::{Entry, Kind, UserData, UserError};

const SETTINGS: &str = r#"{"theme":1,"fontScale":1.25}"#;
const FRAG: &str = r#"{"exact":"synthetic phrase","pre":"before ","post":" after"}"#;

fn entry(id: &str, kind: Kind) -> Entry {
    Entry {
        id: id.into(),
        module: "synthetic-bible".into(),
        kind,
        book: "GEN".into(),
        chapter: 1,
        verse: 1,
        text: format!("synthetic {id}"),
        context: "synthetic context".into(),
        created: 100,
        updated: 200,
        deleted: 0,
        device: "fixture-device".into(),
        rev: 3,
        vrs: "org".into(),
        module_ver: "fixture-content-hash".into(),
        canon_book: "GEN".into(),
        canon_ch1: 1,
        canon_v1: 1,
        canon_ch2: 1,
        canon_v2: 1,
        frag: FRAG.into(),
    }
}

fn records() -> Vec<Entry> {
    let mut list = vec![
        entry("note", Kind::Note),
        entry("highlight", Kind::Highlight),
        entry("bookmark", Kind::Mark),
        entry("tag", Kind::Tag),
        entry("history", Kind::History),
        entry("deleted-note", Kind::Note),
    ];
    list[1].text = "yellow".into();
    list[3].text = "synthetic,fixture".into();
    list[4].text = "hist:search".into();
    list[5].deleted = 200;
    list
}

fn write_zip(path: &Path, payload: &[u8]) {
    let mut zip = zip::ZipWriter::new(std::fs::File::create(path).unwrap());
    zip.start_file(
        "userdata.json",
        zip::write::SimpleFileOptions::default().compression_method(zip::CompressionMethod::Stored),
    )
    .unwrap();
    zip.write_all(payload).unwrap();
    zip.finish().unwrap();
}

fn archive(path: &Path, entries: &[Entry]) {
    write_zip(
        path,
        &serde_json::to_vec(&json!({
            "format": "studybible-userdata", "version": "4", "entries": entries
        }))
        .unwrap(),
    );
}

fn exported(db: &UserData, path: &Path) -> Vec<Entry> {
    db.export_zip(path).unwrap();
    let mut zip = zip::ZipArchive::new(std::fs::File::open(path).unwrap()).unwrap();
    assert_eq!(
        zip.len(),
        1,
        "record ZIP has no metadata or attachment files"
    );
    let mut payload = String::new();
    zip.by_name("userdata.json")
        .unwrap()
        .read_to_string(&mut payload)
        .unwrap();
    let doc: Value = serde_json::from_str(&payload).unwrap();
    assert_eq!(doc["format"], "studybible-userdata");
    assert_eq!(doc["version"], "4");
    let mut entries: Vec<Entry> = serde_json::from_value(doc["entries"].clone()).unwrap();
    entries.sort_by(|a, b| a.id.cmp(&b.id));
    entries
}

fn sorted(mut entries: Vec<Entry>) -> Vec<Entry> {
    entries.sort_by(|a, b| a.id.cmp(&b.id));
    entries
}

// Construct each documented schema independently instead of downgrading a
// current database or relying on UserData to manufacture the expected rows.
fn schema_fixture(path: &Path, version: u8) -> Vec<Entry> {
    let conn = Connection::open(path).unwrap();
    conn.execute_batch(
        "CREATE TABLE meta(key TEXT PRIMARY KEY, value TEXT NOT NULL);
         CREATE TABLE entries(
         id TEXT PRIMARY KEY, module TEXT NOT NULL, kind TEXT NOT NULL,
         book TEXT NOT NULL, chapter INTEGER NOT NULL, verse INTEGER NOT NULL,
         text TEXT NOT NULL DEFAULT '', context TEXT NOT NULL DEFAULT '',
         created INTEGER NOT NULL, updated INTEGER NOT NULL,
         deleted INTEGER NOT NULL DEFAULT 0, device TEXT NOT NULL DEFAULT '',
         rev INTEGER NOT NULL DEFAULT 1);",
    )
    .unwrap();
    if version >= 2 {
        conn.execute_batch(
            "ALTER TABLE entries ADD COLUMN vrs TEXT NOT NULL DEFAULT '';
             ALTER TABLE entries ADD COLUMN module_ver TEXT NOT NULL DEFAULT '';",
        )
        .unwrap();
    }
    if version >= 3 {
        conn.execute_batch(
            "ALTER TABLE entries ADD COLUMN canon_book TEXT NOT NULL DEFAULT '';
             ALTER TABLE entries ADD COLUMN canon_c1 INTEGER NOT NULL DEFAULT 0;
             ALTER TABLE entries ADD COLUMN canon_v1 INTEGER NOT NULL DEFAULT 0;
             ALTER TABLE entries ADD COLUMN canon_c2 INTEGER NOT NULL DEFAULT 0;
             ALTER TABLE entries ADD COLUMN canon_v2 INTEGER NOT NULL DEFAULT 0;",
        )
        .unwrap();
    }
    if version >= 4 {
        conn.execute_batch("ALTER TABLE entries ADD COLUMN frag TEXT NOT NULL DEFAULT '';")
            .unwrap();
    }
    for (key, value) in [
        ("schema", version.to_string()),
        ("device", "fixture-device".into()),
        ("settings", SETTINGS.into()),
        ("last_position", "GEN:1".into()),
    ] {
        conn.execute("INSERT INTO meta VALUES(?1,?2)", params![key, value])
            .unwrap();
    }
    let mut expected = records();
    for e in &mut expected {
        conn.execute(
            "INSERT INTO entries
             (id,module,kind,book,chapter,verse,text,context,created,updated,deleted,device,rev)
             VALUES(?1,?2,?3,?4,?5,?6,?7,?8,?9,?10,?11,?12,?13)",
            params![
                e.id,
                e.module,
                e.kind.as_str(),
                e.book,
                e.chapter,
                e.verse,
                e.text,
                e.context,
                e.created,
                e.updated,
                e.deleted,
                e.device,
                e.rev
            ],
        )
        .unwrap();
        if version >= 2 {
            conn.execute(
                "UPDATE entries SET vrs=?2,module_ver=?3 WHERE id=?1",
                params![e.id, e.vrs, e.module_ver],
            )
            .unwrap();
        } else {
            e.vrs.clear();
            e.module_ver.clear();
        }
        if version >= 3 {
            conn.execute(
                "UPDATE entries SET canon_book=?2,canon_c1=1,canon_v1=1,
                 canon_c2=1,canon_v2=1 WHERE id=?1",
                params![e.id, e.canon_book],
            )
            .unwrap();
        }
        // Documented backfill: schema 2 live org GEN 1:1 -> org GEN 1:1.
        // Schema 1 has no vrs; schema 2 tombstones are not backfilled.
        if version == 1 || (version == 2 && e.deleted != 0) {
            e.canon_book.clear();
            e.canon_ch1 = 0;
            e.canon_v1 = 0;
            e.canon_ch2 = 0;
            e.canon_v2 = 0;
        }
        if version >= 4 {
            conn.execute(
                "UPDATE entries SET frag=?2 WHERE id=?1",
                params![e.id, e.frag],
            )
            .unwrap();
        } else {
            e.frag.clear();
        }
    }
    sorted(expected)
}

fn check_upgrade(version: u8) {
    let dir = tempfile::tempdir().unwrap();
    let path = dir.path().join("userdata.db");
    let expected = schema_fixture(&path, version);
    for _ in 0..2 {
        let db = UserData::open(&path)
            .unwrap_or_else(|e| panic!("documented schema {version} -> 4 open failed: {e}"));
        assert_eq!(db.meta_get("schema").unwrap().as_deref(), Some("4"));
        assert_eq!(
            db.meta_get("device").unwrap().as_deref(),
            Some("fixture-device")
        );
        assert_eq!(db.meta_get("settings").unwrap().as_deref(), Some(SETTINGS));
        assert_eq!(
            db.meta_get("last_position").unwrap().as_deref(),
            Some("GEN:1")
        );
        assert_eq!(exported(&db, &dir.path().join("check.zip")), expected);
        assert_eq!(db.entries(Kind::History, None).unwrap().len(), 1);
        assert_eq!(db.entries(Kind::Note, None).unwrap().len(), 1);
    }
}

#[test]
fn schema_1_upgrade_and_reopen_preserve_records_and_metadata() {
    check_upgrade(1);
}

#[test]
fn schema_2_upgrade_and_reopen_backfill_only_live_canonical_ranges() {
    check_upgrade(2);
}

#[test]
fn schema_3_upgrade_and_reopen_preserve_records_and_metadata() {
    check_upgrade(3);
}

#[test]
fn schema_4_release_1_1_2_baseline_reopens_without_loss() {
    check_upgrade(4);
}

#[test]
fn record_zip_restores_exact_fields_and_tombstones_without_duplicates() {
    let dir = tempfile::tempdir().unwrap();
    let source = dir.path().join("source");
    let target = dir.path().join("fresh");
    std::fs::create_dir(&source).unwrap();
    std::fs::create_dir(&target).unwrap();
    let expected = schema_fixture(&source.join("userdata.db"), 4);
    let db = UserData::open(&source.join("userdata.db")).unwrap();
    let zip = dir.path().join("backup.zip");
    assert_eq!(db.export_zip(&zip).unwrap(), expected.len());
    let restored = UserData::open(&target.join("userdata.db")).unwrap();
    let first = restored.import_zip(&zip).unwrap();
    assert_eq!((first.added, first.updated, first.skipped), (6, 0, 0));
    assert_eq!(
        exported(&restored, &dir.path().join("restored.zip")),
        expected
    );
    let replay = restored.import_zip(&zip).unwrap();
    assert_eq!((replay.added, replay.updated, replay.skipped), (0, 0, 6));
    assert_eq!(
        exported(&restored, &dir.path().join("replay.zip")),
        expected
    );
    // These fields are outside the documented entry ZIP, not verified backups.
    assert_eq!(restored.meta_get("settings").unwrap(), None);
    assert_eq!(restored.meta_get("last_position").unwrap(), None);
}

#[test]
fn legacy_zip_versions_default_only_fields_absent_in_that_schema() {
    let dir = tempfile::tempdir().unwrap();
    for version in 1..=4 {
        let mut expected = entry("legacy", Kind::Note);
        let mut value = serde_json::to_value(&expected).unwrap();
        let object = value.as_object_mut().unwrap();
        if version < 2 {
            object.remove("vrs");
            object.remove("module_ver");
            expected.vrs.clear();
            expected.module_ver.clear();
        }
        if version < 3 {
            for key in [
                "canon_book",
                "canon_ch1",
                "canon_v1",
                "canon_ch2",
                "canon_v2",
            ] {
                object.remove(key);
            }
            expected.canon_book.clear();
            expected.canon_ch1 = 0;
            expected.canon_v1 = 0;
            expected.canon_ch2 = 0;
            expected.canon_v2 = 0;
        }
        if version < 4 {
            object.remove("frag");
            expected.frag.clear();
        }
        let zip = dir.path().join(format!("v{version}.zip"));
        write_zip(
            &zip,
            &serde_json::to_vec(&json!({
                "format": "studybible-userdata", "version": version.to_string(),
                "entries": [value]
            }))
            .unwrap(),
        );
        let db = UserData::open(&dir.path().join(format!("v{version}.db"))).unwrap();
        assert_eq!(db.import_zip(&zip).unwrap().added, 1);
        assert_eq!(exported(&db, &dir.path().join("read.zip")), vec![expected]);
        assert_eq!(db.import_zip(&zip).unwrap().skipped, 1);
    }
}

#[test]
fn attachment_index_and_bytes_are_outside_record_zip_contract() {
    let dir = tempfile::tempdir().unwrap();
    let source = dir.path().join("source");
    let target = dir.path().join("target");
    std::fs::create_dir_all(source.join("attachments")).unwrap();
    std::fs::create_dir(&target).unwrap();
    let note = entry("attached-note", Kind::Note);
    let index = serde_json::to_vec(&json!([{
        "id": "synthetic-audio", "entryId": note.id,
        "name": "fixture.m4a", "mime": "audio/mp4"
    }]))
    .unwrap();
    let bytes = b"synthetic bytes, not a playable recording";
    std::fs::write(source.join("attachments.json"), &index).unwrap();
    std::fs::write(source.join("attachments/synthetic-audio"), bytes).unwrap();
    let seed = dir.path().join("seed.zip");
    archive(&seed, std::slice::from_ref(&note));
    let db = UserData::open(&source.join("userdata.db")).unwrap();
    db.import_zip(&seed).unwrap();
    let backup = dir.path().join("backup.zip");
    db.export_zip(&backup).unwrap();
    let restored = UserData::open(&target.join("userdata.db")).unwrap();
    restored.import_zip(&backup).unwrap();
    assert_eq!(restored.entries(Kind::Note, None).unwrap(), vec![note]);
    assert_eq!(
        std::fs::read(source.join("attachments.json")).unwrap(),
        index
    );
    assert_eq!(
        std::fs::read(source.join("attachments/synthetic-audio")).unwrap(),
        bytes
    );
    assert!(!target.join("attachments.json").exists());
    assert!(!target.join("attachments/synthetic-audio").exists());
    // Adapter-shaped fixture only: no Dart adapter, audio decoding, or transfer
    // is tested. Keeping the note ID does not restore its attachment reference.
}

#[test]
fn corrupt_truncated_and_bad_json_archives_leave_existing_state_unchanged() {
    let dir = tempfile::tempdir().unwrap();
    let db = UserData::open(&dir.path().join("userdata.db")).unwrap();
    db.meta_set("settings", SETTINGS).unwrap();
    let expected = records();
    let seed = dir.path().join("seed.zip");
    archive(&seed, &expected);
    db.import_zip(&seed).unwrap();
    let full = std::fs::read(&seed).unwrap();
    let invalid = [b"not a ZIP".to_vec(), full[..full.len() / 2].to_vec()];
    for (n, bytes) in invalid.iter().enumerate() {
        let path = dir.path().join(format!("corrupt-{n}.zip"));
        std::fs::write(&path, bytes).unwrap();
        let error = db.import_zip(&path).unwrap_err();
        assert!(!error.to_string().is_empty());
        assert_eq!(
            exported(&db, &dir.path().join("after.zip")),
            sorted(expected.clone())
        );
        assert_eq!(db.meta_get("settings").unwrap().as_deref(), Some(SETTINGS));
    }
    let bad_json = dir.path().join("bad-json.zip");
    write_zip(&bad_json, b"{incomplete");
    assert!(matches!(
        db.import_zip(&bad_json),
        Err(UserError::BadFormat(_))
    ));
    assert_eq!(
        exported(&db, &dir.path().join("after.zip")),
        sorted(expected)
    );
}

#[test]
fn invalid_later_entry_must_not_partially_apply_restore() {
    // P2 safe-restore acceptance gate. Current import writes before validating
    // every entry; retain this assertion to expose partial mutation on error.
    let dir = tempfile::tempdir().unwrap();
    let path = dir.path().join("userdata.db");
    let db = UserData::open(&path).unwrap();
    db.meta_set("settings", SETTINGS).unwrap();
    let original = entry("existing", Kind::Note);
    let seed = dir.path().join("seed.zip");
    archive(&seed, std::slice::from_ref(&original));
    db.import_zip(&seed).unwrap();
    let mut changed = original.clone();
    changed.text = "must not commit".into();
    changed.updated = 300;
    let bad = dir.path().join("invalid-entry.zip");
    write_zip(
        &bad,
        &serde_json::to_vec(&json!({
            "format": "studybible-userdata", "version": "4",
            "entries": [changed, entry("must-not-add", Kind::Note), {"id":"invalid"}]
        }))
        .unwrap(),
    );
    assert!(matches!(db.import_zip(&bad), Err(UserError::BadFormat(_))));
    drop(db);
    let reopened = UserData::open(&path).unwrap();
    assert_eq!(
        reopened.meta_get("settings").unwrap().as_deref(),
        Some(SETTINGS)
    );
    assert_eq!(
        exported(&reopened, &dir.path().join("after.zip")),
        vec![original],
        "failed restore must neither commit earlier edits nor add earlier entries"
    );
}

#[test]
fn documented_newer_timestamp_wins_for_edits_and_tombstones() {
    let dir = tempfile::tempdir().unwrap();
    let db = UserData::open(&dir.path().join("userdata.db")).unwrap();
    let zip = dir.path().join("exchange.zip");
    let mut state = entry("same-id", Kind::Note);
    archive(&zip, std::slice::from_ref(&state));
    assert_eq!(db.import_zip(&zip).unwrap().added, 1);
    state.updated = 300;
    state.deleted = 300;
    archive(&zip, std::slice::from_ref(&state));
    assert_eq!(db.import_zip(&zip).unwrap().updated, 1);
    assert!(db.entries(Kind::Note, None).unwrap().is_empty());
    let mut stale_edit = state.clone();
    stale_edit.updated = 250;
    stale_edit.deleted = 0;
    stale_edit.rev = 999; // Revision/device are not causal versions in v1.
    stale_edit.device = "other-device".into();
    archive(&zip, &[stale_edit]);
    assert_eq!(db.import_zip(&zip).unwrap().skipped, 1);
    assert_eq!(
        exported(&db, &dir.path().join("state.zip")),
        vec![state.clone()]
    );
    state.updated = 400;
    state.deleted = 0;
    state.text = "newer edit revives under documented v1 rule".into();
    archive(&zip, std::slice::from_ref(&state));
    assert_eq!(db.import_zip(&zip).unwrap().updated, 1);
    assert_eq!(db.entries(Kind::Note, None).unwrap(), vec![state.clone()]);
    let mut tied = state.clone();
    tied.text = "equal timestamp alternative".into();
    tied.device = "other-device".into();
    archive(&zip, &[tied]);
    assert_eq!(db.import_zip(&zip).unwrap().skipped, 1);
    assert_eq!(db.entries(Kind::Note, None).unwrap(), vec![state]);
    // Equal timestamps retain the local row; this is not proof of multi-device
    // convergence, clock-skew safety, or conflict preservation (deferred sync).
}
