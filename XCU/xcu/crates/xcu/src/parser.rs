//! Hand-rolled argument parsing driven by the registry (spec §6): option
//! metadata comes from each command's static `CommandSpec`, so `--help` and
//! parsing can never drift apart. Security note (spec §20): arguments are
//! never passed through any shell.

use std::collections::{HashMap, HashSet};

use xcu_core::{CommandSpec, XcuError, XcuResult};

#[derive(Debug, Default)]
pub struct Globals {
    pub json: bool,
    pub plain: bool,
    pub quiet: bool,
    pub verbose: bool,
    pub remaining: Vec<String>,
}

/// Pull global flags out of argv; they are accepted anywhere (§16.1).
pub fn extract_globals(args: &[String]) -> Globals {
    let mut g = Globals::default();
    for a in args {
        match a.as_str() {
            "--json" => g.json = true,
            "--plain" => g.plain = true,
            "--quiet" | "-q" => g.quiet = true,
            "--verbose" | "-v" => g.verbose = true,
            _ => g.remaining.push(a.clone()),
        }
    }
    g
}

#[derive(Debug, Default)]
pub struct ParsedArgs {
    pub positionals: Vec<String>,
    pub flags: HashSet<&'static str>,
    pub values: HashMap<&'static str, String>,
}

impl ParsedArgs {
    pub fn flag(&self, long: &str) -> bool {
        self.flags.contains(long)
    }

    pub fn value(&self, long: &str) -> Option<&str> {
        self.values.get(long).map(|s| s.as_str())
    }

    pub fn pos(&self, index: usize) -> Option<&str> {
        self.positionals.get(index).map(|s| s.as_str())
    }

    pub fn pos_count(&self) -> usize {
        self.positionals.len()
    }
}

fn unknown_option(cmd: &CommandSpec, rendered: &str) -> XcuError {
    XcuError::invalid(format!(
        "unknown option '{}' for command '{}'",
        rendered, cmd.name
    ))
    .with_suggestion(format!("run 'xcu help {}'", cmd.name))
}

fn find_long<'a>(spec: &'a CommandSpec, name: &str) -> Option<&'a xcu_core::OptionSpec> {
    spec.options.iter().find(|o| o.long == name)
}

fn find_short<'a>(spec: &'a CommandSpec, c: char) -> Option<&'a xcu_core::OptionSpec> {
    spec.options.iter().find(|o| o.short == Some(c))
}

fn take_value(
    spec: &CommandSpec,
    opt: &xcu_core::OptionSpec,
    inline: Option<String>,
    tokens: &[String],
    i: &mut usize,
) -> XcuResult<String> {
    if let Some(v) = inline {
        return Ok(v);
    }
    *i += 1;
    match tokens.get(*i) {
        Some(v) => Ok(v.clone()),
        None => Err(XcuError::invalid(format!(
            "option '--{}' expects a value <{}>",
            opt.long, opt.value_hint
        ))
        .with_suggestion(format!("run 'xcu help {}'", spec.name))),
    }
}

/// Parse command-local tokens into flags/values/positionals per the spec.
pub fn parse(spec: &CommandSpec, tokens: &[String]) -> XcuResult<ParsedArgs> {
    let mut out = ParsedArgs::default();
    let chars: Vec<String> = tokens.to_vec();
    let mut i = 0usize;
    let mut no_more_options = false;

    while i < chars.len() {
        let tok = chars[i].clone();

        if no_more_options || tok == "-" || !tok.starts_with('-') {
            out.positionals.push(tok);
            i += 1;
            continue;
        }

        if tok == "--" {
            no_more_options = true;
            i += 1;
            continue;
        }

        if let Some(body) = tok.strip_prefix("--") {
            let (name, inline) = match body.split_once('=') {
                Some((n, v)) => (n.to_string(), Some(v.to_string())),
                None => (body.to_string(), None),
            };
            let opt = find_long(spec, &name)
                .ok_or_else(|| unknown_option(spec, &format!("--{}", name)))?;
            if opt.takes_value {
                let v = take_value(spec, opt, inline, &chars, &mut i)?;
                out.values.insert(opt.long, v);
            } else {
                if inline.is_some() {
                    return Err(XcuError::invalid(format!(
                        "option '--{}' does not take a value",
                        name
                    )));
                }
                out.flags.insert(opt.long);
            }
            i += 1;
            continue;
        }

        // Short cluster: -abc or -nVALUE.
        let cluster: Vec<char> = tok[1..].chars().collect();
        let mut ci = 0usize;
        while ci < cluster.len() {
            let c = cluster[ci];
            let opt = find_short(spec, c)
                .ok_or_else(|| unknown_option(spec, &format!("-{}", c)))?;
            if opt.takes_value {
                let rest: String = cluster[ci + 1..].iter().collect();
                let inline = if rest.is_empty() { None } else { Some(rest) };
                let v = take_value(spec, opt, inline, &chars, &mut i)?;
                out.values.insert(opt.long, v);
                break;
            }
            out.flags.insert(opt.long);
            ci += 1;
        }
        i += 1;
    }

    Ok(out)
}

/// Shared positional-count validation used by handlers.
pub fn require_at_least(cmd: &CommandSpec, args: &ParsedArgs, n: usize) -> XcuResult<()> {
    if args.pos_count() < n {
        Err(XcuError::invalid(format!(
            "'{}' requires at least {} argument(s), got {}",
            cmd.name,
            n,
            args.pos_count()
        ))
        .with_suggestion(format!("usage: {}", cmd.signature())))
    } else {
        Ok(())
    }
}
