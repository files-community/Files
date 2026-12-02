# Linux port documentation index

Working notes, policies and investigations for the Linux port. Historical plans and spikes are
marked as archived; they describe past decisions, not current guidance. Start with the
[repository README](../../README.md) for build and install basics.

## Policy and rules

| Document | Contents |
|---|---|
| [upstream-policy.md](upstream-policy.md) | Fork independence, the (hand-run) selective cherry-pick process, license/attribution rules |
| [AGENT-RULES.md](AGENT-RULES.md) | Linux developer rules for agents |

## Architecture and behavior

| Document | Contents |
|---|---|
| [wayland-previews.md](wayland-previews.md) | Media and HTML previews without native window embedding |
| [dnd.md](dnd.md) | Clipboard and drag & drop of files (W-CLIP) |
| [volumes-network.md](volumes-network.md) | Volumes and network locations (W-NET) |
| [appearance-transparency.md](appearance-transparency.md) | Appearance: background image, window opacity, backdrop |
| [grouped-virtualization.md](grouped-virtualization.md) | Grouped Grid/List/Cards virtualization |
| [LIST-JUMP.md](LIST-JUMP.md) | Details/Grid list jumps and the Details header |
| [third-party-fonts.md](third-party-fonts.md) | Third-party fonts in the Linux build |
| [residual-windows.md](residual-windows.md) | Residual Windows code audit |

## Packaging and distribution

| Document | Contents |
|---|---|
| [packaging.md](packaging.md) | App id, packaging layout, AppImage/Flatpak/AUR/Nix flows, publishing |
| [wayland-packages.md](wayland-packages.md) | Uno Wayland package distribution: release asset contract, pins, overrides |
| [threat-model-elevation.md](threat-model-elevation.md) | Threat model: root actions |
| [threat-model-launching.md](threat-model-launching.md) | Threat model: opening and launching files |

## Performance and debugging

| Document | Contents |
|---|---|
| [performance-tracing.md](performance-tracing.md) | Slow-action tracing (issue #131) |
| [compat-off-baseline.txt](compat-off-baseline.txt) | Compatibility-off baseline notes |
| [compile-errors-snapshot.txt](compile-errors-snapshot.txt) | Compiler error snapshot from a porting phase |

## Showcases and assets

| Document | Contents |
|---|---|
| [SHOWCASE.md](SHOWCASE.md) | Linux port showcase tour |
| [wayland-spike.md](wayland-spike.md) | Native Wayland host spike (issue #113) |
| `images/`, `screenshots/`, `showcase/` | Screenshots and comparison captures |
| [release-notes/](release-notes/) | Per-alpha release note drafts |

## Archived plans and spikes (historical)

| Document | Contents |
|---|---|
| [PLAN.md](PLAN.md) | Original port plan |
| [PLAN-alpha3.md](PLAN-alpha3.md) | Alpha 3 plan |
| [PLAN-rust-and-trim.md](PLAN-rust-and-trim.md) | Rust/trim evaluation plan |
| [spikes.md](spikes.md) | Early port spikes |
| [phase2-errors.md](phase2-errors.md) | Phase 2 error inventory |
| [investigations/](investigations/) | Point investigations (blurry icons, root actions in packages, security review, select-all at 10k items, slow actions, rust benchmark, removing Windows code, cursor/status-center verification, invalid-item dialog, pixelation findings) |
