use std::env;
use std::path::PathBuf;
use std::process::Command;

fn main() {
    println!("cargo:rerun-if-changed=src/jni_bridge.c");
    let out_dir = PathBuf::from(env::var("OUT_DIR").unwrap());
    let obj = out_dir.join("jni_bridge.o");
    let lib = out_dir.join("libjni_bridge.a");

    let jni_inc = env::var("JAVA_HOME")
        .map(|h| PathBuf::from(h).join("include"))
        .unwrap_or_else(|_| PathBuf::from("/usr/lib/jvm/default/include"));
    let jni_linux_inc = jni_inc.join("linux");

    let status = Command::new("cc")
        .args(["-O2", "-fPIC", "-c", "src/jni_bridge.c", "-o"])
        .arg(&obj)
        .arg(format!("-I{}", jni_inc.display()))
        .arg(format!("-I{}", jni_linux_inc.display()))
        .status()
        .expect("failed to invoke cc for jni_bridge.c");
    assert!(status.success(), "cc failed compiling jni_bridge.c");

    let ar_status = Command::new("ar")
        .args(["rcs"])
        .arg(&lib)
        .arg(&obj)
        .status()
        .expect("failed to invoke ar");
    assert!(ar_status.success(), "ar failed creating libjni_bridge.a");

    println!("cargo:rustc-link-search=native={}", out_dir.display());
    println!("cargo:rustc-link-lib=static:+whole-archive=jni_bridge");
    println!("cargo:rustc-cdylib-link-arg=-Wl,--export-dynamic-symbol=Java_*");
}
