#ifndef QQWP_EXPORTS_H
#define QQWP_EXPORTS_H
#include <stdint.h>

#if defined(_WIN32) || defined(_WIN64)
#if defined(QQWP_BUILD_DLL)
#define QQWP_API __declspec(dllexport)
#elif defined(QQWP_SHARED) && !defined(QQWP_STATIC)
#define QQWP_API __declspec(dllimport)
#else
#define QQWP_API
#endif
#elif defined(__GNUC__) || defined(__clang__)
#if defined(QQWP_BUILD_DLL)
#define QQWP_API __attribute__((visibility("default")))
#else
#define QQWP_API
#endif
#else
#define QQWP_API
#endif

/* This value is part of the managed/native ABI. Do not change existing fields. */
#define QQWP_ABI_VERSION 1u
#define QQWP_FEATURE_WEBP 1u

typedef struct {
    uint32_t struct_size;
    uint32_t abi_version;
    uint32_t pointer_size;
    uint32_t int_size;
    uint32_t endian_marker;
    uint32_t feature_flags;
    uint32_t reserved;
    uint64_t material_cache_size;
    uint64_t cached_result_size;
    uint32_t material_cache_material_offset;
    uint32_t material_cache_token_offset;
    uint32_t material_cache_ready_offset;
    uint32_t cached_result_token_offset;
    uint32_t cached_result_sign_offset;
    uint32_t cached_result_token_size_offset;
    uint32_t cached_result_extra_size_offset;
} qqwp_abi_info;

/* Exposes the complete upstream core vector suite to the managed SelfCheck. */
typedef struct {
    uint32_t checks, bits, varints, seeds, transforms, encoders, digests, signs;
    uint32_t state_tokens, state_extras, state_results, materials, reports;
    uint32_t corrected_results, failed;
} qqwp_core_results;

#ifdef __cplusplus
extern "C" {
#endif

QQWP_API int qqwp_md5(const uint8_t *data, uint32_t size, uint8_t out16[16]);

QQWP_API int qqwp_tea_encrypt(const uint8_t key[16], const uint8_t *input, uint32_t size,
    const uint8_t pad[9], uint8_t *output, uint32_t capacity, uint32_t *written);

QQWP_API int qqwp_tea_decrypt(const uint8_t key[16], const uint8_t *input, uint32_t size,
    uint8_t *output, uint32_t capacity, uint32_t *written);

QQWP_API int qqwp_ecdh(const uint8_t priv[32], const uint8_t server_pub[65],
    uint8_t client_pub[65], uint8_t share_key[16], const uint8_t rng_seed[64]);

QQWP_API int qqwp_energy_login(uint32_t random_seed, uint32_t utc_seconds,
    uint32_t mask_seed, uint32_t uin, const uint8_t guid[16], uint8_t out68[68]);

QQWP_API int qqwp_energy_subcmd(uint32_t random_seed, uint32_t utc_seconds,
    uint32_t mask_seed, uint32_t uin, const uint8_t guid[16], uint32_t subcmd, uint8_t out68[68]);

QQWP_API int qqwp_signer_prepare(uint8_t state256[256], const uint8_t uuid[16],
    uint32_t utc_seconds, const uint8_t entropy[5]);

QQWP_API int qqwp_build_reserve(const uint8_t state256[256], uint64_t uin,
    const uint8_t *body, uint32_t body_len,
    uint32_t random_seed, uint32_t utc_seconds, uint32_t mask_seed,
    uint8_t *out, uint32_t cap, uint32_t *out_len);

QQWP_API int qqwp_webp_get_info(const uint8_t *data, uint32_t size,
    uint32_t *width, uint32_t *height);

QQWP_API int qqwp_webp_decode_bgra(const uint8_t *data, uint32_t size,
    uint8_t *out_bgra, uint32_t capacity, uint32_t *width, uint32_t *height);

QQWP_API int qqwp_get_abi_info(qqwp_abi_info *info);
QQWP_API int qqwp_core_selftest(qqwp_core_results *results);

#ifdef __cplusplus
}
#endif

#endif
