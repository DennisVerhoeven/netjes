# Releasing Netjes

The Release workflow, [.github/workflows/release.yml](.github/workflows/release.yml), releases the npm package `netjes` and the NuGet packages `Netjes` and `Netjes.Images.SkiaSharp` together, under one version. Nothing is published on a push or a tag. A maintainer starts the workflow for a tag and approves the publishing job.

## What the workflow does

1. Checks out the tag it is given, such as `v0.0.1`.
2. Stops unless all of these hold:
   - The CI workflow passed on `main` for the tag's commit. That run includes both end-to-end suites, the package check and the tests on macOS and Windows.
   - The version in the tag is the version in each of these places:
     - `packages/netjes/package.json`, its entry in `package-lock.json` and `Directory.Build.props`;
     - the example page package's `examples/HelpCenter/package.json` and its entry in `package-lock.json`, whose peer range on `netjes` is `^<version>`;
     - the places in the docs that pin the version.
   - Every `blob`, `tree` and `raw.githubusercontent.com` link to this repository in the three package READMEs is on `main`. Step 4 moves them to the tag. The READMEs: `packages/netjes/README.md`, `src/Netjes/README.md`, `src/Netjes.Images.SkiaSharp/README.md`.
   - `CHANGELOG.md` has an entry for that version.
   - `packages/netjes/package.json` names this repository, which npm checks against the provenance statement.
3. Builds, then runs the type checks, `npm test` (the Vitest suites and the script tests, including the release script's), the generated-types check and the .NET tests.
4. Moves the package READMEs' links from `main` to the tag with `node scripts/release.mjs links <version>`. The registries, npmjs.com and nuget.org, show the README each version was packed with and resolve no relative link. The change stays in the job's checkout. Then it packs the three packages. It checks that each file name carries the version and that each package's README is the moved one (`cmp`). It uploads the packages as the `packages` artifact.
5. Waits for a reviewer to approve the `release` environment, then pushes the NuGet packages to nuget.org (trusted publishing) and publishes the npm package with provenance.
6. Creates the GitHub release for the tag, with the changelog entry as its notes and the packages attached.

Each publishing step skips a version that is already published, so a run that failed halfway can be re-run.

The checks of step 2 other than the CI run also work locally: `node scripts/release.mjs check v0.0.1 --repository DennisVerhoeven/netjes`.

`node scripts/release.mjs links <version>` makes step 4's change to the READMEs in a checkout. Run it once: a second run refuses the tag links the first one wrote. `git checkout -- packages/netjes/README.md src/Netjes/README.md src/Netjes.Images.SkiaSharp/README.md` puts the READMEs back.

## One-time setup

The workflow needs the repository, the `release` environment and the registry accounts. Set them up in the web interfaces: nothing in the repository changes.

### GitHub

1. Create the public repository https://github.com/DennisVerhoeven/netjes and push `main`. CI runs on that push.
2. **Settings → Actions → General**: set the default workflow permissions to read-only. Each workflow asks for the extra permissions it needs.
3. **Settings → Rules → Rulesets**:
   - For `main`: require a pull request and the status checks `build-and-test`, `e2e (Blog)`, `e2e (TaskBoard)` and `packages`, and block force pushes. The jobs on macOS and Windows, `build-and-test (macos-latest)` and `build-and-test (windows-latest)`, are not required here. A release still needs them, since it requires the whole CI run on `main` to have passed.
   - For tags matching `v*`: restrict creation, updates and deletion to maintainers, so a release tag cannot move after its CI run.
4. **Settings → Environments → New environment** `release`:
   - Required reviewers: the maintainers who may publish. With a single maintainer, leave "Prevent self-review" off.
   - Deployment branches and tags: selected branches, `main` only. The workflow is started from `main`.
   - Environment secret `NUGET_USER`: the nuget.org profile name of the account that owns the packages, not its e-mail address.
   - Environment secret `NPM_TOKEN`: see npm below.
5. In the security settings, enable private vulnerability reporting (`SECURITY.md` asks reporters to use it), Dependabot alerts and security updates. Version updates are configured in [.github/dependabot.yml](.github/dependabot.yml).
6. **Settings → General → Features**: turn on Discussions. The README, `CONTRIBUTING.md` and the issue chooser's contact link send questions there, and their links lead nowhere until it is on.
7. **Settings → General → Social preview**: upload [assets/social-preview.png](assets/social-preview.png), the Netjes mark and name at 1280x640. Links to the repository show it instead of the owner's avatar. `node assets/render.mjs` makes it from `assets/social-preview.svg`.

### nuget.org

1. Sign in with the account that will own the packages, with two-factor authentication on.
2. **Your profile → Trusted Publishing → Create**, with these values, one package per line:

   ```text
   Package owner                 DennisVerhoeven
   CI/CD provider                GitHub Actions
   Repository owner              DennisVerhoeven
   Repository                    netjes
   Workflow file                 release.yml
   Environment                   release
   Scope                         Push new packages and package versions
   Glob patterns and packages    Netjes
                                 Netjes.Images.SkiaSharp
   ```

   A policy covers every package its owner has, so it works for the first push too. The workflow exchanges the job's OIDC token for an API key that is valid for one hour, so there is no NuGet API key to store. If nuget.org shows the policy as temporarily active, publish within seven days or restart the window.
3. Reserve the `Netjes` ID prefix. E-mail account@nuget.org with the owner's display name, asking for `Netjes` and `Netjes.*`. Once reserved, only that owner can push packages whose IDs start with it, and nuget.org marks them as verified. The criteria are in [ID prefix reservation](https://learn.microsoft.com/nuget/nuget-org/id-prefix-reservation). Ask around the first push.

### npm

npm sets up trusted publishing per package, in the package's settings, so you cannot set it up before `netjes` exists. The first release publishes with a token.

1. Sign in to npmjs.com with the account that will own `netjes`, with two-factor authentication on.
2. For the first release, create a granular access token with the permission "Read and write (publish and stage)". The stage-only permission cannot run `npm publish`. Select all packages, since `netjes` does not exist yet. Check "Bypass two-factor authentication" and set an expiry a few days out. Store the token as the `NPM_TOKEN` secret of the `release` environment.
3. For the release after that, set up trusted publishing just before it:
   - Open **netjes → Settings → Trusted publishing** and add GitHub Actions with owner `DennisVerhoeven`, repository `netjes`, workflow `release.yml` and environment `release`.
   - Allow direct `npm publish`. New configurations allow only `npm stage publish` by default.

   A new configuration expires if nothing publishes through it within two days. npm then publishes through trusted publishing rather than the token. Afterwards, set the package's publishing access to "Require two-factor authentication and disallow tokens", revoke the token and delete the `NPM_TOKEN` secret.

The publish job installs npm 11, which trusted publishing needs (11.5.1 or later). Node.js 22 comes with npm 10.

## Cutting a release

1. On a branch off `main`, make these changes:
   - Run `npm pkg set version=<version> -w packages/netjes`, and set the same `<Version>` in `Directory.Build.props`. `VersionTests` fails when the npm and NuGet versions differ.
   - Set the example page package's version and its peer range on `netjes`: `npm pkg set version=<version> peerDependencies.netjes=^<version> -w examples/HelpCenter`. Its NuGet half takes the version in `Directory.Build.props`. An app stops at startup when its page package's halves have two versions, or when its Netjes is outside the package's range. Without this change both examples stop. `VersionTests` checks it too.
   - Carry both changes into the lockfile with `npm install --package-lock-only`. Change both `package.json` files first. `npm version` updates the lockfile at once, and while the package's peer range and the workspace's `netjes` disagree, npm refuses with `ERESOLVE` (`^0.0.3` is `>=0.0.3 <0.0.4`).
   - Set the same version where the docs pin it. `VERSION_PINS` in [scripts/release.mjs](scripts/release.mjs) lists every pinned text, such as the install commands in the getting-started page and the package READMEs, and the version in the README's "Status" paragraph. `node scripts/release.mjs check` reports a pin that carries another version, or one that has gone from its file. When you reword a pinned text in a doc, change it in `VERSION_PINS` too.
   - Run `npm run docs:llms` to carry the pins into `llms-full.txt`. `npm run docs:check` fails until it has run.
   - Leave the links in the package READMEs on `main`. The workflow moves them to the tag in the packages it publishes. `node scripts/release.mjs check` reports a `blob`, `tree` or `raw.githubusercontent.com` link to this repository, in one of the package READMEs in the checkout, on any other ref.
   - In `CHANGELOG.md`, move the entries under `## [Unreleased]` to a new `## [<version>] - <yyyy-mm-dd>` section. Update the comparison links at the bottom.
   - Run `node scripts/release.mjs check v<version> --repository DennisVerhoeven/netjes`. It reports no problems.
2. Merge it, and wait for CI to pass on `main` for the merge commit.
3. Tag that commit and push the tag:
   ```bash
   git tag -a v<version> -m "Netjes <version>" <commit>
   git push origin v<version>
   ```
4. **Actions → Release → Run workflow**: run it from `main`, with tag `v<version>`. After the check, test and pack job passes, approve the `release` deployment.
5. Check the result:
   - both packages on nuget.org (indexing takes a few minutes);
   - `npm view netjes@<version>`;
   - the READMEs on the package pages of npmjs.com and nuget.org, whose docs links name `v<version>`;
   - the GitHub release;
   - a new app made from the published packages:
     ```bash
     npx netjes@<version> new my-app
     cd my-app && npm test && dotnet test tests/MyApp.Tests && npx netjes dev
     ```

## When something goes wrong

- **A check, test or pack step fails.** Nothing has been published. Fix it on `main`, delete the tag locally and on GitHub, and tag the fixed commit with the same version.
- **The publish job fails halfway**, for example on an expired npm token. Fix the cause and re-run the failed jobs.
- **A published release is broken.** A version cannot be published twice: npm never reuses one, and nuget.org can unlist a version but not delete it. Release a fixed patch version. Then mark the broken one with `npm deprecate netjes@<version> "<reason>"` and unlist it on nuget.org.
