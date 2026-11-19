//! Сборка модулей из настоящих источников и проверка результата.
//! Пропускается с пометкой SKIPPED, если каталога данных нет.

use std::path::{Path, PathBuf};
use std::process::Command;

fn data_root() -> Option<PathBuf> {
    let root = std::env::var("STUDYBIBLE_DATA")
        .map(PathBuf::from)
        .unwrap_or_else(|_| Path::new(env!("CARGO_MANIFEST_DIR")).join("../../StudyBible-data"));
    root.join("sources/russyn").is_dir().then_some(root)
}

/// Builds only russyn: the full defs list takes minutes in a debug build.
fn build_russyn(data: &Path, out: &Path) {
    let all = Path::new(env!("CARGO_MANIFEST_DIR")).join("../../data/modules.json");
    let mut j: serde_json::Value =
        serde_json::from_str(&std::fs::read_to_string(all).unwrap()).unwrap();
    j["modules"]
        .as_array_mut()
        .unwrap()
        .retain(|m| m["id"] == "russyn");
    let defs = out.join("defs.json");
    std::fs::write(&defs, j.to_string()).unwrap();
    let status = Command::new(env!("CARGO_BIN_EXE_studybible"))
        .args([
            "module",
            "build",
            "--defs",
            defs.to_str().expect("путь"),
            "--data",
            data.to_str().expect("путь"),
            "--out",
            out.to_str().expect("путь"),
        ])
        .status()
        .expect("запуск studybible");
    assert!(status.success(), "module build завершился с ошибкой");
    // Build выдаёт .sbz; тесты ниже работают с .sb — распаковать все.
    for e in std::fs::read_dir(out).unwrap().flatten() {
        let p = e.path();
        if p.extension().and_then(|x| x.to_str()) == Some("sbz") {
            let raw =
                studybible_store::sbz::unpack(&std::fs::read(&p).unwrap()).expect("распаковка sbz");
            std::fs::write(p.with_extension("sb"), raw).unwrap();
        }
    }
}

#[test]
fn cli_read_and_search() {
    let Some(data) = data_root() else {
        eprintln!("SKIPPED: нет каталога данных");
        return;
    };
    let dir = tempfile::tempdir().unwrap();
    build_russyn(&data, dir.path());
    let syn = dir.path().join("russyn.sb");

    // Чтение диапазона с русским именем книги.
    let out = Command::new(env!("CARGO_BIN_EXE_studybible"))
        .args(["read", syn.to_str().unwrap(), "Быт 1:1-3"])
        .output()
        .unwrap();
    assert!(out.status.success());
    let text = String::from_utf8_lossy(&out.stdout);
    assert!(text.contains("Бытие 1"));
    assert!(text.contains("1.  В начале сотворил Бог"));
    assert!(text.contains("3. И сказал Бог: да будет свет. И стал свет."));
    assert!(
        !text.contains("4. И увидел"),
        "стих 4 за пределами диапазона"
    );

    // Поиск: ё = е, регистр безразличен.
    let idx = dir.path().join("syn.idx");
    let out = Command::new(env!("CARGO_BIN_EXE_studybible"))
        .args([
            "search",
            syn.to_str().unwrap(),
            "ИЕГОВА",
            "--cache",
            idx.to_str().unwrap(),
        ])
        .output()
        .unwrap();
    assert!(out.status.success());
    let hits = String::from_utf8_lossy(&out.stdout);
    assert!(hits.contains("Быт 22:14"));
    assert!(hits.contains("Суд 6:24"));

    // Поиск по нескольким словам — пересечение.
    let out = Command::new(env!("CARGO_BIN_EXE_studybible"))
        .args([
            "search",
            syn.to_str().unwrap(),
            "пастырь мой",
            "--cache",
            idx.to_str().unwrap(),
            "--limit",
            "3",
        ])
        .output()
        .unwrap();
    assert!(out.status.success());
    let hits = String::from_utf8_lossy(&out.stdout);
    assert!(hits.contains("Пс 22:1"));

    // Кэш переиспользуется, а не перестраивается.
    let mtime1 = std::fs::metadata(&idx).unwrap().modified().unwrap();
    let out = Command::new(env!("CARGO_BIN_EXE_studybible"))
        .args([
            "search",
            syn.to_str().unwrap(),
            "свет",
            "--cache",
            idx.to_str().unwrap(),
        ])
        .output()
        .unwrap();
    assert!(out.status.success());
    let mtime2 = std::fs::metadata(&idx).unwrap().modified().unwrap();
    assert_eq!(mtime1, mtime2, "индекс не должен перестраиваться");
}
