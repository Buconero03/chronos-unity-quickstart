# ChronosEngine Unity — Hello World (50 Lines)

Minimal zero-dependency Unity sample (~65 lines of C#) that connects over encrypted **UDP ChaCha20-Poly1305 AEAD**, sends `WASD` + `Space` input, spawns colored capsules for every replicated entity (cyan = local, orange = remote), and displays live `RTT`, `ACT RTT` (`P50 / P99`), and `OVR` telemetry.

## Run in 3 Steps

1. **Start a ChronosEngine Server** (Docker or local binary):
   ```bash
   docker compose -f docker-compose.prod.yml up -d shard-0
   # or locally:
   # ./build/chronos_engine --daemon --udp-port 7777 --auth-secret chronos-dev-secret --require-aead --tickrate 60
   ```
2. **Attach `ChronosHelloWorld` to a Scene:**
   - Import `com.chronosengine.sdk` in Unity Package Manager and import the **Hello World (50 Lines)** sample.
   - Create an empty `GameObject` in a blank 3D scene (with a Camera looking at `(60, 10, 60)` or following your local capsule) and attach `ChronosHelloWorld.cs`.
   - Set **Server Host** (`127.0.0.1` or your VPS IP), **Server Port** (`7777` or `7778`), and **Auth Secret** to match `CHRONOS_AUTH_SECRET`.
3. **Press Play (and optionally launch a second build/Godot client):**
   - Move with `WASD` and jump with `Space`.
   - Verify live `Connected | AEAD: ChaCha20`, `RTT`, `ACT RTT P50/P99`, and `OVR: 0` in the top-left HUD.
