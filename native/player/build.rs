use std::{env, fs, path::PathBuf};
fn main() {
    let out = PathBuf::from(env::var_os("OUT_DIR").unwrap());
    // Extract the exact same JS that ships in the WPF reference release.
    for (file, script) in [
        ("SoundCloudLikes", "LikeControl"),
        ("Widget", "Template"),
        ("Library", "ReadList"),
        ("Library", "ScrollDown"),
        ("GeniusLyrics", "Cards"),
        ("GeniusLyrics", "Lines"),
    ] {
        let path = format!("../../src/{file}.cs");
        println!("cargo:rerun-if-changed={path}");
        let source = fs::read_to_string(path).unwrap();
        let marker = format!("const string {script}");
        let js = source
            .split_once(&marker)
            .unwrap()
            .1
            .split("\"\"\"")
            .nth(1)
            .unwrap()
            .trim();
        fs::write(out.join(format!("{script}.js")), js).unwrap();
    }
    println!("cargo:rerun-if-changed=../../src/Loop.ico");
    let mut res = winresource::WindowsResource::new();
    if let Ok(dir) = env::var("VPADLU_LLVM") {
        res.set_windres_path(&format!("{dir}/llvm-windres.exe"));
        res.set_ar_path(&format!("{dir}/llvm-ar.exe"));
    }
    res.set_icon("../../src/Loop.ico")
        .set("ProductName", "Впадлу")
        .compile()
        .unwrap();
}
