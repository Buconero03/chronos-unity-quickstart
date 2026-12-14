using ChronosEngine.Unity;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace ChronosQuickstart.Editor
{
    public static class QuickstartSceneCreator
    {
        [MenuItem("ChronosEngine/Create Quickstart Scene (2 Capsules)")]
        public static void CreateScene()
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);
            if (Camera.main != null)
            {
                Camera.main.transform.position = new Vector3(0f, 12f, -16f);
                Camera.main.transform.rotation = Quaternion.Euler(34f, 0f, 0f);
            }

            var floor = GameObject.CreatePrimitive(PrimitiveType.Plane);
            floor.name = "ArenaFloor";
            floor.transform.localScale = new Vector3(6f, 1f, 6f);

            var core = new GameObject("ChronosQuickstart_Core");
            var netMgr = core.AddComponent<ChronosNetworkManager>();
            netMgr.serverHost = "127.0.0.1";
            netMgr.serverPort = 7777;
            netMgr.autoConnectOnStart = false;

            var netgraph = core.AddComponent<ChronosNetgraphOverlay>();
            netgraph.networkManager = netMgr;

            var ctrl = core.AddComponent<ChronosQuickstartController>();
            ctrl.networkManager = netMgr;

            EditorSceneManager.SaveScene(scene, "Assets/Scenes/Quickstart.unity");
            Debug.Log("[ChronosQuickstart] Created Assets/Scenes/Quickstart.unity — press Play and click Connect AEAD!");
        }
    }
}
