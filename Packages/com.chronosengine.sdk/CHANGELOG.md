# Changelog — `com.chronosengine.sdk`

All notable changes to the ChronosEngine Unity Package Manager SDK are documented here.

## [1.0.0] - 2026-12-02

### Added
- Initial commercial Unity Package Manager release (`com.chronosengine.sdk` v1.0.0) targeting **Unity 2022.3 LTS+** and **Unity 6 URP**.
- Frozen native C-ABI **`v4.3.0` (`0x00040300u`)** with `Runtime/Plugins/x86_64/chronos_client.dll` configured strictly for `StandaloneWindows64`.
- Decoupled, zero-dependency core runtime (`ChronosNative.cs`, `ChronosNetworkManager.cs`, `ChronosNetgraphOverlay.cs`, `ChronosFlightRecorder.cs`) synced from the Single Source of Truth.
- Live `Action-to-Confirm RTT` (`P50 / P95 / P99`) instrumentation in `ChronosNetworkManager` and `[F5]` Netgraph.
- Minimal `Samples~/HelloWorld50Lines/` drop-in sample (~60 lines of C#) with zero MegaCity dependencies.

### Certified Quality Gates
- `npm test`: 35/35 passing (including `.NET 8` 10x Play/Stop P/Invoke lifecycle & 3-engine coordinate parity).
- Unity URP reference verification: `119.4 FPS`, `281.28 MB` peak RAM, `0` hang events, `0` `not_responding` samples, `0%` magenta.
- End-to-End Latency Truth: `80/80` local 60 Hz & 128 Hz trials (`0` AEAD failures, `+0` overruns), live Hetzner Helsinki VPS `128 Hz` `80/80` (`ActAck P50 = 75.24 ms`, `rx_to_tx P50 = 3.18 ms`, `+0` overruns).
