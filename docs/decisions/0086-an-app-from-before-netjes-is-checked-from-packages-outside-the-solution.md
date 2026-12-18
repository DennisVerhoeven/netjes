# 0086 – An app from before Netjes is checked from packages outside the solution

Status: accepted.

## Context

The examples already depend on Netjes. They cannot catch a missing installation step or show which existing responses change.

## Decision

Keep Depot outside the solution. Copy it to a temporary directory, record its responses and apply the getting-started instructions there. Install both packages from a local pack or a release. Give each installation its own NuGet cache so builds with the same version cannot mask each other.

## Consequences

The check exercises the published build targets and the app’s own test settings. Changes to the tutorial and its executable steps must agree. Checking a released version requires the package registries.
