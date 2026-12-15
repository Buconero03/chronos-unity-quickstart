using ChronosEngine.Unity;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace ChronosQuickstart.Editor
{
    /// <summary>
    /// Generatore one-click della scena non-shooter `Assets/Scenes/GenericMultiUserSync.unity`
    /// per applicazioni VR, training, simulazione e co-op generico (zero armi/HP).
    /// </summary>
    public static class GenericSyncSceneCreator
    {
        [MenuItem("ChronosEngine/Create Generic Multi-User Sync Scene (VR / Simulation)")]
        public static void CreateScene()
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);

            if (Camera.main != null)
            {
                Camera.main.transform.position = new Vector3(0f, 6.5f, -10.5f);
                Camera.main.transform.rotation = Quaternion.Euler(26f, 0f, 0f);
            }

            // Pavimento pulito della stanza di simulazione
            var floor = GameObject.CreatePrimitive(PrimitiveType.Plane);
            floor.name = "SimulationFloor";
            floor.transform.localScale = new Vector3(5f, 1f, 5f);

            // Core networking (ChronosNetworkManager + Netgraph)
            var core = new GameObject("ChronosGeneric_Core");
            var netMgr = core.AddComponent<ChronosNetworkManager>();
            netMgr.serverHost = "127.0.0.1";
            netMgr.serverPort = 7777;
            netMgr.autoConnectOnStart = false;

            var netgraph = core.AddComponent<ChronosNetgraphOverlay>();
            netgraph.networkManager = netMgr;
            netgraph.visible = false;
            netgraph.drawCrosshairAndWeaponHud = false;

            // Avatar Locale (6-DOF: testa + mano sinistra + mano destra)
            var localAvatarGo = CreateAvatarRig("LocalAvatar_6DOF", new Vector3(-2.5f, 1.5f, -2.0f), true, 1001);
            var remoteAvatarGo = CreateAvatarRig("RemoteAvatar_6DOF", new Vector3(2.5f, 1.5f, -2.0f), false, 1002);

            // 2 Oggetti interattivi condivisi (grab/release + ownership transfer + custom state)
            var obj1 = CreateSharedObject("SharedCube_Alpha", PrimitiveType.Cube, new Vector3(-1.2f, 1.0f, 1.8f), 3001);
            var obj2 = CreateSharedObject("SharedSphere_Beta", PrimitiveType.Sphere, new Vector3(1.4f, 1.0f, 1.8f), 3002);

            var demo = core.AddComponent<ChronosGenericSyncDemo>();
            demo.networkManager = netMgr;
            demo.localAvatar = localAvatarGo.GetComponent<ChronosGenericAvatarSync>();
            demo.remoteAvatarTemplate = remoteAvatarGo.GetComponent<ChronosGenericAvatarSync>();
            demo.sharedObjects = new[]
            {
                obj1.GetComponent<ChronosGenericObjectSync>(),
                obj2.GetComponent<ChronosGenericObjectSync>()
            };

            const string outPath = "Assets/Scenes/GenericMultiUserSync.unity";
            EditorSceneManager.SaveScene(scene, outPath);
            Debug.Log($"[ChronosQuickstart] Created {outPath} (non-shooter 6-DOF VR/Simulation sync scene).");
        }

        private static GameObject CreateAvatarRig(string name, Vector3 pos, bool isLocal, uint avatarId)
        {
            var root = GameObject.CreatePrimitive(PrimitiveType.Capsule);
            root.name = name;
            root.transform.position = pos;
            root.transform.localScale = new Vector3(0.55f, 0.75f, 0.55f);

            var leftHand = GameObject.CreatePrimitive(PrimitiveType.Cube);
            leftHand.name = "LeftHand";
            leftHand.transform.SetParent(root.transform, false);
            leftHand.transform.localPosition = new Vector3(-0.75f, -0.2f, 0.9f);
            leftHand.transform.localScale = new Vector3(0.32f, 0.25f, 0.32f);

            var rightHand = GameObject.CreatePrimitive(PrimitiveType.Cube);
            rightHand.name = "RightHand";
            rightHand.transform.SetParent(root.transform, false);
            rightHand.transform.localPosition = new Vector3(0.75f, -0.2f, 0.9f);
            rightHand.transform.localScale = new Vector3(0.32f, 0.25f, 0.32f);

            var sync = root.AddComponent<ChronosGenericAvatarSync>();
            sync.avatarId = avatarId;
            sync.isLocalOwner = isLocal;
            sync.headOrRoot = root.transform;
            sync.leftHand = leftHand.transform;
            sync.rightHand = rightHand.transform;
            sync.sendRateHz = 20f;
            return root;
        }

        private static GameObject CreateSharedObject(string name, PrimitiveType shape, Vector3 pos, uint objectId)
        {
            var go = GameObject.CreatePrimitive(shape);
            go.name = name;
            go.transform.position = pos;
            go.transform.localScale = Vector3.one * 0.75f;

            var sync = go.AddComponent<ChronosGenericObjectSync>();
            sync.objectId = objectId;
            sync.isLocalOwner = false;
            sync.sendRateHz = 20f;
            return go;
        }
    }
}
