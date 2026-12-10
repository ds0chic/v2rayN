//! Dynamic-pattern linear-time DFA multi-region classifier and batch regex line filter (`A3`).
//!
//! Compiles dynamically supplied `(exclude_pattern, region_patterns)` into a bounded 32-entry
//! `RwLock` cache (`2 MiB` NFA/DFA limits, recovering poisoned locks), scales worker threads via
//! `(count / 512).clamp(1, max_threads)`, matches `Extension.IsNullOrEmpty` Unicode whitespace,
//! and returns `BatchRegexOutcome::FallbackNeeded` (`-2`) whenever `.NET`-specific regex constructs
//! require managed `.NET Regex` fallback.

use regex::{Regex, RegexBuilder, RegexSet, RegexSetBuilder};
use std::collections::HashMap;
use std::sync::{Arc, LazyLock, PoisonError, RwLock};

const MAX_CACHE_ENTRIES: usize = 32;
const REGEX_DFA_LIMIT: usize = 2 * 1024 * 1024;

/// Result of a batch regex operation.
pub enum BatchRegexOutcome {
    Matched(Vec<u8>),
    FallbackNeeded,
    InvalidInput,
}

struct CompiledPatternSet {
    exclude: Option<Regex>,
    exclude_has_dollar: bool,
    regions: RegexSet,
    regions_have_dollar: bool,
}

static PATTERN_SET_CACHE: LazyLock<RwLock<HashMap<Vec<u8>, Arc<CompiledPatternSet>>>> =
    LazyLock::new(|| RwLock::new(HashMap::with_capacity(MAX_CACHE_ENTRIES)));

static SINGLE_REGEX_CACHE: LazyLock<RwLock<HashMap<String, Regex>>> =
    LazyLock::new(|| RwLock::new(HashMap::with_capacity(MAX_CACHE_ENTRIES)));

/// Validates the `[count: u32 LE]` header before any allocation so malformed lengths cannot OOM-abort.
fn parse_framed_strings(framed: &[u8]) -> Option<Vec<&str>> {
    if framed.len() < 4 {
        return None;
    }
    let count = u32::from_le_bytes([framed[0], framed[1], framed[2], framed[3]]) as usize;
    let max_count = (framed.len() - 4) / 4;
    if count > max_count {
        return None;
    }

    let mut slices = Vec::with_capacity(count);
    let mut cursor = 4usize;
    for _ in 0..count {
        let end_len = cursor.checked_add(4)?;
        if end_len > framed.len() {
            return None;
        }
        let len = u32::from_le_bytes([
            framed[cursor],
            framed[cursor + 1],
            framed[cursor + 2],
            framed[cursor + 3],
        ]) as usize;
        cursor = end_len;
        let end_str = cursor.checked_add(len)?;
        if end_str > framed.len() {
            return None;
        }
        let text = std::str::from_utf8(&framed[cursor..end_str]).ok()?;
        cursor = end_str;
        slices.push(text);
    }

    if cursor != framed.len() {
        return None;
    }
    Some(slices)
}

/// Detects regex syntax whose `.NET` semantics differ from Rust's linear `regex` crate
/// (lookarounds, atomic/conditional groups, backreferences, character-class subtraction `-[`,
/// `\c` control escapes, `\Z`/`\G` anchors).
fn has_dotnet_only_syntax(pattern: &str) -> bool {
    if pattern.contains("(?=")
        || pattern.contains("(?!")
        || pattern.contains("(?<=")
        || pattern.contains("(?<!")
        || pattern.contains("(?>")
        || pattern.contains("(?(")
        || pattern.contains("-[")
    {
        return true;
    }

    let bytes = pattern.as_bytes();
    let mut i = 0usize;
    while i < bytes.len() {
        if bytes[i] == b'\\' {
            let Some(&next) = bytes.get(i + 1) else {
                return true;
            };
            if next.is_ascii_digit() && next != b'0' {
                return true;
            }
            if matches!(next, b'k' | b'c' | b'Z' | b'G') {
                return true;
            }
            i += 2;
            continue;
        }
        i += 1;
    }
    false
}

/// Checks if `pattern` contains an unescaped `$` anchor (in `.NET`, `$` matches before trailing `\n`).
fn has_unescaped_dollar(pattern: &str) -> bool {
    let bytes = pattern.as_bytes();
    let mut i = 0usize;
    while i < bytes.len() {
        if bytes[i] == b'\\' {
            i += 2;
            continue;
        }
        if bytes[i] == b'$' {
            return true;
        }
        i += 1;
    }
    false
}

fn is_csharp_null_or_empty(s: &str) -> bool {
    s.is_empty() || s.chars().all(char::is_whitespace)
}

fn build_regex(pattern: &str) -> Option<Regex> {
    if has_dotnet_only_syntax(pattern) {
        return None;
    }
    RegexBuilder::new(pattern)
        .size_limit(REGEX_DFA_LIMIT)
        .dfa_size_limit(REGEX_DFA_LIMIT)
        .build()
        .ok()
}

fn get_or_compile_pattern_set(
    framed_patterns: &[u8],
) -> Result<Arc<CompiledPatternSet>, BatchRegexOutcome> {
    {
        let guard = PATTERN_SET_CACHE
            .read()
            .unwrap_or_else(PoisonError::into_inner);
        if let Some(cached) = guard.get(framed_patterns) {
            return Ok(Arc::clone(cached));
        }
    }

    let patterns = parse_framed_strings(framed_patterns).ok_or(BatchRegexOutcome::InvalidInput)?;
    if patterns.is_empty() {
        return Err(BatchRegexOutcome::InvalidInput);
    }

    let exclude_str = patterns[0];
    let region_strs = &patterns[1..];
    if region_strs.len() > 32 {
        return Err(BatchRegexOutcome::FallbackNeeded);
    }

    let (exclude, exclude_has_dollar) = if is_csharp_null_or_empty(exclude_str) {
        (None, false)
    } else {
        let compiled = build_regex(exclude_str).ok_or(BatchRegexOutcome::FallbackNeeded)?;
        (Some(compiled), has_unescaped_dollar(exclude_str))
    };

    let mut regions_have_dollar = false;
    for &pat in region_strs {
        if is_csharp_null_or_empty(pat) || has_dotnet_only_syntax(pat) {
            return Err(BatchRegexOutcome::FallbackNeeded);
        }
        if has_unescaped_dollar(pat) {
            regions_have_dollar = true;
        }
    }

    let regions = RegexSetBuilder::new(region_strs)
        .size_limit(REGEX_DFA_LIMIT)
        .dfa_size_limit(REGEX_DFA_LIMIT)
        .build()
        .map_err(|_| BatchRegexOutcome::FallbackNeeded)?;

    let compiled_set = Arc::new(CompiledPatternSet {
        exclude,
        exclude_has_dollar,
        regions,
        regions_have_dollar,
    });

    let mut guard = PATTERN_SET_CACHE
        .write()
        .unwrap_or_else(PoisonError::into_inner);
    if guard.len() >= MAX_CACHE_ENTRIES {
        guard.clear();
    }
    guard.insert(framed_patterns.to_vec(), Arc::clone(&compiled_set));

    Ok(compiled_set)
}

fn eval_single_mask(engine: &CompiledPatternSet, text: &str) -> u32 {
    if is_csharp_null_or_empty(text) {
        return 0;
    }
    if let Some(ref ex) = engine.exclude
        && ex.is_match(text)
    {
        return 0;
    }
    let mut mask: u32 = 0;
    for idx in engine.regions.matches(text) {
        if idx < 32 {
            mask |= 1u32 << idx;
        }
    }
    mask
}

/// Classifies `remarks` against dynamically supplied `[exclude, region_0, ..., region_k]` patterns.
/// Input `framed_patterns`: `[1 + R: u32 LE]([len: u32 LE][utf8])*`
/// Input `framed_remarks`: `[N: u32 LE]([len: u32 LE][utf8])*`
/// Output: `N * 4` little-endian `u32` bitmasks (`bit i == 1` iff remark matches `region_i` and not `exclude`).
pub fn classify_patterns_batch(framed_patterns: &[u8], framed_remarks: &[u8]) -> BatchRegexOutcome {
    let Some(remarks) = parse_framed_strings(framed_remarks) else {
        return BatchRegexOutcome::InvalidInput;
    };
    let engine = match get_or_compile_pattern_set(framed_patterns) {
        Ok(e) => e,
        Err(outcome) => return outcome,
    };

    if (engine.exclude_has_dollar || engine.regions_have_dollar)
        && remarks.iter().any(|r| r.contains('\n'))
    {
        return BatchRegexOutcome::FallbackNeeded;
    }

    let count = remarks.len();
    let Some(out_cap) = count.checked_mul(4) else {
        return BatchRegexOutcome::InvalidInput;
    };
    if count == 0 {
        return BatchRegexOutcome::Matched(Vec::new());
    }

    let max_threads = std::thread::available_parallelism()
        .map(std::num::NonZeroUsize::get)
        .unwrap_or(1)
        .min(8);
    let worker_threads = (count / 512).clamp(1, max_threads);

    let mut out = Vec::with_capacity(out_cap);
    if worker_threads > 1 {
        let chunk_size = count.div_ceil(worker_threads);
        let engine_ref = engine.as_ref();
        std::thread::scope(|s| {
            let handles: Vec<_> = remarks
                .chunks(chunk_size)
                .map(|chunk| {
                    s.spawn(move || {
                        let mut local = Vec::with_capacity(chunk.len() * 4);
                        for &text in chunk {
                            let mask = eval_single_mask(engine_ref, text);
                            local.extend_from_slice(&mask.to_le_bytes());
                        }
                        local
                    })
                })
                .collect();
            for h in handles {
                if let Ok(part) = h.join() {
                    out.extend_from_slice(&part);
                }
            }
        });
        if out.len() != out_cap {
            return BatchRegexOutcome::InvalidInput;
        }
    } else {
        for &text in &remarks {
            let mask = eval_single_mask(&engine, text);
            out.extend_from_slice(&mask.to_le_bytes());
        }
    }

    BatchRegexOutcome::Matched(out)
}

fn get_or_compile_single(pattern: &str) -> Option<Regex> {
    {
        let guard = SINGLE_REGEX_CACHE
            .read()
            .unwrap_or_else(PoisonError::into_inner);
        if let Some(found) = guard.get(pattern) {
            return Some(found.clone());
        }
    }

    let compiled = build_regex(pattern)?;
    let mut guard = SINGLE_REGEX_CACHE
        .write()
        .unwrap_or_else(PoisonError::into_inner);
    if guard.len() >= MAX_CACHE_ENTRIES {
        guard.clear();
    }
    guard.insert(pattern.to_owned(), compiled.clone());
    Some(compiled)
}

/// Evaluates `pattern` across `N` framed UTF-8 lines in guaranteed linear DFA time, matching
/// `Utils.IsRegexMatch` + `Extension.IsNullOrEmpty` Unicode whitespace semantics.
pub fn filter_lines_batch(pattern: &str, framed_lines: &[u8]) -> BatchRegexOutcome {
    let Some(lines) = parse_framed_strings(framed_lines) else {
        return BatchRegexOutcome::InvalidInput;
    };
    if is_csharp_null_or_empty(pattern) {
        return BatchRegexOutcome::Matched(vec![1u8; lines.len()]);
    }
    if has_unescaped_dollar(pattern) && lines.iter().any(|l| l.contains('\n')) {
        return BatchRegexOutcome::FallbackNeeded;
    }
    let Some(regex) = get_or_compile_single(pattern) else {
        return BatchRegexOutcome::FallbackNeeded;
    };

    let mut out = Vec::with_capacity(lines.len());
    for &text in &lines {
        let matched = !is_csharp_null_or_empty(text) && regex.is_match(text);
        out.push(u8::from(matched));
    }
    BatchRegexOutcome::Matched(out)
}
