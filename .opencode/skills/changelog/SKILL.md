---
name: changelog
description: "Bump the TeslaLogger version and move the changes of the new release into TeslaLogger/bin/changelog.md. USE FOR: changelog, changelog anpassen, version bump, version hochzählen, release preparation, new version, changelog aktualisieren. DO NOT USE FOR: translating the changelog, editing the docs site (docs/extras/changelog.md is only a landing page)."
license: MIT
metadata:
  author: TeslaLogger
  version: "1.0.0"
---

# TeslaLogger Changelog + Version Bump

A release is always: **bump the version FIRST**, then write the changelog
entries for the new version. Both files stay **uncommitted** in the working
tree — the user reviews, commits, tags and pushes personally. See the
⚠️ ABSOLUTE RULE in `AGENTS.md`: never `git commit`/`git push`/`git tag` here,
because a push to `NET8` builds and uploads to ~8000 live installations.

## The two files of a release

| File | Role |
|---|---|
| `TeslaLogger/Properties/AssemblyInfo.cs` | the version. `AssemblyVersion` + `AssemblyFileVersion` must both carry the same number. The RPI CI/CD reads the version from here (`.github/workflows/RPI_dotnet8*.yml`). |
| `TeslaLogger/bin/changelog.md` | the changelog shipped to users. The RPI zip copies this file (line 85 of both RPI workflows), the Docker image copies the whole `TeslaLogger/bin` folder (`Dockerfile` line 23). At runtime the admin panel fetches it via `getfile/changelog.md` (`WebServer.cs` `allowed_getfiles`). |

NOT part of a release: `docs/extras/changelog.md` (docs-site landing page,
almost empty) and `TeslaLogger/GrafanaPlugins/.../CHANGELOG.md` (third-party
Grafana plugin).

## Workflow

### 1. Bump the version FIRST

Read the current version:

```
grep: AssemblyVersion (in TeslaLogger/Properties/, include: AssemblyInfo.cs)
```

Bump rules — follow the repo history (`git tag --sort=-creatordate`):

| Change batch | Bump | Example | Changelog heading |
|---|---|---|---|
| features / mixed batch (default) | minor: `X.Y+1.0` | 1.64.1.0 → 1.64.2.0 | `# Version 1.64.2` |
| bug-fix-only batch | patch: `X.Y.Z+1` | 1.63.25.0 → 1.63.25.1 | keep `# Version 1.63.25` or add `# Version 1.63.25.1` (both patterns exist) |

If it is unclear whether the batch is minor or patch, ask the user before
editing. Update **both** attributes and keep the exact line format (the
`AssemblyVersion` line has a trailing space).

### 2. Collect the changes since the last bump

```
git log --oneline <last-bump-commit>..HEAD
```

Find the last bump commit with
`git log --oneline -5 -- TeslaLogger/Properties/AssemblyInfo.cs` or the newest
tag. Inspect candidates with `git show <commit> --stat` (and the diff when the
message is not enough).

Classify every commit:

- **user-facing** → changelog entry: features, bug fixes, UI changes, behavior
  changes, restore/docker/admin-panel changes
- **technical, skip**: unit tests, `.gitignore`, build-file deletions,
  `AGENTS.md`, CI-only changes, merge commits

### 3. Write the changelog

Edit `TeslaLogger/bin/changelog.md` with the **edit tool** — never rewrite the
whole file. It is CRLF **without BOM**; a full rewrite shows the whole file as
changed in the diff.

- New section at the very top (after the leading empty line):
  `# Version X.Y` + entries + blank line, above the previous version section.
- Entries that were already added under the OLD version's heading during
  development but belong to the new release → move them into the new section
  (the old heading keeps only what already shipped with it).
- One `- ` bullet per change, **English**, user perspective (what the user
  notices), no internal details (column names, class names, SQL, file paths).
- Prefixes per the existing style: `BF:` for bug fixes, `Update:` for
  update-mechanism changes, plain text otherwise. No trailing periods.
- Within a section the newest entries come first (established order).
- The changelog is public — no credentials, no fleet-internal details.

### 4. Verify and report

- `git diff` must show only `AssemblyInfo.cs` + `changelog.md`.
- `grep: <old version>` — the old number may only remain in historical
  changelog sections, never in code.
- Report: old → new version, the entries added/moved, and remind the user that
  commit + tag + push are his steps (RPI builds read the version from
  AssemblyInfo.cs, the Docker release uses the git tag).

## Never

- Never `git add`/`git commit`/`git push`/`git tag` or trigger workflows.
- Never bump only one of the two version attributes.
- Never edit `docs/extras/changelog.md` or the Grafana plugin CHANGELOG for a release.
