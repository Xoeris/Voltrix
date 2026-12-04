fn main() {
    let pw = pkg_config::Config::new()
        .atleast_version("0.3")
        .probe("libpipewire-0.3")
        .expect("libpipewire-0.3 development files are required");

    let mut build = cc::Build::new();
    build.file("src/pw_stream.c");
    for inc in &pw.include_paths {
        build.include(inc);
    }
    build.flag_if_supported("-Wno-unused-parameter");
    build.compile("serpher_pw");

    println!("cargo:rerun-if-changed=src/pw_stream.c");
}
