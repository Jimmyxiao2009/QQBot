# Deployment

## Security first

Use a dedicated unprivileged OS user. Keep data and credentials outside the application directory with user-only permissions. Do not expose OneBot or management ports to the public Internet without authentication, firewall rules and a TLS terminator. QQBot does not support disabling TLS certificate validation.

## Linux systemd

`deploy/qqbot.service` is a template. Replace `/opt/qqbot`, the OS user and data path for your installation. Use `systemctl enable --now qqbot` only after `qqbot doctor` and `qqbot config validate` succeed.

The service runs the Headless executable directly, logs to stdout/journald, uses SIGTERM for graceful shutdown and restarts only after a delay. It must not run as root.

## Docker

`Dockerfile` builds a runtime-only Headless image from the CI-published artifact. Mount a persistent data volume, persist configuration read-only, and pass secrets through environment or the platform credential facility. Do not bake tokens or login state into an image. ARM64 images must be built for `linux/arm64`, not merely labeled.

## Login

Run `qqbot accounts login --account <configured-id>` interactively. Scan only with an authorized test account and confirm on the phone. QR codes and tickets are transient secrets. In a fully non-interactive deployment, restore a previously protected session or use the Desktop login flow; do not bypass human verification.

## Operations

- `qqbot status`: account and connection summary.
- `qqbot doctor`: native/runtime/config/storage checks without logging secrets.
- `qqbot logs --follow`: bounded structured stdout logs.
- `qqbot connections stop <id>`: isolate a failed transport without logging out the account.
- `qqbot accounts logout <id>`: explicit logout and credential cleanup.

Back up the protected credential store and SQLite database consistently. Never copy only `session.dat` or only the database while the Host is writing.
