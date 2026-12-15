# ChronosEngine Unity 6 SDK Integration Guide (`ABI 0x00040300u`)

This guide covers integrating `com.chronosengine.sdk` (`v1.0.1`) into Unity 6 (`6000.0+`) for both **non-shooter multi-user applications** (VR/XR, simulation, digital twins, co-op) and **authoritative action/FPS workloads**.

---

## 1. Connection & AEAD Lifecycle

`ChronosNetworkManager` drives the native C++20 UDP transport (`chronos_client.dll` on Windows x64, `libchronos_client.so` on Android arm64-v8a 16 KB page-aligned) without blocking the Unity main thread.

### States (`ChronosConnectionState`)
1. **`Disconnected` (0)**: Initial idle state or after `DisconnectClient()`.
2. **`Connecting` (1)**: Asynchronous HMAC/AEAD ChaCha20-Poly1305 handshake in flight (`connectTimeoutMs`, default `4500 ms`).
3. **`Connected` (2)**: Session authenticated, encrypted UDP streaming active, `LocalEntityId` assigned.
4. **`TimedOut` / `Error`**: Handshake timeout or rejected secret; inspect `ChronosFlightRecorder` / native log queue and retry `ConnectTo(host, port, secret)`.

### Reconnection & Mobile NAT Rebind
- **Transparent 4G/5G NAT Rebind**: The server authenticates packets via session key + AEAD tag rather than static source IP:port; transient NAT port changes rebind seamlessly with `0` AEAD failures.
- **Hard Disconnect Recovery**: Monitor `networkManager.ConnectionState` and `networkManager.DisconnectCount`. On drop, call `ConnectTo(host, port, secret)` with exponential backoff (`500 ms -> 1 s -> 2 s -> 5 s`).
- **Clean Shutdown**: `ChronosNetworkManager` automatically sends `NET_DISCONNECT` and frees native handles in `OnDestroy` / `OnApplicationQuit` (safe for Unity Editor Play/Stop loops).

---

## 2. Error Codes & Diagnostics

| Layer | Code / Signal | Meaning & Action |
|---|---|---|
| Native ABI | `ABI mismatch` | Verify `ChronosNative.ABI_VERSION == 0x00040300u` matches the native plugin version. |
| UDP Handshake | `auth_rejected` / `TimedOut` | Secret mismatch, firewall blocking UDP port, or shard down. Verify `--auth-secret` and `--require-aead`. |
| Wire Crypto | `aead_decrypt_failures > 0` | Corrupted/tampered packet or wrong room secret. Dropped silently before simulation. |
| Control Plane | `HTTP 401` | Missing/invalid `Authorization: Bearer chr_live_*` API key or unauthorized `/v1/admin/*` call. |
| Control Plane | `HTTP 403` | Requested `mode` (`dedicated_shard` / `coop_relay`) not enabled for this tenant. |
| Control Plane | `HTTP 404` | Room does not exist or belongs to a different tenant (strict multi-tenant isolation). |
| Control Plane | `HTTP 429` | Quota reached (`hard_cap` base limit or `soft_burst` safety ceiling `burstLimitRatio`). |

Use `[F5]` (`ChronosNetgraphOverlay`) or **`Window -> ChronosEngine -> Network Debugger`** to inspect live Wire RTT, server tick P99, overruns, reconciliation error, and built-in WAN Chaos Conditioner presets.

---

## 3. Generic Multi-User Sync (`ChronosGenericSync`) vs. Shooter/Action Mode

ChronosEngine separates transport from game genre. Choose the integration layer that fits your application:

| Feature | Generic Sync (VR / Simulation / Co-op) | Authoritative Action / Shooter Mode |
|---|---|---|
| **Primary Components** | `ChronosGenericAvatarSync`, `ChronosGenericObjectSync`, `ChronosGenericEventBus` | `ChronosNetworkManager` inputs + `ChronosTransform` (`ServerEntitySnapshot`) |
| **Weapons / HP Logic** | **None** (100% genre-agnostic) | Built-in authoritative projectiles, hitscan, BVH4 LOS, scoreboard |
| **Server Cartridge** | `cartridges/generic_vr_sync.ts` (TypeScript → C++20 via `bifurcate`) | `examples/mega_battlefield_3d.chronos.ts` / `openzone_256_3d.chronos.ts` |
| **Transport Channels** | Reliable AEAD channels `16` (6-DOF Avatar), `17` (Shared Object), `18` (Event Bus) | High-frequency `CHRP` delta snapshots + `DIRTY_SECTOR` (`±4,096 km`) |
| **Transform Space** | Full 6-DOF Position + Quaternion 3D + optional VR Left/Right Hands | Quantized 3D position, velocity, yaw/pitch + BVH4 collision parity |

### Quick Usage — `ChronosGenericSync`
1. **6-DOF Multi-User Avatar (`ChronosGenericAvatarSync`, Channel 16)**:
   Attach to your player/VR rig, assign `headOrRoot` (and optionally `leftHand`, `rightHand`), set `avatarId` and `isLocalOwner = true` for the local user (`false` on remote instances).
2. **Interactive Shared Objects (`ChronosGenericObjectSync`, Channel 17)**:
   Attach to any shared prop with a unique `objectId`. Call `obj.Grab()` / `obj.Release()` for deterministic epoch-based ownership handoff and `obj.SetCustomState(int code)` to replicate arbitrary application state.
3. **Custom Events / RPC (`ChronosGenericEventBus`, Channel 18)**:
   Subscribe to `ChronosGenericEventBus.OnGenericEvent` and send structured events with:
   ```csharp
   ChronosGenericEventBus.SendEvent(networkManager, eventId: 101, arg0: 1, arg1: 0.5f, position: pos, tag: "valve_open");
   ```

---

## 4. Packet Limits & Unity 6 Best Practices

- **Custom Reliable Payload Cap**: Keep individual `SendCustomReliable` payloads `<= 512 bytes` (header + body) to avoid fragmentation and stay zero-allocation.
- **Reserved Channels**:
  - `14`: `ChronosTransform` (`ClientOwnerChannel`)
  - `15`: `ChronosSynchronizedBehaviour`
  - `16`: `ChronosGenericAvatarSync`
  - `17`: `ChronosGenericObjectSync`
  - `18`: `ChronosGenericEventBus`
  - `19..65535`: Free for application-specific binary protocols.
- **Entity Wire Cap**: `ABI 0x00040300u` replicates up to `256` simultaneous entities per client snapshot; enable server-side `--aoi-cell-size` / `--aoi-radius` / `--aoi-far-radius` for larger open worlds.
- **Zero-GC Frame Loop**: Never allocate `byte[]` or strings in `Update`/`LateUpdate`. Reuse `ChronosPacketWriter` / `ChronosPacketReader` over pre-allocated buffers.
- **Required Unity Built-In Modules**: Ensure `Packages/manifest.json` includes `com.unity.modules.physics`, `com.unity.modules.imgui`, `com.unity.modules.jsonserialize`, `com.unity.modules.screencapture`, and `com.unity.modules.imageconversion` (UTF-8 without BOM).
- **Android 16 KB Alignment**: `Packages/com.chronosengine.sdk/Runtime/Plugins/Android/arm64-v8a/libchronos_client.so` is compiled with `-Wl,-z,max-page-size=16384` for Google Play 16 KB page-size compliance.
