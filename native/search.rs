//! Daybreak's in-memory filename matcher. No file, network or process access.
//! The host owns every buffer and pins it for one synchronous call. Non-ASCII
//! rows are marked with length zero and scored by the Unicode reference path.
use std::slice;

#[repr(C)]
#[derive(Clone, Copy, Default)]
pub struct Row {
    letters: u64,
    folders: u64,
    start: u32,
    directory: u16,
    scope: u16,
    len: u16,
    stem: u16,
    count: u16,
    reserved: u16,
}

const _: () = assert!(std::mem::size_of::<Row>() == 32);
const ABI: u32 = 0x0001_0020;
#[no_mangle]
pub extern "C" fn daybreak_search_abi() -> u32 {
    ABI
}

fn mask(text: &[u8]) -> u64 {
    text.iter().fold(0, |bits, c| bits | (1u64 << (c & 63)))
}

// Each row holds a path followed by space for one pair of byte offsets per
// character. Split before case folding so XMLReader and v2Beta retain edges.
fn prepare(row: &mut Row, bytes: &mut [u8]) -> Option<()> {
    let n = row.len as usize;
    if n == 0 {
        return Some(());
    }
    if n > 255 || row.scope > row.directory {
        return None;
    }
    let start = row.start as usize;
    let d = row.directory as usize;
    let block = bytes.get_mut(start..start + d + n * 3)?;
    let (path, pairs) = block.split_at_mut(d + n);
    if !path.is_ascii() {
        return None;
    }
    let name = &path[d..];
    let stem = name.iter().rposition(|&c| c == b'.').filter(|&i| i > 0).unwrap_or(n);
    let mut begin = None;
    let mut count = 0;
    for i in 0..=stem {
        let c = if i < stem { name[i] } else { 0 };
        let letter = c.is_ascii_alphanumeric();
        if let Some(a) = begin {
            if !letter
                || c.is_ascii_digit() != name[i - 1].is_ascii_digit()
                || (c.is_ascii_uppercase()
                    && (name[i - 1].is_ascii_lowercase() || (i + 1 < stem && name[i + 1].is_ascii_lowercase())))
            {
                pairs[2 * count] = a as u8;
                pairs[2 * count + 1] = (i - a) as u8;
                count += 1;
                begin = None;
            }
        }
        if letter && begin.is_none() {
            begin = Some(i);
        }
    }
    path.make_ascii_uppercase();
    row.count = count as u16;
    row.stem = stem as u16;
    row.letters = mask(&path[d..]);
    row.folders = mask(&path[..d]);
    Some(())
}

/// # Safety
/// rows and data describe distinct writable allocations for the given lengths.
/// Neither pointer is retained. A nonzero result discards the entire index.
#[no_mangle]
pub unsafe extern "C" fn daybreak_prepare(rows: *mut Row, count: u32, data: *mut u8, size: u32) -> i32 {
    if rows.is_null() || data.is_null() || count > 100_000 || size > 100_663_296 {
        return 1;
    }
    let rows = unsafe { slice::from_raw_parts_mut(rows, count as usize) };
    let data = unsafe { slice::from_raw_parts_mut(data, size as usize) };
    for row in rows {
        if prepare(row, data).is_none() {
            return 2;
        }
    }
    0
}

#[derive(Clone, Copy, Default)]
struct Term<'a> {
    text: &'a [u8],
    letters: u64,
    field: u8,
    negative: bool,
    literal: bool,
    edits: u32,
    path: bool,
}

struct Query<'a> {
    terms: [Term<'a>; 32],
    filters: usize,
    count: usize,
    phrase: &'a [u8],
}

impl<'a> Query<'a> {
    // The managed parser validates syntax, folds case and supplies edit budgets.
    // [number of filters, total count] + repeated [flags, edits, length LE, text]
    // + normalized phrase. No parser or locale differences between hosts.
    fn read(mut b: &'a [u8]) -> Option<Self> {
        let filters = *b.first()? as usize;
        let count = *b.get(1)? as usize;
        if filters > count || count > 32 {
            return None;
        }
        let mut terms = [Term::default(); 32];
        b = &b[2..];
        for (index, term) in terms[..count].iter_mut().enumerate() {
            let flags = *b.first()?;
            let edits = *b.get(1)? as u32;
            let len = u16::from_le_bytes([*b.get(2)?, *b.get(3)?]) as usize;
            let text = b.get(4..4 + len)?;
            let field = flags & 3;
            let negative = flags & 4 != 0;
            if field > 2 || edits > 2 || len == 0 || (field != 0 || negative) != (index < filters) {
                return None;
            }
            *term = Term {
                text,
                letters: mask(text),
                field,
                negative,
                literal: flags & 8 != 0,
                edits,
                path: text.contains(&b'\\'),
            };
            b = &b[4 + len..];
        }
        Some(Self { terms, filters, count, phrase: b })
    }
}

#[inline]
fn locate(text: &[u8], q: &[u8]) -> Option<usize> {
    if q.len() > text.len() {
        return None;
    }
    let first = q[0];
    if q.len() == 1 {
        return text.iter().position(|&c| c == first);
    }
    let end = q.len() - 1;
    (0..text.len() - end).find(|&i| text[i] == first && text[i + end] == q[end] && &text[i..i + q.len()] == q)
}

fn near(a: &[u8], b: &[u8], left: usize) -> bool {
    if a.len().abs_diff(b.len()) > left {
        return false;
    }
    if left == 0 {
        return a == b;
    }
    let common = a.iter().zip(b).take_while(|(x, y)| x == y).count();
    let (a, b) = (&a[common..], &b[common..]);
    if a.is_empty() || b.is_empty() {
        return a.len() + b.len() <= left;
    }
    let k = left - 1;
    near(&a[1..], &b[1..], k)
        || near(&a[1..], b, k)
        || near(a, &b[1..], k)
        || (a.len() > 1 && b.len() > 1 && a[0] == b[1] && a[1] == b[0] && near(&a[2..], &b[2..], k))
}

fn subsequence(stem: &[u8], pairs: &[u8], q: &[u8]) -> u32 {
    if stem.len() < q.len() {
        return 0;
    }
    let mut best = 0;
    let max_gaps = 18.min(q.len() * 2 - 2);
    let stride = max_gaps.min(7) + 1;
    for start in 0..=stem.len() - q.len() {
        if stem[start] != q[0] {
            continue;
        }
        let boundary = start == 0 || pairs.chunks_exact(2).any(|p| p[0] as usize == start);
        if !boundary && q.len() == 3 {
            continue;
        }
        let mut offset = start + 1;
        let mut adjacent = 0;
        for &c in &q[1..] {
            let Some(gap) = stem[offset..stem.len().min(offset + stride)].iter().position(|&v| v == c) else {
                offset = 0;
                break;
            };
            if gap == 0 {
                adjacent += 1;
            }
            offset += gap + 1;
        }
        if offset == 0 {
            continue;
        }
        let gaps = offset - start - q.len();
        if gaps > max_gaps || (!boundary && adjacent < 2) {
            continue;
        }
        let score = 460 + if boundary { 65 } else { 0 } + (adjacent * 9).min(45) - gaps * 8 - start.min(30);
        best = best.max(score as u32);
    }
    if best == 0 {
        0
    } else {
        hit(best, 7)
    }
}

// Low byte indexes FileMatcher's static reason table. Score zero is a miss.
#[inline]
fn hit(score: u32, reason: u32) -> u32 {
    (score << 8) | reason
}

#[inline]
fn score_name(row: &Row, name: &[u8], pairs: &[u8], term: &Term) -> u32 {
    let missing = (term.letters & !row.letters).count_ones();
    if missing > term.edits {
        return 0;
    }
    let q = term.text;
    let stem = &name[..row.stem as usize];
    if missing == 0 {
        if let Some(at) = locate(name, q) {
            if at == 0 {
                if q.len() == name.len() {
                    return hit(1000, 0);
                }
                if q.len() == stem.len() {
                    return hit(980, 1);
                }
                return hit(920 - (name.len() - q.len()).min(30) as u32, 2);
            }
            let mut score = 0;
            for p in pairs.chunks_exact(2) {
                let i = p[0] as usize;
                if i >= at && name[i..].starts_with(q) {
                    if p[1] as usize == q.len() {
                        return hit(875, 3);
                    }
                    score = hit(840, 3);
                }
            }
            if score != 0 {
                return score;
            }
            if q.len() > 1 || term.literal {
                return hit(if at > stem.len() { 690 } else { 755 - at.min(40) as u32 }, 4);
            }
        }
        if term.literal {
            return 0;
        }
        let n = row.count as usize;
        if q.len() >= 2 && n >= q.len() {
            for first in 0..=n - q.len() {
                if (0..q.len()).all(|j| name[pairs[2 * (first + j)] as usize] == q[j]) {
                    return hit(if n == q.len() { 820 } else { 785 }, 5);
                }
            }
        }
    }
    if term.edits > 0 {
        if near(q, stem, 1) {
            return hit(680, 6);
        }
        let mut similar = term.edits == 2 && near(q, stem, 2);
        for pair in pairs.chunks_exact(2) {
            let (a, n) = (pair[0] as usize, pair[1] as usize);
            if n == stem.len() || n.abs_diff(q.len()) > term.edits as usize {
                continue;
            }
            let part = &name[a..a + n];
            if near(q, part, 1) {
                return hit(670, 6);
            }
            similar |= term.edits == 2 && near(q, part, 2);
        }
        if similar {
            return hit(600, 6);
        }
    }
    if missing == 0 && (3..=64).contains(&q.len()) {
        subsequence(stem, pairs, q)
    } else {
        0
    }
}

#[inline]
fn score(row: &Row, data: &[u8], query: &Query) -> u32 {
    if row.len == 0 {
        return 0;
    }
    let start = row.start as usize;
    let end = start + row.directory as usize + row.len as usize;
    let path = &data[start..end];
    let (folder, name) = path.split_at(row.directory as usize);
    for term in &query.terms[..query.filters] {
        let found = match term.field {
            1 => name.len() > term.text.len() && name.ends_with(term.text),
            2 => term.letters & !row.folders == 0 && locate(folder, term.text).is_some(),
            _ => locate(&path[row.scope as usize..], term.text).is_some(),
        };
        if found == term.negative {
            return 0;
        }
    }
    let words = &query.terms[query.filters..query.count];
    if words.is_empty() {
        return hit(1, if query.filters == 0 { 8 } else { 9 });
    }
    let phrase = query.phrase;
    if !phrase.is_empty() {
        if name == phrase {
            return hit(1000, 0);
        }
        if &name[..row.stem as usize] == phrase {
            return hit(980, 1);
        }
    }
    let pairs = &data[end..end + row.count as usize * 2];
    let mut folders = 0;
    let mut total = 0;
    for term in words {
        let mut value = score_name(row, name, pairs, term);
        if value == 0 {
            if term.path {
                if locate(path, term.text).is_none() {
                    return 0;
                }
                value = hit(940, 10);
            } else {
                if (!term.literal && term.text.len() < 3)
                    || term.letters & !row.folders != 0
                    || locate(&folder[row.scope as usize..], term.text).is_none()
                {
                    return 0;
                }
                value = hit(280, 11);
            }
            folders += 1;
        }
        if words.len() == 1 {
            return value;
        }
        total += value >> 8;
    }
    if let Some(at) = locate(name, phrase) {
        return if at == 0 { hit(930, 2) } else { hit(850, 12) };
    }
    hit(
        total / words.len() as u32,
        if folders == 0 {
            13
        } else if folders == words.len() {
            11
        } else {
            14
        },
    )
}

/// # Safety
/// rows and data are immutable slices from a successful prepare call. The
/// query is a read-only buffer. Output is an exclusive, count-element array.
#[no_mangle]
pub unsafe extern "C" fn daybreak_match(
    rows: *const Row,
    count: u32,
    data: *const u8,
    size: u32,
    request: *const u8,
    request_len: u32,
    out: *mut u32,
) -> i32 {
    if rows.is_null()
        || data.is_null()
        || request.is_null()
        || out.is_null()
        || count > 100_000
        || size > 100_663_296
        || request_len > 4096
    {
        return 1;
    }
    let rows = unsafe { slice::from_raw_parts(rows, count as usize) };
    let data = unsafe { slice::from_raw_parts(data, size as usize) };
    let Some(q) = Query::read(unsafe { slice::from_raw_parts(request, request_len as usize) }) else {
        return 2;
    };
    if q.count - q.filters > 1 && q.phrase.is_empty() {
        return 2;
    }
    let out = unsafe { slice::from_raw_parts_mut(out, count as usize) };
    for (row, dest) in rows.iter().zip(out.iter_mut()) {
        *dest = score(row, data, &q);
    }
    0
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn names_and_typo() {
        let mut data = [0u8; 90];
        data[..16].copy_from_slice(b"BudgetReport.pdf");
        let mut row = Row { len: 16, ..Row::default() };
        prepare(&mut row, &mut data).unwrap();
        assert_eq!(row.count, 2);
        for (text, expected) in
            [("BR", hit(820, 5)), ("BUDGET", hit(910, 2)), ("BUDEGT", hit(670, 6)), ("Z", 0)]
        {
            let mut b = vec![0, 1, 0, 1, text.len() as u8, 0];
            b.extend(text.as_bytes());
            assert_eq!(score(&row, &data, &Query::read(&b).unwrap()), expected);
        }
    }
    #[test]
    fn bounds() {
        let mut b = [0u8; 4];
        assert!(prepare(&mut Row { len: 3, ..Row::default() }, &mut b).is_none());
        assert!(Query::read(&[0, 1, 0, 0, 3, 0, 65]).is_none());
        assert!(Query::read(&[1, 1, 1, 0, 0, 0]).is_none());
        assert!(near(b"FIEL", b"FILE", 1));
        assert!(!near(b"PLAN", b"DEMO", 2));
    }
}
