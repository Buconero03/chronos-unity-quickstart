using System;
using System.Runtime.InteropServices;

namespace ChronosEngine.Unity
{
    public enum ChronosConnectionState : int
    {
        Disconnected = 0,
        Connecting   = 1,
        Connected    = 2,
        Failed       = 3,
        TimedOut     = 4
    }

    public enum ChronosLogLevel : int
    {
        Debug = 0,
        Info  = 1,
        Warn  = 2,
        Error = 3
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    public delegate void ChronosLogCallback(int level, IntPtr messageUtf8, IntPtr userData);

    [StructLayout(LayoutKind.Sequential)]
    public struct ChronosClientEntityState
    {
        public ushort id;
        public byte   active;
        public float  x;
        public float  y;
        public float  z;
        public float  vx;
        public float  vy;
        public float  vz;
        public float  yaw;
        public float  pitch;
        public float  hp;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ChronosClientInput
    {
        public uint  client_tick;
        public float move_x;
        public float move_y;
        public float aim_yaw;
        public float aim_pitch;
        public byte  buttons;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ChronosClientMetrics
    {
        public byte   connected;
        public ushort session_id;
        public float  rtt_ms;
        public uint   snapshots_rx;
        public uint   recons_count;
        public float  last_recon_error_px;
        public float  jitter_ms;
        public float  effective_interp_ms;
        public float  max_recon_error_px;
        public float  visual_smooth_offset_px;
        public uint   packets_dropped_sim;
        public uint   inputs_sent;
        public byte   aead_encrypted;
        public ulong  bytes_rx;
        public float  wire_rtt_ms;
        public float  rx_kbps;
        public float  tx_kbps;
        public ushort sv_tickrate_hz;
        public ushort sv_active_sessions;
        public ushort sv_total_entities;
        public ushort sv_overruns;
        public float  sv_tick_last_ms;
        public float  sv_tick_p50_ms;
        public float  sv_tick_p99_ms;
        public float  sv_tick_budget_ms;
        public uint   sv_rss_kb;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ChronosClientCombatEvent
    {
        public ushort shooter_id;
        public ushort target_id;
        public byte   hit_zone;
        public byte   damage;
        public float  ox, oy, oz;
        public float  hx, hy, hz;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ChronosClientProjectileState
    {
        public ushort id;
        public ushort owner_id;
        public byte   active;
        public float  x, y, z;
        public float  vx, vy, vz;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ChronosClientKillEvent
    {
        public ushort killer_id;
        public ushort victim_id;
        public byte   weapon_id;
        public byte   headshot;
        public ushort killer_kills;
        public ushort victim_deaths;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ChronosClientScoreEntry
    {
        public ushort entity_id;
        public ushort kills;
        public ushort deaths;
        public ushort ping_ms;
        public byte   weapon_id;
        public byte   alive;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ChronosClientScoreboard
    {
        public ushort match_remaining_sec;
        public byte   match_state;
        public byte   count;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)]
        public ChronosClientScoreEntry[] entries;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ChronosClientCustomMsg
    {
        public ushort sender_session;
        public ushort channel_id;
        public ushort payload_len;
        public ushort reserved;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 512)]
        public byte[] payload;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    public struct ChronosPortalInfo
    {
        public byte   active;
        public byte   reserved;
        public ushort target_port;
        public float  x, y, z;
        public float  radius;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string label;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    public struct ChronosShardHandoff
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string target_host;
        public ushort target_port;
        public ushort ticket_len;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 96)]
        public string target_map;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string target_label;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 96)]
        public byte[] ticket;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ChronosAbiLayout
    {
        public uint abi_version;
        public uint size_input;
        public uint size_entity_state;
        public uint size_metrics;
        public uint size_custom_msg;
    }

    /// <summary>
    /// ChronosEngine Native C-ABI P/Invoke Wrapper (v4.3.0, ABI 0x00040300).
    /// Zero external dependencies: works with chronos_client.dll (Windows) & libchronos_client.so (Linux).
    /// </summary>
    public static class ChronosNative
    {
        public const uint ABI_VERSION = 0x00040300u;
        private const string LIB_NAME = "chronos_client";

        [DllImport(LIB_NAME, CallingConvention = CallingConvention.Cdecl)]
        public static extern uint chronos_client_get_abi_version();

        [DllImport(LIB_NAME, CallingConvention = CallingConvention.Cdecl)]
        public static extern void chronos_client_get_abi_layout(out ChronosAbiLayout outLayout);

        [DllImport(LIB_NAME, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
        public static extern IntPtr chronos_client_create(
            string serverIp, ushort udpPort, string authSecret, uint clientUid, float interpDelayMs
        );

        [DllImport(LIB_NAME, CallingConvention = CallingConvention.Cdecl)]
        public static extern void chronos_client_set_io_thread_enabled(IntPtr handle, int enabled);

        [DllImport(LIB_NAME, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
        public static extern int chronos_client_connect_async(
            IntPtr handle, string host, ushort port, uint clientUid, string authSecret, uint timeoutMs
        );

        [DllImport(LIB_NAME, CallingConvention = CallingConvention.Cdecl)]
        public static extern int chronos_client_get_connection_state(IntPtr handle);

        [DllImport(LIB_NAME, CallingConvention = CallingConvention.Cdecl)]
        public static extern void chronos_client_disconnect(IntPtr handle);

        [DllImport(LIB_NAME, CallingConvention = CallingConvention.Cdecl)]
        public static extern void chronos_client_set_log_callback(IntPtr handle, ChronosLogCallback cb, IntPtr userData);

        [DllImport(LIB_NAME, CallingConvention = CallingConvention.Cdecl)]
        public static extern int chronos_client_send_input(IntPtr handle, ref ChronosClientInput input);

        [DllImport(LIB_NAME, CallingConvention = CallingConvention.Cdecl)]
        public static extern int chronos_client_poll(IntPtr handle, double nowMs);

        [DllImport(LIB_NAME, CallingConvention = CallingConvention.Cdecl)]
        public static extern int chronos_client_sample_interpolated(
            IntPtr handle, double renderTimeMs, [Out] ChronosClientEntityState[] outEntities, uint maxEntities
        );

        [DllImport(LIB_NAME, CallingConvention = CallingConvention.Cdecl)]
        public static extern void chronos_client_get_metrics(IntPtr handle, out ChronosClientMetrics outMetrics);

        [DllImport(LIB_NAME, CallingConvention = CallingConvention.Cdecl)]
        public static extern ushort chronos_client_get_local_entity_id(IntPtr handle);

        [DllImport(LIB_NAME, CallingConvention = CallingConvention.Cdecl)]
        public static extern int chronos_client_pop_combat_event(IntPtr handle, out ChronosClientCombatEvent outEvt);

        [DllImport(LIB_NAME, CallingConvention = CallingConvention.Cdecl)]
        public static extern int chronos_client_get_projectiles(
            IntPtr handle, [Out] ChronosClientProjectileState[] outProj, uint maxProj
        );

        [DllImport(LIB_NAME, CallingConvention = CallingConvention.Cdecl)]
        public static extern int chronos_client_pop_kill_event(IntPtr handle, out ChronosClientKillEvent outKill);

        [DllImport(LIB_NAME, CallingConvention = CallingConvention.Cdecl)]
        public static extern int chronos_client_get_scoreboard(IntPtr handle, out ChronosClientScoreboard outBoard);

        [DllImport(LIB_NAME, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Ansi)]
        public static extern int chronos_client_load_map_obj(IntPtr handle, string objPath);

        [DllImport(LIB_NAME, CallingConvention = CallingConvention.Cdecl)]
        public static extern void chronos_client_set_net_conditioner(
            IntPtr handle, float latencyMs, float jitterMs, float lossPct, uint seed
        );

        [DllImport(LIB_NAME, CallingConvention = CallingConvention.Cdecl)]
        public static extern int chronos_client_send_custom_reliable(
            IntPtr handle, ushort channelId, ushort targetSession, byte[] data, ushort len
        );

        [DllImport(LIB_NAME, CallingConvention = CallingConvention.Cdecl)]
        public static extern int chronos_client_pop_custom_reliable(IntPtr handle, out ChronosClientCustomMsg outMsg);

        [DllImport(LIB_NAME, CallingConvention = CallingConvention.Cdecl)]
        public static extern int chronos_client_get_portal_info(IntPtr handle, out ChronosPortalInfo outInfo);

        [DllImport(LIB_NAME, CallingConvention = CallingConvention.Cdecl)]
        public static extern int chronos_client_pop_handoff(IntPtr handle, out ChronosShardHandoff outHandoff);

        [DllImport(LIB_NAME, CallingConvention = CallingConvention.Cdecl)]
        public static extern int chronos_client_send_handoff_claim(IntPtr handle, byte[] ticket, ushort ticketLen);

        [DllImport(LIB_NAME, CallingConvention = CallingConvention.Cdecl)]
        public static extern uint chronos_client_get_destructible_mask(IntPtr handle);

        [DllImport(LIB_NAME, CallingConvention = CallingConvention.Cdecl)]
        public static extern void chronos_client_destroy(IntPtr handle);

        /// <summary>
        /// Verifica all'avvio che DLL/SO e wrapper C# condividano la stessa versione ABI e layout binario.
        /// </summary>
        public static bool VerifyAbiOrThrow()
        {
            uint nativeVer = chronos_client_get_abi_version();
            if (nativeVer != ABI_VERSION)
            {
                throw new InvalidOperationException(
                    $"[ChronosEngine] ABI version mismatch: C# expects 0x{ABI_VERSION:X8}, native library reports 0x{nativeVer:X8}."
                );
            }
            chronos_client_get_abi_layout(out ChronosAbiLayout layout);
            int csInput  = Marshal.SizeOf<ChronosClientInput>();
            int csEntity = Marshal.SizeOf<ChronosClientEntityState>();
            int csMetric = Marshal.SizeOf<ChronosClientMetrics>();
            int csCustom = Marshal.SizeOf<ChronosClientCustomMsg>();
            if (layout.size_input != csInput || layout.size_entity_state != csEntity ||
                layout.size_metrics != csMetric || layout.size_custom_msg != csCustom)
            {
                throw new InvalidOperationException(
                    $"[ChronosEngine] ABI struct layout mismatch: " +
                    $"Input({layout.size_input}/{csInput}), Entity({layout.size_entity_state}/{csEntity}), " +
                    $"Metrics({layout.size_metrics}/{csMetric}), Custom({layout.size_custom_msg}/{csCustom})."
                );
            }
            return true;
        }
    }
}
