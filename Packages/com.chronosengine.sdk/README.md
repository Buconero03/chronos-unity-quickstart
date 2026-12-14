# ChronosEngine Unity SDK (`com.chronosengine.sdk`)

Zero-dependency C++20 authoritative multiplayer SDK for **Unity 2022.3 LTS & Unity 6 (URP / Built-in)**, backed by the frozen native C-ABI **`v4.3.0` (`0x00040300u`)** and **RFC 8439 ChaCha20-Poly1305 AEAD** over UDP.

## Key Capabilities

- **End-to-End Encrypted UDP (`CHRN`):** stateless 3-way HMAC-SHA256 handshake, per-packet ChaCha20-Poly1305 AEAD, 64-bit sliding anti-replay window.
- **60 Hz & 128 Hz Competitive Netcode:** fixed-timestep client prediction, lag-compensated authoritative snapshots (`CHRP`), live `Action-to-Confirm RTT` (`P50 / P95 / P99`) and `OVR` telemetry.
- **Zero Per-Frame GC Allocations:** pre-allocated entity/projectile buffers, lock-free native log queue (`ConcurrentQueue`), Unity Editor Play/Stop re-entrancy certified over 10 consecutive cycles.
- **Cross-Engine Wire Parity:** interoperates seamlessly on the same live shards with Godot 4.3+ (.NET) and native C++20 clients.

## Installation (Unity Package Manager)

1. Open **Window → Package Manager**.
2. Click **+** → **Add package from disk...** (or **Add package from tarball...** / **Add package from git URL...**).
3. Select `packages/com.chronosengine.sdk/package.json`.
4. Under the package's **Samples** tab, click **Import** on **Hello World (50 Lines)** to get started in under 5 minutes.

## Package Contents

- `Runtime/ChronosNative.cs` — Single Source of Truth P/Invoke bindings (`ABI 0x00040300u`).
- `Runtime/ChronosNetworkManager.cs` — Drop-in MonoBehaviour managing async AEAD connect, fixed-step input, snapshot sampling, portal handoff and `Action-to-Confirm RTT` ring buffer.
- `Runtime/ChronosNetgraphOverlay.cs` — Toggleable `[F5]` live Netgraph (`A+ PRO / A WAN / B WARN / C DEGRADED`).
- `Runtime/ChronosFlightRecorder.cs` — Background watchdog and zero-allocation frame/phase profiler.
- `Runtime/Plugins/x86_64/chronos_client.dll` — Native x86_64 Windows client library (`StandaloneWindows64`).
- `Samples~/HelloWorld50Lines/` — Minimal ~60-line C# example with zero MegaCity dependencies.

## Quick Verification

Attach `ChronosHelloWorld` to any empty `GameObject`, set `Server Host`, `Server Port` (`7777` or `7778`) and `Auth Secret` (matching your server's `CHRONOS_AUTH_SECRET`), then press **Play**.
