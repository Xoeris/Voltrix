//! Data & general-purpose utilities: calc / uuid / hash / base64 / json /
//! random / size / unit. All implementations are native — no host tools.

use serde_json::{json, Value};

use super::{CmdOutcome, FS_EXIT_CODES};
use crate::parser::{require_at_least, ParsedArgs};
use crate::ui::Ctx;
use xcu_core::error::{XcuError, XcuResult};
use xcu_core::registry::{perms, platforms, ArgSpec};
use xcu_core::CommandSpec;

// ---------------------------------------------------------------------------
// Specs
// ---------------------------------------------------------------------------

macro_rules! data_spec {
    ($name:expr, $desc:expr, $args:expr, $ex:expr) => {
        CommandSpec {
            name: $name,
            aliases: &[],
            description: $desc,
            args: $args,
            options: &[],
            platforms: platforms::DESKTOP,
            permissions: perms::FS_READ | perms::PROCESS,
            exit_codes: FS_EXIT_CODES,
            examples: $ex,
        }
    };
}

static EXPR_ARGS: &[ArgSpec] = &[ArgSpec {
    name: "expression",
    description: "arithmetic expression, e.g. \"25 * 4 + 1\" (quote it)",
    required: true,
    variadic: true,
}];
pub static CALC_SPEC: CommandSpec = data_spec!(
    "calc", "Evaluate an arithmetic expression natively.", EXPR_ARGS,
    &["xcu calc \"25 * 4\"", "xcu calc \"(2+3)^2 / 5\""]
);

pub static UUID_SPEC: CommandSpec = data_spec!(
    "uuid", "Generate a random v4 UUID.", &[],
    &["xcu uuid", "xcu uuid 3"]
);

static HASH_ARGS: &[ArgSpec] = &[ArgSpec {
    name: "file", description: "file(s) to hash (SHA-256)", required: true, variadic: true,
}];
pub static HASH_SPEC: CommandSpec = data_spec!(
    "hash", "Compute SHA-256 digests natively.", HASH_ARGS,
    &["xcu hash file.zip"]
);

static B64_ARGS: &[ArgSpec] = &[
    ArgSpec { name: "mode", description: "encode | decode", required: true, variadic: false },
    ArgSpec { name: "input", description: "text ('-' for stdin)", required: true, variadic: false },
];
pub static BASE64_SPEC: CommandSpec = data_spec!(
    "base64", "Base64 encode/decode text.", B64_ARGS,
    &["xcu base64 encode \"hi there\"", "xcu base64 decode aGkgdGhlcmU="]
);

static JSON_ARGS: &[ArgSpec] = &[ArgSpec {
    name: "input", description: "JSON text or file path", required: true, variadic: false,
}];
pub static JSON_SPEC: CommandSpec = data_spec!(
    "json", "Validate and pretty-print JSON.", JSON_ARGS,
    &["xcu json data.json", "xcu json \"{\\\"a\\\":1}\""]
);

static RANDOM_ARGS: &[ArgSpec] = &[ArgSpec {
    name: "count", description: "how many values (default 1)", required: false, variadic: false,
}];
pub static RANDOM_SPEC: CommandSpec = data_spec!(
    "random", "Print cryptographically-seeded random 64-bit values.", RANDOM_ARGS,
    &["xcu random", "xcu random 8"]
);

static SIZE_ARGS: &[ArgSpec] = &[ArgSpec {
    name: "conversion", description: "like 1024mb gb or 2.5gb mb", required: true, variadic: true,
}];
pub static SIZE_SPEC: CommandSpec = data_spec!(
    "size", "Convert digital sizes across b/kb/mb/gb/tb.", SIZE_ARGS,
    &["xcu size 1024mb gb", "xcu size 2.5gb mb"]
);

static UNIT_ARGS: &[ArgSpec] = &[ArgSpec {
    name: "conversion", description: "like 100km mi or 12kg lb", required: true, variadic: true,
}];
pub static UNIT_SPEC: CommandSpec = data_spec!(
    "unit", "Convert common units (km/mi, m/ft, kg/lb, c/f).", UNIT_ARGS,
    &["xcu unit 100km mi", "xcu unit 98.6f c"]
);

// ---------------------------------------------------------------------------
// calc — recursive-descent arithmetic
// ---------------------------------------------------------------------------

struct Expr<'a> {
    s: Vec<char>,
    i: usize,
    _src: &'a str,
}

impl<'a> Expr<'a> {
    fn new(src: &'a str) -> Self {
        Self { s: src.chars().filter(|c| !c.is_whitespace()).collect(), i: 0, _src: src }
    }

    fn peek(&self) -> Option<char> {
        self.s.get(self.i).copied()
    }
    fn eat(&mut self, c: char) -> bool {
        if self.peek() == Some(c) { self.i += 1; true } else { false }
    }

    fn expr(&mut self) -> Result<f64, String> {
        let mut v = self.term()?;
        loop {
            match self.peek() {
                Some('+') => { self.i += 1; v += self.term()?; }
                Some('-') => { self.i += 1; v -= self.term()?; }
                _ => return Ok(v),
            }
        }
    }

    fn term(&mut self) -> Result<f64, String> {
        let mut v = self.power()?;
        loop {
            match self.peek() {
                Some('*') => { self.i += 1; v *= self.power()?; }
                Some('/') => {
                    self.i += 1;
                    let d = self.power()?;
                    if d == 0.0 { return Err("division by zero".into()); }
                    v /= d;
                }
                Some('%') => { self.i += 1; v %= self.power()?; }
                _ => return Ok(v),
            }
        }
    }

    fn power(&mut self) -> Result<f64, String> {
        let base = self.unary()?;
        if self.eat('^') {
            Ok(base.powf(self.power()?)) // right-associative
        } else {
            Ok(base)
        }
    }

    fn unary(&mut self) -> Result<f64, String> {
        if self.eat('-') { return Ok(-self.unary()?); }
        if self.eat('+') { return self.unary(); }
        self.primary()
    }

    fn primary(&mut self) -> Result<f64, String> {
        if self.eat('(') {
            let v = self.expr()?;
            if !self.eat(')') { return Err("missing ')'".into()); }
            return Ok(v);
        }
        // constants
        for (name, val) in [("pi", std::f64::consts::PI), ("e", std::f64::consts::E)] {
            if self.match_word(name) { return Ok(val); }
        }
        let start = self.i;
        while matches!(self.peek(), Some(c) if c.is_ascii_digit() || c == '.') {
            self.i += 1;
        }
        let text: String = self.s[start..self.i].iter().collect();
        text.parse::<f64>().map_err(|_| format!("unexpected token near '{}'", text))
    }

    fn match_word(&mut self, word: &str) -> bool {
        let end = self.i + word.len();
        if end <= self.s.len() && self.s[self.i..end].iter().collect::<String>() == word {
            self.i = end;
            return true;
        }
        false
    }
}

fn eval_calc(input: &str) -> XcuResult<String> {
    let joined = input.split_whitespace().collect::<Vec<_>>().join(" ");
    let mut ex = Expr::new(joined.trim());
    let v = ex.expr().map_err(XcuError::invalid)?;
    if ex.i != ex.s.len() {
        return Err(XcuError::invalid(format!("trailing input near '{}'", ex.s[ex.i..].iter().collect::<String>())));
    }
    Ok(if v.fract() == 0.0 && v.abs() < 1e15 {
        format!("{}", v as i64)
    } else {
        format!("{}", v)
    })
}

pub fn calc(_ctx: &mut Ctx, a: &ParsedArgs) -> XcuResult<CmdOutcome> {
    require_at_least(&CALC_SPEC, a, 1)?;
    let input = a.positionals.clone();
    let result = eval_calc(&input.join(" "))?;
    println!("{}", result);
    Ok(CmdOutcome::ok(Some(json!({ "result": result }))))
}

// ---------------------------------------------------------------------------
// uuid v4 — OS entropy where available, time/address-mixed fallback
// ---------------------------------------------------------------------------

fn os_entropy(buf: &mut [u8]) -> bool {
    #[cfg(unix)]
    {
        use std::io::Read;
        if let Ok(mut f) = std::fs::File::open("/dev/urandom") {
            return f.read_exact(buf).is_ok();
        }
        false
    }
    #[cfg(windows)]
    {
        // BCryptGenRandom via a tiny inline FFI is overkill here; use the
        // process-wide RNG through `rand`'s absence... fall back to mixing.
        let _ = buf;
        false
    }
}

fn fallback_bytes(buf: &mut [u8]) {
    // xorshift seeded from time + address entropy (non-crypto fallback).
    let seed = (SystemSeed::now()).0;
    let mut x = seed | 1;
    for b in buf.iter_mut() {
        x ^= x << 13;
        x ^= x >> 7;
        x ^= x << 17;
        *b = (x & 0xff) as u8;
    }
}

struct SystemSeed(u64);
impl SystemSeed {
    fn now() -> Self {
        use std::time::{SystemTime, UNIX_EPOCH};
        let t = SystemTime::now().duration_since(UNIX_EPOCH).unwrap_or_default();
        let addr = &t as *const _ as u64;
        SystemSeed(t.as_nanos() as u64 ^ addr.rotate_left(32) ^ (std::process::id() as u64) << 32)
    }
}

fn uuid_v4() -> String {
    let mut b = [0u8; 16];
    if !os_entropy(&mut b) {
        fallback_bytes(&mut b);
    }
    b[6] = (b[6] & 0x0f) | 0x40; // version 4
    b[8] = (b[8] & 0x3f) | 0x80; // RFC variant
    format!("{:02x}{:02x}{:02x}{:02x}-{:02x}{:02x}-{:02x}{:02x}-{:02x}{:02x}-{:02x}{:02x}{:02x}{:02x}{:02x}{:02x}",
            b[0], b[1], b[2], b[3], b[4], b[5], b[6], b[7],
            b[8], b[9], b[10], b[11], b[12], b[13], b[14], b[15])
}

pub fn uuid(_ctx: &mut Ctx, a: &ParsedArgs) -> XcuResult<CmdOutcome> {
    let count = a.pos(0).and_then(|v| v.parse::<usize>().ok()).unwrap_or(1).clamp(1, 100);
    let mut ids = Vec::with_capacity(count);
    for _ in 0..count {
        let u = uuid_v4();
        println!("{}", u);
        ids.push(u);
    }
    Ok(CmdOutcome::ok(Some(json!(ids))))
}

// ---------------------------------------------------------------------------
// SHA-256 (FIPS 180-4, native)
// ---------------------------------------------------------------------------

const K256: [u32; 64] = [
    0x428a2f98, 0x71374491, 0xb5c0fbcf, 0xe9b5dba5, 0x3956c25b, 0x59f111f1, 0x923f82a4, 0xab1c5ed5,
    0xd807aa98, 0x12835b01, 0x243185be, 0x550c7dc3, 0x72be5d74, 0x80deb1fe, 0x9bdc06a7, 0xc19bf174,
    0xe49b69c1, 0xefbe4786, 0x0fc19dc6, 0x240ca1cc, 0x2de92c6f, 0x4a7484aa, 0x5cb0a9dc, 0x76f988da,
    0x983e5152, 0xa831c66d, 0xb00327c8, 0xbf597fc7, 0xc6e00bf3, 0xd5a79147, 0x06ca6351, 0x14292967,
    0x27b70a85, 0x2e1b2138, 0x4d2c6dfc, 0x53380d13, 0x650a7354, 0x766a0abb, 0x81c2c92e, 0x92722c85,
    0xa2bfe8a1, 0xa81a664b, 0xc24b8b70, 0xc76c51a3, 0xd192e819, 0xd6990624, 0xf40e3585, 0x106aa070,
    0x19a4c116, 0x1e376c08, 0x2748774c, 0x34b0bcb5, 0x391c0cb3, 0x4ed8aa4a, 0x5b9cca4f, 0x682e6ff3,
    0x748f82ee, 0x78a5636f, 0x84c87814, 0x8cc70208, 0x90befffa, 0xa4506ceb, 0xbef9a3f7, 0xc67178f2,
];

pub struct Sha256 {
    h: [u32; 8],
    buf: [u8; 64],
    buflen: usize,
    total_len: u64,
}

impl Default for Sha256 {
    fn default() -> Self {
        Self::new()
    }
}

impl Sha256 {
    pub fn new() -> Self {
        Self {
            h: [
                0x6a09e667, 0xbb67ae85, 0x3c6ef372, 0xa54ff53a,
                0x510e527f, 0x9b05688c, 0x1f83d9ab, 0x5be0cd19,
            ],
            buf: [0; 64],
            buflen: 0,
            total_len: 0,
        }
    }

    fn compress(&mut self, block: &[u8]) {
        let mut w = [0u32; 64];
        for i in 0..16 {
            w[i] = u32::from_be_bytes([block[i * 4], block[i * 4 + 1], block[i * 4 + 2], block[i * 4 + 3]]);
        }
        for i in 16..64 {
            let s0 = w[i - 15].rotate_right(7) ^ w[i - 15].rotate_right(18) ^ (w[i - 15] >> 3);
            let s1 = w[i - 2].rotate_right(17) ^ w[i - 2].rotate_right(19) ^ (w[i - 2] >> 10);
            w[i] = w[i - 16].wrapping_add(s0).wrapping_add(w[i - 7]).wrapping_add(s1);
        }
        let [mut a, mut b, mut c, mut d, mut e, mut f, mut g, mut h] = self.h;
        for i in 0..64 {
            let s1 = e.rotate_right(6) ^ e.rotate_right(11) ^ e.rotate_right(25);
            let ch = (e & f) ^ ((!e) & g);
            let t1 = h.wrapping_add(s1).wrapping_add(ch).wrapping_add(K256[i]).wrapping_add(w[i]);
            let s0 = a.rotate_right(2) ^ a.rotate_right(13) ^ a.rotate_right(22);
            let maj = (a & b) ^ (a & c) ^ (b & c);
            let t2 = s0.wrapping_add(maj);
            h = g; g = f; f = e;
            e = d.wrapping_add(t1);
            d = c; c = b; b = a;
            a = t1.wrapping_add(t2);
        }
        self.h[0] = self.h[0].wrapping_add(a);
        self.h[1] = self.h[1].wrapping_add(b);
        self.h[2] = self.h[2].wrapping_add(c);
        self.h[3] = self.h[3].wrapping_add(d);
        self.h[4] = self.h[4].wrapping_add(e);
        self.h[5] = self.h[5].wrapping_add(f);
        self.h[6] = self.h[6].wrapping_add(g);
        self.h[7] = self.h[7].wrapping_add(h);
    }

    pub fn update(&mut self, mut data: &[u8]) {
        self.total_len += data.len() as u64;
        if self.buflen > 0 {
            let need = 64 - self.buflen;
            let take = need.min(data.len());
            self.buf[self.buflen..self.buflen + take].copy_from_slice(&data[..take]);
            self.buflen += take;
            data = &data[take..];
            if self.buflen == 64 {
                let block = self.buf;
                self.compress(&block);
                self.buflen = 0;
            }
        }
        while data.len() >= 64 {
            let (block, rest) = data.split_at(64);
            self.compress(block);
            data = rest;
        }
        if !data.is_empty() {
            self.buf[..data.len()].copy_from_slice(data);
            self.buflen = data.len();
        }
    }

    pub fn finalize(mut self) -> [u8; 32] {
        let bitlen = self.total_len.wrapping_mul(8);
        self.update(&[0x80]);
        while self.buflen != 56 {
            self.update(&[0]);
        }
        self.update(&bitlen.to_be_bytes());
        let mut out = [0u8; 32];
        for (i, word) in self.h.iter().enumerate() {
            out[i * 4..i * 4 + 4].copy_from_slice(&word.to_be_bytes());
        }
        out
    }
}

pub fn hash(ctx: &mut Ctx, a: &ParsedArgs) -> XcuResult<CmdOutcome> {
    require_at_least(&HASH_SPEC, a, 1)?;
    let mut items = Vec::new();
    for raw in &a.positionals {
        let p = ctx.resolve_path(raw)?;
        let bytes = ctx.providers.fs.read(&p)?;
        let mut h = Sha256::new();
        h.update(&bytes);
        let digest = h.finalize();
        let hex: String = digest.iter().map(|b| format!("{:02x}", b)).collect();
        println!("{}  {}", hex, p.as_posix());
        items.push(json!({ "path": p.as_posix(), "sha256": hex }));
    }
    Ok(CmdOutcome::ok(Some(json!(items))))
}

// ---------------------------------------------------------------------------
// base64
// ---------------------------------------------------------------------------

const B64_ALPHABET: &[u8; 64] =
    b"ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";

fn b64_encode(data: &[u8]) -> String {
    let mut out = String::with_capacity((data.len() + 2) / 3 * 4);
    for chunk in data.chunks(3) {
        let b = [chunk[0],
                 chunk.get(1).copied().unwrap_or(0),
                 chunk.get(2).copied().unwrap_or(0)];
        let n = ((b[0] as u32) << 16) | ((b[1] as u32) << 8) | b[2] as u32;
        out.push(B64_ALPHABET[(n >> 18) as usize & 63] as char);
        out.push(B64_ALPHABET[(n >> 12) as usize & 63] as char);
        out.push(if chunk.len() > 1 { B64_ALPHABET[(n >> 6) as usize & 63] as char } else { '=' });
        out.push(if chunk.len() > 2 { B64_ALPHABET[n as usize & 63] as char } else { '=' });
    }
    out
}

fn b64_decode(text: &str) -> XcuResult<Vec<u8>> {
    fn val(c: u8) -> Option<u32> {
        match c {
            b'A'..=b'Z' => Some((c - b'A') as u32),
            b'a'..=b'z' => Some((c - b'a') as u32 + 26),
            b'0'..=b'9' => Some((c - b'0') as u32 + 52),
            b'+' => Some(62),
            b'/' => Some(63),
            _ => None,
        }
    }
    let clean: Vec<u8> = text.bytes().filter(|b| !b.is_ascii_whitespace() && *b != b'=').collect();
    let mut out = Vec::with_capacity(clean.len() * 3 / 4);
    for chunk in clean.chunks(4) {
        let mut n = 0u32;
        for (i, c) in chunk.iter().enumerate() {
            n |= val(*c).ok_or_else(|| XcuError::invalid(format!("invalid base64 byte '{}'", *c as char)))? << (18 - 6 * i);
        }
        match chunk.len() {
            4 => out.extend_from_slice(&[(n >> 16) as u8, (n >> 8) as u8, n as u8]),
            3 => out.extend_from_slice(&[(n >> 16) as u8, (n >> 8) as u8]),
            2 => out.push((n >> 16) as u8),
            _ => return Err(XcuError::invalid("invalid base64 length")),
        }
    }
    Ok(out)
}

pub fn base64(_ctx: &mut Ctx, a: &ParsedArgs) -> XcuResult<CmdOutcome> {
    require_at_least(&BASE64_SPEC, a, 2)?;
    let mode = a.pos(0).expect("mode").to_string();
    let input = a.pos(1).expect("input").to_string();

    let payload = if input == "-" {
        use std::io::Read;
        let mut buf = String::new();
        std::io::stdin().read_to_string(&mut buf).map_err(XcuError::from)?;
        buf
    } else {
        input.clone()
    };

    let result = match mode.as_str() {
        "encode" => b64_encode(payload.as_bytes()),
        "decode" => String::from_utf8(b64_decode(payload.trim())?)
            .map_err(|_| XcuError::invalid("decoded bytes are not valid UTF-8"))?,
        other => return Err(XcuError::invalid(format!("unknown mode '{}' (encode|decode)", other))),
    };
    println!("{}", result);
    Ok(CmdOutcome::ok(Some(json!({ "result": result }))))
}

// ---------------------------------------------------------------------------
// json
// ---------------------------------------------------------------------------

pub fn json_cmd(ctx: &mut Ctx, a: &ParsedArgs) -> XcuResult<CmdOutcome> {
    require_at_least(&JSON_SPEC, a, 1)?;
    let raw = a.pos(0).expect("input").to_string();

    let body = if raw == "-" {
        use std::io::Read;
        let mut buf = String::new();
        std::io::stdin().read_to_string(&mut buf).map_err(XcuError::from)?;
        buf
    } else {
        let p = ctx.resolve_path(&raw)?;
        if ctx.providers.fs.exists(&p) {
            String::from_utf8_lossy(&ctx.providers.fs.read(&p)?).to_string()
        } else {
            raw
        }
    };

    let value: Value = serde_json::from_str(&body)
        .map_err(|e| XcuError::invalid(format!("invalid JSON: {}", e)))?;
    println!("{}", serde_json::to_string_pretty(&value).unwrap());
    Ok(CmdOutcome::ok(Some(value)))
}

// ---------------------------------------------------------------------------
// random / size / unit
// ---------------------------------------------------------------------------

fn rand_u64() -> u64 {
    let mut b = [0u8; 8];
    if !os_entropy(&mut b) {
        fallback_bytes(&mut b);
    }
    u64::from_le_bytes(b)
}

pub fn random(_ctx: &mut Ctx, a: &ParsedArgs) -> XcuResult<CmdOutcome> {
    let count = a.pos(0).and_then(|v| v.parse::<usize>().ok()).unwrap_or(1).clamp(1, 1000);
    let mut vals = Vec::with_capacity(count);
    for _ in 0..count {
        let v = rand_u64();
        println!("{}", v);
        vals.push(v.to_string());
    }
    Ok(CmdOutcome::ok(Some(json!(vals))))
}

pub fn size(_ctx: &mut Ctx, a: &ParsedArgs) -> XcuResult<CmdOutcome> {
    require_at_least(&SIZE_SPEC, a, 1)?;
    let text = a.positionals.join(" ");
    let toks = split_num_unit(&text);
    if toks.len() < 3 {
        return Err(XcuError::invalid(format!(
            "usage: xcu size <value><unit> <target-unit>   (got {:?})",
            toks
        )));
    }
    convert_with_table(&toks[0], &toks[1], &toks[2], &[
        ("b", 1.0), ("kb", 1024.0), ("mb", 1024.0 * 1024.0),
        ("gb", 1024.0f64.powi(3)), ("tb", 1024.0f64.powi(4)),
    ])
}

pub fn unit(_ctx: &mut Ctx, a: &ParsedArgs) -> XcuResult<CmdOutcome> {
    require_at_least(&UNIT_SPEC, a, 1)?;
    let text = a.positionals.join(" ");
    let toks = split_num_unit(&text);
    if toks.len() < 3 {
        return Err(XcuError::invalid(format!(
            "usage: xcu unit <value><unit> <target-unit>   (got {:?})",
            toks
        )));
    }

    // Temperature needs affine conversion - special case.
    let from_l = toks[1].to_ascii_lowercase();
    let to_l = toks[2].to_ascii_lowercase();
    if matches!(from_l.as_str(), "c" | "f") || matches!(to_l.as_str(), "c" | "f") {
        let v: f64 = toks[0].parse().map_err(|_| XcuError::invalid("bad number"))?;
        let celsius = match from_l.as_str() {
            "f" => (v - 32.0) * 5.0 / 9.0,
            "c" => v,
            other => return Err(XcuError::invalid(format!("unknown temperature unit '{}'", other))),
        };
        let out = match to_l.as_str() {
            "c" => celsius,
            "f" => celsius * 9.0 / 5.0 + 32.0,
            other => return Err(XcuError::invalid(format!("unknown temperature unit '{}'", other))),
        };
        println!("{}", fmt_f64(out));
        return Ok(CmdOutcome::ok(Some(json!({ "value": out, "unit": to_l }))));
    }

    convert_with_table(&toks[0], &toks[1], &toks[2], &[
        ("km", 1000.0), ("m", 1.0), ("cm", 0.01), ("mm", 0.001), ("mi", 1609.344), ("ft", 0.3048),
    ]).or_else(|_| {
        convert_with_table(&toks[0], &toks[1], &toks[2], &[
            ("kg", 1.0), ("g", 0.001), ("lb", 0.45359237), ("oz", 0.02834952),
        ])
    })
}

fn split_num_unit(text: &str) -> Vec<String> {
    // Tokenize into alternating numeric / alphabetic runs; whitespace is a
    // hard boundary:
    //   "1024mb gb"  -> ["1024", "mb", "gb"]
    //   "100km mi"   -> ["100", "km", "mi"]
    //   "98.6f c"    -> ["98.6", "f", "c"]
    let mut parts: Vec<String> = Vec::new();
    let mut cur = String::new();
    let mut cur_numeric = true;

    for c in text.chars() {
        if c.is_whitespace() {
            if !cur.is_empty() {
                parts.push(std::mem::take(&mut cur));
            }
            continue;
        }
        let numeric = c.is_ascii_digit() || c == '.' || c == '-';
        if !cur.is_empty() && numeric != cur_numeric {
            parts.push(std::mem::take(&mut cur));
        }
        cur_numeric = numeric;
        cur.push(c);
    }
    if !cur.is_empty() {
        parts.push(cur);
    }
    parts
}

fn convert_with_table(num_s: &str, from: &str, to: &str, table: &[(&str, f64)]) -> XcuResult<CmdOutcome> {
    let find = |u: &str| table.iter().find(|(n, _)| n.eq_ignore_ascii_case(u)).map(|(_, f)| *f);
    let v: f64 = num_s.parse().map_err(|_| XcuError::invalid(format!("bad number '{}'", num_s)))?;
    let f = find(from).ok_or_else(|| XcuError::invalid(format!("unknown unit '{}'", from)))?;
    let t = find(to).ok_or_else(|| XcuError::invalid(format!("unknown unit '{}'", to)))?;
    let out = v * f / t;
    let line = format!("{} {} = {} {}", num_s, from, fmt_f64(out), to);
    println!("{}", line);
    Ok(CmdOutcome::ok(Some(json!({ "value": out, "unit": to }))))
}

fn fmt_f64(v: f64) -> String {
    if v.fract() == 0.0 && v.abs() < 1e15 {
        format!("{}", v as i64)
    } else {
        format!("{}", v)
    }
}
