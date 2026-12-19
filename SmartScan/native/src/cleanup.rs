use std::{panic::catch_unwind, slice, sync::OnceLock, thread};

fn parallel(data: &mut [u8], row: usize, f: impl Fn(usize, &mut [u8]) + Sync) {
    let threads = thread::available_parallelism()
        .map_or(1, |n| n.get())
        .min(16);
    let chunk = (data.len() / row).div_ceil(threads) * row;
    thread::scope(|scope| {
        for (i, part) in data.chunks_mut(chunk).enumerate() {
            let work = &f;
            scope.spawn(move || work(i * chunk, part));
        }
    });
}

/// # Safety
/// The three disjoint buffers must hold n BGR pixels, n lighting bytes and n BGR pixels respectively.
#[no_mangle]
pub unsafe extern "C" fn scan_shadow(
    src: *const u8,
    light: *const u8,
    dst: *mut u8,
    n: usize,
) -> i32 {
    if src.is_null() || light.is_null() || dst.is_null() || n == 0 || n > isize::MAX as usize / 3 {
        return 0;
    }
    catch_unwind(|| {
        static TABLE: OnceLock<Vec<u8>> = OnceLock::new();
        let lut = TABLE.get_or_init(|| {
            (0..65536)
                .map(|i| {
                    let illumination = (i >> 8).max(155);
                    (249.0 * (i & 255) as f64 / illumination as f64).round_ties_even() as u8
                })
                .collect()
        });
        let src = slice::from_raw_parts(src, 3 * n);
        let light = slice::from_raw_parts(light, n);
        parallel(slice::from_raw_parts_mut(dst, 3 * n), 3, |offset, part| {
            for ((out, pixel), &l) in part
                .chunks_exact_mut(3)
                .zip(src[offset..].chunks_exact(3))
                .zip(&light[offset / 3..])
            {
                for c in 0..3 {
                    out[c] = lut[l as usize * 256 + pixel[c] as usize];
                }
            }
        });
    })
    .is_ok() as i32
}

fn contrast(pixel: &mut [u8], tables: &[u8], scale: &[i32]) {
    let [b, g, r] = [pixel[0] as i32, pixel[1] as i32, pixel[2] as i32];
    let chroma = b.max(g).max(r) - b.min(g).min(r);
    if !scale.is_empty() && chroma < 48 {
        let lum = (114 * b + 587 * g + 299 * r) / 1000;
        let new_lum = tables[768 + lum as usize] as i32;
        let weight = (chroma - 16).max(0) * 8;
        for c in 0..3 {
            let v = pixel[c] as i32;
            let adjusted = (new_lum + (((v - lum) * scale[lum as usize]) >> 8)).clamp(0, 255);
            pixel[c] = ((adjusted * (256 - weight) + tables[c * 256 + v as usize] as i32 * weight)
                >> 8) as u8;
        }
    } else {
        for c in 0..3 {
            pixel[c] = tables[256 * c + pixel[c] as usize];
        }
    }
}

fn bilateral(src: &[u8], dst: &mut [u8], stride: usize, width: usize, channels: usize) {
    let height = src.len() / stride;
    let spatial: [u32; 225] = std::array::from_fn(|i| {
        let (x, y) = ((i % 15) as i32 - 7, (i / 15) as i32 - 7);
        ((1. - ((x * x + y * y) as f64).sqrt() / 98_f64.sqrt()) * 256.) as u32
    });
    #[cfg(target_arch = "x86_64")]
    if is_x86_feature_detected!("avx2") && width > 15 && height > 15 {
        // Pad each 15-wide kernel row with a zero-weight lane.
        let weights: [i16; 240] = std::array::from_fn(|i| {
            if i % 16 == 15 {
                0
            } else {
                spatial[i / 16 * 15 + i % 16] as i16
            }
        });
        parallel(dst, stride, |offset, part| unsafe {
            filter_avx2(src, part, offset, stride, width, channels, &weights)
        });
        return;
    }
    parallel(dst, stride, |offset, part| {
        part.copy_from_slice(&src[offset..offset + part.len()]);
        for (j, row) in part.chunks_exact_mut(stride).enumerate() {
            let y = offset / stride + j;
            if y <= 7 || y + 7 >= height {
                continue;
            }
            for x in 8..width.saturating_sub(7) {
                let pixel = &mut row[x * channels..][..3];
                let center = pixel[0] as u32 + pixel[1] as u32 + pixel[2] as u32;
                if center == 765 {
                    continue;
                }
                let mut sums = [0u32; 3];
                let mut total = 0;
                for dy in 0..15 {
                    let start = (y + dy - 7) * stride + (x - 7) * channels;
                    let line = &src[start..start + 15 * channels];
                    for (p, &distance) in line.chunks_exact(channels).zip(&spatial[dy * 15..]) {
                        let diff = center.abs_diff(p[0] as u32 + p[1] as u32 + p[2] as u32);
                        let weight = distance * 32u32.saturating_sub(diff / 3);
                        total += weight;
                        for c in 0..3 {
                            sums[c] += weight * p[c] as u32;
                        }
                    }
                }
                for c in 0..3 {
                    pixel[c] = (sums[c] / total) as u8;
                }
            }
        }
    });
}

/// # Safety
/// Source and destination are disjoint stride*h buffers. tables contains four
/// 256-byte curves (B,G,R,luminance); optional scale contains 256 i32 entries.
#[no_mangle]
pub unsafe extern "C" fn scan_correct(
    src: *const u8,
    dst: *mut u8,
    stride: u32,
    w: u32,
    h: u32,
    channels: u32,
    tables: *const u8,
    scale: *const i32,
) -> i32 {
    if src.is_null()
        || dst.is_null()
        || tables.is_null()
        || w == 0
        || h == 0
        || !matches!(channels, 3 | 4)
        || (stride as u64) < w as u64 * channels as u64
        || stride as u64 * h as u64 > isize::MAX as u64
    {
        return 0;
    }
    catch_unwind(|| {
        let (stride, w, h, c) = (stride as usize, w as usize, h as usize, channels as usize);
        let src = slice::from_raw_parts(src, stride * h);
        let dst = slice::from_raw_parts_mut(dst, stride * h);
        let tables = slice::from_raw_parts(tables, 1024);
        let scale = if scale.is_null() {
            &[]
        } else {
            slice::from_raw_parts(scale, 256)
        };
        let mut corrected = src.to_vec();
        parallel(&mut corrected, stride, |_, part| {
            for row in part.chunks_exact_mut(stride) {
                for pixel in row[..w * c].chunks_exact_mut(c) {
                    contrast(pixel, tables, scale);
                }
            }
        });
        bilateral(&corrected, dst, stride, w, c);
    })
    .is_ok() as i32
}

// Process all 15 neighbors in a kernel row in one vector. Cache only the 15
// source rows in use by this thread, with one guard pixel per channel.
#[cfg(target_arch = "x86_64")]
#[target_feature(enable = "avx2")]
unsafe fn filter_avx2(
    src: &[u8],
    part: &mut [u8],
    offset: usize,
    stride: usize,
    width: usize,
    c: usize,
    weights: &[i16; 240],
) {
    use std::arch::x86_64::*;
    part.copy_from_slice(&src[offset..offset + part.len()]);
    let pitch = width + 1;
    let mut cache = vec![0i16; 15 * 4 * pitch];
    let mut next = 0;
    for (j, row) in part.chunks_exact_mut(stride).enumerate() {
        let y = offset / stride + j;
        if y <= 7 || y + 7 >= src.len() / stride {
            continue;
        }
        for sy in next.max(y - 7)..=y + 7 {
            let line = &mut cache[sy % 15 * 4 * pitch..];
            for (i, p) in src[sy * stride..sy * stride + width * c]
                .chunks_exact(c)
                .enumerate()
            {
                line[i] = p[0] as i16;
                line[i + pitch] = p[1] as i16;
                line[i + 2 * pitch] = p[2] as i16;
                line[i + 3 * pitch] = line[i] + line[i + pitch] + line[i + 2 * pitch];
            }
        }
        next = y + 8;
        let starts: [usize; 15] = std::array::from_fn(|i| (y + i - 7) % 15 * 4 * pitch);
        for x in 8..width - 7 {
            let pixel = &mut row[x * c..][..3];
            let center = pixel[0] as i16 + pixel[1] as i16 + pixel[2] as i16;
            if center == 765 {
                continue;
            }
            let mut totals = [_mm256_setzero_si256(); 4];
            for (i, start) in starts.iter().enumerate() {
                let p = cache.as_ptr().add(start + x - 7);
                let sums = _mm256_loadu_si256(p.add(3 * pitch).cast());
                let diff = _mm256_abs_epi16(_mm256_sub_epi16(sums, _mm256_set1_epi16(center)));
                // Exact floor(diff/3) on the full 0..765 range.
                let d = _mm256_mulhi_epu16(diff, _mm256_set1_epi16(21846));
                let w = _mm256_mullo_epi16(
                    _mm256_subs_epu16(_mm256_set1_epi16(32), d),
                    _mm256_loadu_si256(weights.as_ptr().add(i * 16).cast()),
                );
                for k in 0..4 {
                    let values = if k == 3 {
                        _mm256_set1_epi16(1)
                    } else {
                        _mm256_loadu_si256(p.add(k * pitch).cast())
                    };
                    totals[k] = _mm256_add_epi32(totals[k], _mm256_madd_epi16(values, w));
                }
            }
            let sums = totals.map(|v| {
                std::mem::transmute::<__m256i, [i32; 8]>(v)
                    .iter()
                    .sum::<i32>()
            });
            for k in 0..3 {
                pixel[k] = (sums[k] / sums[3]) as u8;
            }
        }
    }
}
