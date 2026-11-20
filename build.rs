#[cfg(windows)]
fn main() {
    use std::{env, path::PathBuf};

    println!("cargo:rerun-if-changed=assets/windows/televault.ico");
    println!("cargo:rerun-if-changed=assets/windows/televault.rc");

    let target = env::var("TARGET").expect("Cargo target");
    if !target.ends_with("-windows-msvc") {
        return;
    }
    let resources =
        PathBuf::from(env::var_os("CARGO_MANIFEST_DIR").expect("Cargo package directory"))
            .join("assets/windows");
    let compiled = PathBuf::from(env::var_os("OUT_DIR").expect("Cargo output directory"))
        .join("televault.res");
    let compiler = cc::windows_registry::find_tool(&target, "rc.exe")
        .expect("The Windows SDK resource compiler is required");
    let status = compiler
        .to_command()
        .current_dir(resources)
        .args(["/nologo", "/fo"])
        .arg(&compiled)
        .arg("televault.rc")
        .status()
        .expect("Run the Windows SDK resource compiler");
    assert!(status.success(), "Windows icon resource compilation failed");
    println!("cargo:rustc-link-arg={}", compiled.display());
}

#[cfg(not(windows))]
fn main() {}
