# Coding agents

Netjes gives coding agents (Claude Code, Codex, Cursor, Copilot) three things: the docs as plain text, an `AGENTS.md` guide in each app, and a skill with the conventions.

## The docs as text

- [llms.txt](https://raw.githubusercontent.com/DennisVerhoeven/netjes/main/llms.txt) indexes the docs in the [llms.txt](https://llmstxt.org) format. It holds a summary, then a link and a one-line description for each document. The `netjes` skill is listed too, so an agent can read it in an app that lacks it.
- [llms-full.txt](https://raw.githubusercontent.com/DennisVerhoeven/netjes/main/llms-full.txt) holds those documents in one file, for agents that take a whole file as context. It leaves out the documents `llms.txt` marks as not in it: the architecture page, the benchmarks, the example apps' READMEs and the contributing guide.

Both follow the `main` branch, so they can describe a newer version than your app uses. The installed version's sources and types are in `node_modules/netjes/`.

## A new app

`npx netjes new my-app` writes three things next to the code:

| File | For |
|---|---|
| `AGENTS.md` | Any agent that reads `AGENTS.md`. It describes the layout (`app/`, `Features/`, `tests/<App>.Tests/`, `e2e/`, `generated/netjes.ts`), the commands and how to add a page with data. It states the rules: C# decides, zod at the boundaries, TanStack Query for server state, never edit generated files. It lists the checks to run before finishing: the C# tests, and the Playwright tests for a change to a page or a form. |
| `CLAUDE.md` | Claude Code, which reads `CLAUDE.md`. It holds one line, `@AGENTS.md`, which imports the guide. |
| `.claude/skills/netjes/` | The `netjes` skill ([SKILL.md](../../packages/netjes/skills/netjes/SKILL.md)) and references for routing, data and actions, caching and streaming, testing and deployment. Claude Code loads skills from `.claude/skills/`. `AGENTS.md` points other agents at the folder. |

Commit them with the app. `AGENTS.md` is the app's own from then on: add your codebase's rules to it.

## An existing app

[`netjes agents`](../reference/cli.md#netjes-agents) adds the same three. Run it in the app's directory, the one with the `.csproj`, or pass that directory:

```bash
npx netjes agents            # or: npx netjes agents path/to/app
```

The title of `AGENTS.md` is the project file's name. `--name` sets another. Without a single `.csproj` the command takes the directory's name and warns on stderr, so run it in the right folder or pass `--name`.

The command never replaces a file that exists. It prints the directory, then each file it wrote or kept. If a `CLAUDE.md` of your own does not import `AGENTS.md`, it tells you to add the line `@AGENTS.md`. `--force` replaces all three.

`AGENTS.md` lists a test suite only when the app has one where `netjes new` puts it, so it never sends an agent to a command the app lacks:

- **C# tests.** When `tests/<App>.Tests/<App>.Tests.csproj` exists, `AGENTS.md` names `tests/<App>.Tests/` and `dotnet test tests/<App>.Tests`. `<App>` is the project file's name, or the .NET name `--name` gives: `--name my-shop` looks for `tests/MyShop.Tests/MyShop.Tests.csproj`. Without that file, `AGENTS.md` says it found no test project there and where to read how to add one.
- **Playwright tests.** When `playwright.config.ts`, an `e2e/` folder and a `test:e2e` script in `package.json` all exist, `AGENTS.md` names `e2e/` and `npm run test:e2e`.

The command checks those paths and that script only. Where `AGENTS.md` names the files in a suite, such as `AppFactory.cs`, or the Playwright config's two servers, it describes what `netjes new` writes. A suite in another place or under another script is not listed: add a line for it to `AGENTS.md`. The check runs when the command writes the file. After you add a suite, compare with `npx netjes agents --force`, as under [After upgrading Netjes](#after-upgrading-netjes). The skill is the same in every app and states those checks for any app.

## After upgrading Netjes
nSee [Upgrading](upgrading.md) for the package commands and checks.

The skill and `AGENTS.md` describe the version that wrote them. The skill belongs to Netjes, so replace it with the installed version's:

```bash
rm -r .claude/skills/netjes && npx netjes agents
```

This keeps `AGENTS.md` and `CLAUDE.md`, which belong to the app. To compare your `AGENTS.md` with the installed version's, run `npx netjes agents --force`, which replaces all three. Then restore your additions with `git diff`.

## Working on Netjes itself

The repository has its own [AGENTS.md](../../AGENTS.md), which `CLAUDE.md` imports, for people and agents changing Netjes. Two skills in `.claude/skills/` cover the work:

- [netjes-contributing](../../.claude/skills/netjes-contributing/SKILL.md): making a change, from branch to merge.
- [netjes-verification](../../.claude/skills/netjes-verification/SKILL.md): proving it works.

`scripts/llms.mjs` generates `llms.txt` and `llms-full.txt` from the docs. Run `npm run docs:llms` after changing a document. `npm run docs:check` fails in three cases:

- The generated files are out of date.
- A link in the docs points at nothing.
- A link points at a folder that holds a `README.md` instead of at that file.

In a git checkout the files are built only from the documents git tracks, so `git add` a new document first.
