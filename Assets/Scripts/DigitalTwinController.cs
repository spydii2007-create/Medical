using UnityEngine;

namespace InfusionDigitalTwin
{
    /// <summary>
    /// Central Digital Twin coordinator. Selects between Simulation Mode and Raspberry Pi Mode
    /// (with automatic fallback), updates the mathematical model, runs AI/statistical diagnostics,
    /// executes software calibration checks, and notifies all synchronized 3D and UI components.
    /// </summary>
    public class DigitalTwinController : MonoBehaviour
    {
        [Header("Core Components")]
        [SerializeField] private DigitalTwinDataModel dataModel;
        [SerializeField] private PumpController pumpController;
        [SerializeField] private SensorSimulator sensorSimulator;
        [SerializeField] private DriftDetection driftDetection;
        [SerializeField] private CalibrationManager calibrationManager;
        [SerializeField] private DataReceiver dataReceiver;
        [SerializeField] private ValveController valveController;

        private float _sampleAccumulator;

        public DigitalTwinDataModel DataModel => dataModel;

        private void Awake()
        {
            AutoResolveReferences();
        }

        private void Start()
        {
            InitializeAll();
        }

        private void AutoResolveReferences()
        {
            if (dataModel == null) dataModel = FindAnyObjectByType<DigitalTwinDataModel>();
            if (pumpController == null) pumpController = FindAnyObjectByType<PumpController>();
            if (sensorSimulator == null) sensorSimulator = FindAnyObjectByType<SensorSimulator>();
            if (driftDetection == null) driftDetection = FindAnyObjectByType<DriftDetection>();
            if (calibrationManager == null) calibrationManager = FindAnyObjectByType<CalibrationManager>();
            if (dataReceiver == null) dataReceiver = FindAnyObjectByType<DataReceiver>();
            if (valveController == null) valveController = FindAnyObjectByType<ValveController>();
        }

        public void InitializeAll()
        {
            AutoResolveReferences();
            if (dataModel == null) return;

            dataModel.ResetToNominal();
            pumpController?.Initialize(dataModel);
            sensorSimulator?.Initialize(dataModel, pumpController);
            driftDetection?.Initialize(dataModel);
            calibrationManager?.Initialize(dataModel);
            valveController?.Initialize(dataModel);

            dataModel.LogAlert(
                DeviceHealthState.Healthy,
                "DIGITAL TWIN INITIALIZED",
                "Laboratory demonstration ready. Simulation mode active.");
            dataModel.NotifyStateUpdated();
        }

        private void Update()
        {
            if (dataModel == null) return;

            float interval = Mathf.Max(0.02f, dataModel.Config.sampleIntervalSeconds);
            _sampleAccumulator += Time.deltaTime;

            while (_sampleAccumulator >= interval)
            {
                _sampleAccumulator -= interval;
                StepCycle(interval);
            }
        }

        /// <summary>
        /// Executes one synchronized Digital Twin update tick (also callable directly from tests).
        /// </summary>
        public void StepCycle(float deltaTime)
        {
            if (dataModel == null) return;

            bool rpiRequested = dataModel.RequestedSourceMode == DataSourceMode.RaspberryPi;
            RaspberryPiTelemetryPacket packet = null;
            bool gotRpiPacket = dataReceiver != null && dataReceiver.TryGetLatestTelemetry(out packet);

            if (rpiRequested && gotRpiPacket && packet != null)
            {
                dataModel.ActiveSourceMode = DataSourceMode.RaspberryPi;
                dataModel.IsRaspberryPiConnected = true;
                dataModel.ConnectionStatusNote = $"Raspberry Pi Connected (TCP/HTTP :{dataReceiver.ListenPort})";
                ApplyRaspberryPiPacket(packet, deltaTime);
            }
            else
            {
                dataModel.ActiveSourceMode = DataSourceMode.Simulation;
                dataModel.IsRaspberryPiConnected = false;
                dataModel.ConnectionStatusNote = rpiRequested
                    ? $"RPi Disconnected (Port {dataReceiver?.ListenPort ?? 5005}) - Simulation Fallback Active"
                    : "Simulation Mode Active (Local Test-Rig)";

                float occlusionRatio = valveController != null ? valveController.CurrentClosureRatio : 0f;
                dataModel.OcclusionRatio = occlusionRatio;

                sensorSimulator?.StepSimulation(deltaTime, occlusionRatio);
                driftDetection?.ProcessSample(deltaTime);
                calibrationManager?.StepCalibration(deltaTime);
            }

            dataModel.NotifyStateUpdated();
        }

        private void ApplyRaspberryPiPacket(RaspberryPiTelemetryPacket packet, float deltaTime)
        {
            dataModel.PrimaryPressureRaw = packet.primary_pressure;
            dataModel.RedundantPressure = packet.redundant_pressure;
            dataModel.ReferencePressure = packet.reference_pressure;
            dataModel.TwinExpectedPressure = packet.twin_pressure;
            dataModel.TemperatureC = packet.temperature;
            dataModel.HumidityPercent = packet.humidity;

            calibrationManager?.StepCalibration(deltaTime);
            driftDetection?.ProcessSample(deltaTime);

            // Honor explicit RPi status string if provided when not locally overridden by calibration
            if (!string.IsNullOrEmpty(packet.status))
            {
                string upper = packet.status.Trim().ToUpperInvariant();
                if (upper.Contains("FAULT"))
                {
                    dataModel.HealthState = DeviceHealthState.HardwareFault;
                }
                else if (upper.Contains("OCCLUSION"))
                {
                    dataModel.HealthState = DeviceHealthState.Occlusion;
                }
                else if (upper.Contains("DRIFT"))
                {
                    dataModel.HealthState = DeviceHealthState.DriftDetected;
                }
            }

            // Preserve reported drift_percent if local reference is zero
            if (Mathf.Abs(packet.reference_pressure) < 0.001f)
            {
                dataModel.DriftPercent = packet.drift_percent;
            }
        }

        public void ToggleDataSourceMode()
        {
            if (dataModel == null) return;

            dataModel.RequestedSourceMode = dataModel.RequestedSourceMode == DataSourceMode.Simulation
                ? DataSourceMode.RaspberryPi
                : DataSourceMode.Simulation;

            string modeLabel = dataModel.RequestedSourceMode == DataSourceMode.RaspberryPi
                ? "RASPBERRY PI MODE"
                : "SIMULATION MODE";

            dataModel.LogAlert(
                DeviceHealthState.Healthy,
                $"MODE SWITCHED: {modeLabel}",
                dataModel.RequestedSourceMode == DataSourceMode.RaspberryPi
                    ? $"Listening for JSON telemetry on port {dataReceiver?.ListenPort ?? 5005}. Falls back to simulation while disconnected."
                    : "Switched to local test-rig simulation.");

            StepCycle(dataModel.Config.sampleIntervalSeconds);
        }
    }
}
