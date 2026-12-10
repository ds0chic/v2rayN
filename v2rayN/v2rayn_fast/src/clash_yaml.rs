//! Zero-DOM top-level Clash/Mihomo YAML config patcher (`A2`).
//!
//! Scans top-level YAML mapping keys (`indent == 0`) without constructing a 300k-node DOM,
//! copying untouched `proxies:`, `proxy-groups:`, and `rules:` blocks (including column-0 `- `
//! sequence items emitted by Go `gopkg.in/yaml`) verbatim. Returns `None` (`STATUS_FALLBACK_NEEDED`)
//! whenever YAML anchors/aliases/merge keys (`&`, `*`, `<<:`), multi-doc markers (`---`, `...`),
//! `%` directives, quoted/spaced top-level keys, block scalars on patched keys, or quote escapes
//! inside `secret` require full `YamlDotNet` DOM fallback on the C# side.

use serde::Deserialize;
use std::borrow::Cow;

#[derive(Deserialize)]
pub struct ClashPatchSpec {
    pub mixed_port: u16,
    pub log_level: String,
    pub external_controller: String,
    pub default_secret: String,
    pub allow_lan: bool,
    pub enable_ipv6: bool,
    pub default_mode: String,
    pub tun_block_yaml: Option<String>,
}

/// Patched Clash YAML payload paired with the effective Clash API secret chosen.
pub struct PatchedClashYaml {
    pub effective_secret: String,
    pub patched_yaml: String,
}

struct TopBlock<'a> {
    key: &'a str,
    raw_span: &'a str,
    inline_after_colon: &'a str,
}

enum ParsedSecret<'a> {
    Absent,
    Value(&'a str),
}

fn is_patched_key(key: &str) -> bool {
    matches!(
        key,
        "mixed-port"
            | "log-level"
            | "external-controller"
            | "secret"
            | "allow-lan"
            | "bind-address"
            | "ipv6"
            | "mode"
            | "tun"
    )
}

fn allows_column_zero_sequence(key: &str) -> bool {
    matches!(
        key,
        "proxies"
            | "proxy-groups"
            | "rules"
            | "rule-providers"
            | "proxy-providers"
            | "listeners"
            | "sub-rules"
    ) || !is_patched_key(key)
}

/// Fast-path top-level Clash YAML patcher.
/// Frames output via `PatchedClashYaml` or returns `None` when `YamlDotNet` fallback is required.
pub fn patch_clash_yaml_fast(raw_yaml: &str, spec: &ClashPatchSpec) -> Option<PatchedClashYaml> {
    let yaml = raw_yaml.strip_prefix('\u{feff}').unwrap_or(raw_yaml);
    let trimmed = yaml.trim_start();
    if trimmed.is_empty() || trimmed.starts_with('{') || trimmed.starts_with('[') {
        return None;
    }
    if yaml.contains("<<:") || has_yaml_anchor_or_alias(yaml) {
        return None;
    }

    let blocks = split_top_level_blocks(yaml)?;

    let mut existing_secret: Option<&str> = None;
    let mut has_mode = false;

    for b in &blocks {
        if is_patched_key(b.key) {
            let after_trim = b.inline_after_colon.trim_start();
            if after_trim.starts_with('|') || after_trim.starts_with('>') {
                return None;
            }
        }
        if b.key == "secret" {
            match parse_secret_block(b)? {
                ParsedSecret::Absent => existing_secret = None,
                ParsedSecret::Value(v) => existing_secret = Some(v),
            }
        } else if b.key == "mode" {
            if block_has_multiline_body(b.raw_span) && b.inline_after_colon.trim().is_empty() {
                return None;
            }
            has_mode = true;
        }
    }

    let final_secret: &str = existing_secret.unwrap_or(&spec.default_secret);

    let mut out = String::with_capacity(yaml.len() + 512);
    let mut wrote_mixed_port = false;
    let mut wrote_log_level = false;
    let mut wrote_ext_ctrl = false;
    let mut wrote_secret = false;
    let mut wrote_allow_lan = false;
    let mut wrote_bind_addr = false;
    let mut wrote_ipv6 = false;
    let mut wrote_tun = false;

    for b in &blocks {
        match b.key {
            "mixed-port" => {
                if !wrote_mixed_port {
                    push_kv(&mut out, "mixed-port", &spec.mixed_port.to_string());
                    wrote_mixed_port = true;
                }
            }
            "log-level" => {
                if !wrote_log_level {
                    push_kv(&mut out, "log-level", &spec.log_level);
                    wrote_log_level = true;
                }
            }
            "external-controller" => {
                if !wrote_ext_ctrl {
                    push_kv(&mut out, "external-controller", &spec.external_controller);
                    wrote_ext_ctrl = true;
                }
            }
            "secret" => {
                if !wrote_secret {
                    push_kv_double_quoted(&mut out, "secret", final_secret);
                    wrote_secret = true;
                }
            }
            "allow-lan" => {
                if !wrote_allow_lan {
                    push_kv(
                        &mut out,
                        "allow-lan",
                        if spec.allow_lan { "true" } else { "false" },
                    );
                    wrote_allow_lan = true;
                }
            }
            "bind-address" => {
                if spec.allow_lan {
                    if !wrote_bind_addr {
                        push_kv(&mut out, "bind-address", "'*'");
                        wrote_bind_addr = true;
                    }
                } else {
                    out.push_str(&replace_str_tag(b.raw_span));
                    ensure_trailing_newline(&mut out);
                }
            }
            "ipv6" => {
                if !wrote_ipv6 {
                    push_kv(
                        &mut out,
                        "ipv6",
                        if spec.enable_ipv6 { "true" } else { "false" },
                    );
                    wrote_ipv6 = true;
                }
            }
            "tun" if spec.tun_block_yaml.is_some() => {
                if !wrote_tun && let Some(tun_yaml) = &spec.tun_block_yaml {
                    out.push_str(tun_yaml);
                    ensure_trailing_newline(&mut out);
                    wrote_tun = true;
                }
            }
            _ => {
                out.push_str(&replace_str_tag(b.raw_span));
                ensure_trailing_newline(&mut out);
            }
        }
    }

    if !wrote_mixed_port {
        push_kv(&mut out, "mixed-port", &spec.mixed_port.to_string());
    }
    if !wrote_log_level {
        push_kv(&mut out, "log-level", &spec.log_level);
    }
    if !wrote_ext_ctrl {
        push_kv(&mut out, "external-controller", &spec.external_controller);
    }
    if !wrote_secret {
        push_kv_double_quoted(&mut out, "secret", final_secret);
    }
    if !wrote_allow_lan {
        push_kv(
            &mut out,
            "allow-lan",
            if spec.allow_lan { "true" } else { "false" },
        );
    }
    if spec.allow_lan && !wrote_bind_addr {
        push_kv(&mut out, "bind-address", "'*'");
    }
    if !wrote_ipv6 {
        push_kv(
            &mut out,
            "ipv6",
            if spec.enable_ipv6 { "true" } else { "false" },
        );
    }
    if !has_mode {
        push_kv(&mut out, "mode", &spec.default_mode);
    }
    if !wrote_tun && let Some(tun_yaml) = &spec.tun_block_yaml {
        out.push_str(tun_yaml);
        ensure_trailing_newline(&mut out);
    }

    Some(PatchedClashYaml {
        effective_secret: final_secret.to_owned(),
        patched_yaml: out,
    })
}

/// Frames `PatchedClashYaml` as `[effective_secret_len: u32 LE][effective_secret_utf8][patched_yaml_utf8]`.
pub fn encode_patched_output(patched: &PatchedClashYaml) -> Option<Vec<u8>> {
    let sec_bytes = patched.effective_secret.as_bytes();
    let yaml_bytes = patched.patched_yaml.as_bytes();
    let sec_len = u32::try_from(sec_bytes.len()).ok()?;
    let total = 4usize
        .checked_add(sec_bytes.len())?
        .checked_add(yaml_bytes.len())?;
    let mut buf = Vec::with_capacity(total);
    buf.extend_from_slice(&sec_len.to_le_bytes());
    buf.extend_from_slice(sec_bytes);
    buf.extend_from_slice(yaml_bytes);
    Some(buf)
}

fn ensure_trailing_newline(out: &mut String) {
    if !out.is_empty() && !out.ends_with('\n') {
        out.push('\n');
    }
}

fn replace_str_tag(s: &str) -> Cow<'_, str> {
    if s.contains("!<str>") {
        Cow::Owned(s.replace("!<str>", "!!str"))
    } else {
        Cow::Borrowed(s)
    }
}

fn push_kv(out: &mut String, key: &str, val: &str) {
    out.push_str(key);
    out.push_str(": ");
    out.push_str(val);
    out.push('\n');
}

fn push_kv_double_quoted(out: &mut String, key: &str, val: &str) {
    out.push_str(key);
    out.push_str(": \"");
    for ch in val.chars() {
        match ch {
            '"' => out.push_str("\\\""),
            '\\' => out.push_str("\\\\"),
            '\n' => out.push_str("\\n"),
            '\r' => out.push_str("\\r"),
            '\t' => out.push_str("\\t"),
            c => out.push(c),
        }
    }
    out.push_str("\"\n");
}

fn block_has_multiline_body(raw_span: &str) -> bool {
    let mut lines = raw_span.lines();
    let _ = lines.next();
    for line in lines {
        let t = line.trim();
        if !t.is_empty() && !t.starts_with('#') {
            return true;
        }
    }
    false
}

/// Parses the inline value of `secret:`, returning `None` if complex YAML (multiline, tags,
/// quote escapes) requires `YamlDotNet` fallback.
fn parse_secret_block<'a>(block: &TopBlock<'a>) -> Option<ParsedSecret<'a>> {
    if block_has_multiline_body(block.raw_span) {
        return None;
    }
    let s = block.inline_after_colon.trim();
    if s.is_empty() || s.starts_with('#') {
        return Some(ParsedSecret::Absent);
    }
    if s.starts_with('!') || s.starts_with('|') || s.starts_with('>') {
        return None;
    }
    if let Some(rest) = s.strip_prefix('"') {
        let close = rest.find('"')?;
        let inner = &rest[..close];
        if inner.contains('\\') {
            return None;
        }
        let trailing = rest[close + 1..].trim_start();
        if !trailing.is_empty() && !trailing.starts_with('#') {
            return None;
        }
        return if inner.is_empty() {
            Some(ParsedSecret::Absent)
        } else {
            Some(ParsedSecret::Value(inner))
        };
    }
    if let Some(rest) = s.strip_prefix('\'') {
        let close = rest.find('\'')?;
        let inner = &rest[..close];
        let after = &rest[close + 1..];
        if after.starts_with('\'') {
            // Escaped single quote `''` inside single-quoted scalar -> fallback to YamlDotNet
            return None;
        }
        let trailing = after.trim_start();
        if !trailing.is_empty() && !trailing.starts_with('#') {
            return None;
        }
        return if inner.is_empty() {
            Some(ParsedSecret::Absent)
        } else {
            Some(ParsedSecret::Value(inner))
        };
    }

    // Unquoted plain scalar: strip inline comment preceded by whitespace
    let plain = strip_plain_comment(s).trim_end();
    if plain.contains('"')
        || plain.contains('\'')
        || plain.starts_with('{')
        || plain.starts_with('[')
    {
        return None;
    }
    if plain.is_empty() || matches!(plain, "~" | "null" | "Null" | "NULL") {
        Some(ParsedSecret::Absent)
    } else {
        Some(ParsedSecret::Value(plain))
    }
}

fn strip_plain_comment(s: &str) -> &str {
    let bytes = s.as_bytes();
    for i in 1..bytes.len() {
        if bytes[i] == b'#' && (bytes[i - 1] == b' ' || bytes[i - 1] == b'\t') {
            return &s[..i - 1];
        }
    }
    s
}

/// Detects YAML node anchors (`&name`) or aliases (`*name`) at YAML token boundaries outside quotes
/// and comments, without false-positiving on URL query strings (`?a=1&b=2`) or rule globs (`DOMAIN,*.a.com`).
fn has_yaml_anchor_or_alias(yaml: &str) -> bool {
    for raw_line in yaml.lines() {
        let bytes = raw_line.as_bytes();
        let mut i = 0usize;
        let mut in_single = false;
        let mut in_double = false;
        let mut flow_depth: usize = 0;
        let mut at_node_start = true;

        while i < bytes.len() {
            let b = bytes[i];
            if in_single {
                if b == b'\'' {
                    if bytes.get(i + 1) == Some(&b'\'') {
                        i += 2;
                        continue;
                    }
                    in_single = false;
                }
                i += 1;
                continue;
            }
            if in_double {
                if b == b'\\' {
                    i += 2;
                    continue;
                }
                if b == b'"' {
                    in_double = false;
                }
                i += 1;
                continue;
            }

            match b {
                b' ' | b'\t' | b'\r' => {
                    i += 1;
                }
                b'#' => {
                    if i == 0 || bytes[i - 1] == b' ' || bytes[i - 1] == b'\t' {
                        break;
                    }
                    at_node_start = false;
                    i += 1;
                }
                b'\'' => {
                    in_single = true;
                    at_node_start = false;
                    i += 1;
                }
                b'"' => {
                    in_double = true;
                    at_node_start = false;
                    i += 1;
                }
                b'[' | b'{' => {
                    flow_depth += 1;
                    at_node_start = true;
                    i += 1;
                }
                b']' | b'}' => {
                    flow_depth = flow_depth.saturating_sub(1);
                    at_node_start = false;
                    i += 1;
                }
                b',' if flow_depth > 0 => {
                    at_node_start = true;
                    i += 1;
                }
                b':' if bytes.get(i + 1).is_none_or(|n| *n == b' ' || *n == b'\t') => {
                    at_node_start = true;
                    i += 1;
                }
                b'-' if at_node_start
                    && flow_depth == 0
                    && bytes.get(i + 1).is_none_or(|n| *n == b' ' || *n == b'\t') =>
                {
                    at_node_start = true;
                    i += 1;
                }
                b'&' | b'*' if at_node_start => {
                    return true;
                }
                _ => {
                    at_node_start = false;
                    i += 1;
                }
            }
        }
    }
    false
}

fn split_top_level_blocks(yaml: &str) -> Option<Vec<TopBlock<'_>>> {
    let mut blocks: Vec<TopBlock<'_>> = Vec::new();
    let mut current_key: Option<&str> = None;
    let mut current_after_colon: &str = "";
    let mut current_has_inline_scalar = false;
    let mut current_start: usize = 0;
    let mut offset: usize = 0;

    for line in yaml.split_inclusive('\n') {
        let line_no_nl = line.trim_end_matches(['\r', '\n']);
        let trimmed = line_no_nl.trim_start();

        if trimmed == "..."
            || trimmed.starts_with("... ")
            || trimmed.starts_with("...\t")
            || trimmed == "---"
            || trimmed.starts_with("--- ")
            || trimmed.starts_with("---\t")
            || line_no_nl.starts_with('%')
        {
            return None;
        }

        let is_col_zero = !line_no_nl.is_empty()
            && !line_no_nl.starts_with(' ')
            && !line_no_nl.starts_with('\t')
            && !trimmed.starts_with('#');

        if is_col_zero {
            if line_no_nl == "-" || line_no_nl.starts_with("- ") || line_no_nl.starts_with("-\t") {
                // Column-0 sequence item: valid only inside a sequence-capable top-level block
                match current_key {
                    Some(k) if !current_has_inline_scalar && allows_column_zero_sequence(k) => {
                        offset += line.len();
                        continue;
                    }
                    _ => return None,
                }
            }

            let colon = line_no_nl.find(':')?;
            let key_candidate = &line_no_nl[..colon];
            let after_colon = &line_no_nl[colon + 1..];
            if key_candidate.is_empty()
                || !key_candidate
                    .bytes()
                    .all(|b| b.is_ascii_alphanumeric() || b == b'-' || b == b'_')
                || (!after_colon.is_empty()
                    && !after_colon.starts_with(' ')
                    && !after_colon.starts_with('\t'))
            {
                return None;
            }

            if let Some(prev_key) = current_key {
                blocks.push(TopBlock {
                    key: prev_key,
                    raw_span: &yaml[current_start..offset],
                    inline_after_colon: current_after_colon,
                });
            } else if offset > 0 {
                blocks.push(TopBlock {
                    key: "",
                    raw_span: &yaml[0..offset],
                    inline_after_colon: "",
                });
            }

            current_key = Some(key_candidate);
            current_after_colon = after_colon;
            let after_trim = after_colon.trim();
            current_has_inline_scalar = !after_trim.is_empty() && !after_trim.starts_with('#');
            current_start = offset;
        }

        offset += line.len();
    }

    if let Some(prev_key) = current_key {
        blocks.push(TopBlock {
            key: prev_key,
            raw_span: &yaml[current_start..yaml.len()],
            inline_after_colon: current_after_colon,
        });
        Some(blocks)
    } else {
        None
    }
}
