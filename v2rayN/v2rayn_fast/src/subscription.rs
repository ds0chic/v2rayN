//! Protocol-agnostic subscription structural preprocessor (`A1`).
//!
//! Performs single-pass tolerant Base64 auto-detection and decoding, UTF-8 BOM stripping,
//! `\r`/`\n` line splitting, Unicode whitespace trimming, optional `FxHash` exact-line
//! deduplication, and single-pass classification of `v2rayn://` internal URIs and share-link
//! scheme counts while keeping `FmtHandler.ResolveConfig` on the C# side as the single source
//! of protocol field truth.

use crate::base64_fast;
use std::collections::HashSet;
use std::hash::{BuildHasherDefault, Hasher};

/// Controls whether exact trimmed lines are deduplicated during preprocessing.
#[derive(Clone, Copy, PartialEq, Eq)]
pub enum LineDedup {
    Disabled,
    Enabled,
}

/// Fast 64-bit `FxHasher` used inside `HashSet<&str, BuildFxHasher>` for exact-match deduplication.
#[derive(Default)]
struct FxHasher {
    hash: u64,
}

impl Hasher for FxHasher {
    #[inline]
    fn finish(&self) -> u64 {
        self.hash
    }

    #[inline]
    fn write(&mut self, bytes: &[u8]) {
        const K: u64 = 0x517c_c1b7_2722_0a95;
        let mut h = self.hash;
        let mut chunks = bytes.chunks_exact(8);
        for chunk in &mut chunks {
            let word = u64::from_le_bytes([
                chunk[0], chunk[1], chunk[2], chunk[3], chunk[4], chunk[5], chunk[6], chunk[7],
            ]);
            h = (h.rotate_left(5) ^ word).wrapping_mul(K);
        }
        for &b in chunks.remainder() {
            h = (h.rotate_left(5) ^ u64::from(b)).wrapping_mul(K);
        }
        self.hash = h;
    }
}

type BuildFxHasher = BuildHasherDefault<FxHasher>;

fn starts_with_inner_uri(line: &str) -> bool {
    line.get(..9)
        .is_some_and(|prefix| prefix.eq_ignore_ascii_case("v2rayn://"))
}

/// Checks whether a trimmed line begins with a valid RFC-3986 URI scheme (`<scheme>://`,
/// e.g. `vless://`, `vmess://`, `ss://`, `hy2://`, `hysteria2+realm+http://`, `https://`),
/// excluding `v2rayn://` which is tracked separately via `has_inner_uri`.
fn has_non_inner_uri_scheme(line: &str) -> bool {
    if starts_with_inner_uri(line) {
        return false;
    }
    let bytes = line.as_bytes();
    let Some(colon_pos) = bytes.iter().take(36).position(|&b| b == b':') else {
        return false;
    };
    if colon_pos < 2 || bytes.get(colon_pos..colon_pos + 3) != Some(b"://") {
        return false;
    }
    let scheme = &bytes[..colon_pos];
    if !scheme[0].is_ascii_alphabetic() {
        return false;
    }
    scheme[1..]
        .iter()
        .all(|&b| b.is_ascii_alphanumeric() || matches!(b, b'+' | b'-' | b'.'))
}

/// Checks whether decoded Base64 UTF-8 text represents a URI list, skipping leading UTF-8 BOM
/// and `#` comment lines before inspecting candidate lines.
fn decoded_looks_like_uri_list(decoded_text: &str) -> bool {
    let clean = decoded_text
        .strip_prefix('\u{feff}')
        .unwrap_or(decoded_text);
    for raw_line in clean.split(['\r', '\n']) {
        let line = raw_line.trim();
        if line.is_empty() || line.starts_with('#') {
            continue;
        }
        if starts_with_inner_uri(line) || has_non_inner_uri_scheme(line) {
            return true;
        }
    }
    false
}

/// Preprocesses a raw or Base64 subscription payload into a framed binary buffer:
/// `[has_inner_uri: u8][share_scheme_count: u32 LE][line_count: u32 LE]([len: u32 LE][utf8])*`
pub fn preprocess_subscription(input: &[u8], dedup: LineDedup) -> Option<Vec<u8>> {
    let decoded_buf = base64_fast::decode_tolerant(input);
    let active_text: &str = if let Some(ref dec_bytes) = decoded_buf
        && let Ok(dec_str) = std::str::from_utf8(dec_bytes)
        && decoded_looks_like_uri_list(dec_str)
    {
        dec_str
    } else {
        std::str::from_utf8(input).ok()?
    };

    let clean_text = active_text.strip_prefix('\u{feff}').unwrap_or(active_text);

    let mut lines: Vec<&str> = Vec::new();
    let mut total_bytes: usize = 0;
    let mut has_inner_uri: u8 = 0;
    let mut share_scheme_count: u32 = 0;

    let mut seen: Option<HashSet<&str, BuildFxHasher>> = match dedup {
        LineDedup::Enabled => Some(HashSet::with_hasher(BuildFxHasher::default())),
        LineDedup::Disabled => None,
    };

    for raw_line in clean_text.split(['\r', '\n']) {
        let trimmed = raw_line.trim_matches(|c: char| c.is_whitespace() || c == '\u{feff}');
        if trimmed.is_empty() {
            continue;
        }
        if let Some(ref mut set) = seen
            && !set.insert(trimmed)
        {
            continue;
        }
        if starts_with_inner_uri(trimmed) {
            has_inner_uri = 1;
        } else if has_non_inner_uri_scheme(trimmed) {
            share_scheme_count = share_scheme_count.saturating_add(1);
        }
        total_bytes = total_bytes.checked_add(4)?.checked_add(trimmed.len())?;
        lines.push(trimmed);
    }

    let line_count = u32::try_from(lines.len()).ok()?;
    let out_cap = 9usize.checked_add(total_bytes)?;
    let mut out = Vec::with_capacity(out_cap);
    out.push(has_inner_uri);
    out.extend_from_slice(&share_scheme_count.to_le_bytes());
    out.extend_from_slice(&line_count.to_le_bytes());

    for line in lines {
        let len_u32 = u32::try_from(line.len()).ok()?;
        out.extend_from_slice(&len_u32.to_le_bytes());
        out.extend_from_slice(line.as_bytes());
    }

    Some(out)
}
