# Releasing EliteLevel Game Asset Studio

The tag workflow tests, builds a Windows installer, a macOS package and a Linux AppImage, creates the GitHub release, and attaches `SHA256SUMS.txt`. Do the steps below on `main`.

1. Set `<Version>` in `Directory.Build.props` to `X.Y.Z`.
2. Add a `CHANGELOG.md` section headed `## X.Y.Z`. That section is the What's new text.
3. Commit, then tag and push:

```text
git tag vX.Y.Z
git push origin vX.Y.Z
```

A tag with a hyphen after the version (`v0.3.0-beta.1`) is published as a pre-release. The changelog heading must match (`## 0.3.0-beta.1`).

## What a release contains

- `GameAssetStudio-<version>-Windows-Setup.exe`
- `GameAssetStudio-<version>-macOS-AppleSilicon.pkg`
- `GameAssetStudio-<version>-Linux-x64.AppImage`
- `SHA256SUMS.txt`, written from the GitHub asset digests

Windows is the Elite Level Installer wrapped around Velopack's `Setup.exe`. It installs for the current user to `%LocalAppData%\Programs\EliteLevelSoftware\GameAssetStudio` with no administrator, or for all users to `%ProgramFiles%\EliteLevelSoftware\GameAssetStudio`. Change location installs to `<chosen folder>\EliteLevelSoftware\GameAssetStudio` instead, and `--install-dir "<folder>"` does the same silently. The installer checks free space on the chosen drive first. The installer includes the app, the `egas` command line, and both plugins. The macOS package is unsigned and Linux is best-effort (it does not fail the workflow).

No game data and no keys are ever part of a release. CI refuses a commit that tracks `prod.keys`, `title.keys`, disc images, CPKs or Switch containers.

## Building the Windows installer locally

```text
pwsh scripts/build-windows-installer.ps1
pwsh scripts/smoke-windows.ps1 artifacts/GameAssetStudio-X.Y.Z-Windows-Setup.exe
```

The smoke test installs for the current user, checks the layout, the Start Menu shortcut and the uninstall entry, runs `egas`, opens and closes the app, uninstalls, then installs to a custom folder, checks it and uninstalls again. It refuses to run if Game Asset Studio is already installed.

## After the release

Put the Windows installer link and its SHA-256 from `SHA256SUMS.txt` in the README Download section.