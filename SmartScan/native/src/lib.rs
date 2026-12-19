mod cleanup;
mod crop;
mod layout;
use fast_image_resize::{
    images::{Image, ImageRef},
    FilterType, PixelType, ResizeAlg, ResizeOptions, Resizer,
};
use std::{panic::catch_unwind, slice};

fn encode(
    data: &[u8],
    stride: usize,
    width: u32,
    height: u32,
    channels: usize,
    w: u32,
    h: u32,
) -> Option<Vec<u8>> {
    let (kind, color) = match channels {
        3 => (PixelType::U8x3, png::ColorType::Rgb),
        4 => (PixelType::U8x4, png::ColorType::Rgba),
        _ => return None,
    };
    let row = width as usize * channels;
    if width == 0 || height == 0 || stride < row || w == 0 || h == 0 || w > width || h > height {
        return None;
    }
    let mut pixels = Vec::with_capacity(row * height as usize);
    for line in data.chunks(stride).take(height as usize) {
        pixels.extend_from_slice(line.get(..row)?);
    }
    if pixels.len() != row * height as usize {
        return None;
    }
    if (w, h) != (width, height) {
        let input = ImageRef::new(width, height, &pixels, kind).ok()?;
        let mut out = Image::new(w, h, kind);
        let options =
            ResizeOptions::new().resize_alg(ResizeAlg::Convolution(FilterType::CatmullRom));
        Resizer::new().resize(&input, &mut out, &options).ok()?;
        pixels = out.into_vec();
    }
    // GDI stores the blue component first. Exchange red and blue after resizing.
    for p in pixels.chunks_exact_mut(channels) {
        p.swap(0, 2);
    }
    let mut result = Vec::new();
    let mut encoder = png::Encoder::new(&mut result, w, h);
    // Match GDI color metadata: OpenCV uses it when converting the source to grayscale for OCR.
    encoder.set_source_srgb(png::SrgbRenderingIntent::Perceptual);
    encoder.set_source_gamma(png::ScaledFloat::from_scaled(45455));
    encoder.set_color(color);
    encoder.set_depth(png::BitDepth::Eight);
    encoder.set_compression(png::Compression::Fast);
    let mut writer = encoder.write_header().ok()?;
    writer.write_image_data(&pixels).ok()?;
    writer.finish().ok()?;
    Some(result)
}

/// # Safety
/// The caller owns a read-locked GDI bitmap with positive stride, and a writable
/// length slot. Release a non-null result exactly once using scan_free.
#[no_mangle]
pub unsafe extern "C" fn scan_png(
    ptr: *const u8,
    stride: u32,
    width: u32,
    height: u32,
    channels: u32,
    w: u32,
    h: u32,
    len: *mut usize,
) -> *mut u8 {
    if ptr.is_null() || len.is_null() || height == 0 || stride == 0 {
        return std::ptr::null_mut();
    }
    let size = stride as u64 * height as u64;
    if size > i32::MAX as u64 {
        return std::ptr::null_mut();
    }
    let result = catch_unwind(|| {
        let bytes = slice::from_raw_parts(ptr, size as usize);
        encode(
            bytes,
            stride as usize,
            width,
            height,
            channels as usize,
            w,
            h,
        )
        .map(Vec::into_boxed_slice)
    });
    if let Ok(Some(bytes)) = result {
        *len = bytes.len();
        Box::into_raw(bytes) as *mut u8
    } else {
        std::ptr::null_mut()
    }
}

/// # Safety
/// Both arguments must be the unmodified output of a successful scan_png or scan_markdown call.
#[no_mangle]
pub unsafe extern "C" fn scan_free(ptr: *mut u8, len: usize) {
    if !ptr.is_null() {
        drop(Box::from_raw(std::ptr::slice_from_raw_parts_mut(ptr, len)));
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn channel_order_padding_and_alpha() {
        for channels in [3, 4] {
            let bytes = [1, 2, 3, 4, 5, 6, 7, 8];
            let png = encode(&bytes, 4, 1, 2, channels, 1, 2).unwrap();
            let mut reader = png::Decoder::new(std::io::Cursor::new(png))
                .read_info()
                .unwrap();
            let mut actual = vec![0; channels * 2];
            reader.next_frame(&mut actual).unwrap();
            assert_eq!(
                actual,
                if channels == 3 {
                    vec![3, 2, 1, 7, 6, 5]
                } else {
                    vec![3, 2, 1, 4, 7, 6, 5, 8]
                }
            );
        }
    }
    #[test]
    fn reject_invalid_layout() {
        assert!(encode(&[0; 12], 3, 2, 2, 3, 1, 1).is_none());
        assert!(encode(&[0; 11], 6, 2, 2, 3, 1, 1).is_none());
        assert!(encode(&[0; 12], 6, 2, 2, 3, 0, 1).is_none());
    }
    #[test]
    fn resize_preserves_solid_color() {
        let data = [7, 13, 200].repeat(65 * 35);
        let png = encode(&data, 65 * 3, 65, 35, 3, 13, 7).unwrap();
        let mut reader = png::Decoder::new(std::io::Cursor::new(png))
            .read_info()
            .unwrap();
        let mut actual = vec![0; 13 * 7 * 3];
        reader.next_frame(&mut actual).unwrap();
        assert_eq!(actual, [200, 13, 7].repeat(13 * 7));
    }
}

// The SDK retains peak selection and clustering. Feed the exact same f32
// coefficients and distance-major histogram back to preserve its tie breaking.
fn score(
    data: &[u8],
    stride: usize,
    width: usize,
    height: usize,
    channels: usize,
    margin: usize,
    angles: &[[f32; 2]],
    scores: &mut [i32],
) -> bool {
    let distances = 2 * (width + height);
    if !matches!(channels, 3 | 4)
        || width * channels > stride
        || width < 3
        || height < margin * 2 + 3
        || scores.len() != distances * angles.len()
        || angles.is_empty()
    {
        return false;
    }
    let dark = |i: usize| {
        u32::from(data[i]) * 114 + u32::from(data[i + 1]) * 587 + u32::from(data[i + 2]) * 299
            < 140000
    };
    let mut edges = Vec::new();
    for y in 1 + margin..height - 1 - margin {
        for x in 1..width - 1 {
            let i = stride * y + x * channels;
            if dark(i) && !dark(i + stride) {
                edges.push((x as f32, y as f32));
            }
        }
    }
    let workers = std::thread::available_parallelism().map_or(1, |n| n.get().min(4));
    let chunk = angles.len().div_ceil(workers);
    // Each angle owns its own histogram. No contended increments between workers.
    let mut bins = vec![0i32; scores.len()];
    std::thread::scope(|scope| {
        for (coeff, group) in angles.chunks(chunk).zip(bins.chunks_mut(chunk * distances)) {
            let points = &edges;
            scope.spawn(move || {
                for (&[sin, cos], counts) in coeff.iter().zip(group.chunks_mut(distances)) {
                    for &(x, y) in points {
                        counts[(y * cos - x * sin + width as f32) as usize] += 1;
                    }
                }
            });
        }
    });
    for (i, counts) in bins.chunks(distances).enumerate() {
        for (j, &v) in counts.iter().enumerate() {
            scores[j * angles.len() + i] = v;
        }
    }
    true
}

/// # Safety
/// Input must be locked for stride*height bytes. Coefficients are count pairs of
/// f32. Output must be a separate, writable array of exactly size i32 elements.
#[no_mangle]
pub unsafe extern "C" fn scan_scores(
    ptr: *const u8,
    stride: u32,
    width: u32,
    height: u32,
    channels: u32,
    margin: u32,
    angles: *const [f32; 2],
    count: u32,
    output: *mut i32,
    size: u32,
) -> i32 {
    if ptr.is_null()
        || angles.is_null()
        || output.is_null()
        || stride as u64 * height as u64 > i32::MAX as u64
        || width as u64 * height as u64 > 120_000_000
        || count > 1024
        || size > 32_000_000
    {
        return 0;
    }
    catch_unwind(|| {
        score(
            slice::from_raw_parts(ptr, stride as usize * height as usize),
            stride as usize,
            width as usize,
            height as usize,
            channels as usize,
            margin as usize,
            slice::from_raw_parts(angles, count as usize),
            slice::from_raw_parts_mut(output, size as usize),
        )
    })
    .unwrap_or(false) as i32
}

#[test]
fn score_only_bottom_edges() {
    let mut pixels = [255; 5 * 6 * 3];
    pixels[18..27].fill(0);
    pixels[33..42].fill(0);
    let mut scores = [0; 44];
    assert!(score(
        &pixels,
        15,
        5,
        6,
        3,
        0,
        &[[0., 1.], [1., 0.]],
        &mut scores
    ));
    assert_eq!(scores[14], 3);
    assert_eq!(scores[5], 1);
    assert_eq!(scores.iter().sum::<i32>(), 6);
}
