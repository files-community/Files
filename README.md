# LinuxFiles

**LinuxFiles** is an independent, Linux-only port of [Files](https://github.com/files-community/Files),
the modern file manager. It is a fork, not a re-skin: the Windows shell code is replaced with Linux
integrations, and the UI runs on .NET 10 with the [Uno Platform](https://platform.uno/) (Skia desktop).

- **Native Wayland by default**, with an X11/XWayland fallback (`UNO_SKIA_HOST=x11`).
- Status: **alpha** — expect rough edges and keep backups.
  Current release: [0.1.0-alpha8](../../releases/tag/linux-v0.1.0-alpha8); a
  [nightly](../../releases/tag/nightly) build tracks `main`.
- Report issues in [this repository](../../issues).

## Install

| Channel | How |
|---|---|
| Arch Linux (AUR) | `yay linuxfiles-bin` (binary package) |
| Nix | `flake.nix` in the repository root (repackages the release tarball) |
| Other GNU/Linux | Tarballs and AppImage from [Releases](../../releases) |
| Flatpak | Manifest in `packaging/linux/flatpak/` (see [packaging docs](docs/linux-port/packaging.md)) |

Optional runtime features: audio/video previews use `mpv`, HTML previews use `webkit2gtk-4.1`
(both optional — without them the affected previews fall back gracefully).

## Build from source

Requires the .NET 10 SDK. Source builds fetch the pinned Uno fork packages first:

```sh
./build/fetch-uno-wayland.sh
dotnet build src/Files.App -f net10.0-desktop
```

Platform unit tests live in `tests/Files.Platform.Tests`. For UI checks on a private display use
`scripts/linux/headless-run.sh` (never your desktop session). Publishing and packaging helpers
(AppImage, Flatpak, AUR recipes, user-local install) are described in
[docs/linux-port/packaging.md](docs/linux-port/packaging.md).

## Upstream policy

LinuxFiles is an independent fork of [files-community/Files](https://github.com/files-community/Files).
There is **no automatic upstream sync** (none since 2026-10-12); fixes are cherry-picked selectively by
hand per [docs/linux-port/upstream-policy.md](docs/linux-port/upstream-policy.md). Inherited licenses,
notices and contributor attribution are preserved (`LICENSE-MIT`, `LICENSE-MPL`, `NOTICE.md`).

## Documentation

Developer and port documentation lives under [`docs/linux-port/`](docs/linux-port/), indexed in
[docs/linux-port/README.md](docs/linux-port/README.md). Release notes for each alpha are in
[CHANGELOG.md](CHANGELOG.md).
