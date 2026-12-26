# Contributing

## Ground rules

- Keep QQWP upstream untouched. All QQBot work belongs in this independent repository.
- Do not compile, restore large dependencies or run memory-intensive builds on the maintained phone workspace. Use GitHub Actions.
- Do not log in with a personal account without explicit authorization. Never commit credentials, QR images, session databases or private data.
- Preserve native C algorithms and test vectors. A behavioral change requires equivalent regression vectors and an explanation.
- Distinguish source complete, CI passed, locally tested, real-QQ verified and not verified. Do not use Mock success as protocol evidence.
- Follow the ownership boundaries in `docs/HANDOFF.md`; coordinate cross-module interface changes before editing.

## Development checks

Run the documented GitHub Actions workflow. A pull request should identify affected modules, tests, security implications, compatibility changes and remaining unverified platforms. Formatting, dependency audit and secret scanning must pass before release consideration.

## License

Contributions are accepted under GPL-3.0-only. Preserve upstream copyright and third-party notices. Do not add code whose license is incompatible with the project.
