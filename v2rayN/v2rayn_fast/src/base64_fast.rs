//! Single-pass 256-byte LUT tolerant Base64 validation and decoding
//! (standard + URL-safe + line-wrapped + optional missing `'='` padding).

const INVALID: u8 = 0xFF;
const SKIP_WS: u8 = 0xFE;
const PAD: u8 = 0xFD;

const LUT: [u8; 256] = build_lut();

const fn build_lut() -> [u8; 256] {
    let mut table = [INVALID; 256];
    let mut c = b'A';
    while c <= b'Z' {
        table[c as usize] = c - b'A';
        c += 1;
    }
    c = b'a';
    while c <= b'z' {
        table[c as usize] = c - b'a' + 26;
        c += 1;
    }
    c = b'0';
    while c <= b'9' {
        table[c as usize] = c - b'0' + 52;
        c += 1;
    }
    table[b'+' as usize] = 62;
    table[b'-' as usize] = 62;
    table[b'/' as usize] = 63;
    table[b'_' as usize] = 63;
    table[b'=' as usize] = PAD;
    table[b' ' as usize] = SKIP_WS;
    table[b'\t' as usize] = SKIP_WS;
    table[b'\r' as usize] = SKIP_WS;
    table[b'\n' as usize] = SKIP_WS;
    table
}

/// Validates tolerant Base64 input in zero allocations and returns the exact decoded byte count.
fn validate_and_measure(slice: &[u8]) -> Option<usize> {
    let mut data_count: usize = 0;
    let mut pad_count: usize = 0;
    let mut seen_pad = false;

    for &b in slice {
        match LUT[b as usize] {
            SKIP_WS => {}
            PAD => {
                seen_pad = true;
                pad_count += 1;
            }
            INVALID => return None,
            _ => {
                if seen_pad {
                    return None;
                }
                data_count += 1;
            }
        }
    }

    if data_count == 0 {
        return None;
    }

    let rem = data_count % 4;
    match rem {
        0 => {
            if pad_count > 0 && pad_count % 4 != 0 {
                return None;
            }
            Some((data_count / 4) * 3)
        }
        1 => None,
        2 => {
            if pad_count > 2 {
                return None;
            }
            Some((data_count / 4) * 3 + 1)
        }
        3 => {
            if pad_count > 1 {
                return None;
            }
            Some((data_count / 4) * 3 + 2)
        }
        _ => None,
    }
}

/// Decodes standard/URL-safe/line-wrapped/unpadded Base64 bytes without intermediate copies.
/// Allocates zero heap bytes when `input` is not valid Base64 (e.g. raw URI list, YAML, or JSON).
pub fn decode_tolerant(input: &[u8]) -> Option<Vec<u8>> {
    let raw = input.strip_prefix(b"\xEF\xBB\xBF").unwrap_or(input);
    let start = raw.iter().position(|b| !b.is_ascii_whitespace())?;
    let end = raw.iter().rposition(|b| !b.is_ascii_whitespace())? + 1;
    let slice = &raw[start..end];

    let exact_len = validate_and_measure(slice)?;
    let mut out = Vec::with_capacity(exact_len);
    let mut quantum: u32 = 0;
    let mut q_len: u8 = 0;

    for &b in slice {
        let v = LUT[b as usize];
        if v < 64 {
            quantum = (quantum << 6) | u32::from(v);
            q_len += 1;
            if q_len == 4 {
                out.push((quantum >> 16) as u8);
                out.push((quantum >> 8) as u8);
                out.push(quantum as u8);
                quantum = 0;
                q_len = 0;
            }
        }
    }

    match q_len {
        2 => out.push((quantum >> 4) as u8),
        3 => {
            out.push((quantum >> 10) as u8);
            out.push((quantum >> 2) as u8);
        }
        _ => {}
    }

    Some(out)
}
