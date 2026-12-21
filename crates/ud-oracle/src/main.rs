use std::path::Path;

use studybible_store::UserData;

fn main() {
    let args: Vec<String> = std::env::args().collect();
    if args.len() != 3 {
        eprintln!("usage: ud-oracle <userdata.db> <export.zip>");
        std::process::exit(2);
    }
    let db = UserData::open(Path::new(&args[1])).expect("open");
    let n = db.export_zip(Path::new(&args[2])).expect("export");
    println!(
        "schema={:?} device={:?} entries={}",
        db.meta_get("schema").expect("schema"),
        db.meta_get("device").expect("device"),
        n
    );
}
