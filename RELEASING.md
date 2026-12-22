# Releasing the NUnit engine and console

The engine and console are built from several repositories, each released separately. This guide
gives the order to release them in, the steps for each one, and what to do when a release fails.

Here, a _public release_ is a stable, `beta.N` or `rc.N` version that goes to nuget.org,
Chocolatey and GitHub. Every other build of `main` goes only to our MyGet feed, for our own use.

## Rules for every release

- **A public release depends only on public packages.** Every NUnit package it depends on must
  already be on nuget.org, or on chocolatey.org for a Chocolatey package. Versions such as
  `4.0.0-beta.7.2` or `4.1.4-alpha.0.4` are only on MyGet.
- **Release only what has changed.** If a repository has no changes to release, keep using its
  current public version.
- **Never reuse a version.** Once a package is on nuget.org or Chocolatey, any change to it needs
  a new version.

## Release order

Release a repository only after everything above it that it depends on is public.

| Step | Repository | Depends on |
|---|---|---|
| 1 | [NUnit.Cake.Recipe](https://github.com/nunit/NUnit.Cake.Recipe) | Nothing here, but every other repository builds with it |
| 2 | [NUnit.Engine.Api](https://github.com/nunit/NUnit.Engine.Api) | |
| 3 | [NUnit.Common](https://github.com/nunit/NUnit.Common) | Engine.Api |
| 4 | [NUnit.Extensibility](https://github.com/nunit/NUnit.Extensibility) | Engine.Api, Common |
| 5 | [NUnit.Agent.Core](https://github.com/nunit/NUnit.Agent.Core) | Engine.Api, Common, Extensibility |
| 6 | The agents: [net462](https://github.com/nunit/net462-pluggable-agent), [net80](https://github.com/nunit/net80-pluggable-agent), [net90](https://github.com/nunit/net90-pluggable-agent), [net10](https://github.com/nunit/net10-pluggable-agent), [net11](https://github.com/nunit/net11-pluggable-agent) | Engine.Api, Common, Extensibility, Agent.Core |
| 6 | The extensions: [nunit-project-loader](https://github.com/nunit/nunit-project-loader), [nunit-v2-result-writer](https://github.com/nunit/nunit-v2-result-writer) | Engine.Api, Extensibility |
| 7 | [nunit-console](https://github.com/nunit/nunit-console) | All the libraries, and the agents it bundles |

Repositories in the same step can be released in any order, or together.

The [V2 framework driver](https://github.com/nunit/nunit-v2-framework-driver) and the
[Visual Studio project loader](https://github.com/nunit/vs-project-loader) aren't part of this
sequence and are released on their own.

## Releasing one repository

### 1. Update its dependencies

Set each NUnit dependency to the public version you want, in a pull request:

- **The recipe:** the `#load` line in `build.cake`.
- **The libraries:** `Directory.Packages.props` (in `src` for NUnit.Agent.Core).
- **The agents bundled with the console,** which are listed in four files that must agree:
  `Directory.Packages.props`, `KnownExtensions.cake`, `nuget/runners/NUnit.ConsoleRunner.nuspec`
  and `choco/nunit-console-runner.nuspec`. Chocolatey spells pre-release versions differently:
  `4.1.5-beta.1` on nuget.org is `4.1.5-beta001` on Chocolatey.

Look up each version on nuget.org or chocolatey.org. A successful build doesn't prove that a
package is public, because `NuGet.config` may allow it to come from MyGet.

### 2. Prepare the milestone

The release notes are generated from a milestone with exactly the same name as the version, for
example `4.0.0-beta.6`.

- Add the issues completed since the last release, and any pull request without an issue that
  belongs in the notes.
- Move open issues to another milestone.
- Give each item exactly one of these labels: `Breaking Change`, `Feature`, `Enhancement`, `Bug`,
  `Build` or `Documentation`. An item with two of them is listed twice. `Refactor` keeps an item
  out of the notes. An item with none of these labels stops the release. Each repository lists the
  labels it accepts in `GitReleaseManager.yaml`.

### 3. Check that it's ready

- The latest CI run on `main` passed.
- **For the console:** review the pending acceptance tests, as described in
  [BUILDING.md](BUILDING.md), and check that [BREAKING_CHANGES.md](BREAKING_CHANGES.md) is up to
  date.

### 4. Push the tag

The tag is the version, with no `v` in front. Tag the release commit on an up-to-date `main`, and
push only that tag:

```
git switch main
git pull
git tag 4.0.0-beta.6
git push origin 4.0.0-beta.6
```

**This starts the public release.** Two things to watch for:

- The tagged commit must already be on GitHub's `main`, or the release stops.
- Don't use `git push --tags`. It starts a release for every local tag that isn't on GitHub.

### 5. Watch the Release workflow

The workflow first checks that the release is allowed, and stops with a list of problems if it
isn't. It then builds, tests and packages, creates a draft GitHub release, publishes the packages,
attaches them to the release, closes the milestone and publishes the release.

It doesn't check that the dependencies are public, so that check in step 1 is up to you.

### 6. Check the result

- Each package is on nuget.org. A new version can take a while to appear.
- Each Chocolatey package is on chocolatey.org. It may have to wait for moderation.
- The GitHub release is published with the packages attached, and is marked as a pre-release if it
  is one.
- The milestone is closed.

Wait until the packages can be found on nuget.org before updating the next repository.

**For the console,** also update the
[release notes](https://docs.nunit.org/articles/nunit-engine/release-notes.html) on the web site
and announce the release.

## When a release fails

Look in the workflow log for the first error. It's usually safe to run the job again after fixing
the cause: packages already on a feed are skipped, and the draft release is updated.

| Problem | What to do |
|---|---|
| "is not a public release: the tagged commit isn't on main" | Push `main`. Delete the tag on GitHub with `git push origin :refs/tags/<version>`, then push it again. |
| A milestone problem, or an item without a label | Fix the milestone, then run the failed job again. Nothing has been published yet. |
| A build or test failure | If the cause was temporary, run the failed job again. If the code needs a fix, see below. |
| 403 from nuget.org or Chocolatey | The key has expired, or its account isn't an owner of that package. Ask an owner to fix that, then run the failed job again. If it can't wait, publish by hand as described below. |
| "GitHub release is already published" | Someone finished the release by hand. Check the result as in step 6 instead of running it again. |

### When the code needs a fix

If nothing has reached nuget.org or Chocolatey, merge the fix, delete the tag locally and on
GitHub, and tag the new commit. Otherwise, leave the tag alone and release a new version.

### Publishing by hand

This needs your own API key, from an account that owns the package. Set it in `NUGET_API_KEY` or
`CHOCO_API_KEY`, then build the tagged version and publish it:

```
git switch --detach 4.0.0-beta.6
build -t Package
build -t PublishToNuGet
```

Use `PublishToChocolatey` for Chocolatey. Then run the failed job again on GitHub. It skips what
you published and finishes the release. Don't publish the GitHub release yourself first, or the
job will refuse to run.
