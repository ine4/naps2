//! Rebuild ruled, underlined and borderless tables from Tesseract TSV.
use std::{collections::BTreeMap, panic::catch_unwind, slice};
type Grid = (Vec<i32>, Vec<i32>);
type Header = (i32, Vec<(i32, i32)>);
type Word<'a> = (i32, i32, i32, i32, &'a str);

fn median(mut v: Vec<i32>) -> i32 {
    v.sort_unstable();
    ((v[v.len() / 2] + v[(v.len() - 1) / 2]) / 2).max(1)
}

fn table(mut rows: Vec<Vec<String>>) -> String {
    let mut widths = vec![3; rows[0].len()];
    for row in &mut rows {
        for (cell, width) in row.iter_mut().zip(&mut widths) {
            *cell = cell.replace('\\', "\\\\").replace('|', "\\|");
            *width = (*width).max(cell.chars().count());
        }
    }
    rows.insert(1, widths.iter().map(|&n| "-".repeat(n)).collect());
    rows.iter()
        .map(|row| {
            let cells = row
                .iter()
                .zip(&widths)
                .map(|(s, w)| format!("{s:<w$}"))
                .collect::<Vec<_>>();
            format!("| {} |", cells.join(" | "))
        })
        .collect::<Vec<_>>()
        .join("\n")
}

fn append(cell: &mut String, word: &str) {
    if !cell.is_empty() {
        cell.push(' ');
    }
    cell.push_str(word);
}

fn clean_amount(cell: &mut String) {
    if let Some((value, "’" | "‘" | "'")) = cell.rsplit_once(' ') {
        if let Some((whole, cents)) = value
            .strip_prefix(['$', '€', '£'])
            .and_then(|s| s.split_once('.'))
        {
            if !whole.is_empty()
                && whole.chars().all(|c| c.is_ascii_digit() || c == ',')
                && cents.len() == 2
                && cents.bytes().all(|c| c.is_ascii_digit())
            {
                cell.truncate(value.len());
            }
        }
    }
}

fn layout(tsv: &str, grids: Vec<Grid>, headers: Vec<Header>) -> Option<String> {
    let mut blocks = Vec::new();
    let mut lines = BTreeMap::<_, Vec<Word>>::new();
    let mut cells = Vec::new();
    for (xs, ys) in &grids {
        if xs.len() < 2 || ys.len() < 2 || xs.len() * ys.len() > 1_000_000 {
            return None;
        }
        cells.push(vec![vec![String::new(); xs.len() - 1]; ys.len() - 1]);
    }
    'records: for row in tsv.lines().skip(1) {
        let f: Vec<_> = row.splitn(12, '\t').collect();
        if f.len() != 12 || f[0] != "5" || f[11].trim().is_empty() {
            continue;
        }
        let word = f[11].trim();
        let [x, y, w, h]: [i32; 4] = [
            f[6].parse().ok()?,
            f[7].parse().ok()?,
            f[8].parse().ok()?,
            f[9].parse().ok()?,
        ];
        if w.max(h) <= 3 && f[10].parse::<f64>().ok()? < 10.0 {
            continue;
        }
        // Double coordinates so centers landing on half pixels remain exact.
        let (cx, cy) = (2 * x + w, 2 * y + h);
        for ((xs, ys), grid) in grids.iter().zip(&mut cells) {
            let i = xs.partition_point(|a| 2 * a <= cx);
            let j = ys.partition_point(|a| 2 * a <= cy);
            if i > 0 && i < xs.len() && j > 0 && j < ys.len() {
                if !(5 * w < h && xs.iter().any(|a| (cx - 2 * a).abs() <= 2 * w.max(4))) {
                    append(&mut grid[j - 1][i - 1], word);
                }
                continue 'records;
            }
        }
        if word != "|" {
            lines
                .entry([f[1], f[2], f[3], f[4]])
                .or_default()
                .push((x, y, w, h, word));
        }
    }
    for (base, spans) in headers {
        let mut words: Vec<_> = lines
            .values()
            .flatten()
            .map(|&(x, y, w, h, t)| (2 * y + h, x, w, h, t))
            .collect();
        if words.is_empty() {
            break;
        }
        words.sort();
        let size = median(words.iter().map(|v| v.3).collect());
        let start = 10 * base - 16 * size;
        let mut rows: Vec<Vec<Word>> = vec![];
        for v in words {
            if 5 * v.0 < start
                || v.2.max(v.3) * 100 < 38 * size
                || v.4.trim_matches(['~', '_']).is_empty()
            {
                continue;
            }
            if rows.last().is_none_or(|r| 5 * (v.0 - r[0].0) > 7 * size) {
                rows.push(vec![]);
            }
            rows.last_mut()?.push(v);
        }
        if rows.is_empty() || rows[0][0].0 > 2 * base {
            continue;
        }
        let limits: Vec<_> = spans
            .windows(2)
            .map(|p| (p[0].1 + p[1].0).max(2 * (p[1].0 - size)))
            .collect();
        let mut records = vec![];
        let mut prev = None;
        for mut row in rows {
            let cy = row[0].0;
            if prev.is_some_and(|y| cy - y > 6 * size) {
                break;
            }
            row.sort_by_key(|v| v.1);
            let mut fields = vec![String::new(); spans.len()];
            for (_, x, w, _, t) in row {
                let col = limits.partition_point(|&a| a <= 2 * x + w);
                append(fields.get_mut(col)?, t);
            }
            if fields.iter().filter(|v| !v.is_empty()).count() * 5 < 15.max(fields.len() * 2) {
                break;
            }
            fields.iter_mut().for_each(clean_amount);
            records.push(fields);
            prev = Some(cy);
        }
        if records.len() >= 3 {
            let end = 5 * prev? + 7 * size;
            lines.retain(|_, v| {
                v.retain(|w| !(start..=end).contains(&(5 * (2 * w.1 + w.3))));
                !v.is_empty()
            });
            blocks.push((base, table(records)));
        }
    }
    for ((_, ys), rows) in grids.into_iter().zip(cells) {
        if rows.iter().flatten().any(|s| !s.is_empty()) {
            blocks.push((ys[0], table(rows)));
        }
    }
    let mut text = vec![];
    for mut words in lines.into_values() {
        words.sort();
        let top = words.iter().map(|w| w.1).min()?;
        let height = median(words.iter().map(|w| w.3).collect());
        let mut fields = vec![];
        let mut end = None;
        for (x, _, w, _, word) in words {
            if end.is_none_or(|e| 2 * (x - e) > 3 * height) {
                fields.push((x, String::new()));
            }
            append(&mut fields.last_mut()?.1, word);
            end = Some(x + w);
        }
        text.push((top, height, fields));
    }
    text.sort();
    let mut i = 0;
    while i < text.len() {
        let (top, h, fields) = &text[i];
        let mut j = i + 1;
        while fields.len() >= 2 && j < text.len() {
            let (y, _, other) = &text[j];
            if y - text[j - 1].0 > 4 * h
                || fields.len() != other.len()
                || fields
                    .iter()
                    .zip(other)
                    .any(|(a, b)| (a.0 - b.0).abs() > *h)
            {
                break;
            }
            j += 1;
        }
        if j - i >= 3 {
            blocks.push((
                *top,
                table(
                    text[i..j]
                        .iter()
                        .map(|r| r.2.iter().map(|v| v.1.clone()).collect())
                        .collect(),
                ),
            ));
            i = j;
        } else {
            blocks.push((
                *top,
                fields
                    .iter()
                    .map(|v| v.1.as_str())
                    .collect::<Vec<_>>()
                    .join(" "),
            ));
            i += 1;
        }
    }
    blocks.sort();
    Some(
        blocks
            .into_iter()
            .map(|b| b.1)
            .collect::<Vec<_>>()
            .join("\n\n"),
    )
}

/// # Safety
/// Input must be readable for len bytes and out must point to writable length storage.
/// Release the returned buffer with scan_free.
#[no_mangle]
pub unsafe extern "C" fn scan_markdown(ptr: *const u8, len: usize, out: *mut usize) -> *mut u8 {
    if ptr.is_null() || out.is_null() || len > isize::MAX as usize {
        return std::ptr::null_mut();
    }
    let result = catch_unwind(|| {
        let (tsv, grids, headers): (String, Vec<Grid>, Vec<Header>) =
            serde_json::from_slice(slice::from_raw_parts(ptr, len)).ok()?;
        layout(&tsv, grids, headers)
    });
    if let Ok(Some(s)) = result {
        *out = s.len();
        Box::into_raw(s.into_bytes().into_boxed_slice()) as *mut u8
    } else {
        std::ptr::null_mut()
    }
}
