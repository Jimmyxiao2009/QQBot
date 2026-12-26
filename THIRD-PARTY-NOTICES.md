# Third-party notices

QQBot is distributed under GPL-3.0-only. The following notices preserve upstream authorship and dependency licenses; they do not relicense QQBot.

| Component | Use | License / notice |
| --- | --- | --- |
| Jimmyxiao2009/QQWP | Classic QQ protocol and vendored C implementation | GPL-3.0; [upstream LICENSE](.upstream/QQWP/LICENSE) is the authoritative upstream text |
| HelloClyde/BBKH1-QQ | Upstream protocol/signature algorithms | GPL-3.0; see [native upstream notice](src/QQBot.Native/LICENSE-UPSTREAM.txt) |
| kmackay/micro-ecc | ECDH P-256 | BSD-2-Clause; [license](src/QQBot.Native/third_party/micro-ecc/LICENSE.txt) |
| webmproject/libwebp | Optional native image decoding | BSD-3-Clause; not vendored or downloaded by QQBot's CMake build |
| .NET / ASP.NET Core | Runtime and HTTP/WebSocket transport | MIT; Microsoft .NET license notices apply |
| Avalonia UI | Native desktop management UI | MIT; Avalonia contributors |
| Microsoft.Data.Sqlite / SQLitePCLRaw | Persistence | MIT; SQLite is public domain |
| xUnit / Microsoft.NET.Test.Sdk | Tests only | MIT; xUnit contributors |
| CMake | Native build tooling | BSD-3-Clause; not distributed in application artifacts |

The upstream signature implementation's provenance includes reverse-engineered protocol behavior. Upstream documentation notes that public-release authorization should be confirmed. QQBot does not add verification bypasses or claim endorsement from any algorithm author or Tencent.

Build dependencies are resolved by CI and are not copied into this repository. A release must include the corresponding dependency license texts and an SBOM. No code-signing certificate is bundled.
