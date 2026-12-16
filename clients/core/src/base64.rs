//! Base64 (standard alphabet, padded) for the PCM payloads the GUI and the
//! engine exchange: voice in arrives as `audio.chunk.pcm`, voice out leaves as
//! `audio.out.pcm`. The alphabet is 64 bytes of table; a crate for it would
//! be a dependency the engine does not otherwise need.

const ALPHABET: &[u8; 64] = b"ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";

pub fn encode(data: &[u8]) -> String {
    let mut out = String::with_capacity(data.len().div_ceil(3) * 4);
    for chunk in data.chunks(3) {
        let b = [chunk[0], *chunk.get(1).unwrap_or(&0), *chunk.get(2).unwrap_or(&0)];
        let n = u32::from(b[0]) << 16 | u32::from(b[1]) << 8 | u32::from(b[2]);
        let six = |i: u32| ALPHABET[(n >> (18 - 6 * i)) as usize & 63] as char;
        out.push(six(0));
        out.push(six(1));
        out.push(if chunk.len() > 1 { six(2) } else { '=' });
        out.push(if chunk.len() > 2 { six(3) } else { '=' });
    }
    out
}

/// Decode what [`encode`] wrote. Padding may be left off (a GUI that streams
/// chunks often does); a length that cannot come from whole bytes is refused.
pub fn decode(text: &str) -> Result<Vec<u8>, String> {
    let mut out = Vec::with_capacity(text.len() / 4 * 3);
    let mut acc: u32 = 0;
    let mut bits = 0u32;
    for c in text.bytes() {
        let v = match c {
            b'A'..=b'Z' => c - b'A',
            b'a'..=b'z' => c - b'a' + 26,
            b'0'..=b'9' => c - b'0' + 52,
            b'+' => 62,
            b'/' => 63,
            b'=' | b'\n' | b'\r' => continue,
            _ => return Err(format!("bad base64 byte {c:#04x}")),
        };
        acc = acc << 6 | u32::from(v);
        bits += 6;
        if bits >= 8 {
            bits -= 8;
            out.push((acc >> bits) as u8);
        }
    }
    if bits >= 6 {
        return Err("bad base64 length".into());
    }
    Ok(out)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn matches_the_rfc_4648_vectors() {
        for (plain, coded) in [
            ("", ""),
            ("f", "Zg=="),
            ("fo", "Zm8="),
            ("foo", "Zm9v"),
            ("foob", "Zm9vYg=="),
            ("fooba", "Zm9vYmE="),
            ("foobar", "Zm9vYmFy"),
        ] {
            assert_eq!(encode(plain.as_bytes()), coded);
            assert_eq!(decode(coded).unwrap(), plain.as_bytes());
        }
    }

    #[test]
    fn round_trips_pcm_and_refuses_rubbish() {
        let pcm: Vec<u8> = (0..=255u8).cycle().take(1000).collect();
        assert_eq!(decode(&encode(&pcm)).unwrap(), pcm);
        assert_eq!(decode("Zm9vYg").unwrap(), b"foob", "padding may be left off");
        assert!(decode("Zm9vY").is_err(), "five characters are not whole bytes");
        assert!(decode("Zm9v*g==").is_err());
    }
}
