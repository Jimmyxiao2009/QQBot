#include <stdio.h>
#include <string.h>
#include "qqwp_exports.h"

static int check_md5(void)
{
    static const uint8_t expected[16] = {
        0x90, 0x01, 0x50, 0x98, 0x3c, 0xd2, 0x4f, 0xb0,
        0xd6, 0x96, 0x3f, 0x7d, 0x28, 0xe1, 0x7f, 0x72
    };
    uint8_t out[16] = {0};
    if (!qqwp_md5((const uint8_t *)"abc", 3, out)) return 0;
    return memcmp(out, expected, 16) == 0;
}

static int check_tea(void)
{
    static const uint8_t key[16] = {1,2,3,4,5,6,7,8,9,10,11,12,13,14,15,16};
    static const uint8_t pad[9]  = {11,22,33,44,55,66,77,88,99};
    static const char msg[] = "Hello QQWP UWP TEA!";
    uint8_t enc[128] = {0}, dec[128] = {0};
    uint32_t enc_len = 0, dec_len = 0;
    if (!qqwp_tea_encrypt(key, (const uint8_t *)msg, (uint32_t)strlen(msg), pad, enc, sizeof enc, &enc_len)) return 0;
    if (!qqwp_tea_decrypt(key, enc, enc_len, dec, sizeof dec, &dec_len)) return 0;
    return dec_len == strlen(msg) && memcmp(dec, msg, dec_len) == 0;
}

static int check_ecdh(void)
{
    uint8_t priv_a[32], priv_b[32], pub_a[65] = {0}, pub_b[65] = {0};
    uint8_t share_a[16] = {0}, share_b[16] = {0}, seed[64];
    static const uint8_t pub_zero[65] = {
        4,
        0x79,0xbe,0x66,0x7e,0xf9,0xdc,0xbb,0xac,0x55,0xa0,0x62,0x95,0xce,0x87,0x0b,0x07,
        0x02,0x9b,0xfc,0xdb,0x2d,0xce,0x28,0xd9,0x59,0xf2,0x81,0x5b,0x16,0xf8,0x17,0x98,
        0x48,0x3a,0xda,0x77,0x26,0xa3,0xc4,0x65,0x5d,0xa4,0xfb,0xfc,0x0e,0x11,0x08,0xa8,
        0xfd,0x17,0xb4,0x48,0xa6,0x85,0x54,0x19,0x9c,0x47,0xd0,0x8f,0xfb,0x10,0xd4,0xb8
    };
    /* Valid P-256 base point? Actually use a genuine P-256 generator G */
    static const uint8_t p256_g[65] = {
        4,
        0x6b,0x17,0xd1,0xf2,0xe1,0x2c,0x42,0x47,0xf8,0xbc,0xe6,0xe5,0x63,0xa4,0x40,0xf2,
        0x77,0x03,0x7d,0x81,0x2d,0xeb,0x33,0xa0,0xf4,0xa1,0x39,0x45,0xd8,0x98,0xc2,0x96,
        0x4f,0xe3,0x42,0xe2,0xfe,0x1a,0x7f,0x9b,0x8e,0xe7,0xeb,0x4a,0x7c,0x0f,0x9e,0x16,
        0x2b,0xce,0x33,0x57,0x6b,0x31,0x5e,0xce,0xcb,0xb6,0x40,0x68,0x37,0xbf,0x51,0xf5
    };
    (void)pub_zero;
    for (unsigned i = 0; i < 32; ++i) { priv_a[i] = (uint8_t)(0x11 + i); priv_b[i] = (uint8_t)(0x41 + i); }
    for (unsigned i = 0; i < 64; ++i) seed[i] = (uint8_t)(0x80 + i);

    uint8_t dummy_share[16];
    if (!qqwp_ecdh(priv_a, p256_g, pub_a, dummy_share, seed)) return 0;
    if (!qqwp_ecdh(priv_b, p256_g, pub_b, dummy_share, seed)) return 0;
    if (!qqwp_ecdh(priv_a, pub_b, pub_a, share_a, seed)) return 0;
    if (!qqwp_ecdh(priv_b, pub_a, pub_b, share_b, seed)) return 0;
    return memcmp(share_a, share_b, 16) == 0;
}

static int check_signer(void)
{
    uint8_t guid[16] = {0x10,0x20,0x30,0x40,0x50,0x60,0x40,0x80,0x90,0xa0,0xb0,0xc0,0xd0,0xe0,0xf0,0x01};
    uint8_t energy[68] = {0}, energy9[68] = {0}, energy15[68] = {0};
    uint8_t state[256] = {0}, entropy[5] = {1,2,3,4,5};
    uint8_t reserve[1024] = {0};
    uint32_t out_len = 0;
    uint8_t body[16] = {0x08, 0x01, 0x12, 0x04, 't', 'e', 's', 't'};

    if (!qqwp_energy_login(123000u, 1734096000u, 456000u, 100000001u, guid, energy)) return 0;
    if (!qqwp_energy_subcmd(123000u, 1734096000u, 456000u, 100000001u, guid, 9u, energy9)) return 0;
    if (memcmp(energy, energy9, 68) != 0) return 0;
    if (!qqwp_energy_subcmd(123000u, 1734096000u, 456000u, 100000001u, guid, 15u, energy15)) return 0;
    if (memcmp(energy, energy15, 68) == 0) return 0;
    if (!qqwp_signer_prepare(state, guid, 1734096000u, entropy)) return 0;
    if (!qqwp_build_reserve(state, 100000001ull, body, 8, 123000u, 1734096005u, 456000u, reserve, sizeof reserve, &out_len)) return 0;
    return out_len > 68;
}

#if !defined(QQWP_WITH_WEBP) || !QQWP_WITH_WEBP
static int check_webp(void)
{
    printf("SKIP: WebP disabled at build time (QQWP_WITH_WEBP=OFF).\n");
    return 1;
}
#else
static int check_webp(void)
{
    /* Minimal valid 1x1 VP8L lossless WebP (opaque pixel: R=0x40, G=0x80, B=0xC0, A=0xFF) */
    static const uint8_t webp_1x1[] = {
        'R','I','F','F', 24, 0, 0, 0, 'W','E','B','P',
        'V','P','8','L', 12, 0, 0, 0,
        0x2f, 0x00, 0x00, 0x00, 0x00,
        0x28, 0x60, 0x81, 0x0A, 0xDC, 0xFF, 0x00
    };
    uint32_t w = 0, h = 0;
    uint8_t bgra[16] = {0};
    if (!qqwp_webp_get_info(webp_1x1, (uint32_t)sizeof(webp_1x1), &w, &h)) return 0;
    if (w != 1 || h != 1) return 0;
    if (!qqwp_webp_decode_bgra(webp_1x1, (uint32_t)sizeof(webp_1x1), bgra, sizeof bgra, &w, &h)) return 0;
    if (w != 1 || h != 1) return 0;
    /* BGRA premultiplied: B=0xC0, G=0x80, R=0x40, A=0xFF */
    return bgra[0] == 0xC0 && bgra[1] == 0x80 && bgra[2] == 0x40 && bgra[3] == 0xFF;
}
#endif

int main(void)
{
    qqwp_core_results res = {0};
    int ok = qqwp_core_selftest(&res);
    printf("h1qq_core_selftest: ok=%d checks=%u failed=%u (bits=%u varints=%u seeds=%u transforms=%u encoders=%u digests=%u signs=%u tokens=%u extras=%u results=%u materials=%u reports=%u corrected=%u)\n",
        ok, res.checks, res.failed, res.bits, res.varints, res.seeds, res.transforms, res.encoders,
        res.digests, res.signs, res.state_tokens, res.state_extras, res.state_results,
        res.materials, res.reports, res.corrected_results);
    if (!ok || res.failed != 0 || res.checks == 0) {
        printf("FAIL: upstream core selftest failed\n");
        return 1;
    }

    if (!check_md5())    { printf("FAIL: md5\n"); return 2; }
    if (!check_tea())    { printf("FAIL: tea\n"); return 3; }
    if (!check_ecdh())   { printf("FAIL: ecdh\n"); return 4; }
    if (!check_signer()) { printf("FAIL: signer\n"); return 5; }
    if (!check_webp())   { printf("FAIL: webp\n"); return 6; }

#if defined(QQWP_WITH_WEBP) && QQWP_WITH_WEBP
    printf("PASS: all %u upstream checks + wrapper + webp checks passed.\n", res.checks);
#else
    printf("PASS: all %u upstream core checks + wrapper checks passed; WebP explicitly skipped.\n", res.checks);
#endif
    return 0;
}
