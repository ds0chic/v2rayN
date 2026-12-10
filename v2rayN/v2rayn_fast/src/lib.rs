//! C-ABI native accelerator library for `v2rayN` (`ServiceLib`).
//!
//! Every `extern "C"` boundary validates raw pointer preconditions via `ffi_slice`, executes all
//! slice conversions, business logic, and `leak_boxed_bytes` inside `std::panic::catch_unwind`,
//! and returns heap buffers owned by Rust (`(null_mut(), 0)` when empty) that C# releases
//! deterministically via `v2rayn_fast_free`.

pub mod base64_fast;
pub mod clash_yaml;
pub mod regex_batch;
pub mod subscription;

use clash_yaml::ClashPatchSpec;
use regex_batch::BatchRegexOutcome;
use std::panic::{AssertUnwindSafe, catch_unwind};
use std::ptr;
use subscription::LineDedup;

const STATUS_OK: i32 = 0;
const STATUS_ERROR: i32 = -1;
const STATUS_FALLBACK_NEEDED: i32 = -2;

/// Validates a raw FFI byte slice pointer and length.
///
/// # Safety
/// When `len > 0` and `ptr` is non-null, the caller must guarantee `ptr` points to `len`
/// initialized, immutable bytes valid for the lifetime `'a`.
// SAFETY: Internal helper validating raw FFI pointers before constructing a slice.
unsafe fn ffi_slice<'a>(ptr: *const u8, len: usize) -> Option<&'a [u8]> {
    if len == 0 {
        return Some(&[]);
    }
    if ptr.is_null() || len > (isize::MAX as usize) || ptr.addr().checked_add(len).is_none() {
        return None;
    }
    // SAFETY: `ptr` is non-null, `0 < len <= isize::MAX`, and `ptr + len` does not overflow;
    // the FFI caller pins the backing buffer for the duration of the call.
    Some(unsafe { std::slice::from_raw_parts(ptr, len) })
}

fn leak_boxed_bytes(vec: Vec<u8>) -> (*mut u8, usize) {
    if vec.is_empty() {
        return (ptr::null_mut(), 0);
    }
    let boxed = vec.into_boxed_slice();
    let len = boxed.len();
    let raw = Box::into_raw(boxed).cast::<u8>();
    (raw, len)
}

/// Preprocesses a raw or Base64-encoded subscription payload into framed, trimmed, optionally
/// deduplicated UTF-8 lines with `has_inner_uri` and `share_scheme_count` metadata.
///
/// # Safety
/// When `len > 0`, `input` must point to `len` readable bytes; `out_ptr` and `out_len` must be
/// valid non-null writable pointers.
#[unsafe(no_mangle)]
// SAFETY: Exported C ABI symbol; pointer preconditions are checked before dereferencing.
pub unsafe extern "C" fn v2rayn_fast_preprocess_subscription(
    input: *const u8,
    len: usize,
    dedup_lines: u32,
    out_ptr: *mut *mut u8,
    out_len: *mut usize,
) -> i32 {
    if out_ptr.is_null() || out_len.is_null() {
        return STATUS_ERROR;
    }
    // SAFETY: `out_ptr` and `out_len` were checked non-null above.
    unsafe {
        *out_ptr = ptr::null_mut();
        *out_len = 0;
    }

    let res = catch_unwind(AssertUnwindSafe(|| -> Option<(*mut u8, usize)> {
        // SAFETY: Caller guarantees `input` points to `len` readable bytes when `len > 0`.
        let bytes = unsafe { ffi_slice(input, len) }?;
        let mode = if dedup_lines != 0 {
            LineDedup::Enabled
        } else {
            LineDedup::Disabled
        };
        let framed = subscription::preprocess_subscription(bytes, mode)?;
        Some(leak_boxed_bytes(framed))
    }));

    match res {
        Ok(Some((raw, elen))) => {
            // SAFETY: `out_ptr` and `out_len` were validated non-null at entry.
            unsafe {
                *out_ptr = raw;
                *out_len = elen;
            }
            STATUS_OK
        }
        _ => STATUS_ERROR,
    }
}

/// Fast top-level Clash/Mihomo YAML patcher.
/// Frames output as `[effective_secret_len: u32 LE][effective_secret_utf8][patched_yaml_utf8]`,
/// or returns `STATUS_FALLBACK_NEEDED` (`-2`) when full `YamlDotNet` DOM processing is required.
///
/// # Safety
/// `yaml_ptr`/`yaml_len` and `spec_ptr`/`spec_len` must satisfy `ffi_slice` preconditions;
/// `out_ptr` and `out_len` must be valid non-null writable pointers.
#[unsafe(no_mangle)]
// SAFETY: Exported C ABI symbol; pointer preconditions are checked before dereferencing.
pub unsafe extern "C" fn v2rayn_fast_patch_clash_yaml(
    yaml_ptr: *const u8,
    yaml_len: usize,
    spec_ptr: *const u8,
    spec_len: usize,
    out_ptr: *mut *mut u8,
    out_len: *mut usize,
) -> i32 {
    if out_ptr.is_null() || out_len.is_null() {
        return STATUS_ERROR;
    }
    // SAFETY: `out_ptr` and `out_len` were checked non-null above.
    unsafe {
        *out_ptr = ptr::null_mut();
        *out_len = 0;
    }

    let res = catch_unwind(AssertUnwindSafe(|| -> Result<(*mut u8, usize), i32> {
        // SAFETY: Caller guarantees `yaml_ptr` points to `yaml_len` readable bytes when `yaml_len > 0`.
        let yaml_bytes = unsafe { ffi_slice(yaml_ptr, yaml_len) }.ok_or(STATUS_ERROR)?;
        // SAFETY: Caller guarantees `spec_ptr` points to `spec_len` readable bytes when `spec_len > 0`.
        let spec_bytes = unsafe { ffi_slice(spec_ptr, spec_len) }.ok_or(STATUS_ERROR)?;
        let yaml_str = std::str::from_utf8(yaml_bytes).map_err(|_| STATUS_ERROR)?;
        let spec: ClashPatchSpec = serde_json::from_slice(spec_bytes).map_err(|_| STATUS_ERROR)?;
        let patched =
            clash_yaml::patch_clash_yaml_fast(yaml_str, &spec).ok_or(STATUS_FALLBACK_NEEDED)?;
        let encoded = clash_yaml::encode_patched_output(&patched).ok_or(STATUS_ERROR)?;
        Ok(leak_boxed_bytes(encoded))
    }));

    match res {
        Ok(Ok((raw, plen))) => {
            // SAFETY: `out_ptr` and `out_len` were validated non-null at entry.
            unsafe {
                *out_ptr = raw;
                *out_len = plen;
            }
            STATUS_OK
        }
        Ok(Err(code)) => code,
        Err(_) => STATUS_ERROR,
    }
}

/// Evaluates dynamically supplied `[exclude_pattern, region_0, ..., region_k]` regexes across a
/// batch of framed UTF-8 remarks in a single linear DFA pass per remark.
///
/// # Safety
/// `patterns_ptr`/`patterns_len` and `remarks_ptr`/`remarks_len` must satisfy `ffi_slice`
/// preconditions; `out_ptr` and `out_len` must be valid non-null writable pointers.
#[unsafe(no_mangle)]
// SAFETY: Exported C ABI symbol; pointer preconditions are checked before dereferencing.
pub unsafe extern "C" fn v2rayn_fast_classify_patterns_batch(
    patterns_ptr: *const u8,
    patterns_len: usize,
    remarks_ptr: *const u8,
    remarks_len: usize,
    out_ptr: *mut *mut u8,
    out_len: *mut usize,
) -> i32 {
    if out_ptr.is_null() || out_len.is_null() {
        return STATUS_ERROR;
    }
    // SAFETY: `out_ptr` and `out_len` were checked non-null above.
    unsafe {
        *out_ptr = ptr::null_mut();
        *out_len = 0;
    }

    let res = catch_unwind(AssertUnwindSafe(|| -> Result<(*mut u8, usize), i32> {
        // SAFETY: Caller guarantees `patterns_ptr` points to `patterns_len` readable bytes when `patterns_len > 0`.
        let patterns = unsafe { ffi_slice(patterns_ptr, patterns_len) }.ok_or(STATUS_ERROR)?;
        // SAFETY: Caller guarantees `remarks_ptr` points to `remarks_len` readable bytes when `remarks_len > 0`.
        let remarks = unsafe { ffi_slice(remarks_ptr, remarks_len) }.ok_or(STATUS_ERROR)?;
        match regex_batch::classify_patterns_batch(patterns, remarks) {
            BatchRegexOutcome::Matched(masks) => Ok(leak_boxed_bytes(masks)),
            BatchRegexOutcome::FallbackNeeded => Err(STATUS_FALLBACK_NEEDED),
            BatchRegexOutcome::InvalidInput => Err(STATUS_ERROR),
        }
    }));

    match res {
        Ok(Ok((raw, mlen))) => {
            // SAFETY: `out_ptr` and `out_len` were validated non-null at entry.
            unsafe {
                *out_ptr = raw;
                *out_len = mlen;
            }
            STATUS_OK
        }
        Ok(Err(code)) => code,
        Err(_) => STATUS_ERROR,
    }
}

/// Filters a framed batch of UTF-8 lines against a linear-time DFA regex.
/// Returns `STATUS_FALLBACK_NEEDED` (`-2`) if `pattern` uses `.NET`-specific constructs.
///
/// # Safety
/// `pat_ptr`/`pat_len` and `framed_ptr`/`framed_len` must satisfy `ffi_slice` preconditions;
/// `out_ptr` and `out_len` must be valid non-null writable pointers.
#[unsafe(no_mangle)]
// SAFETY: Exported C ABI symbol; pointer preconditions are checked before dereferencing.
pub unsafe extern "C" fn v2rayn_fast_filter_lines_batch(
    pat_ptr: *const u8,
    pat_len: usize,
    framed_ptr: *const u8,
    framed_len: usize,
    out_ptr: *mut *mut u8,
    out_len: *mut usize,
) -> i32 {
    if out_ptr.is_null() || out_len.is_null() {
        return STATUS_ERROR;
    }
    // SAFETY: `out_ptr` and `out_len` were checked non-null above.
    unsafe {
        *out_ptr = ptr::null_mut();
        *out_len = 0;
    }

    let res = catch_unwind(AssertUnwindSafe(|| -> Result<(*mut u8, usize), i32> {
        // SAFETY: Caller guarantees `pat_ptr` points to `pat_len` readable bytes when `pat_len > 0`.
        let pat_bytes = unsafe { ffi_slice(pat_ptr, pat_len) }.ok_or(STATUS_ERROR)?;
        // SAFETY: Caller guarantees `framed_ptr` points to `framed_len` readable bytes when `framed_len > 0`.
        let framed = unsafe { ffi_slice(framed_ptr, framed_len) }.ok_or(STATUS_ERROR)?;
        let pat_str = std::str::from_utf8(pat_bytes).map_err(|_| STATUS_ERROR)?;
        match regex_batch::filter_lines_batch(pat_str, framed) {
            BatchRegexOutcome::Matched(flags) => Ok(leak_boxed_bytes(flags)),
            BatchRegexOutcome::FallbackNeeded => Err(STATUS_FALLBACK_NEEDED),
            BatchRegexOutcome::InvalidInput => Err(STATUS_ERROR),
        }
    }));

    match res {
        Ok(Ok((raw, flen))) => {
            // SAFETY: `out_ptr` and `out_len` were validated non-null at entry.
            unsafe {
                *out_ptr = raw;
                *out_len = flen;
            }
            STATUS_OK
        }
        Ok(Err(code)) => code,
        Err(_) => STATUS_ERROR,
    }
}

/// Frees a byte buffer previously allocated by `v2rayn_fast_*`.
///
/// # Safety
/// `ptr` and `len` must match an allocation returned by `v2rayn_fast_*` and must be freed at most once.
#[unsafe(no_mangle)]
// SAFETY: Exported C ABI symbol; caller passes exact `(ptr, len)` returned from `leak_boxed_bytes`.
pub unsafe extern "C" fn v2rayn_fast_free(ptr: *mut u8, len: usize) {
    let _ = catch_unwind(AssertUnwindSafe(|| {
        if !ptr.is_null() && len > 0 {
            // SAFETY: Non-null `ptr` with `len > 0` originated from `Box::into_raw(Vec::into_boxed_slice)`
            // in `leak_boxed_bytes` and is freed at most once.
            drop(unsafe { Box::from_raw(ptr::slice_from_raw_parts_mut(ptr, len)) });
        }
    }));
}

#[cfg(test)]
mod tests {
    use super::*;

    fn frame_strings(items: &[&str]) -> Vec<u8> {
        let mut buf = Vec::new();
        buf.extend_from_slice(&(u32::try_from(items.len()).unwrap()).to_le_bytes());
        for s in items {
            buf.extend_from_slice(&(u32::try_from(s.len()).unwrap()).to_le_bytes());
            buf.extend_from_slice(s.as_bytes());
        }
        buf
    }

    #[test]
    fn ffi_slice_null_zero_and_empty_box_are_safe() {
        // SAFETY: `len == 0` allows null pointer without calling `slice::from_raw_parts(null, 0)`.
        let empty = unsafe { ffi_slice(ptr::null(), 0) };
        assert_eq!(empty, Some(&[][..]));

        // SAFETY: `len > 0` with null pointer is safely rejected.
        let bad = unsafe { ffi_slice(ptr::null(), 4) };
        assert!(bad.is_none());

        let (raw, len) = leak_boxed_bytes(Vec::new());
        assert!(raw.is_null());
        assert_eq!(len, 0);
        // SAFETY: Passing `(null, 0)` to `v2rayn_fast_free` is a safe no-op.
        unsafe { v2rayn_fast_free(raw, len) };
    }

    #[test]
    fn malformed_count_header_rejected_before_oom() {
        let bogus = [0xFFu8, 0xFF, 0xFF, 0xFF, 0, 0, 0, 0];
        assert!(matches!(
            regex_batch::filter_lines_batch("", &bogus),
            BatchRegexOutcome::InvalidInput
        ));
        assert!(matches!(
            regex_batch::classify_patterns_batch(&bogus, &bogus),
            BatchRegexOutcome::InvalidInput
        ));
    }

    #[test]
    fn preprocess_subscription_handles_bom_comments_dedup_and_inner_uri() {
        // "\u{feff}# header\nvless://u@a.com:443#HK\nvless://u@a.com:443#HK\nv2rayn://masque/abc\n"
        // Base64 of that exact UTF-8 payload (URL-safe, unpadded):
        let plain = "\u{feff}# profile-title: test\r\nvless://u@a.com:443#HK\r\nvless://u@a.com:443#HK\r\nv2rayn://masque/abc\r\n";
        let alphabet = b"ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_";
        let mut b64 = String::new();
        let bytes = plain.as_bytes();
        let mut i = 0;
        while i < bytes.len() {
            let b0 = bytes[i];
            let b1 = if i + 1 < bytes.len() { bytes[i + 1] } else { 0 };
            let b2 = if i + 2 < bytes.len() { bytes[i + 2] } else { 0 };
            b64.push(alphabet[(b0 >> 2) as usize] as char);
            b64.push(alphabet[(((b0 & 0x03) << 4) | (b1 >> 4)) as usize] as char);
            if i + 1 < bytes.len() {
                b64.push(alphabet[(((b1 & 0x0F) << 2) | (b2 >> 6)) as usize] as char);
            }
            if i + 2 < bytes.len() {
                b64.push(alphabet[(b2 & 0x3F) as usize] as char);
            }
            i += 3;
        }

        let out =
            subscription::preprocess_subscription(b64.as_bytes(), LineDedup::Enabled).unwrap();
        assert_eq!(out[0], 1); // has_inner_uri == 1
        let share_cnt = u32::from_le_bytes([out[1], out[2], out[3], out[4]]);
        let line_cnt = u32::from_le_bytes([out[5], out[6], out[7], out[8]]);
        assert_eq!(share_cnt, 1); // duplicate vless:// deduplicated
        assert_eq!(line_cnt, 3); // comment + 1 vless + 1 v2rayn
    }

    #[test]
    fn clash_patcher_handles_bom_col0_seq_empty_null_secret_and_fallbacks() {
        let yaml = "\u{feff}port: 7890\nsecret: \"\"\nproxies:\n- name: hk1\n  type: vless\n  ws-opts:\n    path: /ws?a=1&b=2\nrules:\n- DOMAIN-SUFFIX,*.google.com,PROXY\n- MATCH,DIRECT";
        let spec = ClashPatchSpec {
            mixed_port: 10808,
            log_level: "warning".to_owned(),
            external_controller: "127.0.0.1:9090".to_owned(),
            default_secret: "gen-secret-123".to_owned(),
            allow_lan: true,
            enable_ipv6: false,
            default_mode: "Rule".to_owned(),
            tun_block_yaml: None,
        };

        let res = clash_yaml::patch_clash_yaml_fast(yaml, &spec).unwrap();
        assert_eq!(res.effective_secret, "gen-secret-123");
        assert!(res.patched_yaml.contains("secret: \"gen-secret-123\"\n"));
        assert!(
            res.patched_yaml
                .contains("- MATCH,DIRECT\nmixed-port: 10808\n")
        );
        assert!(res.patched_yaml.contains("bind-address: '*'\n"));

        // Unquoted `~` / `null` treated as absent:
        let yaml_tilde = "secret: ~\nproxies: []\n";
        let res_tilde = clash_yaml::patch_clash_yaml_fast(yaml_tilde, &spec).unwrap();
        assert_eq!(res_tilde.effective_secret, "gen-secret-123");

        // User secret with `#` inside quotes preserved:
        let yaml_user = "secret: \"my # secret\"\nproxies: []\n";
        let res_user = clash_yaml::patch_clash_yaml_fast(yaml_user, &spec).unwrap();
        assert_eq!(res_user.effective_secret, "my # secret");
        assert!(res_user.patched_yaml.contains("secret: \"my # secret\"\n"));

        // Anchors, `...`, `---`, `%YAML`, block scalar, escaped quote in secret all return None (-2):
        assert!(
            clash_yaml::patch_clash_yaml_fast("proxies:\n  - &p1 { name: a }\n", &spec).is_none()
        );
        assert!(clash_yaml::patch_clash_yaml_fast("proxies: []\n...\n", &spec).is_none());
        assert!(clash_yaml::patch_clash_yaml_fast("---\nproxies: []\n", &spec).is_none());
        assert!(clash_yaml::patch_clash_yaml_fast("%YAML 1.2\nproxies: []\n", &spec).is_none());
        assert!(clash_yaml::patch_clash_yaml_fast("\"mixed-port\": 7890\n", &spec).is_none());
        assert!(clash_yaml::patch_clash_yaml_fast("secret: |\n  abc\n", &spec).is_none());
        assert!(clash_yaml::patch_clash_yaml_fast("secret: \"a\\\"b\"\n", &spec).is_none());
    }

    #[test]
    fn dynamic_patterns_and_filter_lines_match_dotnet_semantics() {
        let patterns = frame_strings(&[
            r"剩余|过期|[Rr]emaining",
            r"日本|\b[Jj][Pp]\b",
            r"香港|\b[Hh][Kk]\b",
        ]);
        let remarks = frame_strings(&["🇭🇰 HK 香港 IPLC", "🇯🇵 JP 剩余流量 50G", "\u{3000}"]);
        let out = match regex_batch::classify_patterns_batch(&patterns, &remarks) {
            BatchRegexOutcome::Matched(v) => v,
            _ => Vec::new(),
        };
        assert_eq!(out.len(), 12);
        assert_eq!(u32::from_le_bytes([out[0], out[1], out[2], out[3]]), 1 << 1);
        assert_eq!(u32::from_le_bytes([out[4], out[5], out[6], out[7]]), 0);
        assert_eq!(u32::from_le_bytes([out[8], out[9], out[10], out[11]]), 0);

        // Unicode whitespace input returns 0; lookaround and `$` with `\n` return FallbackNeeded:
        let lines = frame_strings(&["\u{3000}", "error timeout", "ok\n"]);
        let flags = match regex_batch::filter_lines_batch(".*", &lines) {
            BatchRegexOutcome::Matched(v) => v,
            _ => Vec::new(),
        };
        assert_eq!(flags, vec![0, 1, 1]);

        assert!(matches!(
            regex_batch::filter_lines_batch("^(?!.*debug).*$", &lines),
            BatchRegexOutcome::FallbackNeeded
        ));
        assert!(matches!(
            regex_batch::filter_lines_batch("^ok$", &lines),
            BatchRegexOutcome::FallbackNeeded
        ));
    }
}
