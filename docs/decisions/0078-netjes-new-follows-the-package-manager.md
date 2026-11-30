# 0078 – Netjes new follows the package manager

Status: accepted

## Context

`netjes new` installed packages with npm and wrote a Dockerfile that expected `package-lock.json`. A standalone pnpm app has `pnpm-lock.yaml`. A pnpm workspace can keep its lockfile, linked packages and vendored archives above the app folder, outside that Dockerfile's build context.

## Decision

- Use pnpm when the CLI was launched by pnpm or an ancestor of the target contains `pnpm-workspace.yaml` or `pnpm-lock.yaml`. `--package-manager npm|pnpm` overrides detection.
- Read `packages` in `pnpm-workspace.yaml` and warn when the new app falls outside its patterns. Use the `yaml` package for the manifest because the file can use YAML syntax such as flow sequences and aliases. A parser for a subset of YAML could report the wrong membership. Node supplies the glob matcher.
- A workspace app's Dockerfile builds from the workspace root. Its per-Dockerfile ignore file applies to that context. The image installs pnpm at a pinned version and uses a frozen install filtered to the app and its dependencies. The standalone pnpm Dockerfile uses the app directory and its lockfile. Both run the app under tini as a non-root user and check `/healthz`.
- A standalone pnpm app can opt into Compose with `netjes new --compose`. The development stage uses the same pinned pnpm and dependencies as the `deps` stage. The opt-in keeps the default scaffold focused on host development and a production image. A pnpm workspace needs its root lockfile and can have linked packages outside the app folder, so the CLI rejects `--compose` there.

## Alternatives considered

- **Use the app directory for every Docker build.** A workspace lockfile and local packages can be outside that context and Docker cannot copy them from there.
- **Choose only from the launcher.** `npx netjes new` can target an existing pnpm workspace, so the scaffold also checks the target's ancestors.

## Consequences

- A new pnpm app can develop on the host with `pnpm dev`. Pass `--compose` for a standalone app to also develop with `docker compose up`. Run `pnpm install` and commit the lockfile before building the image.
- A workspace app must be included in `packages` for the filtered build. A new npm app receives the existing Docker and Compose setup.
