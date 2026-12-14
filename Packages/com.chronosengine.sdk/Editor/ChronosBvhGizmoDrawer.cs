using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace ChronosEngine.Unity.Editor
{
    /// <summary>
    /// Visualizzatore 3D wireframe nella SceneView Unity per la mesh di collisione BVH (.obj)
    /// e i punti `# CHRONOS_SPAWN` usati dal server C++20, con trasformazione Z-Up -> Y-Up 1:1.
    /// </summary>
    [InitializeOnLoad]
    public static class ChronosBvhGizmoDrawer
    {
        private const string kPrefKey = "ChronosEngine.ShowBvhGizmos";
        private const int kMaxDrawnEdges = 6000;

        private static bool s_enabled;
        private static string s_cachedObjPath = "";
        private static DateTime s_cachedWriteUtc;
        private static float s_cachedUnitsPerMeter = 32.0f;
        private static Vector3[] s_lineSegments = Array.Empty<Vector3>();
        private static readonly List<Vector3> s_spawnPoints = new List<Vector3>();
        private static Bounds s_worldBounds;

        public static bool Enabled => s_enabled;

        static ChronosBvhGizmoDrawer()
        {
            s_enabled = EditorPrefs.GetBool(kPrefKey, false);
            SceneView.duringSceneGui += OnSceneGUI;
        }

        [MenuItem("Window/ChronosEngine/Toggle BVH Scene Gizmos")]
        public static void ToggleGizmos()
        {
            s_enabled = !s_enabled;
            EditorPrefs.SetBool(kPrefKey, s_enabled);
            SceneView.RepaintAll();
        }

        private static void OnSceneGUI(SceneView sceneView)
        {
            if (!s_enabled) return;

            float unitsPerMeter = 32.0f;
            string objPath = ResolveCandidateObjPath(out unitsPerMeter);
            if (string.IsNullOrEmpty(objPath) || !File.Exists(objPath)) return;

            EnsureCacheUpToDate(objPath, unitsPerMeter);
            if (s_lineSegments.Length < 2) return;

            Handles.zTest = UnityEngine.Rendering.CompareFunction.LessEqual;
            Handles.color = new Color(0.0f, 0.92f, 0.85f, 0.45f);
            Handles.DrawLines(s_lineSegments);

            Handles.color = new Color(1.0f, 0.78f, 0.15f, 0.85f);
            Handles.DrawWireCube(s_worldBounds.center, s_worldBounds.size);

            Handles.color = new Color(0.2f, 1.0f, 0.35f, 0.95f);
            for (int i = 0; i < s_spawnPoints.Count; i++)
            {
                Vector3 sp = s_spawnPoints[i];
                Handles.DrawWireDisc(sp, Vector3.up, 0.65f);
                Handles.DrawLine(sp, sp + Vector3.up * 1.8f);
            }
        }

        private static string ResolveCandidateObjPath(out float unitsPerMeter)
        {
            unitsPerMeter = 32.0f;
#if UNITY_2022_2_OR_NEWER
            var mgr = UnityEngine.Object.FindFirstObjectByType<ChronosNetworkManager>();
#else
            var mgr = UnityEngine.Object.FindObjectOfType<ChronosNetworkManager>();
#endif
            if (mgr != null)
            {
                unitsPerMeter = Mathf.Max(0.001f, mgr.unitsPerMeter);
                if (!string.IsNullOrEmpty(mgr.ActiveMapFullPath) && File.Exists(mgr.ActiveMapFullPath))
                {
                    return mgr.ActiveMapFullPath;
                }
                if (!string.IsNullOrEmpty(mgr.mapObjRelativePath))
                {
                    string candidate = Path.Combine(Application.streamingAssetsPath, mgr.mapObjRelativePath);
                    if (File.Exists(candidate)) return candidate;
                }
            }

            string mapsDir = Path.Combine(Application.streamingAssetsPath, "ChronosMaps");
            if (Directory.Exists(mapsDir))
            {
                string[] objs = Directory.GetFiles(mapsDir, "*.obj");
                if (objs.Length > 0) return objs[0];
            }
            return "";
        }

        private static void EnsureCacheUpToDate(string fullPath, float unitsPerMeter)
        {
            DateTime writeUtc = File.GetLastWriteTimeUtc(fullPath);
            if (string.Equals(s_cachedObjPath, fullPath, StringComparison.OrdinalIgnoreCase) &&
                s_cachedWriteUtc == writeUtc &&
                Mathf.Approximately(s_cachedUnitsPerMeter, unitsPerMeter))
            {
                return;
            }

            s_cachedObjPath = fullPath;
            s_cachedWriteUtc = writeUtc;
            s_cachedUnitsPerMeter = unitsPerMeter;
            s_spawnPoints.Clear();

            float invScale = 1.0f / Mathf.Max(0.001f, unitsPerMeter);
            var verts = new List<Vector3>(2048);
            var segs = new List<Vector3>(kMaxDrawnEdges * 2);
            bool boundsInit = false;
            Bounds b = default;

            foreach (string rawLine in File.ReadLines(fullPath))
            {
                string line = rawLine.Trim();
                if (line.Length == 0) continue;

                if (line.StartsWith("# CHRONOS_SPAWN", StringComparison.Ordinal))
                {
                    string[] sp = line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                    if (sp.Length >= 5 &&
                        float.TryParse(sp[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float sx) &&
                        float.TryParse(sp[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float sy) &&
                        float.TryParse(sp[4], NumberStyles.Float, CultureInfo.InvariantCulture, out float sz))
                    {
                        s_spawnPoints.Add(new Vector3(sx * invScale, sz * invScale, sy * invScale));
                    }
                    continue;
                }

                if (line.StartsWith("v ", StringComparison.Ordinal))
                {
                    string[] parts = line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 4 &&
                        float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float cx) &&
                        float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float cy) &&
                        float.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float cz))
                    {
                        // Chronos Z-Up (cx, cy, cz) -> Unity Y-Up (ux=cx/s, uy=cz/s, uz=cy/s)
                        Vector3 uv = new Vector3(cx * invScale, cz * invScale, cy * invScale);
                        verts.Add(uv);
                        if (!boundsInit) { b = new Bounds(uv, Vector3.zero); boundsInit = true; }
                        else { b.Encapsulate(uv); }
                    }
                }
                else if (line.StartsWith("f ", StringComparison.Ordinal) && segs.Count < kMaxDrawnEdges * 2)
                {
                    string[] parts = line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length < 4) continue;
                    int i0 = ParseObjIndex(parts[1], verts.Count);
                    for (int k = 2; k + 1 < parts.Length; k++)
                    {
                        int i1 = ParseObjIndex(parts[k], verts.Count);
                        int i2 = ParseObjIndex(parts[k + 1], verts.Count);
                        if (i0 < 0 || i1 < 0 || i2 < 0) continue;
                        segs.Add(verts[i0]); segs.Add(verts[i1]);
                        segs.Add(verts[i1]); segs.Add(verts[i2]);
                        segs.Add(verts[i2]); segs.Add(verts[i0]);
                        if (segs.Count >= kMaxDrawnEdges * 2) break;
                    }
                }
            }

            s_lineSegments = segs.ToArray();
            s_worldBounds = b;
        }

        private static int ParseObjIndex(string token, int vertCount)
        {
            int slash = token.IndexOf('/');
            string num = slash >= 0 ? token.Substring(0, slash) : token;
            if (!int.TryParse(num, NumberStyles.Integer, CultureInfo.InvariantCulture, out int idx) || idx == 0)
                return -1;
            int zeroBased = idx > 0 ? idx - 1 : vertCount + idx;
            return (zeroBased >= 0 && zeroBased < vertCount) ? zeroBased : -1;
        }
    }
}
