# Release Notes - Dev Branch (2026-12-15)

Summary of changes on the `dev` branch since it diverged from `main`.

---

## Image Processing: Replace ImageSharp with SkiaSharp

The image library has been switched from **SixLabors.ImageSharp 2.1.13** to **SkiaSharp 4.159.0**, with platform-specific native asset packages for Windows (`SkiaSharp.NativeAssets.Win32`) and Linux (`SkiaSharp.NativeAssets.Linux.NoDependencies`).

Key changes in `ImageController`:

- Supported file types updated for SkiaSharp capabilities; formats SkiaSharp can read but not write (GIF, BMP) are saved as PNG when resized.
- **Alt-size records now store the actual saved file dimensions** instead of the requested or source dimensions. The `ImageAltSizeListModel` version is bumped from 2 to 3; older records are re-read from the file when used.
- A correction pass fixes size records that were saved before this change.
- New characterization tests cover output file size, format, alpha transparency, and animated frames.

## OAuth: Custom-Scheme Redirect Support

- **`WebServerController.normalizeUrl`** now passes through absolute URIs with non-HTTP(S) schemes (e.g. `claude://`). Previously, custom-scheme redirect URIs were incorrectly treated as relative site paths.
- A null guard was added to `normalizeUrl` with accompanying test coverage.
- **`OAuthAuthorizeRemoteMethod`** now validates the `redirect_uri` against the registered client's allowed list before redirecting, preventing open-redirect attacks. Unregistered clients are still allowed through for backward compatibility.

## Security: Pin Microsoft.Bcl.Memory

`Microsoft.Bcl.Memory` is pinned to **9.0.23** to address vulnerability **GHSA-73j8-2gch-69rq** (transitive dependency via `Microsoft.IdentityModel.Tokens`).

## Uninstall: Retry on Locked Files

`etc/uninstall-core.ps1` now retries failed deletes up to 5 times with a 3-second delay. Background processes that briefly hold files open no longer cause the uninstall to fail immediately.

## Addon Release Pipeline

A new **`scripts/addon-release.psm1`** module (~2,000 lines) provides a complete per-addon release workflow:

- Steps: preflight, merge, packages, build, test, e2e, publish, record.
- Resumable state file at `<repo>/.release/current.json`.
- Publish gate with y/N confirmation before uploading to the Addon Collection Library.
- Hotfix path that skips the merge step.
- `-New` flag resets state without running any steps.
- Scan-secrets warning before push.
- Documentation added in `docs/addon-release.md`.

## Release Runner Improvements

- `-Help` / `--help` / `-h` / `/?` now works correctly (no positional binding).
- Unknown arguments are rejected with an error.
- Test output now prints each test as it finishes and reads both `dotnet test` summary formats.

## Collection XML: Remove Password Hash Tool

The "Convert Text Passwords to Hashed" addon and its backing class (`ConvertToHashedPasswordToolClass`) have been removed from both the collection XML and the codebase.

## Build & Tooling

- `scripts/build-core.cmd` now manages `web.config` assembly binding redirects automatically during the build.
- Crawler user-agent list updated.
- AdminUI pattern documentation updated for records-per-page gear implementation guidance.

## Plans & Docs

- `plans/move-files-private.md` added (private file relocation plan).
- `docs/addon-release.md` added (addon release workflow documentation).
- `docs/e2e-testing-strategy.md` updated to reference the per-repo addon release.
