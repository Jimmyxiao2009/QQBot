#ifndef QQWP_PLATFORM_CONTRACT_H
#define QQWP_PLATFORM_CONTRACT_H

/* The native platform layer has no ambient clock, file system, UI, or UWP
 * dependency. Material/refresh functions receive epoch seconds, UUID bytes and
 * entropy explicitly; reports and WebP bytes are supplied by the caller.
 *
 * Host file persistence and the current RTC are intentionally injected by the
 * managed NativeSignerSession through IDeviceMaterialStore and TimeProvider.
 * Keep this boundary free of Windows.Storage, ApplicationData and UWP APIs. */
#define QQWP_PLATFORM_CONTRACT_VERSION 1u

#endif
