# Upstream provenance

QQBot is an independent derivative of [Jimmyxiao2009/QQWP](https://github.com/Jimmyxiao2009/QQWP).

- Reviewed upstream commit: `efb4b78fb1b1b3ff2b0f50d4a82a56d3e46b33fa`
- Upstream license: GPL-3.0-only; see [LICENSE](LICENSE).
- The upstream commit is retained as a Git object through the `upstream` remote. It is not a commit on the QQBot `main` branch and QQBot never pushes to QQWP.
- Native C sources in `src/QQBot.Native/` are vendored from `src/QQWP.Native/` without translating the algorithms. Their notices and micro-ecc license are preserved.
- QQWP's UWP client, Windows 10 Mobile targets, and minimum version 10240 remain untouched in the upstream repository.
- This project is not affiliated with Tencent. Upstream's protocol claims are historical evidence, not verification of QQBot.

The OneBot 11 reference implementation target is the official [botuniverse/onebot-11](https://github.com/botuniverse/onebot-11) specification.
