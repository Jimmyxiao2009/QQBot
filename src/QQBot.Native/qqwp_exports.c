#include "qqwp_exports.h"
#include "core/core.h"
#include "net/qq_codec.h"
#include "net/qq_crypto.h"
#include "net/qq_energy.h"
#include "net/qq_profile.h"
#include "platform/material_cache.h"
#if defined(QQWP_WITH_WEBP) && QQWP_WITH_WEBP
#include <webp/decode.h>
#include <webp/demux.h>
#endif
#include <string.h>

typedef char qqwp_chk_cache_size[(sizeof(h1qq_material_cache) <= 256) ? 1 : -1];

#ifdef QQWP_NODEFAULTLIB
#pragma function(memset, memcpy)
void *memset(void *dst, int val, size_t count)
{
    volatile uint8_t *p = (volatile uint8_t *)dst;
    uint8_t v = (uint8_t)val;
    while (count--) *p++ = v;
    return dst;
}

void *memcpy(void *dst, const void *src, size_t count)
{
    uint8_t *d = (uint8_t *)dst;
    const uint8_t *s = (const uint8_t *)src;
    while (count--) *d++ = *s++;
    return dst;
}

int __stdcall DllMain(void *hinst, uint32_t reason, void *reserved)
{
    (void)hinst;
    (void)reason;
    (void)reserved;
    return 1;
}
#endif

static uint8_t g_rng_state[64];
static uint32_t g_rng_counter;

static int seeded_rng(uint8_t *dest, unsigned size)
{
    uint8_t input[68], digest[16];
    h1qq_bytes empty = {0, 0};
    if (!dest) return 0;
    for (unsigned i = 0; i < 64; ++i) input[i] = g_rng_state[i];
    while (size > 0) {
        uint32_t c = ++g_rng_counter;
        input[64] = (uint8_t)(c >> 24);
        input[65] = (uint8_t)(c >> 16);
        input[66] = (uint8_t)(c >> 8);
        input[67] = (uint8_t)c;
        h1qq_bytes msg = {input, sizeof input};
        if (!h1qq_sign_digest(empty, empty, msg, digest)) return 0;
        unsigned take = size < 16u ? size : 16u;
        for (unsigned i = 0; i < take; ++i) *dest++ = digest[i];
        size -= take;
    }
    qq_clear(input, sizeof input);
    qq_clear(digest, sizeof digest);
    return 1;
}

QQWP_API int qqwp_md5(const uint8_t *data, uint32_t size, uint8_t out16[16])
{
    if ((!data && size) || !out16) return 0;
    h1qq_bytes empty = {0, 0}, msg = {data, size};
    return h1qq_sign_digest(empty, empty, msg, out16);
}

QQWP_API int qqwp_tea_encrypt(const uint8_t key[16], const uint8_t *input, uint32_t size,
    const uint8_t pad[9], uint8_t *output, uint32_t capacity, uint32_t *written)
{
    return qq_tea_encrypt(key, input, size, pad, output, capacity, written);
}

QQWP_API int qqwp_tea_decrypt(const uint8_t key[16], const uint8_t *input, uint32_t size,
    uint8_t *output, uint32_t capacity, uint32_t *written)
{
    return qq_tea_decrypt(key, input, size, output, capacity, written);
}

QQWP_API int qqwp_ecdh(const uint8_t priv[32], const uint8_t server_pub[65],
    uint8_t client_pub[65], uint8_t share_key[16], const uint8_t rng_seed[64])
{
    if (!rng_seed) return 0;
    for (unsigned i = 0; i < 64; ++i) g_rng_state[i] = rng_seed[i];
    g_rng_counter = 0;
    int ok = qq_ecdh_with_rng(priv, server_pub, client_pub, share_key, seeded_rng);
    qq_clear(g_rng_state, sizeof g_rng_state);
    g_rng_counter = 0;
    return ok;
}

QQWP_API int qqwp_energy_login(uint32_t random_seed, uint32_t utc_seconds,
    uint32_t mask_seed, uint32_t uin, const uint8_t guid[16], uint8_t out68[68])
{
    if (!guid || !out68) return 0;
    h1qq_sign_clock clock = {random_seed, utc_seconds, mask_seed, 0x04040404u};
    return qq_energy_login(&clock, uin, guid, out68);
}

QQWP_API int qqwp_energy_subcmd(uint32_t random_seed, uint32_t utc_seconds,
    uint32_t mask_seed, uint32_t uin, const uint8_t guid[16], uint32_t subcmd, uint8_t out68[68])
{
    if (!guid || !out68) return 0;
    h1qq_sign_clock clock = {random_seed, utc_seconds, mask_seed, 0x04040404u};
    return qq_energy_subcmd(&clock, uin, guid, subcmd, out68);
}

QQWP_API int qqwp_signer_prepare(uint8_t state256[256], const uint8_t uuid[16],
    uint32_t utc_seconds, const uint8_t entropy[5])
{
    if (!state256 || !uuid || !entropy) return 0;
    return h1qq_material_prepare((h1qq_material_cache *)state256, uuid, utc_seconds, entropy);
}

static qq_view format_uin(uint64_t x, char s[24])
{
    char r[24];
    unsigned n = 0;
    do {
        r[n++] = (char)('0' + (x % 10u));
        x /= 10u;
    } while (x);
    for (unsigned i = 0; i < n; ++i) s[i] = r[n - 1 - i];
    s[n] = 0;
    return (qq_view){(const uint8_t *)s, n};
}

QQWP_API int qqwp_build_reserve(const uint8_t state256[256], uint64_t uin,
    const uint8_t *body, uint32_t body_len,
    uint32_t random_seed, uint32_t utc_seconds, uint32_t mask_seed,
    uint8_t *out, uint32_t cap, uint32_t *out_len)
{
    if (!state256 || (!body && body_len) || !out || !out_len) return 0;
    *out_len = 0;

    h1qq_sign_clock clock = {random_seed, utc_seconds, mask_seed, 0x04040404u};
    h1qq_cached_result result;
    uint8_t extra[512], secure[768];
    qq_view qua_str = qq_string(QQ_NATIVE_QUA);
    h1qq_bytes qua = {qua_str.data, qua_str.size};
    h1qq_bytes data = {body, body_len};

    if (!h1qq_cached_sign((const h1qq_material_cache *)state256, qua, data, &clock, &result, extra, sizeof extra)) {
        qq_clear(&result, sizeof result);
        qq_clear(extra, sizeof extra);
        return 0;
    }

    qq_writer sec = {secure, 0, sizeof secure, 1};
    qq_pb_bytes(&sec, 1, (qq_view){result.sign, 68});
    qq_pb_bytes(&sec, 2, (qq_view){result.token, result.token_size});
    qq_pb_bytes(&sec, 3, (qq_view){extra, result.extra_size});

    qq_writer w = {out, 0, cap, 1};
    char uin_str[24];
    qq_pb_bytes(&w, 16, format_uin(uin, uin_str));
    qq_pb_uint(&w, 19, 1);
    qq_pb_uint(&w, 20, 1);
    qq_pb_bytes(&w, 24, (qq_view){secure, sec.size});

    int ok = sec.ok && w.ok;
    if (ok) *out_len = w.size;

    qq_clear(&result, sizeof result);
    qq_clear(extra, sizeof extra);
    qq_clear(secure, sizeof secure);
    return ok;
}

#define QQWP_WEBP_MAX_DIM 8192u

#if !defined(QQWP_WITH_WEBP) || !QQWP_WITH_WEBP
/* Honest feature-disabled result: callers can distinguish this through
 * qqwp_get_abi_info(). Never pretend that a WebP image was decoded. */
QQWP_API int qqwp_webp_get_info(const uint8_t *data, uint32_t size,
    uint32_t *width, uint32_t *height)
{
    (void)data; (void)size;
    if (width) *width = 0;
    if (height) *height = 0;
    return 0;
}

QQWP_API int qqwp_webp_decode_bgra(const uint8_t *data, uint32_t size,
    uint8_t *out_bgra, uint32_t capacity, uint32_t *width, uint32_t *height)
{
    (void)data; (void)size; (void)out_bgra; (void)capacity;
    if (width) *width = 0;
    if (height) *height = 0;
    return 0;
}
#else
QQWP_API int qqwp_webp_get_info(const uint8_t *data, uint32_t size,
    uint32_t *width, uint32_t *height)
{
    if (!data || size < 12 || !width || !height) return 0;
    *width = 0;
    *height = 0;
    WebPBitstreamFeatures features;
    if (WebPGetFeatures(data, (size_t)size, &features) != VP8_STATUS_OK) return 0;
    if (features.width <= 0 || features.height <= 0 ||
        (uint32_t)features.width > QQWP_WEBP_MAX_DIM ||
        (uint32_t)features.height > QQWP_WEBP_MAX_DIM)
        return 0;
    *width = (uint32_t)features.width;
    *height = (uint32_t)features.height;
    return 1;
}

QQWP_API int qqwp_webp_decode_bgra(const uint8_t *data, uint32_t size,
    uint8_t *out_bgra, uint32_t capacity, uint32_t *width, uint32_t *height)
{
    if (!data || size < 12 || !out_bgra || !width || !height) return 0;
    *width = 0;
    *height = 0;

    WebPBitstreamFeatures features;
    if (WebPGetFeatures(data, (size_t)size, &features) != VP8_STATUS_OK) return 0;
    if (features.width <= 0 || features.height <= 0 ||
        (uint32_t)features.width > QQWP_WEBP_MAX_DIM ||
        (uint32_t)features.height > QQWP_WEBP_MAX_DIM)
        return 0;

    uint64_t required = (uint64_t)(uint32_t)features.width * (uint64_t)(uint32_t)features.height * 4ull;
    if (required == 0 || required > (uint64_t)capacity) return 0;

    if (features.has_animation) {
        WebPData wp_data;
        wp_data.bytes = data;
        wp_data.size = (size_t)size;
        WebPAnimDecoderOptions dec_opts;
        if (!WebPAnimDecoderOptionsInit(&dec_opts)) return 0;
        dec_opts.color_mode = MODE_bgrA;
        dec_opts.use_threads = 0;

        WebPAnimDecoder *dec = WebPAnimDecoderNew(&wp_data, &dec_opts);
        if (!dec) return 0;

        WebPAnimInfo info;
        uint8_t *frame_buf = NULL;
        int timestamp = 0;
        int ok = 0;
        if (WebPAnimDecoderGetInfo(dec, &info) &&
            info.canvas_width > 0 && info.canvas_height > 0 &&
            info.canvas_width <= QQWP_WEBP_MAX_DIM && info.canvas_height <= QQWP_WEBP_MAX_DIM) {
            uint64_t anim_req = (uint64_t)info.canvas_width * (uint64_t)info.canvas_height * 4ull;
            if (anim_req <= (uint64_t)capacity &&
                WebPAnimDecoderGetNext(dec, &frame_buf, &timestamp) && frame_buf) {
                memcpy(out_bgra, frame_buf, (size_t)anim_req);
                *width = info.canvas_width;
                *height = info.canvas_height;
                ok = 1;
            }
        }
        WebPAnimDecoderDelete(dec);
        return ok;
    }

    WebPDecoderConfig config;
    if (!WebPInitDecoderConfig(&config)) return 0;
    config.options.use_threads = 0;
    config.output.colorspace = MODE_bgrA;
    config.output.u.RGBA.rgba = out_bgra;
    config.output.u.RGBA.stride = features.width * 4;
    config.output.u.RGBA.size = (size_t)required;
    config.output.is_external_memory = 1;

    VP8StatusCode status = WebPDecode(data, (size_t)size, &config);
    WebPFreeDecBuffer(&config.output);
    if (status != VP8_STATUS_OK) return 0;

    *width = (uint32_t)features.width;
    *height = (uint32_t)features.height;
    return 1;
}
#endif
