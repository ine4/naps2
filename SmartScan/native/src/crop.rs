//! Pixel coordinates are half-open. Keep the full page on ambiguous input.
use std::{panic::catch_unwind, slice};

fn extent(counts: &[usize], threshold: usize) -> Option<(usize, usize)> {
    // Require neighboring ink lines so isolated specks don't set a boundary.
    let run = |w: &[usize]| w.iter().all(|&v| v >= threshold);
    let start = counts.windows(3).position(run)?;
    let end = counts.windows(3).rposition(run)? + 3;
    let pad = (counts.len() / 65).max(4);
    Some((start.saturating_sub(pad), (end + pad).min(counts.len())))
}

fn detect(src: &[u8], stride: usize, w: usize, h: usize, c: usize) -> [usize; 4] {
    let full = [0, 0, w, h];
    if w < 32 || h < 32 {
        return full;
    }
    let mut rows = vec![0; h];
    let mut cols = vec![0; w];
    let ink = |p: &[u8]| (p[0] as u32 * 114 + p[1] as u32 * 587 + p[2] as u32 * 299) < 204000;
    // Ignore continuous scanner-bed bands along the edges of the sheet.
    for (y, row) in src.chunks_exact(stride).enumerate() {
        for (x, p) in row[..w * c].chunks_exact(c).enumerate() {
            if ink(p) {
                rows[y] += 1;
                cols[x] += 1;
            }
        }
    }
    let Some(left) = cols.iter().position(|v| v * 10 < h * 9) else {
        return full;
    };
    let right = cols.iter().rposition(|v| v * 10 < h * 9).unwrap() + 1;
    let Some(top) = rows.iter().position(|v| v * 10 < w * 9) else {
        return full;
    };
    let bottom = rows.iter().rposition(|v| v * 10 < w * 9).unwrap() + 1;
    if right - left < w / 5 || bottom - top < h / 5 {
        return full;
    }
    // Ignore scanner seams and the narrow triangular fringe left by deskew.
    // The final padding exceeds this guard so nearby text still reaches the edge.
    let guard_x = w / 90;
    let guard_y = h / 90;
    {
        rows.fill(0);
        cols.fill(0);
        for y in top.max(guard_y)..bottom.min(h - guard_y) {
            let start = left.max(guard_x);
            let line = &src[y * stride..][start * c..right.min(w - guard_x) * c];
            for (i, p) in line.chunks_exact(c).enumerate() {
                if ink(p) {
                    rows[y] += 1;
                    cols[start + i] += 1;
                }
            }
        }
    }
    let Some((x0, x1)) = extent(&cols, (h / 400).max(2)) else {
        return full;
    };
    let Some((y0, y1)) = extent(&rows, (w / 400).max(2)) else {
        return full;
    };
    if x1 - x0 < w / 15 || y1 - y0 < h / 30 {
        return full;
    }
    [x0.max(left), y0.max(top), x1.min(right), y1.min(bottom)]
}

/// # Safety
/// src contains stride*h readable BGR(A) bytes. bounds points to four writable i32s.
#[no_mangle]
pub unsafe extern "C" fn scan_detect_crop(
    src: *const u8,
    stride: u32,
    w: u32,
    h: u32,
    c: u32,
    bounds: *mut i32,
) -> i32 {
    if src.is_null()
        || bounds.is_null()
        || !matches!(c, 3 | 4)
        || w == 0
        || h == 0
        || w > 100000
        || h > 100000
        || stride < w * c
        || stride as u64 * h as u64 > isize::MAX as u64
    {
        return 0;
    }
    catch_unwind(|| {
        let data = slice::from_raw_parts(src, stride as usize * h as usize);
        let result = detect(data, stride as usize, w as usize, h as usize, c as usize);
        for (i, v) in result.into_iter().enumerate() {
            *bounds.add(i) = v as i32;
        }
    })
    .is_ok() as i32
}

/// # Safety
/// The disjoint buffers hold stride*h and dst_stride*height bytes respectively.
/// Copy whole pixels without resampling or changing alpha.
#[no_mangle]
pub unsafe extern "C" fn scan_crop(
    src: *const u8,
    stride: u32,
    w: u32,
    h: u32,
    c: u32,
    dst: *mut u8,
    dst_stride: u32,
    x: u32,
    y: u32,
    width: u32,
    height: u32,
) -> i32 {
    if src.is_null()
        || dst.is_null()
        || !matches!(c, 3 | 4)
        || width == 0
        || height == 0
        || w > 100000
        || h > 100000
        || x > w
        || y > h
        || width > w - x
        || height > h - y
        || stride < w * c
        || dst_stride < width * c
        || stride as u64 * h as u64 > isize::MAX as u64
        || dst_stride as u64 * height as u64 > isize::MAX as u64
    {
        return 0;
    }
    for row in 0..height as usize {
        let offset = (row + y as usize) * stride as usize + (x * c) as usize;
        std::ptr::copy_nonoverlapping(
            src.add(offset),
            dst.add(row * dst_stride as usize),
            (width * c) as usize,
        );
    }
    1
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn bounds_preserve_content_and_skip_noise() {
        let mut page = vec![255; 300 * 160];
        assert_eq!(detect(&page, 300, 100, 160, 3), [0, 0, 100, 160]);
        page[6..9].fill(0);
        for y in 30..110 {
            page[y * 300 + 60..y * 300 + 240].fill(0);
        }
        assert_eq!(detect(&page, 300, 100, 160, 3), [16, 26, 84, 114]);
        for row in page.chunks_exact_mut(300) {
            row[..24].fill(0);
        }
        assert_eq!(detect(&page, 300, 100, 160, 3), [16, 26, 84, 114]);
    }

    #[test]
    fn scanner_fringe_does_not_pin_crop_to_full_page() {
        let mut page = vec![255; 600 * 400];
        for row in page.chunks_exact_mut(600) {
            row[..3].fill(0);
        }
        page[600..1200].fill(0);
        for y in 50..140 {
            page[y * 600 + 60..y * 600 + 540].fill(0);
        }
        assert_eq!(detect(&page, 600, 200, 400, 3), [16, 44, 184, 146]);
    }

    #[test]
    fn exact_crop_and_reject_invalid_bounds() {
        let src: Vec<u8> = (0..36).collect();
        let mut dst = [0; 16];
        unsafe {
            assert_eq!(
                scan_crop(src.as_ptr(), 12, 3, 3, 3, dst.as_mut_ptr(), 8, 1, 1, 2, 2),
                1
            );
            assert_eq!(&dst[0..6], &src[15..21]);
            assert_eq!(&dst[8..14], &src[27..33]);
            assert_eq!(
                scan_crop(src.as_ptr(), 12, 3, 3, 3, dst.as_mut_ptr(), 8, 2, 1, 2, 2),
                0
            );
        }
    }
}
