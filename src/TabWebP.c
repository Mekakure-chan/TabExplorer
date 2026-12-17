// Windows x64, statically linked against libwebp and libwebpdemux.
// The caller owns the compressed data and the cleared, premultiplied BGRA bitmap.
#include <stdint.h>
#include <webp/decode.h>
#include <webp/demux.h>

__declspec(dllexport) int WebPDimensions(const uint8_t* bytes, int length, int* width, int* height) {
    WebPBitstreamFeatures f;
    if (!bytes || length < 12 || WebPGetFeatures(bytes, length, &f) != VP8_STATUS_OK ||
        f.width <= 0 || f.height <= 0 || (int64_t)f.width * f.height > 100000000) return 0;
    *width = f.width;
    *height = f.height;
    return 1;
}

static int render(const uint8_t* data, size_t size, uint8_t* dst, int stride, int w, int h) {
    WebPDecoderConfig cfg;
    if (!WebPInitDecoderConfig(&cfg) ||
        WebPGetFeatures(data, size, &cfg.input) != VP8_STATUS_OK ||
        (int64_t)cfg.input.width * cfg.input.height > 100000000) return 0;
    cfg.output.colorspace = MODE_bgrA;
    cfg.output.is_external_memory = 1;
    cfg.output.u.RGBA.rgba = dst;
    cfg.output.u.RGBA.stride = stride;
    cfg.output.u.RGBA.size = (size_t)(h - 1) * stride + w * 4;
    cfg.options.use_scaling = 1;
    cfg.options.scaled_width = w;
    cfg.options.scaled_height = h;
    VP8StatusCode result = WebPDecode(data, size, &cfg);
    WebPFreeDecBuffer(&cfg.output);
    return result == VP8_STATUS_OK;
}

__declspec(dllexport) int WebPRender(const uint8_t* bytes, int length, uint8_t* dst, int stride, int w, int h) {
    WebPBitstreamFeatures f;
    if (!bytes || length < 12 || !dst || w < 1 || h < 1 || w > 16384 || h > 16384 ||
        stride < w * 4 || WebPGetFeatures(bytes, length, &f) != VP8_STATUS_OK) return 0;
    if (!f.has_animation) return render(bytes, length, dst, stride, w, h);

    // Only the first frame is needed. Preserve its offset on the transparent canvas.
    WebPData input = {bytes, (size_t)length};
    WebPDemuxState state;
    WebPDemuxer* demux = WebPDemuxPartial(&input, &state);
    if (!demux) return 0;
    WebPIterator frame;
    int ok = 0;
    if (WebPDemuxGetFrame(demux, 1, &frame)) {
        if (frame.complete && f.width > 0 && f.height > 0 &&
            frame.x_offset >= 0 && frame.y_offset >= 0 && frame.width > 0 && frame.height > 0 &&
            (int64_t)frame.x_offset + frame.width <= f.width &&
            (int64_t)frame.y_offset + frame.height <= f.height) {
            int left = (int)((int64_t)frame.x_offset * w / f.width);
            int top = (int)((int64_t)frame.y_offset * h / f.height);
            int right = (int)(((int64_t)(frame.x_offset + frame.width) * w + f.width - 1) / f.width);
            int bottom = (int)(((int64_t)(frame.y_offset + frame.height) * h + f.height - 1) / f.height);
            ok = render(frame.fragment.bytes, frame.fragment.size, dst + (size_t)top * stride + left * 4,
                        stride, right - left, bottom - top);
        }
        WebPDemuxReleaseIterator(&frame);
    }
    WebPDemuxDelete(demux);
    return ok;
}