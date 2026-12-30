# Local manager and CLI integration, 2026-12-29

This development build combined the tracked service sources at `306284e` (#32) with the macOS directory at `3cd6293` (#33) in a temporary directory. No installed application was replaced. Nothing was published. The manager signature is ad hoc and this test does not establish Gatekeeper acceptance.

## ARM64 bundle

The normal `macOS/build-app.sh` path produced a new self-contained CLI ZIP and a manager embedding that host. Both dependency checks passed for 14 ARM64 images. The archive passed its checksum check and all 193 host files were byte-identical in the extracted CLI and the app. These identifiers describe this local build only.

| Component | SHA-256 prefix |
| --- | --- |
| Local CLI ZIP | `62ae0d6d079a` |
| ValleyServer.Lan.dll | `e21f9638e7d6` |
| ValleyServer.Standalone.dll | `aba9c3aa50ff` |

## Snapshot handoff

The deployment smoke test ran the prior local manager host (LAN assembly `f50c9e6e21ba`), the combined manager host and the extracted CLI in order on loopback. The three-slot test farm used separate wallets. All three launches produced a heartbeat, confirmed shutdown and preserved the idle snapshot byte for byte. The test ran the embedded executables without opening the application window.

## Earned farm

A second rehearsal used two clients. The previous host saved an ordinary day-2 farm with 195g from foraging. Separate copies advanced on the combined build and the previous build. Both reached day 4 with 585g at revision 944 and agreed on the inventory and item ledger. Rollback started from the pre-upgrade backup. Damage to a third copy was rejected by default, and explicit previous-generation recovery preserved the original manifest and snapshot bytes.

A real cross-device installation, the GUI and the Gatekeeper download flow remain untested.
