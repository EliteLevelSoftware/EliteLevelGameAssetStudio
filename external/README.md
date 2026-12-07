# External

`EliteLevelDiscfolio` is a git submodule of [EliteLevelSoftware/EliteLevelDiscfolio](https://github.com/EliteLevelSoftware/EliteLevelDiscfolio), pinned to the `v0.7.1` release commit `e521963ca8045718ef3de64c2690cafbd666a28a`.

The URL is public HTTPS, so a plain clone works with no credentials:

```text
git clone --recurse-submodules https://github.com/EliteLevelSoftware/EliteLevelGameAssetStudio.git
```

Or, in an existing clone:

```text
git submodule update --init
```

Game Asset Studio references `src/EliteLevel.Disc.Core` for disc mounting (including the optional Switch keys path), `src/EliteLevel.Avalonia` for shared controls, and `src/EliteLevel.Paths` for the standard Elite Level Software folders. The Windows installer is built from the pinned checkout's `EliteLevel.Installer` by `scripts/build-windows-installer.ps1`, which copies the sources and never edits the submodule.

To move the pin, check out the new Discfolio tag inside `external/EliteLevelDiscfolio`, run the tests, and commit the changed submodule pointer.