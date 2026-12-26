#include "qqwp_exports.h"
#include "core/selftest.h"
#include "platform/material_cache.h"
#include <stddef.h>
#include <string.h>

/* All serialized/scalar input is read and written byte-wise by core and net.
 * These checks protect the two opaque structs crossing the managed boundary;
 * no compiler packing or host-endian casts are used for protocol bytes. */
_Static_assert(sizeof(uint8_t) == 1, "QQBot requires 8-bit bytes");
_Static_assert(sizeof(uint32_t) == 4, "QQBot requires 32-bit uint32_t");
_Static_assert(sizeof(uint64_t) == 8, "QQBot requires 64-bit uint64_t");
_Static_assert(sizeof(qqwp_abi_info) == 80, "ABI info struct size changed");
_Static_assert(sizeof(h1qq_material_cache) == 160, "material cache ABI changed");
_Static_assert(offsetof(h1qq_material_cache, material) == 0, "material offset changed");
_Static_assert(offsetof(h1qq_material_cache, token) == 144, "token offset changed");
_Static_assert(offsetof(h1qq_material_cache, ready) == 156, "ready offset changed");
_Static_assert(sizeof(h1qq_cached_result) == 88, "cached result ABI changed");
_Static_assert(offsetof(h1qq_cached_result, token) == 0, "result token offset changed");
_Static_assert(offsetof(h1qq_cached_result, sign) == 12, "result sign offset changed");
_Static_assert(offsetof(h1qq_cached_result, token_size) == 80, "result token size offset changed");
_Static_assert(offsetof(h1qq_cached_result, extra_size) == 84, "result extra size offset changed");
_Static_assert(sizeof(qqwp_core_results) == sizeof(h1qq_core_results), "selftest result ABI changed");

QQWP_API int qqwp_get_abi_info(qqwp_abi_info *info)
{
    if (!info) return 0;
    const uint32_t endian = 1;
    *info = (qqwp_abi_info){0};
    info->struct_size = (uint32_t)sizeof(*info);
    info->abi_version = QQWP_ABI_VERSION;
    info->pointer_size = (uint32_t)sizeof(void *);
    info->int_size = (uint32_t)sizeof(int);
    info->endian_marker = *(const uint8_t *)&endian;
    info->feature_flags = 0;
#if defined(QQWP_WITH_WEBP) && QQWP_WITH_WEBP
    info->feature_flags |= QQWP_FEATURE_WEBP;
#endif
    info->material_cache_size = (uint64_t)sizeof(h1qq_material_cache);
    info->cached_result_size = (uint64_t)sizeof(h1qq_cached_result);
    info->material_cache_material_offset = (uint32_t)offsetof(h1qq_material_cache, material);
    info->material_cache_token_offset = (uint32_t)offsetof(h1qq_material_cache, token);
    info->material_cache_ready_offset = (uint32_t)offsetof(h1qq_material_cache, ready);
    info->cached_result_token_offset = (uint32_t)offsetof(h1qq_cached_result, token);
    info->cached_result_sign_offset = (uint32_t)offsetof(h1qq_cached_result, sign);
    info->cached_result_token_size_offset = (uint32_t)offsetof(h1qq_cached_result, token_size);
    info->cached_result_extra_size_offset = (uint32_t)offsetof(h1qq_cached_result, extra_size);
    return 1;
}

QQWP_API int qqwp_core_selftest(qqwp_core_results *results)
{
    if (!results) return 0;
    h1qq_core_results native = {0};
    int ok = h1qq_core_selftest(&native);
    /* The two structs are field-for-field identical and checked above. */
    memcpy(results, &native, sizeof(native));
    return ok;
}
