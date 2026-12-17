using System;
using System.Collections.Generic;
using System.IO;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace InfusionDigitalTwin.Editor
{
    /// <summary>
    /// Automates creation of all URP materials, 3D Infusion Pump prefabs, Digital Twin visualization,
    /// Config assets, MainDashboard scene, and TMP Dashboard UI with all references wired.
    /// </summary>
    public static class DigitalTwinSceneBuilder
    {
        private const string ScenePath = "Assets/Scenes/MainDashboard.unity";
        private const string ConfigPath = "Assets/Data/DigitalTwinConfig.asset";

        [MenuItem("Digital Twin/Build Complete Prototype")]
        public static void BuildCompleteProject()
        {
            EnsureFolders();
            EnsureTmpEssentials();
            ConfigureProjectIdentity();

            DigitalTwinConfig config = CreateOrLoadConfig();
            Dictionary<string, Material> mats = CreateAllMaterials();

            // Build Prefabs
            GameObject sensorNodePrefab = BuildSensorNodePrefab(mats);
            GameObject occlusionClampPrefab = BuildOcclusionClampPrefab(mats);
            GameObject pumpPrefab = BuildInfusionPumpPrefab(mats, sensorNodePrefab, occlusionClampPrefab);

            // Build MainDashboard Scene
            BuildMainDashboardScene(config, mats, pumpPrefab);

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            Debug.Log("[DigitalTwinSceneBuilder] Complete Infusion Pump Digital Twin project built successfully.");
        }

        [MenuItem("Digital Twin/Verify Scenarios (Batchmode)")]
        public static void VerifyPrototypeInBatchmode()
        {
            if (!File.Exists(ScenePath))
            {
                BuildCompleteProject();
            }

            Scene scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
            if (!scene.IsValid())
            {
                throw new Exception("Failed to open MainDashboard.unity");
            }

            DigitalTwinDataModel model = UnityEngine.Object.FindAnyObjectByType<DigitalTwinDataModel>();
            DigitalTwinController twin = UnityEngine.Object.FindAnyObjectByType<DigitalTwinController>();
            ScenarioManager scenario = UnityEngine.Object.FindAnyObjectByType<ScenarioManager>();
            DashboardManager dashboard = UnityEngine.Object.FindAnyObjectByType<DashboardManager>();
            PumpAnimator animator = UnityEngine.Object.FindAnyObjectByType<PumpAnimator>();
            ValveController valve = UnityEngine.Object.FindAnyObjectByType<ValveController>();
            DataReceiver receiver = UnityEngine.Object.FindAnyObjectByType<DataReceiver>();
            Camera cam = Camera.main;

            if (model == null || twin == null || scenario == null || dashboard == null ||
                animator == null || valve == null || receiver == null || cam == null)
            {
                throw new Exception("One or more core components are missing in MainDashboard.unity!");
            }

            // Verify 3D Pump visibility inside left viewport region
            GameObject pumpRoot = GameObject.Find("InfusionPump3D");
            if (pumpRoot == null) throw new Exception("InfusionPump3D not found in scene.");
            Renderer[] renderers = pumpRoot.GetComponentsInChildren<Renderer>();
            Bounds bounds = renderers[0].bounds;
            for (int i = 1; i < renderers.Length; i++) bounds.Encapsulate(renderers[i].bounds);

            Vector3 minVp = cam.WorldToViewportPoint(bounds.min);
            Vector3 maxVp = cam.WorldToViewportPoint(bounds.max);
            Debug.Log($"[Verify] Pump viewport bounds X:[{minVp.x:0.00}..{maxVp.x:0.00}] Y:[{minVp.y:0.00}..{maxVp.y:0.00}]");

            // Initialize & step through all 5 scenarios + reset
            twin.InitializeAll();

            // 1. Normal
            scenario.SelectNormalOperation();
            for (int i = 0; i < 15; i++) twin.StepCycle(0.1f);
            Debug.Log($"[Verify-Normal] Health={model.HealthState}, Pri={model.ActivePrimaryPressure:0.00}, Ref={model.ReferencePressure:0.00}");
            if (model.HealthState != DeviceHealthState.Healthy) throw new Exception("Expected Healthy state in Normal Operation");

            // 2. Gradual Drift
            scenario.SelectGradualDrift();
            for (int i = 0; i < 55; i++) twin.StepCycle(0.1f);
            Debug.Log($"[Verify-Drift] Health={model.HealthState}, Pri={model.ActivePrimaryPressure:0.00}, Ref={model.ReferencePressure:0.00}, Drift={model.DriftPercent:0.0}%, CUSUM={model.CusumScore:0.00}, TTB={model.PredictedTimeToBreachSeconds:0.0}s");
            if (model.HealthState != DeviceHealthState.DriftDetected) throw new Exception("Expected DriftDetected state in Gradual Drift");

            // 3. Sudden Fault
            scenario.SelectSuddenFault();
            for (int i = 0; i < 12; i++) twin.StepCycle(0.1f);
            Debug.Log($"[Verify-Fault] Health={model.HealthState}, Pri={model.ActivePrimaryPressure:0.00}, Ref={model.ReferencePressure:0.00}");
            if (model.HealthState != DeviceHealthState.HardwareFault) throw new Exception("Expected HardwareFault state in Sudden Fault");

            // 4. Tubing Occlusion
            scenario.SelectTubingOcclusion();
            for (int i = 0; i < 35; i++)
            {
                valve.SetClampClosed(true, immediate: true);
                twin.StepCycle(0.1f);
            }
            Debug.Log($"[Verify-Occlusion] Health={model.HealthState}, Pri={model.ActivePrimaryPressure:0.00}, Ref={model.ReferencePressure:0.00}, Clamp={model.OcclusionRatio:0.00}");
            if (model.HealthState != DeviceHealthState.Occlusion) throw new Exception("Expected Occlusion state in Tubing Occlusion");

            // 5. Self-Calibration (from clean drifted state -> Verified)
            scenario.SelectNormalOperation();
            for (int i = 0; i < 10; i++) twin.StepCycle(0.1f);
            float initialTargetFlow = UnityEngine.Object.FindAnyObjectByType<PumpController>().TargetFlowRateMlPerHr;
            scenario.SelectSelfCalibration();
            for (int i = 0; i < 25; i++) twin.StepCycle(0.1f);
            float afterCalTargetFlow = UnityEngine.Object.FindAnyObjectByType<PumpController>().TargetFlowRateMlPerHr;
            Debug.Log($"[Verify-SelfCal] CalState={model.CalibrationState}, Raw={model.PrimaryPressureFiltered:0.00}, Corrected={model.PrimaryPressureCorrected:0.00}, Ref={model.ReferencePressure:0.00}");
            if (model.CalibrationState != CalibrationStatus.CalibrationVerified)
                throw new Exception($"Expected CalibrationVerified, got {model.CalibrationState}");
            if (!Mathf.Approximately(initialTargetFlow, afterCalTargetFlow))
                throw new Exception("Calibration must NEVER modify pump delivery-rate controller!");

            // 5b. Self-Calibration during Sudden Fault -> Rejected
            scenario.SelectSuddenFault();
            for (int i = 0; i < 10; i++) twin.StepCycle(0.1f);
            scenario.SelectSelfCalibration();
            for (int i = 0; i < 25; i++) twin.StepCycle(0.1f);
            Debug.Log($"[Verify-SelfCalRejected] CalState={model.CalibrationState}, Note={model.CalibrationNote}");
            if (model.CalibrationState != CalibrationStatus.CalibrationRejected)
                throw new Exception($"Expected CalibrationRejected during fault, got {model.CalibrationState}");

            // Check for missing scripts anywhere in scene
            foreach (GameObject go in scene.GetRootGameObjects())
            {
                foreach (Transform t in go.GetComponentsInChildren<Transform>(true))
                {
                    if (GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(t.gameObject) > 0)
                        throw new Exception($"Missing script detected on GameObject: {t.gameObject.name}");
                }
            }

            // 6. RPi JSON Injection test
            string sampleJson = File.ReadAllText("Assets/Data/sample_rpi_telemetry.json");
            receiver.InjectJsonPacket(sampleJson);
            model.RequestedSourceMode = DataSourceMode.RaspberryPi;
            twin.StepCycle(0.1f);
            Debug.Log($"[Verify-RPi] ActiveMode={model.ActiveSourceMode}, Pri={model.PrimaryPressureRaw:0.00}, Health={model.HealthState}");
            if (model.ActiveSourceMode != DataSourceMode.RaspberryPi)
                throw new Exception("Expected RaspberryPi active mode after JSON injection");

            // 7. Reset
            model.RequestedSourceMode = DataSourceMode.Simulation;
            scenario.ResetAll();
            for (int i = 0; i < 10; i++) twin.StepCycle(0.1f);
            Debug.Log($"[Verify-Reset] Health={model.HealthState}, CalState={model.CalibrationState}, Alerts={model.AlertHistory.Count}");
            if (model.HealthState != DeviceHealthState.Healthy || model.CalibrationState != CalibrationStatus.Normal)
                throw new Exception("Reset failed to restore Healthy/Normal state");

            receiver.StopListener();
            Debug.Log("[DigitalTwinSceneBuilder] ALL SCENARIO VERIFICATIONS PASSED.");
        }

        private static void EnsureFolders()
        {
            string[] folders =
            {
                "Assets/Scenes",
                "Assets/Scripts",
                "Assets/Scripts/Editor",
                "Assets/Materials",
                "Assets/Models",
                "Assets/Prefabs",
                "Assets/UI",
                "Assets/Data"
            };

            foreach (string folder in folders)
            {
                if (!AssetDatabase.IsValidFolder(folder))
                {
                    string parent = Path.GetDirectoryName(folder)?.Replace('\\', '/');
                    string name = Path.GetFileName(folder);
                    if (!string.IsNullOrEmpty(parent))
                    {
                        AssetDatabase.CreateFolder(parent, name);
                    }
                }
            }
        }

        private static void EnsureTmpEssentials()
        {
            if (AssetDatabase.IsValidFolder("Assets/TextMesh Pro")) return;

            string editorDir = Path.GetDirectoryName(EditorApplication.applicationPath)?.Replace('\\', '/');
            string tmpPkg = $"{editorDir}/Data/Resources/PackageManager/BuiltInPackages/com.unity.ugui/Package Resources/TMP Essential Resources.unitypackage";
            if (File.Exists(tmpPkg))
            {
                AssetDatabase.ImportPackage(tmpPkg, false);
                AssetDatabase.Refresh();
                Debug.Log("[DigitalTwinSceneBuilder] Imported TMP Essential Resources.");
            }
            else
            {
                Debug.LogWarning($"[DigitalTwinSceneBuilder] TMP Essential Resources package not found at: {tmpPkg}");
            }
        }

        private static void ConfigureProjectIdentity()
        {
            PlayerSettings.companyName = "TECHgium Medical Digital Twin";
            PlayerSettings.productName = "Infusion Pump Digital Twin";
        }

        private static DigitalTwinConfig CreateOrLoadConfig()
        {
            DigitalTwinConfig cfg = AssetDatabase.LoadAssetAtPath<DigitalTwinConfig>(ConfigPath);
            if (cfg == null)
            {
                cfg = ScriptableObject.CreateInstance<DigitalTwinConfig>();
                AssetDatabase.CreateAsset(cfg, ConfigPath);
            }
            EditorUtility.SetDirty(cfg);
            return cfg;
        }

        private static Dictionary<string, Material> CreateAllMaterials()
        {
            Shader urpLit = Shader.Find("Universal Render Pipeline/Lit") ?? Shader.Find("Standard");
            var mats = new Dictionary<string, Material>();

            mats["MedicalWhite"] = CreateUrpMaterial("Assets/Materials/Mat_MedicalWhite.mat", urpLit,
                new Color(0.95f, 0.97f, 0.99f, 1f), 0.05f, 0.65f);
            mats["LightGrey"] = CreateUrpMaterial("Assets/Materials/Mat_LightGrey.mat", urpLit,
                new Color(0.76f, 0.80f, 0.85f, 1f), 0.10f, 0.45f);
            mats["DarkBlue"] = CreateUrpMaterial("Assets/Materials/Mat_DarkBlue.mat", urpLit,
                new Color(0.08f, 0.17f, 0.34f, 1f), 0.12f, 0.55f);
            mats["CyanAccent"] = CreateUrpMaterial("Assets/Materials/Mat_CyanAccent.mat", urpLit,
                new Color(0.05f, 0.72f, 0.90f, 1f), 0.10f, 0.70f, emissive: true,
                emissionColor: new Color(0.04f, 0.50f, 0.68f, 1f));
            mats["DarkScreen"] = CreateUrpMaterial("Assets/Materials/Mat_DarkScreen.mat", urpLit,
                new Color(0.03f, 0.06f, 0.11f, 1f), 0.05f, 0.85f);
            mats["BrushedMetal"] = CreateUrpMaterial("Assets/Materials/Mat_BrushedMetal.mat", urpLit,
                new Color(0.72f, 0.75f, 0.80f, 1f), 0.82f, 0.75f);
            mats["GaugeDial"] = CreateUrpMaterial("Assets/Materials/Mat_GaugeDial.mat", urpLit,
                new Color(0.96f, 0.98f, 1f, 1f), 0.0f, 0.3f);
            mats["GaugeNeedle"] = CreateUrpMaterial("Assets/Materials/Mat_GaugeNeedle.mat", urpLit,
                new Color(0.92f, 0.20f, 0.20f, 1f), 0.1f, 0.6f, emissive: true,
                emissionColor: new Color(0.55f, 0.08f, 0.08f, 1f));

            mats["TransparentTubing"] = CreateUrpMaterial("Assets/Materials/Mat_TransparentTubing.mat", urpLit,
                new Color(0.78f, 0.93f, 1.0f, 0.32f), 0.05f, 0.90f, transparent: true);
            mats["SyringeGlass"] = CreateUrpMaterial("Assets/Materials/Mat_SyringeGlass.mat", urpLit,
                new Color(0.88f, 0.95f, 1.0f, 0.42f), 0.05f, 0.92f, transparent: true);
            mats["FluidCyan"] = CreateUrpMaterial("Assets/Materials/Mat_FluidCyan.mat", urpLit,
                new Color(0.06f, 0.88f, 0.98f, 0.92f), 0.05f, 0.85f, emissive: true,
                emissionColor: new Color(0.05f, 0.95f, 1.15f, 1f));
            mats["TwinHologram"] = CreateUrpMaterial("Assets/Materials/Mat_TwinHologram.mat", urpLit,
                new Color(0.04f, 0.80f, 0.98f, 0.24f), 0.0f, 0.80f, transparent: true, emissive: true,
                emissionColor: new Color(0.04f, 0.65f, 0.90f, 1f));

            mats["IndicatorPrimary"] = CreateUrpMaterial("Assets/Materials/Mat_IndicatorPrimary.mat", urpLit,
                new Color(0.13f, 0.77f, 0.37f, 1f), 0.1f, 0.75f, emissive: true,
                emissionColor: new Color(0.13f, 0.77f, 0.37f, 1f));
            mats["IndicatorRedundant"] = CreateUrpMaterial("Assets/Materials/Mat_IndicatorRedundant.mat", urpLit,
                new Color(0.13f, 0.77f, 0.37f, 1f), 0.1f, 0.75f, emissive: true,
                emissionColor: new Color(0.13f, 0.77f, 0.37f, 1f));
            mats["IndicatorClamp"] = CreateUrpMaterial("Assets/Materials/Mat_IndicatorClamp.mat", urpLit,
                new Color(0.13f, 0.77f, 0.37f, 1f), 0.1f, 0.75f, emissive: true,
                emissionColor: new Color(0.13f, 0.77f, 0.37f, 1f));
            mats["IndicatorPumpLed"] = CreateUrpMaterial("Assets/Materials/Mat_IndicatorPumpLed.mat", urpLit,
                new Color(0.13f, 0.77f, 0.37f, 1f), 0.1f, 0.75f, emissive: true,
                emissionColor: new Color(0.13f, 0.77f, 0.37f, 1f));

            mats["StudioFloor"] = CreateUrpMaterial("Assets/Materials/Mat_StudioFloor.mat", urpLit,
                new Color(0.07f, 0.10f, 0.16f, 1f), 0.15f, 0.38f);
            mats["PatientMarker"] = CreateUrpMaterial("Assets/Materials/Mat_PatientMarker.mat", urpLit,
                new Color(0.06f, 0.78f, 0.95f, 1f), 0.1f, 0.6f, emissive: true,
                emissionColor: new Color(0.04f, 0.45f, 0.65f, 1f));

            return mats;
        }

        private static Material CreateUrpMaterial(
            string path,
            Shader shader,
            Color baseColor,
            float metallic,
            float smoothness,
            bool transparent = false,
            bool emissive = false,
            Color emissionColor = default)
        {
            Material mat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (mat == null)
            {
                mat = new Material(shader);
                AssetDatabase.CreateAsset(mat, path);
            }
            else
            {
                mat.shader = shader;
            }

            mat.SetColor("_BaseColor", baseColor);
            mat.SetColor("_Color", baseColor);
            mat.SetFloat("_Metallic", metallic);
            mat.SetFloat("_Smoothness", smoothness);

            if (transparent)
            {
                mat.SetFloat("_Surface", 1f);
                mat.SetFloat("_Blend", 0f);
                mat.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
                mat.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
                mat.SetFloat("_ZWrite", 0f);
                mat.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                mat.renderQueue = (int)RenderQueue.Transparent;
            }
            else
            {
                mat.SetFloat("_Surface", 0f);
                mat.SetFloat("_SrcBlend", (float)BlendMode.One);
                mat.SetFloat("_DstBlend", (float)BlendMode.Zero);
                mat.SetFloat("_ZWrite", 1f);
                mat.DisableKeyword("_SURFACE_TYPE_TRANSPARENT");
                mat.renderQueue = (int)RenderQueue.Geometry;
            }

            if (emissive)
            {
                mat.EnableKeyword("_EMISSION");
                mat.SetColor("_EmissionColor", emissionColor);
            }
            else
            {
                mat.DisableKeyword("_EMISSION");
                mat.SetColor("_EmissionColor", Color.black);
            }

            EditorUtility.SetDirty(mat);
            return mat;
        }

        private static GameObject BuildSensorNodePrefab(Dictionary<string, Material> mats)
        {
            GameObject root = new GameObject("PressureSensorNode");
            CreatePrimitivePart("SensorBody", PrimitiveType.Cube, root.transform,
                Vector3.zero, new Vector3(0.14f, 0.11f, 0.12f), mats["DarkBlue"]);
            CreatePrimitivePart("SensorCap", PrimitiveType.Cube, root.transform,
                new Vector3(0f, 0.06f, 0f), new Vector3(0.12f, 0.025f, 0.10f), mats["LightGrey"]);
            CreatePrimitivePart("SensorCollarL", PrimitiveType.Cylinder, root.transform,
                new Vector3(-0.075f, 0f, 0f), new Vector3(0.055f, 0.025f, 0.055f), mats["BrushedMetal"],
                Quaternion.Euler(0f, 0f, 90f));
            CreatePrimitivePart("SensorCollarR", PrimitiveType.Cylinder, root.transform,
                new Vector3(0.075f, 0f, 0f), new Vector3(0.055f, 0.025f, 0.055f), mats["BrushedMetal"],
                Quaternion.Euler(0f, 0f, 90f));
            CreatePrimitivePart("HealthDome", PrimitiveType.Sphere, root.transform,
                new Vector3(0f, 0.095f, 0f), new Vector3(0.06f, 0.06f, 0.06f), mats["IndicatorPrimary"]);

            GameObject prefab = PrefabUtility.SaveAsPrefabAsset(root, "Assets/Prefabs/PressureSensorNode.prefab");
            UnityEngine.Object.DestroyImmediate(root);
            return prefab;
        }

        private static GameObject BuildOcclusionClampPrefab(Dictionary<string, Material> mats)
        {
            GameObject root = new GameObject("OcclusionClamp");
            ValveController valve = root.AddComponent<ValveController>();

            CreatePrimitivePart("ClampFrame", PrimitiveType.Cube, root.transform,
                new Vector3(0f, 0f, 0.05f), new Vector3(0.15f, 0.24f, 0.06f), mats["DarkBlue"]);
            CreatePrimitivePart("ActuatorHousing", PrimitiveType.Cube, root.transform,
                new Vector3(0f, 0.145f, 0f), new Vector3(0.12f, 0.07f, 0.11f), mats["LightGrey"]);

            GameObject upperJaw = CreatePrimitivePart("UpperJaw", PrimitiveType.Cube, root.transform,
                new Vector3(0f, 0.085f, 0f), new Vector3(0.09f, 0.035f, 0.09f), mats["BrushedMetal"]);
            GameObject lowerJaw = CreatePrimitivePart("LowerJaw", PrimitiveType.Cube, root.transform,
                new Vector3(0f, -0.085f, 0f), new Vector3(0.09f, 0.035f, 0.09f), mats["BrushedMetal"]);
            GameObject statusLed = CreatePrimitivePart("ClampStatusLED", PrimitiveType.Sphere, root.transform,
                new Vector3(0f, 0.195f, -0.02f), new Vector3(0.045f, 0.045f, 0.045f), mats["IndicatorClamp"]);

            SerializedObject so = new SerializedObject(valve);
            so.FindProperty("upperJaw").objectReferenceValue = upperJaw.transform;
            so.FindProperty("lowerJaw").objectReferenceValue = lowerJaw.transform;
            so.FindProperty("clampStatusIndicator").objectReferenceValue = statusLed.GetComponent<Renderer>();
            so.ApplyModifiedPropertiesWithoutUndo();

            GameObject prefab = PrefabUtility.SaveAsPrefabAsset(root, "Assets/Prefabs/OcclusionClamp.prefab");
            UnityEngine.Object.DestroyImmediate(root);
            return prefab;
        }

        private static GameObject BuildInfusionPumpPrefab(
            Dictionary<string, Material> mats,
            GameObject sensorNodePrefab,
            GameObject occlusionClampPrefab)
        {
            GameObject root = new GameObject("InfusionPump3D");
            PumpAnimator animator = root.AddComponent<PumpAnimator>();

            // 1. Rectangular Infusion Pump Body
            GameObject bodyGroup = new GameObject("PumpBodyAssembly");
            bodyGroup.transform.SetParent(root.transform, false);

            CreatePrimitivePart("BasePlinth", PrimitiveType.Cube, bodyGroup.transform,
                new Vector3(-0.35f, 0.05f, 0f), new Vector3(0.96f, 0.10f, 0.56f), mats["DarkBlue"]);
            CreatePrimitivePart("MainChassis", PrimitiveType.Cube, bodyGroup.transform,
                new Vector3(-0.35f, 0.36f, 0f), new Vector3(0.90f, 0.52f, 0.48f), mats["MedicalWhite"]);
            CreatePrimitivePart("TopBezel", PrimitiveType.Cube, bodyGroup.transform,
                new Vector3(-0.35f, 0.64f, 0f), new Vector3(0.86f, 0.05f, 0.44f), mats["LightGrey"]);
            CreatePrimitivePart("FrontAccentTrim", PrimitiveType.Cube, bodyGroup.transform,
                new Vector3(-0.35f, 0.36f, -0.245f), new Vector3(0.84f, 0.46f, 0.02f), mats["LightGrey"]);

            // 2. Front Digital Display (LCD + WorldSpace TMP)
            CreatePrimitivePart("FrontScreenFrame", PrimitiveType.Cube, bodyGroup.transform,
                new Vector3(-0.48f, 0.40f, -0.258f), new Vector3(0.48f, 0.28f, 0.02f), mats["DarkBlue"]);
            CreatePrimitivePart("FrontScreenGlass", PrimitiveType.Cube, bodyGroup.transform,
                new Vector3(-0.48f, 0.40f, -0.266f), new Vector3(0.44f, 0.24f, 0.01f), mats["DarkScreen"]);

            TextMeshPro frontLcdTmp = CreateWorldText("FrontScreenTMP", bodyGroup.transform,
                new Vector3(-0.48f, 0.40f, -0.275f), new Vector2(0.42f, 0.22f), 0.36f,
                "INFUSION PUMP [SIM]\nFLOW: 25.0 mL/h\nPRI:  12.00 kPa\nREF:  12.00 kPa\nSTAT: HEALTHY",
                new Color(0.13f, 0.85f, 0.45f, 1f), TextAlignmentOptions.Left);

            // Status LED bar on front bezel
            GameObject pumpLed = CreatePrimitivePart("PumpStatusLED", PrimitiveType.Sphere, bodyGroup.transform,
                new Vector3(-0.14f, 0.53f, -0.262f), new Vector3(0.045f, 0.045f, 0.045f), mats["IndicatorPumpLed"]);

            // 3. Power and Control Buttons
            CreatePrimitivePart("Btn_Power", PrimitiveType.Cylinder, bodyGroup.transform,
                new Vector3(-0.14f, 0.43f, -0.258f), new Vector3(0.065f, 0.018f, 0.065f), mats["CyanAccent"],
                Quaternion.Euler(90f, 0f, 0f));
            CreatePrimitivePart("Btn_StartPause", PrimitiveType.Cube, bodyGroup.transform,
                new Vector3(-0.14f, 0.33f, -0.258f), new Vector3(0.11f, 0.045f, 0.025f), mats["DarkBlue"]);
            CreatePrimitivePart("Btn_Up", PrimitiveType.Cube, bodyGroup.transform,
                new Vector3(-0.18f, 0.25f, -0.258f), new Vector3(0.055f, 0.045f, 0.025f), mats["LightGrey"]);
            CreatePrimitivePart("Btn_Down", PrimitiveType.Cube, bodyGroup.transform,
                new Vector3(-0.10f, 0.25f, -0.258f), new Vector3(0.055f, 0.045f, 0.025f), mats["LightGrey"]);
            CreatePrimitivePart("Btn_Bolus", PrimitiveType.Cube, bodyGroup.transform,
                new Vector3(-0.48f, 0.21f, -0.258f), new Vector3(0.24f, 0.04f, 0.025f), mats["CyanAccent"]);

            // 4. Syringe / Pumping Mechanism mounted on top cradle
            GameObject syringeGroup = new GameObject("SyringePumpMechanism");
            syringeGroup.transform.SetParent(root.transform, false);
            syringeGroup.transform.localPosition = new Vector3(-0.35f, 0.76f, -0.02f);

            CreatePrimitivePart("SyringeCradle", PrimitiveType.Cube, syringeGroup.transform,
                new Vector3(0f, -0.06f, 0f), new Vector3(0.72f, 0.05f, 0.18f), mats["DarkBlue"]);
            CreatePrimitivePart("BarrelFlange", PrimitiveType.Cube, syringeGroup.transform,
                new Vector3(-0.18f, 0.02f, 0f), new Vector3(0.03f, 0.16f, 0.16f), mats["LightGrey"]);
            CreatePrimitivePart("SyringeBarrel", PrimitiveType.Cylinder, syringeGroup.transform,
                new Vector3(0.06f, 0.02f, 0f), new Vector3(0.11f, 0.24f, 0.11f), mats["SyringeGlass"],
                Quaternion.Euler(0f, 0f, 90f));
            CreatePrimitivePart("SyringeNozzle", PrimitiveType.Cylinder, syringeGroup.transform,
                new Vector3(0.33f, 0.02f, 0f), new Vector3(0.035f, 0.04f, 0.035f), mats["LightGrey"],
                Quaternion.Euler(0f, 0f, 90f));

            // Animated plunger assembly
            GameObject plungerRoot = new GameObject("SyringePlungerPivot");
            plungerRoot.transform.SetParent(syringeGroup.transform, false);
            plungerRoot.transform.localPosition = new Vector3(-0.34f, 0.02f, 0f);
            CreatePrimitivePart("PlungerStopper", PrimitiveType.Cylinder, plungerRoot.transform,
                new Vector3(0.22f, 0f, 0f), new Vector3(0.095f, 0.03f, 0.095f), mats["DarkBlue"],
                Quaternion.Euler(0f, 0f, 90f));
            CreatePrimitivePart("PlungerRod", PrimitiveType.Cylinder, plungerRoot.transform,
                new Vector3(0.05f, 0f, 0f), new Vector3(0.03f, 0.17f, 0.03f), mats["BrushedMetal"],
                Quaternion.Euler(0f, 0f, 90f));
            CreatePrimitivePart("PlungerDriveHead", PrimitiveType.Cube, plungerRoot.transform,
                new Vector3(-0.12f, 0f, 0f), new Vector3(0.04f, 0.15f, 0.15f), mats["CyanAccent"]);

            // 5. Test-Rig Base Platform for Sensors, Clamp, Gauge, and Patient Tubing
            CreatePrimitivePart("TestRigPlatform", PrimitiveType.Cube, root.transform,
                new Vector3(0.56f, 0.03f, 0f), new Vector3(0.96f, 0.06f, 0.56f), mats["LightGrey"]);

            // 6. Primary Pressure Sensor, Redundant Pressure Sensor, Occlusion Clamp
            GameObject primarySensor = (GameObject)PrefabUtility.InstantiatePrefab(sensorNodePrefab, root.transform);
            primarySensor.name = "PrimaryPressureSensor";
            primarySensor.transform.localPosition = new Vector3(0.22f, 0.42f, -0.02f);
            Renderer primaryDome = primarySensor.transform.Find("HealthDome").GetComponent<Renderer>();
            primaryDome.sharedMaterial = mats["IndicatorPrimary"];

            GameObject redundantSensor = (GameObject)PrefabUtility.InstantiatePrefab(sensorNodePrefab, root.transform);
            redundantSensor.name = "RedundantPressureSensor";
            redundantSensor.transform.localPosition = new Vector3(0.48f, 0.42f, -0.02f);
            Renderer redundantDome = redundantSensor.transform.Find("HealthDome").GetComponent<Renderer>();
            redundantDome.sharedMaterial = mats["IndicatorRedundant"];

            GameObject clampObj = (GameObject)PrefabUtility.InstantiatePrefab(occlusionClampPrefab, root.transform);
            clampObj.name = "OcclusionClampAssembly";
            clampObj.transform.localPosition = new Vector3(0.73f, 0.42f, -0.02f);

            // Sensor labels
            CreateWorldText("Label_PrimarySensor", root.transform,
                new Vector3(0.22f, 0.27f, -0.10f), new Vector2(0.26f, 0.08f), 0.24f,
                "PRIMARY\nSENSOR", Color.white, TextAlignmentOptions.Center);
            CreateWorldText("Label_RedundantSensor", root.transform,
                new Vector3(0.48f, 0.27f, -0.10f), new Vector2(0.26f, 0.08f), 0.24f,
                "REDUNDANT\nSENSOR", Color.white, TextAlignmentOptions.Center);
            CreateWorldText("Label_Clamp", root.transform,
                new Vector3(0.73f, 0.23f, -0.10f), new Vector2(0.26f, 0.08f), 0.24f,
                "OCCLUSION\nCLAMP", Color.white, TextAlignmentOptions.Center);

            // 7. Reference Pressure Gauge (Dial + Animated Needle)
            GameObject gaugeGroup = new GameObject("ReferencePressureGauge");
            gaugeGroup.transform.SetParent(root.transform, false);
            gaugeGroup.transform.localPosition = new Vector3(0.58f, 0.80f, 0.08f);

            CreatePrimitivePart("GaugeStem", PrimitiveType.Cylinder, gaugeGroup.transform,
                new Vector3(0f, -0.22f, -0.10f), new Vector3(0.03f, 0.18f, 0.03f), mats["BrushedMetal"]);
            CreatePrimitivePart("GaugeHousing", PrimitiveType.Cylinder, gaugeGroup.transform,
                new Vector3(0f, 0f, 0f), new Vector3(0.28f, 0.035f, 0.28f), mats["DarkBlue"],
                Quaternion.Euler(90f, 0f, 0f));
            CreatePrimitivePart("GaugeFace", PrimitiveType.Cylinder, gaugeGroup.transform,
                new Vector3(0f, 0f, -0.022f), new Vector3(0.24f, 0.01f, 0.24f), mats["GaugeDial"],
                Quaternion.Euler(90f, 0f, 0f));
            CreatePrimitivePart("GaugeCenterCap", PrimitiveType.Cylinder, gaugeGroup.transform,
                new Vector3(0f, 0f, -0.034f), new Vector3(0.03f, 0.012f, 0.03f), mats["DarkBlue"],
                Quaternion.Euler(90f, 0f, 0f));

            // Tick marks around gauge face
            for (int tick = 0; tick <= 6; tick++)
            {
                float angle = Mathf.Lerp(125f, -125f, tick / 6f) * Mathf.Deg2Rad;
                Vector3 tickPos = new Vector3(-Mathf.Sin(angle) * 0.098f, Mathf.Cos(angle) * 0.098f, -0.029f);
                CreatePrimitivePart($"GaugeTick_{tick}", PrimitiveType.Cube, gaugeGroup.transform,
                    tickPos, new Vector3(0.008f, 0.022f, 0.004f), mats["DarkBlue"],
                    Quaternion.Euler(0f, 0f, Mathf.Lerp(125f, -125f, tick / 6f)));
            }

            GameObject needlePivot = new GameObject("GaugeNeedlePivot");
            needlePivot.transform.SetParent(gaugeGroup.transform, false);
            needlePivot.transform.localPosition = new Vector3(0f, 0f, -0.032f);
            CreatePrimitivePart("GaugeNeedleBlade", PrimitiveType.Cube, needlePivot.transform,
                new Vector3(0f, 0.045f, 0f), new Vector3(0.011f, 0.095f, 0.006f), mats["GaugeNeedle"]);

            CreateWorldText("Label_RefGauge", gaugeGroup.transform,
                new Vector3(0f, -0.17f, -0.03f), new Vector2(0.30f, 0.07f), 0.24f,
                "REFERENCE GAUGE", Color.white, TextAlignmentOptions.Center);

            // 8. Transparent Fluid Tubing + Patient-End Marker + Waypoints + Animated Fluid Flow
            GameObject tubingGroup = new GameObject("FluidTubingAssembly");
            tubingGroup.transform.SetParent(root.transform, false);

            Vector3[] points =
            {
                new Vector3(0.02f, 0.78f, -0.02f), // Syringe exit
                new Vector3(0.11f, 0.78f, -0.02f),
                new Vector3(0.11f, 0.42f, -0.02f), // Drop to sensor line
                new Vector3(0.95f, 0.42f, -0.02f), // Past Primary, Redundant, Clamp
                new Vector3(0.98f, 0.22f, -0.02f)  // Patient-end distal tip
            };

            List<Transform> waypoints = new List<Transform>();
            for (int i = 0; i < points.Length; i++)
            {
                GameObject wp = new GameObject($"TubingWP_{i}");
                wp.transform.SetParent(tubingGroup.transform, false);
                wp.transform.localPosition = points[i];
                waypoints.Add(wp.transform);
            }

            for (int i = 0; i < points.Length - 1; i++)
            {
                CreateTubeSegment($"TubeSegment_{i}", tubingGroup.transform, points[i], points[i + 1], 0.032f, mats["TransparentTubing"]);
            }

            // Patient-End Tubing Marker
            GameObject patientMarker = new GameObject("PatientEndMarker");
            patientMarker.transform.SetParent(root.transform, false);
            patientMarker.transform.localPosition = new Vector3(0.98f, 0.20f, -0.02f);
            CreatePrimitivePart("DistalConnector", PrimitiveType.Cylinder, patientMarker.transform,
                Vector3.zero, new Vector3(0.065f, 0.045f, 0.065f), mats["PatientMarker"]);
            TextMeshPro patientLabel = CreateWorldText("PatientEndLabel", patientMarker.transform,
                new Vector3(0f, -0.09f, -0.04f), new Vector2(0.36f, 0.08f), 0.22f,
                "PATIENT-END (SIM FLOW)", new Color(0.35f, 0.90f, 1f, 1f), TextAlignmentOptions.Center);

            // Fluid Flow Visualization Spheres
            List<Transform> flowMarkers = new List<Transform>();
            for (int i = 0; i < 8; i++)
            {
                GameObject bead = CreatePrimitivePart($"FluidFlowMarker_{i}", PrimitiveType.Sphere, tubingGroup.transform,
                    points[0], new Vector3(0.022f, 0.022f, 0.022f), mats["FluidCyan"]);
                flowMarkers.Add(bead.transform);
            }

            // 9. Digital Twin Virtual Ghost Projection (visible beside/above test-rig)
            GameObject twinOverlay = new GameObject("DigitalTwinVirtualOverlay");
            twinOverlay.transform.SetParent(root.transform, false);
            twinOverlay.transform.localPosition = new Vector3(-0.35f, 1.18f, 0.06f);

            GameObject twinAura = CreatePrimitivePart("TwinHoloFrame", PrimitiveType.Cube, twinOverlay.transform,
                Vector3.zero, new Vector3(0.84f, 0.34f, 0.04f), mats["TwinHologram"]);
            TextMeshPro twinText = CreateWorldText("TwinHoloTMP", twinOverlay.transform,
                new Vector3(0f, 0f, -0.025f), new Vector2(0.80f, 0.30f), 0.36f,
                "DIGITAL TWIN MODEL\nExpected: 12.00 kPa\nActual:   12.00 kPa\nError:    +0.00 kPa\nDrift:    +0.0%",
                new Color(0.55f, 0.95f, 1f, 1f), TextAlignmentOptions.Left);

            // Wire PumpAnimator
            SerializedObject animSo = new SerializedObject(animator);
            animSo.FindProperty("syringePlunger").objectReferenceValue = plungerRoot.transform;
            animSo.FindProperty("gaugeNeedlePivot").objectReferenceValue = needlePivot.transform;
            animSo.FindProperty("primarySensorNode").objectReferenceValue = primaryDome;
            animSo.FindProperty("redundantSensorNode").objectReferenceValue = redundantDome;
            animSo.FindProperty("pumpStatusLed").objectReferenceValue = pumpLed.GetComponent<Renderer>();
            animSo.FindProperty("digitalTwinAuraRenderer").objectReferenceValue = twinAura.GetComponent<Renderer>();
            animSo.FindProperty("frontDisplayText").objectReferenceValue = frontLcdTmp;
            animSo.FindProperty("twinHoloText").objectReferenceValue = twinText;
            animSo.FindProperty("patientEndLabelText").objectReferenceValue = patientLabel;

            SerializedProperty markersProp = animSo.FindProperty("fluidFlowMarkers");
            markersProp.arraySize = flowMarkers.Count;
            for (int i = 0; i < flowMarkers.Count; i++)
                markersProp.GetArrayElementAtIndex(i).objectReferenceValue = flowMarkers[i];

            SerializedProperty wpProp = animSo.FindProperty("tubingWaypoints");
            wpProp.arraySize = waypoints.Count;
            for (int i = 0; i < waypoints.Count; i++)
                wpProp.GetArrayElementAtIndex(i).objectReferenceValue = waypoints[i];

            animSo.ApplyModifiedPropertiesWithoutUndo();

            GameObject prefab = PrefabUtility.SaveAsPrefabAsset(root, "Assets/Prefabs/InfusionPump3D.prefab");
            UnityEngine.Object.DestroyImmediate(root);
            return prefab;
        }

        private static void BuildMainDashboardScene(
            DigitalTwinConfig config,
            Dictionary<string, Material> mats,
            GameObject pumpPrefab)
        {
            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            // Studio Camera positioned so 3D pump occupies the left 42% of the viewport cleanly
            GameObject camObj = new GameObject("Main Camera");
            camObj.tag = "MainCamera";
            Camera cam = camObj.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.043f, 0.070f, 0.125f, 1f);
            cam.fieldOfView = 38f;
            cam.nearClipPlane = 0.1f;
            cam.farClipPlane = 50f;
            camObj.transform.position = new Vector3(1.38f, 1.44f, -5.35f);
            camObj.transform.LookAt(new Vector3(1.46f, 0.56f, 0f));

            UniversalAdditionalCameraData urpCam = camObj.AddComponent<UniversalAdditionalCameraData>();
            urpCam.renderPostProcessing = false;
            urpCam.antialiasing = AntialiasingMode.FastApproximateAntialiasing;

            // Lighting with crisp shadows
            GameObject keyLightObj = new GameObject("Directional Key Light");
            Light keyLight = keyLightObj.AddComponent<Light>();
            keyLight.type = LightType.Directional;
            keyLight.color = new Color(1.0f, 0.98f, 0.95f, 1f);
            keyLight.intensity = 1.45f;
            keyLight.shadows = LightShadows.Soft;
            keyLightObj.transform.rotation = Quaternion.Euler(42f, -30f, 0f);

            GameObject rimLightObj = new GameObject("Cyan Rim Light");
            Light rimLight = rimLightObj.AddComponent<Light>();
            rimLight.type = LightType.Directional;
            rimLight.color = new Color(0.45f, 0.85f, 1.0f, 1f);
            rimLight.intensity = 0.55f;
            rimLight.shadows = LightShadows.None;
            rimLightObj.transform.rotation = Quaternion.Euler(20f, 145f, 0f);

            RenderSettings.ambientMode = AmbientMode.Flat;
            RenderSettings.ambientLight = new Color(0.20f, 0.25f, 0.34f, 1f);

            // Studio Floor Pedestal
            CreatePrimitivePart("StudioPedestal", PrimitiveType.Cube, null,
                new Vector3(0.15f, -0.05f, 0f), new Vector3(3.0f, 0.10f, 1.8f), mats["StudioFloor"]);

            // Instantiate 3D Infusion Pump
            GameObject pumpInstance = (GameObject)PrefabUtility.InstantiatePrefab(pumpPrefab);
            pumpInstance.name = "InfusionPump3D";
            pumpInstance.transform.position = new Vector3(0.05f, 0f, 0f);
            pumpInstance.transform.rotation = Quaternion.Euler(0f, 10f, 0f);

            // Core Digital Twin Managers
            GameObject systemRoot = new GameObject("DigitalTwinSystem");
            DigitalTwinDataModel dataModel = systemRoot.AddComponent<DigitalTwinDataModel>();
            dataModel.Config = config;

            PumpController pumpCtrl = systemRoot.AddComponent<PumpController>();
            SensorSimulator sensorSim = systemRoot.AddComponent<SensorSimulator>();
            DriftDetection driftDet = systemRoot.AddComponent<DriftDetection>();
            CalibrationManager calMgr = systemRoot.AddComponent<CalibrationManager>();
            DataReceiver dataRx = systemRoot.AddComponent<DataReceiver>();
            DigitalTwinController twinCtrl = systemRoot.AddComponent<DigitalTwinController>();
            ScenarioManager scenarioMgr = systemRoot.AddComponent<ScenarioManager>();
            ValveController valveCtrl = pumpInstance.GetComponentInChildren<ValveController>();
            PumpAnimator pumpAnimator = pumpInstance.GetComponent<PumpAnimator>();

            // EventSystem using Unity 6 Input System UI module
            GameObject eventSysObj = new GameObject("EventSystem");
            eventSysObj.AddComponent<EventSystem>();
            eventSysObj.AddComponent<InputSystemUIInputModule>();

            // Build Dashboard UI Canvas + wire DashboardManager
            DashboardManager dashboardMgr = BuildDashboardCanvas(systemRoot, dataModel, scenarioMgr);

            // Wire all core component serialized fields explicitly
            WireObjectField(dataModel, "config", config);
            WireObjectField(pumpCtrl, "dataModel", dataModel);
            WireObjectField(sensorSim, "dataModel", dataModel);
            WireObjectField(sensorSim, "pumpController", pumpCtrl);
            WireObjectField(driftDet, "dataModel", dataModel);
            WireObjectField(calMgr, "dataModel", dataModel);
            WireObjectField(valveCtrl, "dataModel", dataModel);
            WireObjectField(pumpAnimator, "dataModel", dataModel);

            WireObjectField(twinCtrl, "dataModel", dataModel);
            WireObjectField(twinCtrl, "pumpController", pumpCtrl);
            WireObjectField(twinCtrl, "sensorSimulator", sensorSim);
            WireObjectField(twinCtrl, "driftDetection", driftDet);
            WireObjectField(twinCtrl, "calibrationManager", calMgr);
            WireObjectField(twinCtrl, "dataReceiver", dataRx);
            WireObjectField(twinCtrl, "valveController", valveCtrl);

            WireObjectField(scenarioMgr, "dataModel", dataModel);
            WireObjectField(scenarioMgr, "twinController", twinCtrl);
            WireObjectField(scenarioMgr, "sensorSimulator", sensorSim);
            WireObjectField(scenarioMgr, "driftDetection", driftDet);
            WireObjectField(scenarioMgr, "calibrationManager", calMgr);
            WireObjectField(scenarioMgr, "valveController", valveCtrl);
            WireObjectField(scenarioMgr, "pumpController", pumpCtrl);

            EditorSceneManager.SaveScene(scene, ScenePath);

            // Register MainDashboard as Scene 0 in Build Settings
            EditorBuildSettings.scenes = new[]
            {
                new EditorBuildSettingsScene(ScenePath, true)
            };
        }

        private static DashboardManager BuildDashboardCanvas(
            GameObject systemRoot,
            DigitalTwinDataModel dataModel,
            ScenarioManager scenarioMgr)
        {
            GameObject canvasObj = new GameObject("DashboardCanvas");
            Canvas canvas = canvasObj.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = 10;

            CanvasScaler scaler = canvasObj.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
            scaler.matchWidthOrHeight = 0.5f;

            canvasObj.AddComponent<GraphicRaycaster>();
            DashboardManager dash = systemRoot.AddComponent<DashboardManager>();
            WireObjectField(dash, "dataModel", dataModel);
            WireObjectField(dash, "scenarioManager", scenarioMgr);

            Color panelDark = new Color(0.06f, 0.10f, 0.18f, 0.90f);
            Color cardDark = new Color(0.09f, 0.15f, 0.26f, 0.94f);
            Color cyanText = new Color(0.22f, 0.85f, 0.98f, 1f);
            Color mutedText = new Color(0.65f, 0.74f, 0.86f, 1f);

            // 1. Top Header Bar (y: 1004..1072)
            RectTransform header = CreatePanel("HeaderBar", canvasObj.transform,
                new Vector2(0f, 1f), new Vector2(1f, 1f),
                new Vector2(16f, -76f), new Vector2(-16f, -10f), panelDark);

            TextMeshProUGUI deviceNameTmp = CreateUiText("DeviceNameText", header,
                new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(18f, 10f), new Vector2(460f, 34f),
                "Infusion Pump Digital Twin", 24, FontStyles.Bold, Color.white, TextAlignmentOptions.Left);

            TextMeshProUGUI safetyTmp = CreateUiText("SafetyBannerText", header,
                new Vector2(0f, 0.5f), new Vector2(0f, 0.5f), new Vector2(18f, -16f), new Vector2(480f, 22f),
                "LAB SIMULATION ONLY - NOT FOR CLINICAL USE", 13, FontStyles.Bold, new Color(0.98f, 0.75f, 0.20f, 1f), TextAlignmentOptions.Left);

            TextMeshProUGUI scenarioTmp = CreateUiText("ActiveScenarioText", header,
                new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(-120f, 10f), new Vector2(480f, 28f),
                "SCENARIO: NORMAL OPERATION", 17, FontStyles.Bold, cyanText, TextAlignmentOptions.Center);

            TextMeshProUGUI sourceTmp = CreateUiText("DataSourceStatusText", header,
                new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(-120f, -15f), new Vector2(560f, 22f),
                "Simulation Mode Active (Local Test-Rig)", 13, FontStyles.Normal, mutedText, TextAlignmentOptions.Center);

            RectTransform badgeRect = CreatePanel("StatusBadge", header,
                new Vector2(1f, 0.5f), new Vector2(1f, 0.5f),
                new Vector2(-235f, -22f), new Vector2(-16f, 22f), new Color(0.13f, 0.77f, 0.37f, 1f));
            TextMeshProUGUI badgeTmp = CreateUiText("StatusBadgeText", badgeRect,
                Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero,
                "HEALTHY", 18, FontStyles.Bold, Color.white, TextAlignmentOptions.Center, stretch: true);

            // 2. Right Dashboard Container (leaves left 42% clear for 3D Pump!)
            RectTransform rightDeck = CreatePanel("RightDashboardDeck", canvasObj.transform,
                new Vector2(0.43f, 0f), new Vector2(1f, 1f),
                new Vector2(0f, 88f), new Vector2(-16f, -86f), new Color(0.05f, 0.08f, 0.15f, 0.84f));

            // Row 1: 4 Pressure Metric Cards (Top 0..112 from top)
            float cardWidth = 252f;
            float gap = 12f;
            TextMeshProUGUI priTmp = CreateKpiCard(rightDeck, "Card_Primary", 14f, -14f, cardWidth, 94f,
                "PRIMARY PRESSURE", "12.00 kPa", cardDark, new Color(0.98f, 0.75f, 0.14f, 1f));
            TextMeshProUGUI redTmp = CreateKpiCard(rightDeck, "Card_Redundant", 14f + (cardWidth + gap) * 1, -14f, cardWidth, 94f,
                "REDUNDANT PRESSURE", "12.00 kPa", cardDark, new Color(0.38f, 0.65f, 0.98f, 1f));
            TextMeshProUGUI refTmp = CreateKpiCard(rightDeck, "Card_Reference", 14f + (cardWidth + gap) * 2, -14f, cardWidth, 94f,
                "REFERENCE GAUGE", "12.00 kPa", cardDark, new Color(0.13f, 0.85f, 0.45f, 1f));
            TextMeshProUGUI twinTmp = CreateKpiCard(rightDeck, "Card_TwinExpected", 14f + (cardWidth + gap) * 3, -14f, cardWidth, 94f,
                "TWIN EXPECTED", "12.00 kPa", cardDark, Color.white);

            // Row 2: 8 Compact Telemetry Cards (4 columns x 2 rows)
            float smallW = 252f;
            TextMeshProUGUI errTmp = CreateKpiCard(rightDeck, "Card_Error", 14f, -118f, smallW, 74f,
                "PRESSURE ERROR", "+0.00 kPa", cardDark, Color.white, 19);
            TextMeshProUGUI driftTmp = CreateKpiCard(rightDeck, "Card_Drift", 14f + (smallW + gap) * 1, -118f, smallW, 74f,
                "DRIFT PERCENTAGE", "+0.0 %", cardDark, Color.white, 19);
            TextMeshProUGUI tempTmp = CreateKpiCard(rightDeck, "Card_Temp", 14f + (smallW + gap) * 2, -118f, smallW, 74f,
                "TEMPERATURE", "27.0 C", cardDark, cyanText, 19);
            TextMeshProUGUI humTmp = CreateKpiCard(rightDeck, "Card_Humidity", 14f + (smallW + gap) * 3, -118f, smallW, 74f,
                "HUMIDITY", "55.0 %", cardDark, cyanText, 19);

            TextMeshProUGUI healthTmp = CreateKpiCard(rightDeck, "Card_SensorHealth", 14f, -200f, smallW, 74f,
                "SENSOR HEALTH", "HEALTHY", cardDark, new Color(0.13f, 0.85f, 0.45f, 1f), 18);
            TextMeshProUGUI calStatusTmp = CreateKpiCard(rightDeck, "Card_Calibration", 14f + (smallW + gap) * 1, -200f, smallW, 74f,
                "CALIBRATION STATUS", "NORMAL", cardDark, Color.white, 17);
            TextMeshProUGUI ttbTmp = CreateKpiCard(rightDeck, "Card_TTB", 14f + (smallW + gap) * 2, -200f, smallW, 74f,
                "PRED. TIME TO BREACH", "Stable (>60 s)", cardDark, new Color(0.98f, 0.82f, 0.35f, 1f), 18);
            TextMeshProUGUI confTmp = CreateKpiCard(rightDeck, "Card_Confidence", 14f + (smallW + gap) * 3, -200f, smallW, 74f,
                "AI CONFIDENCE", "96% (Experimental)", cardDark, cyanText, 15);

            // Row 3: Twin Comparison Panel
            RectTransform compPanel = CreatePanel("TwinComparisonPanel", rightDeck,
                new Vector2(0f, 1f), new Vector2(1f, 1f),
                new Vector2(14f, -404f), new Vector2(-14f, -284f), cardDark);

            TextMeshProUGUI twinCompTmp = CreateUiText("TwinComparisonText", compPanel,
                new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(14f, -72f), new Vector2(-14f, -8f),
                "Actual vs Reference & Twin Model", 14, FontStyles.Normal, Color.white, TextAlignmentOptions.TopLeft);
            TextMeshProUGUI calDetailTmp = CreateUiText("CalibrationDetailText", compPanel,
                new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(14f, -96f), new Vector2(-14f, -72f),
                "Nominal - No software offset correction active.", 13, FontStyles.Italic, cyanText, TextAlignmentOptions.Left);

            RectTransform barBg = CreatePanel("ResidualBarBg", compPanel,
                new Vector2(0f, 0f), new Vector2(1f, 0f),
                new Vector2(14f, 8f), new Vector2(-14f, 18f), new Color(0.03f, 0.05f, 0.10f, 1f));
            RectTransform barFillRect = CreatePanel("ResidualBarFill", barBg,
                Vector2.zero, Vector2.one, Vector2.zero, Vector2.zero, new Color(0.13f, 0.77f, 0.37f, 1f));
            Image barFillImg = barFillRect.GetComponent<Image>();
            barFillImg.type = Image.Type.Filled;
            barFillImg.fillMethod = Image.FillMethod.Horizontal;
            barFillImg.fillAmount = 0f;

            // Row 4: Two Live Graphs Side-by-Side
            RectTransform graphLeftCard = CreatePanel("PressureGraphCard", rightDeck,
                new Vector2(0f, 1f), new Vector2(0.54f, 1f),
                new Vector2(14f, -660f), new Vector2(-6f, -414f), cardDark);
            CreateUiText("PressureGraphTitle", graphLeftCard,
                new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(12f, -28f), new Vector2(-12f, -4f),
                "LIVE PRESSURE (0-28 kPa)  |  <color=#FBBF24>Pri</color>  <color=#60A5FA>Red</color>  <color=#22D37A>Ref</color>  <color=#E2E8F0>Twin</color>  <color=#05E6D9>Corr</color>",
                13, FontStyles.Bold, Color.white, TextAlignmentOptions.Left);

            PressureGraph pressureGraph = CreateGraphElement("PressureGraphPlot", graphLeftCard,
                new Vector2(12f, 10f), new Vector2(-12f, -32f));
            pressureGraph.Configure(PressureGraph.GraphMode.PressureComparison, 0f, 28f);

            RectTransform graphRightCard = CreatePanel("DriftGraphCard", rightDeck,
                new Vector2(0.54f, 1f), new Vector2(1f, 1f),
                new Vector2(6f, -660f), new Vector2(-14f, -414f), cardDark);
            CreateUiText("DriftGraphTitle", graphRightCard,
                new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(12f, -28f), new Vector2(-12f, -4f),
                "DRIFT TREND (-25% to +75%)  |  Amber = ±12.5% Limit",
                13, FontStyles.Bold, Color.white, TextAlignmentOptions.Left);

            PressureGraph driftGraph = CreateGraphElement("DriftTrendPlot", graphRightCard,
                new Vector2(12f, 10f), new Vector2(-12f, -32f));
            driftGraph.Configure(PressureGraph.GraphMode.DriftTrend, -25f, 75f, 12.5f);

            // Row 5: Active Alert Banner + Timestamped Alert History
            RectTransform alertCard = CreatePanel("AlertAndHistoryPanel", rightDeck,
                new Vector2(0f, 0f), new Vector2(1f, 1f),
                new Vector2(14f, 12f), new Vector2(-14f, -670f), cardDark);

            RectTransform activeAlertBanner = CreatePanel("ActiveAlertBanner", alertCard,
                new Vector2(0f, 1f), new Vector2(1f, 1f),
                new Vector2(10f, -86f), new Vector2(-10f, -8f), new Color(0.13f, 0.77f, 0.37f, 0.22f));

            TextMeshProUGUI alertTitleTmp = CreateUiText("ActiveAlertTitle", activeAlertBanner,
                new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(10f, -26f), new Vector2(-10f, -4f),
                "System Healthy", 15, FontStyles.Bold, new Color(0.13f, 0.85f, 0.45f, 1f), TextAlignmentOptions.Left);
            TextMeshProUGUI alertBodyTmp = CreateUiText("ActiveAlertBody", activeAlertBanner,
                new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(10f, -54f), new Vector2(-10f, -26f),
                "All simulated pressure transducers agree with independent reference.", 13, FontStyles.Normal, Color.white, TextAlignmentOptions.Left);
            TextMeshProUGUI maintTmp = CreateUiText("MaintenanceActionText", activeAlertBanner,
                new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(10f, -76f), new Vector2(-10f, -54f),
                "Action: No maintenance required.", 12, FontStyles.Italic, cyanText, TextAlignmentOptions.Left);

            CreateUiText("AlertHistoryHeader", alertCard,
                new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(12f, -112f), new Vector2(-12f, -90f),
                "EVENT & ALERT HISTORY", 13, FontStyles.Bold, mutedText, TextAlignmentOptions.Left);

            TextMeshProUGUI historyTmp = CreateUiText("AlertHistoryText", alertCard,
                new Vector2(0f, 0f), new Vector2(1f, 1f), new Vector2(12f, 8f), new Vector2(-12f, -114f),
                "", 12, FontStyles.Normal, new Color(0.88f, 0.92f, 0.96f, 1f), TextAlignmentOptions.TopLeft);

            // 3. Bottom Scenario & Control Bar
            RectTransform bottomBar = CreatePanel("BottomScenarioBar", canvasObj.transform,
                new Vector2(0f, 0f), new Vector2(1f, 0f),
                new Vector2(16f, 10f), new Vector2(-16f, 78f), panelDark);

            HorizontalLayoutGroup hlg = bottomBar.gameObject.AddComponent<HorizontalLayoutGroup>();
            hlg.padding = new RectOffset(12, 12, 10, 10);
            hlg.spacing = 10f;
            hlg.childForceExpandWidth = true;
            hlg.childForceExpandHeight = true;

            Button btnNormal = CreateActionButton("Btn_NormalOperation", bottomBar, "1. NORMAL OPERATION", new Color(0.11f, 0.56f, 0.30f, 1f));
            Button btnDrift = CreateActionButton("Btn_GradualDrift", bottomBar, "2. GRADUAL DRIFT", new Color(0.75f, 0.47f, 0.05f, 1f));
            Button btnFault = CreateActionButton("Btn_SuddenFault", bottomBar, "3. SUDDEN FAULT", new Color(0.76f, 0.19f, 0.19f, 1f));
            Button btnOcclusion = CreateActionButton("Btn_TubingOcclusion", bottomBar, "4. TUBING OCCLUSION", new Color(0.50f, 0.22f, 0.78f, 1f));
            Button btnSelfCal = CreateActionButton("Btn_SelfCalibration", bottomBar, "5. SELF-CALIBRATION", new Color(0.06f, 0.49f, 0.68f, 1f));
            Button btnReset = CreateActionButton("Btn_Reset", bottomBar, "RESET", new Color(0.24f, 0.31f, 0.42f, 1f));
            Button btnMode = CreateActionButton("Btn_ModeToggle", bottomBar, "MODE: SIMULATION\n(Click for RPi)", new Color(0.14f, 0.22f, 0.36f, 1f));
            TextMeshProUGUI modeBtnText = btnMode.GetComponentInChildren<TextMeshProUGUI>();

            // Wire all DashboardManager fields
            WireObjectField(dash, "deviceNameText", deviceNameTmp);
            WireObjectField(dash, "safetyBannerText", safetyTmp);
            WireObjectField(dash, "activeScenarioText", scenarioTmp);
            WireObjectField(dash, "dataSourceStatusText", sourceTmp);
            WireObjectField(dash, "statusBadgeText", badgeTmp);
            WireObjectField(dash, "statusBadgeBackground", badgeRect.GetComponent<Image>());

            WireObjectField(dash, "primaryPressureText", priTmp);
            WireObjectField(dash, "redundantPressureText", redTmp);
            WireObjectField(dash, "referencePressureText", refTmp);
            WireObjectField(dash, "twinExpectedPressureText", twinTmp);
            WireObjectField(dash, "pressureErrorText", errTmp);
            WireObjectField(dash, "driftPercentText", driftTmp);
            WireObjectField(dash, "temperatureText", tempTmp);
            WireObjectField(dash, "humidityText", humTmp);
            WireObjectField(dash, "sensorHealthText", healthTmp);
            WireObjectField(dash, "calibrationStatusText", calStatusTmp);
            WireObjectField(dash, "timeToBreachText", ttbTmp);
            WireObjectField(dash, "experimentalConfidenceText", confTmp);

            WireObjectField(dash, "twinComparisonText", twinCompTmp);
            WireObjectField(dash, "calibrationDetailText", calDetailTmp);
            WireObjectField(dash, "residualBarFill", barFillImg);

            WireObjectField(dash, "activeAlertPanel", activeAlertBanner.GetComponent<Image>());
            WireObjectField(dash, "activeAlertTitleText", alertTitleTmp);
            WireObjectField(dash, "activeAlertBodyText", alertBodyTmp);
            WireObjectField(dash, "maintenanceActionText", maintTmp);
            WireObjectField(dash, "alertHistoryText", historyTmp);

            WireObjectField(dash, "pressureGraph", pressureGraph);
            WireObjectField(dash, "driftTrendGraph", driftGraph);

            WireObjectField(dash, "normalButton", btnNormal);
            WireObjectField(dash, "driftButton", btnDrift);
            WireObjectField(dash, "faultButton", btnFault);
            WireObjectField(dash, "occlusionButton", btnOcclusion);
            WireObjectField(dash, "selfCalibrationButton", btnSelfCal);
            WireObjectField(dash, "resetButton", btnReset);
            WireObjectField(dash, "modeToggleButton", btnMode);
            WireObjectField(dash, "modeToggleButtonText", modeBtnText);

            return dash;
        }

        private static GameObject CreatePrimitivePart(
            string name,
            PrimitiveType type,
            Transform parent,
            Vector3 localPos,
            Vector3 localScale,
            Material mat,
            Quaternion? localRot = null)
        {
            GameObject go = GameObject.CreatePrimitive(type);
            go.name = name;
            if (parent != null) go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;
            go.transform.localRotation = localRot ?? Quaternion.identity;
            go.transform.localScale = localScale;

            Collider col = go.GetComponent<Collider>();
            if (col != null) UnityEngine.Object.DestroyImmediate(col);

            Renderer rend = go.GetComponent<Renderer>();
            if (rend != null && mat != null)
            {
                rend.sharedMaterial = mat;
            }
            return go;
        }

        private static void CreateTubeSegment(
            string name,
            Transform parent,
            Vector3 start,
            Vector3 end,
            float diameter,
            Material mat)
        {
            Vector3 diff = end - start;
            float len = diff.magnitude;
            if (len < 0.001f) return;

            GameObject seg = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            seg.name = name;
            seg.transform.SetParent(parent, false);
            seg.transform.localPosition = (start + end) * 0.5f;
            seg.transform.localRotation = Quaternion.FromToRotation(Vector3.up, diff.normalized);
            seg.transform.localScale = new Vector3(diameter, len * 0.5f, diameter);

            Collider col = seg.GetComponent<Collider>();
            if (col != null) UnityEngine.Object.DestroyImmediate(col);

            Renderer rend = seg.GetComponent<Renderer>();
            if (rend != null && mat != null) rend.sharedMaterial = mat;
        }

        private static TextMeshPro CreateWorldText(
            string name,
            Transform parent,
            Vector3 localPos,
            Vector2 rectSize,
            float fontSize,
            string text,
            Color color,
            TextAlignmentOptions alignment)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPos;

            TextMeshPro tmp = go.AddComponent<TextMeshPro>();
            tmp.text = text;
            tmp.fontSize = fontSize;
            tmp.color = color;
            tmp.alignment = alignment;
            tmp.textWrappingMode = TextWrappingModes.Normal;

            RectTransform rt = tmp.GetComponent<RectTransform>();
            rt.sizeDelta = rectSize;
            return tmp;
        }

        private static RectTransform CreatePanel(
            string name,
            Transform parent,
            Vector2 anchorMin,
            Vector2 anchorMax,
            Vector2 offsetMin,
            Vector2 offsetMax,
            Color bgColor)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(parent, false);
            RectTransform rt = go.AddComponent<RectTransform>();
            rt.anchorMin = anchorMin;
            rt.anchorMax = anchorMax;
            rt.offsetMin = offsetMin;
            rt.offsetMax = offsetMax;

            Image img = go.AddComponent<Image>();
            img.color = bgColor;
            return rt;
        }

        private static TextMeshProUGUI CreateUiText(
            string name,
            Transform parent,
            Vector2 anchorMin,
            Vector2 anchorMax,
            Vector2 offsetMin,
            Vector2 offsetMax,
            string initialText,
            float fontSize,
            FontStyles style,
            Color color,
            TextAlignmentOptions alignment,
            bool stretch = false)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(parent, false);
            RectTransform rt = go.AddComponent<RectTransform>();
            rt.anchorMin = anchorMin;
            rt.anchorMax = anchorMax;
            if (stretch)
            {
                rt.offsetMin = offsetMin;
                rt.offsetMax = offsetMax;
            }
            else
            {
                rt.offsetMin = offsetMin;
                rt.offsetMax = offsetMax;
            }

            TextMeshProUGUI tmp = go.AddComponent<TextMeshProUGUI>();
            tmp.text = initialText;
            tmp.fontSize = fontSize;
            tmp.fontStyle = style;
            tmp.color = color;
            tmp.alignment = alignment;
            tmp.textWrappingMode = TextWrappingModes.Normal;
            return tmp;
        }

        private static TextMeshProUGUI CreateKpiCard(
            Transform parent,
            string name,
            float left,
            float topOffset,
            float width,
            float height,
            string title,
            string initialValue,
            Color bgColor,
            Color valueColor,
            float valueFontSize = 23f)
        {
            RectTransform card = CreatePanel(name, parent,
                new Vector2(0f, 1f), new Vector2(0f, 1f),
                new Vector2(left, topOffset - height), new Vector2(left + width, topOffset), bgColor);

            CreateUiText("Title", card,
                new Vector2(0f, 1f), new Vector2(1f, 1f),
                new Vector2(10f, -24f), new Vector2(-10f, -4f),
                title, 11f, FontStyles.Bold, new Color(0.66f, 0.75f, 0.88f, 1f), TextAlignmentOptions.Left);

            return CreateUiText("Value", card,
                new Vector2(0f, 0f), new Vector2(1f, 1f),
                new Vector2(10f, 6f), new Vector2(-10f, -24f),
                initialValue, valueFontSize, FontStyles.Bold, valueColor, TextAlignmentOptions.Left);
        }

        private static PressureGraph CreateGraphElement(
            string name,
            Transform parent,
            Vector2 offsetMin,
            Vector2 offsetMax)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(parent, false);
            RectTransform rt = go.AddComponent<RectTransform>();
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = offsetMin;
            rt.offsetMax = offsetMax;

            // Subtle graph plot backdrop
            GameObject bg = new GameObject("PlotBackdrop");
            bg.transform.SetParent(go.transform, false);
            RectTransform bgRt = bg.AddComponent<RectTransform>();
            bgRt.anchorMin = Vector2.zero;
            bgRt.anchorMax = Vector2.one;
            bgRt.offsetMin = Vector2.zero;
            bgRt.offsetMax = Vector2.zero;
            bg.AddComponent<Image>().color = new Color(0.03f, 0.05f, 0.10f, 0.90f);

            GameObject lineObj = new GameObject("Lines");
            lineObj.transform.SetParent(go.transform, false);
            RectTransform lineRt = lineObj.AddComponent<RectTransform>();
            lineRt.anchorMin = Vector2.zero;
            lineRt.anchorMax = Vector2.one;
            lineRt.offsetMin = Vector2.zero;
            lineRt.offsetMax = Vector2.zero;
            return lineObj.AddComponent<PressureGraph>();
        }

        private static Button CreateActionButton(string name, Transform parent, string label, Color bgColor)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.AddComponent<RectTransform>();

            Image img = go.AddComponent<Image>();
            img.color = bgColor;

            Button btn = go.AddComponent<Button>();
            ColorBlock cb = btn.colors;
            cb.normalColor = Color.white;
            cb.highlightedColor = new Color(1.15f, 1.15f, 1.15f, 1f);
            cb.pressedColor = new Color(0.80f, 0.80f, 0.80f, 1f);
            btn.colors = cb;

            CreateUiText("Label", go.transform,
                Vector2.zero, Vector2.one, new Vector2(6f, 4f), new Vector2(-6f, -4f),
                label, 14f, FontStyles.Bold, Color.white, TextAlignmentOptions.Center, stretch: true);

            return btn;
        }

        private static void WireObjectField(UnityEngine.Object target, string fieldName, UnityEngine.Object value)
        {
            if (target == null) return;
            SerializedObject so = new SerializedObject(target);
            SerializedProperty prop = so.FindProperty(fieldName);
            if (prop != null)
            {
                prop.objectReferenceValue = value;
                so.ApplyModifiedPropertiesWithoutUndo();
            }
            else
            {
                Debug.LogWarning($"[DigitalTwinSceneBuilder] Property '{fieldName}' not found on {target.GetType().Name}");
            }
        }
    }
}
