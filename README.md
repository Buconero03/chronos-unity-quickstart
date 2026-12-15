# ChronosEngine Unity Quickstart (`v1.0.1`)

**Authoritative C++20 UDP networking** with mandatory **AEAD ChaCha20-Poly1305** encryption (`ABI 0x00040300u`), **SSE2 BVH4 SIMD** collision/LOS physics, and a **zero-allocation C++20 CHRR Co-op Relay** — packaged as a drop-in **Unity 6 UPM SDK** (Windows x64 + Android arm64-v8a 16 KB aligned) with zero C++ source dependencies.

Works out-of-the-box for both **real-time action games** and **non-shooter multi-user apps** (VR/XR, training, digital twins, collaborative simulation).

## Included Scenes (Unity 6 `6000.0.62f1+`)

1. **`Assets/Scenes/GenericMultiUserSync.unity`** *(Non-Shooter VR / Simulation / Co-op)*
   - Zero weapons, zero HP.
   - Multi-user 6-DOF avatar sync (head + left/right hands via `ChronosGenericAvatarSync`, Channel 16).
   - 2 interactive shared objects (`SharedCube_Alpha`, `SharedSphere_Beta`) with deterministic epoch-based ownership handoff (`[E]` Grab/Release, `[T]` Custom State, Channel 17).
   - Structured custom event bus (`[G]` Broadcast Event, Channel 18) over encrypted AEAD UDP.
2. **`Assets/Scenes/Quickstart.unity`** *(Minimal 2-Capsule Authoritative Sync)*
   - 100-line authoritative input streaming, client prediction/reconciliation, and remote interpolation.

## 5 Minutes to 2 Synchronized Clients

1. **Open in Unity 6 (`6000.0.62f1+`)**: clone this repository (or unzip the `v1.0.1` release archive) and open the folder in Unity Hub.
2. **Open or regenerate a scene**:
   - Open `Assets/Scenes/GenericMultiUserSync.unity` (or click `ChronosEngine -> Create Generic Multi-User Sync Scene (VR / Simulation)`), or
   - Open `Assets/Scenes/Quickstart.unity` (or click `ChronosEngine -> Create Quickstart Scene (2 Capsules)`).
3. **Start a local authoritative shard**:
   ```bash
   chronos_engine --daemon --require-aead --tickrate 60 --udp-port 7777 --auth-secret quickstart-dev-secret
   ```
4. **Press Play & Connect**: click **Connect AEAD** (`127.0.0.1:7777`), move with **`WASD`** / arrow keys, test **`[E]` Grab/Release**, **`[T]` State**, **`[G]` Event**, and press **`[F5]`** for live Wire RTT, tick budget, and AEAD status (launch a second build to test two live users side-by-side).

## Package Layout & Documentation

- `Packages/com.chronosengine.sdk/` — Official UPM SDK (`ChronosNetworkManager`, `ChronosGenericSync`, `ChronosTransform`, `ChronosSynchronizedBehaviour`, `ChronosNetgraphOverlay`, `ChronosNetworkDebuggerWindow`, `ChronosBvhGizmoDrawer`, native Win64 + Android 16 KB plugins).
- `docs/SDK_INTEGRATION.md` — AEAD connection lifecycle, error codes, `ChronosGenericSync` vs. action mode, packet limits, and Unity 6 best practices.
- `Assets/Scripts/ChronosGenericSyncDemo.cs` — Non-shooter VR/simulation multi-user demo controller.
- `Assets/Scripts/ChronosQuickstartController.cs` — Minimal 2-capsule sync controller.
