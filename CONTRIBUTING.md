# Contributing to Netjes

Netjes keeps a small API on purpose. Open an issue before a big change, so the design is agreed first.

By taking part you agree to follow the [Code of Conduct](CODE_OF_CONDUCT.md). Report security problems through [SECURITY.md](SECURITY.md), not the issue tracker.

## Talk first

- **Bugs:** open an issue with the bug report form and a minimal repro. A pull request with a failing test is better still.
- **Features and API changes:** open an issue or a discussion before you write code. Describe the problem you have, not only the change you want. A proposal can be reshaped or declined, because the public API stays small.
- **Questions:** use GitHub Discussions.
- **Small fixes** go straight to a pull request. That means a typo, a docs error or an obvious bug.

## Build and test

[AGENTS.md](AGENTS.md) has the requirements, the commands for every suite, and the rules for end-to-end tests and generated files. You need the .NET SDK 10.0.405 or newer and Node.js `^22.22.2 || ^24.15.0 || >=26.0.0`.

```bash
npm ci && npm run build
```

Then run the suites your change touches. CI runs all of them on Linux. It runs the .NET and JavaScript tests on macOS and Windows too, except the tests that need Docker.

## How a change is made

- **Test first.** Write a failing test for the behaviour, watch it fail for the right reason, then make it pass. A bug fix starts with a test that reproduces the bug. Security-relevant code also needs tests for the bypasses, not only the happy path.
- **One branch per change**, off `main`. Unrelated changes go in separate pull requests.
- **Conventional commits** (`feat:`, `fix:`, `docs:`, `test:`, `refactor:`, `chore:`). Keep them small, and put structural and behavioural changes in separate commits.
- **Match the surrounding code:** naming, comment density, idioms. The build enforces strict TypeScript and warnings-as-errors C#. A new dependency needs a reason that a few lines of our own code cannot meet.
- **A new guide** goes into one of the groups in [docs/README.md](docs/README.md), at its place in the order an app is built, and into `SECTIONS` in `scripts/llms.mjs`. `npm test` checks the groups and the order, also in any line that links four or more guides.

### Docs in the same change

Update these with the code:

- The guides and reference pages in `docs/`. [docs/README.md](docs/README.md) lists them.
- `docs/architecture.md` and the package READMEs.
- An ADR in `docs/decisions/` for a decision a newcomer would not guess.
- [CHANGELOG.md](CHANGELOG.md) under `## [Unreleased]`, for anything a running app can notice: a new default, a limit, a header, a removed API. Say what an app has to do.

npm and NuGet resolve no relative link. A package README therefore links files in this repository with an absolute URL on `main`:

```text
https://github.com/DennisVerhoeven/netjes/blob/main/<path>
```

The release moves those links to its tag in the packages it publishes. `npm test` fails when one of those READMEs has a `blob`, `tree` or `raw.githubusercontent.com` link to any other ref.

The repository's skills hold the longer procedures, for people and coding agents alike: [netjes-contributing](.claude/skills/netjes-contributing/SKILL.md) (from branch to merge) and [netjes-verification](.claude/skills/netjes-verification/SKILL.md) (proving a change works).

## Reviews

Every pull request is reviewed before it merges. The reviewer checks four things:

- The change does what it says.
- The new tests fail without it.
- Nothing else regressed.
- The docs are accurate.

Reply to review comments in the pull request. Push fixes as new commits so the review can follow them. A maintainer who reshapes or declines a change says why.

## Licence of contributions

Netjes is released under the [MIT licence](LICENSE). By submitting a contribution you agree that it is licensed under the same terms (inbound = outbound), and that you have the right to submit it.
