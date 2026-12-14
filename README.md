# ChronosEngine Unity Quickstart (`v1.0.0`)

**Authoritative C++20 UDP multiplayer** with mandatory **AEAD ChaCha20-Poly1305** encryption (`ABI 0x00040300u`), **SSE2 BVH4 SIMD** anti-wallhack physics, and a **~600 KiB C++20 CHRR Co-op Relay** — packaged as a drop-in **Unity 6 UPM (`v1.0.0`)** with Windows x64 and Android arm64-v8a (16 KB aligned) native plugins and zero C++ source dependencies.

## 5 Minutes to 2 Synchronized Clients

1. **Open in Unity 6 (`6000.0.62f1+`)**: clone this repo (or unzip the release archive) and open the folder in Unity Hub.
2. **Generate the scene**: click **`ChronosEngine -> Create Quickstart Scene (2 Capsules)`** in the Unity top menu to create `Assets/Scenes/Quickstart.unity`.
3. **Start an authoritative shard** (local binary or Chronos Cloud Control Plane room):
   ```bash
   chronos_engine --daemon --require-aead --tickrate 60 --udp-port 7777 --auth-secret quickstart-dev-secret --bots 1
   ```
4. **Press Play & Connect**: click **Connect AEAD** (`127.0.0.1:7777`), move with **`WASD`** / **`Q/E`**, and press **`F5`** to inspect live RTT, tick budget, reconciliation error, and AEAD status (run a second standalone build to sync two live players).

## Included

- `Packages/com.chronosengine.sdk/` — Official UPM `v1.0.0` (`ChronosNetworkManager`, `ChronosTransform`, `ChronosNetgraphOverlay`, `ChronosNetworkDebuggerWindow`, `ChronosBvhGizmoDrawer`, native plugins).
- `Assets/Scripts/ChronosQuickstartController.cs` — Minimal 2-capsule authoritative sync & interpolation example.
- `Assets/Editor/QuickstartSceneCreator.cs` — One-click scene generator.

## Raw Benchmarks & Design Partner Program

- **Live Telemetry & Raw Auditable Benchmarks (JSON + 600s Soak CSV):** https://korvex.it/chronos/
- **Design Partner Program (60 days free dedicated infrastructure & engineering support):** `chronos@korvex.it`
