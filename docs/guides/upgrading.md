# Upgrading

Upgrade the NuGet and npm packages together. Before 1.0 a release can change the API. Read the [changelog](../../CHANGELOG.md) for each version you cross and keep the previous publish folder, source and lockfile.

## Change versions

Starting with Netjes 0.0.8, every app needs matching React and React DOM releases in the 19.x series from 19.2 onwards, even with instant loading disabled. Upgrade them together with Netjes.

From the app folder, replace `VERSION` with the same released number in both commands.

```bash
dotnet add package Netjes --version VERSION
npm install netjes@VERSION 'react@^19.2.0' 'react-dom@^19.2.0'
npx netjes generate
npx netjes info
npx netjes generate --check
npm run typecheck
dotnet publish -c Release
```

Check the versions printed by `info` and run the app's server and browser tests. A mismatch fails `info`. The generated file can stay current across an upgrade. For example, going back from 0.0.7 to 0.0.6 in Depot needs no change to the app's types. Run the check even if the diff is empty.

Check layouts that inspect their children and effects that must restart when a hidden page returns. See [While a page loads](routing.md#while-a-page-loads).

## Visitors during a deploy

Keep the Data Protection key ring, application name, cookie scheme and authentication configuration stable. Keep old content-hashed assets available for as long as old tabs may ask for them. The [existing app check](../../scripts/check-existing-app.sh) swaps one process on the same origin. For overlapping instances see [Deployment](deployment.md).

- The same cookie signs the visitor in through both changes. When a page request returns a different build version, the browser loads a new document. Unsaved fields can be lost on a document load.
- A form already open can still post to the same action with its old antiforgery token. Depot keeps its field names, action and validation compatible. Both plain and scripted posts save a valid note or return field errors. A changed action contract can break this.
- A script unique to the previous publish folder gets a 404 once that folder is gone. An unchanged script still served under its hash remains available.

## Going back

Check database and configuration compatibility before restoring the previous deployment. To rebuild with an earlier version, repeat the commands with that version and undo any source changes it cannot read. Restore the matching lockfile and run `npm ci` to reproduce the original dependencies. Run the checks again.

On Linux, `scripts/check-existing-app.sh` goes from the newest release of another version to a local pack and back. Use `--from 0.0.6 --to 0.0.7` for the two published versions. Depot checks that its project file, npm manifest and generated types return to their original contents. That result applies to this app and these version pairs.
