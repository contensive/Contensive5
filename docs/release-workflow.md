# Core Release Workflow

How to release **Contensive5 core** with `scripts/release/release-runner.ps1`.
The runner builds, tests and publishes core only. It does not touch any addon repo.
Addon releases: see [addon-release.md](addon-release.md).

All commands run from an **Administrator PowerShell** prompt:

```
cd C:\Git\Contensive5\scripts\release
```

---

## Prerequisites

- A Contensive5 clone with `main` and `dev` branches (the examples use `C:\Git\Contensive5`). `scripts\build-core.cmd` builds the clone it is started from.
- Feature branches merged into `dev` before you start.
- Administrator PowerShell (the test step runs `upgrade-full.ps1`).
- Visual Studio installed (MSBuild).
- 7-Zip at `C:\Program Files\7-Zip\7z.exe`.
- AWS CLI installed and signed in with rights to `s3://contensive`.
- A clean working tree (no uncommitted tracked changes).

---

## The five steps

Start a release, then run everything, or one step at a time:

```powershell
.\release-runner.ps1 -New          # start a new release (resets .release\current.json)
.\release-runner.ps1 -Run          # run all remaining steps in order; stops at the first failure
.\release-runner.ps1 -Step build   # or run one step
.\release-runner.ps1 -Status       # where things stand (also what you get with no switches)
.\release-runner.ps1 -Help         # list every argument (also --help)
```

A step runs only when every step before it is `done` or `skipped`.
When a step finishes `done`, every later step is reset to `pending` (its result no longer applies). Re-running `build` therefore means `test`, `publish` and `record` must run again.
`-Force` works only with `-New`, and `-Reason` only with `-Mark`.

| Step | What it does |
|------|--------------|
| `merge` | Needs a clean tracked tree. `git fetch`, `git checkout main`, `git pull --ff-only origin main`, `git merge origin/dev`. Nothing is pushed. A failed merge shows the git output. On a conflict, resolve and commit by hand, then `-Mark done -Step merge`. |
| `build` | Needs `main` and a clean tracked tree. Runs `scripts\build-core.cmd /nopause`. Then finds the new folder under `C:\Deployments\Contensive5-Core` (not there before the build, or with a `contensive.zip` written since the build started; the newest zip wins), and records the version (`YY.M.D.S`, no suffix), folder, zip path, zip SHA-256 and the commit built. |
| `test` | Refuses if `contensive.zip` no longer matches the recorded SHA-256. Extracts the zip to a temp folder (`%TEMP%\c5-release-<version>`, always removed afterwards), runs `upgrade-full.ps1` (Administrator) to upgrade the local server and database, then runs `dotnet test` on each `*Test*.csproj` (ProcessorTests, ModelsTests). Tests run with `-p:SkipBotDetectionUpdate=true` so the build does not re-download the tracked bot data files, and with `--logger "console;verbosity=normal"` so each test prints a `Passed`/`Failed`/`Skipped` line as it finishes (the last line shows where a hung run stopped). Pass/fail/skipped counts are added up from every `dotnet test` summary (one per target framework; both the `Passed! - Failed: ...` line and the `Total tests:` block are read) and recorded; if no summary is found only exit codes are kept. A project that reports 0 tests fails the step. Not elevated: the step stays `pending` and says so. |
| `publish` | Automates `etc\s3-deploy-NOT-ELEVATED.cmd`. Refuses unless `contensive.zip` is in the version folder with the recorded SHA-256 (and nothing else is in the folder), and unless a test result newer than the build is recorded (or `test` was marked `skipped`). The hash is checked again after you type `y`, before anything is removed. Runs `aws s3 rm --dryrun` and `aws s3 cp --dryrun` against `s3://contensive/current` and shows them. Then asks `Upload to s3://contensive/current? (y/N)`. Only `y` runs the real `rm`, then `cp`, then `aws s3 ls`. Any non-zero exit fails the step, except a failed final `ls`, which only warns because the upload had already succeeded. |
| `record` | Writes `releases\<version>.json` (version, commit of `main`, zip SHA-256, test results, publish time, user), commits it on `main` as `Release <version>` (`releases/` is un-ignored in `.gitignore`, and the file is added with `git add -f`), creates tag `v<version>`, then asks `Push main and tag v<version> to origin? (y/N)`. Only `y` pushes. If you say no, the commands to push later are printed. |

Only two prompts exist: the upload and the push. Nothing uploads or pushes without a typed `y`.

### S3 risk: `current` can be left empty

Publish keeps today's order: it removes everything under `s3://contensive/current`, then copies the new files.
If the copy fails after the remove, `current` is empty until you upload again. The runner says so in the failure message.
Uploading under the version folder first, then switching `current`, would avoid this. That change is not made yet (Jay decides).

---

## Failure handling

Retry a failed step (resets it to `pending` and runs it again):

```powershell
.\release-runner.ps1 -Step build -Retry
.\release-runner.ps1 -Retry          # retry the failed step and carry on with the rest (implies -Run)
```

Mark a step by hand, for example after fixing a merge conflict yourself. `-Reason` goes in the step notes:

```powershell
.\release-runner.ps1 -Mark done    -Step merge -Reason "conflict in X resolved by hand"
.\release-runner.ps1 -Mark skipped -Step test  -Reason "<who said so, and why>"
.\release-runner.ps1 -Mark pending -Step build        # run a finished step again
```

Marking a step `pending` or `failed` resets every later step to `pending`. Marking `done` or `skipped` is a deliberate override and leaves later steps alone.
A new build clears the earlier test and publish results and resets `test`, `publish` and `record` to `pending`, so run them again after it.
If you mark `build` done by hand, the version and zip hash are not recorded and `test`, `publish` and `record` will refuse: run `build`.

---

## State and release records

- **State** for the release in progress: `.release\current.json` in the repo root. It is git-ignored. It holds step statuses, timestamps, notes, version, zip path and hash, test results and publish time.
- `-New` resets it (nothing is archived). It refuses while a release is in progress unless you add `-Force`.
- If `current.json` is corrupt, the runner says so. Delete the file, or run `-New -Force`.
- `-Status` shows the state and the last 5 files in `releases\`. `-Report` also prints the key facts of those records.
- **Release records** are `releases\<version>.json`, committed on `main` by the `record` step and tagged `v<version>`. They are the permanent history of core releases.

---

## Removed

The runner no longer has tiers, `-All`, `-Tier`, `-Repo`, NuGet updates, staging, e2e, smoke, addon publishing, hotfix mode or the e2e settings commands. `new-release.ps1`, `release-manifest.yml` and `generate-stubs.ps1` are deleted.
`repo-catalog.yml`, `update-contensive-packages.ps1` and `e2e.env.template` stay in `scripts/release/` for the addon release job.

## Files

```
scripts/release/
  release-runner.ps1              # the core release runner
  update-contensive-packages.ps1  # kept for the addon release job
  repo-catalog.yml                # kept for the addon release job
  e2e.env.template                # kept for the addon release job
releases/<version>.json           # one record per release
.release/current.json             # release in progress (git-ignored)
```
