# Addon release

Each addon repo releases on its own, whenever it is ready. There is no shared monthly cycle, no `release-manifest.yml` and no `repo-catalog.yml`. One shared PowerShell module in this repo does the work, and each addon repo has a thin wrapper script:

- Module: `Contensive5\scripts\addon-release.psm1` (`Invoke-AddonRelease`)
- Wrapper in the addon repo: `scripts\release.ps1` and `scripts\release.cmd`
- aoEcommerce is the first user, with its Playwright e2e suite as the gate before publish

Releasing Contensive5 itself (the core) is a different process: see [release-workflow.md](release-workflow.md).

## Prerequisites

- Windows PowerShell 5.1, git, and the .NET SDK on PATH.
- `Contensive5` cloned next to the addon repo (the wrapper imports `..\..\Contensive5\scripts\addon-release.psm1`, the same pattern as `scripts\build.ps1`).
- A clean working tree in the addon repo.
- For a repo with an e2e suite: Node.js LTS 18 or later (`node.exe`, `npm.cmd`, `npx.cmd`) and the e2e settings file. Set it up once:

  ```cmd
  scripts\release.cmd -SetupE2E
  scripts\release.cmd -CheckE2E
  ```

  `-SetupE2E` creates `%LOCALAPPDATA%\contensive\e2e.env` from `scripts\release\e2e.env.template` if it is missing (it never overwrites), opens it in Notepad and prints where each value comes from. `-CheckE2E` checks every key (OK, MISSING, PLACEHOLDER, INVALID) and the Node tools. It never prints a value, and exits 0 when ready, 1 when not. Full instructions: [e2e-setup.md](e2e-setup.md).
- To publish: access to the Addon Collection Library (`deploy-to-addon-library.psm1`), and write access to the repo's `origin` to push the release.

## Add the wrapper to another addon

1. Copy aoEcommerce's `scripts\release.ps1` and `scripts\release.cmd` into the addon repo's `scripts` folder.
2. Change the parameters passed to `Invoke-AddonRelease`:

   | Parameter | Meaning |
   |---|---|
   | `RepoPath` | the repo root (the wrapper computes it) |
   | `CollectionName` | the collection name used by the library upload |
   | `CollectionPath` | folder holding the collection XML |
   | `DeploymentRoot` | where `build.ps1` writes `<version>\<Collection>.zip`, e.g. `C:\Deployments\aoEcommerce` |
   | `UiPath` | the UI folder (promo image for the library listing) |
   | `SolutionPath` | the solution; its folder is searched for `*Test*.csproj` |
   | `E2EPath` | the suite folder relative to the repo, e.g. `tests\e2e`. Empty means no suite |
   | `NuGetPackageIds` | package ids the build publishes to `C:\NuGetLocalPackages`. Empty means none |

3. Add `.release/` to `.gitignore`. (JSON written by the script, the state file and `releases\*.json`, is UTF-8 without a BOM.) Make sure `releases/` is not ignored (Visual Studio ignore lists often contain `[Rr]eleases/`; add `!/releases/`). Add a `releases/README.md`.
4. The repo needs `scripts\build.ps1` (it is run with `CONTENSIVE_NOPAUSE=1`) and `main` and `dev` branches.

## The steps

A release runs these steps in order. With no `-Step`, it runs every remaining step and stops at the first one that does not finish.

| Step | What it does |
|---|---|
| `preflight` | Clean working tree, `git fetch origin`, `git` and `dotnet` present. When the run can reach e2e (a full run, `-Step e2e` or `-Step preflight`) and the repo has a suite, also: `node`, `npm`, `npx` and the e2e settings check. Runs at the start of every run. |
| `merge` | Checks out `main`, `pull --ff-only origin main`, merges `origin/dev` (`--no-edit`), then pushes `main` (`git push origin main`). Publish needs the built commit on `origin/main`. Skipped in a hotfix. |
| `packages` | Only with `-UpdatePackages`: runs `scripts\release\update-contensive-packages.ps1` on the repo. If it changes files, they are listed and the script asks `Commit package updates on main? (y/N)`. `y` commits "Update Contensive packages" and pushes `main`; `n` fails the step with instructions. Otherwise `skipped`. |
| `build` | Needs HEAD on `main` (the hotfix branch in a hotfix), a clean tree, and a branch that contains `origin/main`. Runs the repo's `scripts\build.ps1`. Then requires a **new or changed** collection zip in a version folder under `DeploymentRoot` (zips are snapshotted before the build), and records the version, the zip path, its SHA-256 and the commit. A build that leaves tracked changes fails. |
| `test` | Needs HEAD = the build commit and a clean tree. `dotnet test` on the repo's test projects (`--no-build` when the build step already compiled the project), with `--logger "console;verbosity=normal"` so each test prints a `Passed`/`Failed`/`Skipped` line as it finishes. Records the counts (from either summary format, one per target framework). `skipped` when there is no test project. |
| `e2e` | Only with an `E2EPath`; otherwise `skipped` ("no e2e suite"). Needs HEAD = the build commit and a clean tree. See "The e2e gate" below. |
| `publish` | Needs HEAD = the build commit, a clean tree, and HEAD on `origin/main` (the pushed hotfix branch in a hotfix). Checks the publish gate, asks `Publish <collection> <version> to the addon library? (y/N)`, re-checks everything and that the zip the upload would use is the built zip, then uploads on `y`. |
| `record` | Writes `releases\<version>.json`, commits it on `main` as `Release <version>`, tags `v<version>`, asks `Push main and tag v<version> to origin? (y/N)` and pushes. Then asks `Merge main back into dev and push dev? (y/N)` and does it on `y` (a conflict is aborted and reported). The step stays **pending** until the push has succeeded, and a re-run resumes: when the record is already committed and the tag is on HEAD it goes straight to the push. |

## A normal release

```cmd
scripts\release.cmd
```

Run it from the addon repo. After a finished release, run `scripts\release.cmd -New` first: it only resets the state, then `scripts\release.cmd` starts the next release. It prints each step and a status table at the end. The last step offers to merge `main` back into `dev` (the release record is on `main`); if you answer `n`, do it by hand.

Package refresh first (when core was released since the last addon release):

```cmd
scripts\release.cmd -UpdatePackages
```

## One step, retry, status, next release

```cmd
scripts\release.cmd -Status                 steps, notes, e2e result and report path, the last 5 releases
scripts\release.cmd -Step build             run one step (the steps before it must be done or skipped)
scripts\release.cmd -Step e2e -Retry        re-run a step that failed
scripts\release.cmd -New                    reset the state for the next release; runs nothing (refused while one is in progress)
scripts\release.cmd -New -Force             throw away an unfinished release's state; runs nothing
```

A failed step is never re-run silently: the next run stops at it and tells you to use `-Retry`. `-Retry` resets that step and runs it again, then carries on with the remaining steps (unless you gave `-Step`).

Re-running a step makes every later step stale, so `-Retry`, `-Mark pending|failed` and `-UpdatePackages` (reopening `packages`) reset every later step to pending (a step skipped because the repo has no tests or no suite stays skipped). At or before `build` the recorded version, zip and commit are cleared too. If `main` (or the hotfix branch) moved since the build was recorded, build, test, e2e, publish and record are reset the same way. The release commit made by `record` does not count as a move.

Switch combinations that make no sense are refused: `-Reason` without `-Mark`, `-Force` without `-New`, `-Retry` with `-Mark`, `-New` with `-Step`, `-Retry`, `-UpdatePackages`, `-Hotfix` or `-Branch`, and `-Status`, `-SetupE2E` or `-CheckE2E` with any other switch.

## The e2e gate

"Has a suite" is decided by the wrapper (`E2EPath`). If it is set but `playwright.config.ts` is missing in that folder on the checked-out branch, the step fails ("suite missing on branch X"). It is never skipped.

If the settings file is missing, a key is missing, a value is still a `<placeholder>` or `changeme`, or `E2E_BASE_URL` is invalid, the run prints an "E2E SETUP INCOMPLETE" block (what is wrong, the file path, the two commands above) and changes nothing on the site.

What the e2e step does, in order:

1. Loads `%LOCALAPPDATA%\contensive\e2e.env` (real environment variables win) and checks that `E2E_BASE_URL` is `https` on an allowed host (`test.sitefpo.com` unless `E2E_ALLOWED_HOSTS` says otherwise). Secret values are never printed or written to the state file. `CONTENSIVE_TEST_TOKEN` is read into a variable and is **not** put in the process environment (an existing process variable of that name is hidden for the run and restored afterwards), so `npm ci`, Playwright and the test workers never inherit it. It is passed only to the deploy call.
2. Takes a machine lock (`%LOCALAPPDATA%\contensive\e2e-run.lock`) so two runs cannot overlap on this machine.
3. Runs `npm ci` and `npx playwright install chromium` in the suite folder. It calls `npm.cmd`, `npx.cmd` and `node.exe` explicitly, so Windows PowerShell 5.1 never picks the `.ps1` shims (blocked by a restricted execution policy).
4. Takes the test-site lock (site property `E2E Lock`). If a manual job's build is installed on the test site (`E2E Manual Job`), it prints a warning: the e2e deploy replaces that collection.
5. Deploys **the zip the build step recorded** (the same file publish uploads) to the test site with `CONTENSIVE_TEST_TOKEN`, no prompts, after checking its SHA-256 still matches the build step's. `/installCollection` installs synchronously and answers `{"success":true|false,"message":...}`: HTTP 200 with `success` not `true` fails the step.
6. Waits `E2E_SETTLE_SEC` (default 30 s) for the site to recycle, then for the site to answer 200 twice in a row (up to `E2E_READY_TIMEOUT_SEC`, default 180 s), then runs `npx playwright test`. Installed build = tested build rests on the install result plus the settle wait; the suite does not read the version back from the site.
7. Scans the output after Playwright and before archiving, with the suite's `scripts\scan-secrets.mjs` (`node scripts/scan-secrets.mjs` in the suite folder). Exit code 1 fails the step ("secret value found in e2e output"): the results in `e2e-results` and `playwright-report` contain the leak and must not be shared, and nothing is archived. Exit code 2 is a warning noted on the step. When the suite has no `scan-secrets.mjs` (aoEcommerce gets it with the e2e-seed-endpoint PR), the step prints `WARNING: scripts/scan-secrets.mjs not found, e2e output not scanned` and puts that line in the step notes, so the run is visibly unscanned.
8. Archives the HTML report and results under `C:\Deployments\e2e-reports\<repo>\<runId>\` (override the root with `E2E_REPORT_ROOT`) and records the passed/failed/flaky/skipped counts and the report path.
9. Always (even on failure), restores any leftover site-property snapshot, releases the test-site lock and the machine lock.

The step is `failed` when any test fails, when there is no readable `results.json`, when **0 tests passed**, when the `smoke`, `seed` or `regression` project is missing from the results, or when the suite reports that site properties were **not** restored (restore them from the archived `run-info.json` before anyone tests). In release runs `CI=1`, so a failing test is retried up to 2 times; a test that fails then passes is **flaky** and is counted, not failed.

The archive folder holds Playwright traces, screenshots and videos. Treat it as sensitive: a trace can record typed values. Keep it on the release machine.

### The publish gate and the override

- `publish` cannot start until `e2e` is `done` or `skipped`.
- Publish recomputes the SHA-256 of the built zip and of the zip the library upload would pick, and refuses with "Collection zip changed since e2e tested it" if either differs from the zip e2e tested (someone rebuilt in between). Re-run e2e. The same check against the built zip runs right before the upload in every case, including when there is no suite.
- A repo with an e2e suite cannot skip e2e without an override. A repo with no suite skips it, and publish asks `Verified on the local site? (y/N)` instead.
- To publish despite a failure (for example a known third-party outage):

  ```cmd
  scripts\release.cmd -Mark done -Step e2e -Reason "Stripe hosted page outage, AcceptAll regression passed"
  ```

  `-Reason` is required for `-Mark done` or `-Mark skipped` on every step (the build step cannot be marked done by hand: it must run). On e2e it is stored as `override_reason` with the user name, time and the SHA-256 of the built zip (`override_sha256`), shown in `-Status`, and copied into the release record. An override needs a build first, and publish refuses it if the zip it would upload is a different one. `-Mark pending -Step e2e` or `-Mark failed -Step e2e` clears the override and the tested artifact, and resets the later steps. For other steps `-Reason` goes into the notes.
- For each id in `NuGetPackageIds`, publish checks that `C:\NuGetLocalPackages\<id>.<version>.nupkg` exists (the build copies it there) and fails if not.

## Hotfix

A hotfix ships from its own branch, still through test, e2e and publish:

```cmd
scripts\release.cmd -Hotfix -Branch hotfix/20261106-fix-refund
```

The branch name must be a safe git name, must exist on `origin`, must contain `origin/main`, and cannot be `main`, `master` or `dev`. The tree must be clean. The script checks the branch out and fast-forwards it (warning if it does not contain `origin/main`), runs preflight, build, test, e2e, publish and record, and returns the repo to the branch it was on, whether the run succeeded or not. `merge` and `packages` are skipped. The build uses the package references already on the branch.

If the branch tip changed since the last run, build, test, e2e, publish and record are reset to pending, so an old zip is never tested or published under a new commit. Publish requires the hotfix branch to be pushed. `record` commits the release file on the hotfix branch, tags it and pushes the branch and the tag (after the question); nothing is committed to `main` and `dev` is not touched. Afterwards open PRs to merge the hotfix branch into `main` and `dev`. Pass `-Hotfix -Branch` again for `-Step` and `-Retry` runs.

## State and release records

- `<repo>\.release\current.json` (git-ignored): the release in progress. Each step's status, timestamp and notes; the version, commit, zip path and SHA-256; the e2e results, report path and override. Only this repo's own state is ever read. Delete it, or use `-New -Force`, to start over.
- `<repo>\releases\<version>.json` (committed): the permanent record of a release: version, commit, zip SHA-256, test and e2e counts, e2e report path, override reason if any, publish time and the user who ran it.

## When something fails

The run stops at the first failing step, prints the error and marks the step `failed` with the message as its note. Nothing after it runs. Fix the cause and run `scripts\release.cmd -Retry` (or `-Step <name> -Retry`). A failure in `e2e` still restores the test site and releases both locks. If `merge` conflicts, resolve the conflict in git by hand, push `main`, and then mark it: `scripts\release.cmd -Mark done -Step merge -Reason "resolved by hand"`. If publish or the push was answered `n`, the step stays pending (publish, record) and the next run asks again. If the merge of `main` into `dev` conflicts, it is aborted; merge by hand, push `dev`, then `scripts\release.cmd -Step record -Retry` finishes (it resumes at the push).
