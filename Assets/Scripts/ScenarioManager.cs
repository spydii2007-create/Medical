using UnityEngine;

namespace InfusionDigitalTwin
{
    /// <summary>
    /// Coordinates the 5 interactive Digital Twin demonstration scenarios plus full Reset:
    /// 1. NORMAL OPERATION
    /// 2. GRADUAL SENSOR DRIFT
    /// 3. SUDDEN SENSOR FAULT
    /// 4. TUBING OCCLUSION
    /// 5. SELF-CALIBRATION
    /// </summary>
    public class ScenarioManager : MonoBehaviour
    {
        [Header("Dependencies")]
        [SerializeField] private DigitalTwinDataModel dataModel;
        [SerializeField] private DigitalTwinController twinController;
        [SerializeField] private SensorSimulator sensorSimulator;
        [SerializeField] private DriftDetection driftDetection;
        [SerializeField] private CalibrationManager calibrationManager;
        [SerializeField] private ValveController valveController;
        [SerializeField] private PumpController pumpController;

        private void Awake()
        {
            AutoResolve();
        }

        private void AutoResolve()
        {
            if (dataModel == null) dataModel = FindAnyObjectByType<DigitalTwinDataModel>();
            if (twinController == null) twinController = FindAnyObjectByType<DigitalTwinController>();
            if (sensorSimulator == null) sensorSimulator = FindAnyObjectByType<SensorSimulator>();
            if (driftDetection == null) driftDetection = FindAnyObjectByType<DriftDetection>();
            if (calibrationManager == null) calibrationManager = FindAnyObjectByType<CalibrationManager>();
            if (valveController == null) valveController = FindAnyObjectByType<ValveController>();
            if (pumpController == null) pumpController = FindAnyObjectByType<PumpController>();
        }

        public void SelectNormalOperation()
        {
            AutoResolve();
            if (dataModel == null) return;

            dataModel.CurrentScenario = ScenarioType.NormalOperation;
            valveController?.SetClampClosed(false);
            calibrationManager?.ResetCalibration();
            driftDetection?.ResetDetector();
            sensorSimulator?.OnScenarioChanged(ScenarioType.NormalOperation);

            dataModel.LogAlert(
                DeviceHealthState.Healthy,
                "SCENARIO: NORMAL OPERATION",
                "Restored nominal simulated infusion pump baseline.");
            twinController?.StepCycle(dataModel.Config.sampleIntervalSeconds);
        }

        public void SelectGradualDrift()
        {
            AutoResolve();
            if (dataModel == null) return;

            dataModel.CurrentScenario = ScenarioType.GradualSensorDrift;
            valveController?.SetClampClosed(false);
            calibrationManager?.ResetCalibration();
            driftDetection?.ResetDetector();
            sensorSimulator?.OnScenarioChanged(ScenarioType.GradualSensorDrift);

            dataModel.LogAlert(
                DeviceHealthState.DriftDetected,
                "SCENARIO: GRADUAL SENSOR DRIFT",
                "Simulated primary pressure transducer offset ramping gradually; CUSUM monitor active.");
            twinController?.StepCycle(dataModel.Config.sampleIntervalSeconds);
        }

        public void SelectSuddenFault()
        {
            AutoResolve();
            if (dataModel == null) return;

            dataModel.CurrentScenario = ScenarioType.SuddenSensorFault;
            valveController?.SetClampClosed(false);
            calibrationManager?.ResetCalibration();
            driftDetection?.ResetDetector();
            sensorSimulator?.OnScenarioChanged(ScenarioType.SuddenSensorFault);

            dataModel.LogAlert(
                DeviceHealthState.HardwareFault,
                "SCENARIO: SUDDEN SENSOR FAULT",
                "Injected abrupt primary transducer fault jump for anomaly & maintenance detection.");
            twinController?.StepCycle(dataModel.Config.sampleIntervalSeconds);
        }

        public void SelectTubingOcclusion()
        {
            AutoResolve();
            if (dataModel == null) return;

            dataModel.CurrentScenario = ScenarioType.TubingOcclusion;
            calibrationManager?.ResetCalibration();
            driftDetection?.ResetDetector();
            valveController?.SetClampClosed(true);
            sensorSimulator?.OnScenarioChanged(ScenarioType.TubingOcclusion);

            dataModel.LogAlert(
                DeviceHealthState.Occlusion,
                "SCENARIO: TUBING OCCLUSION",
                "Closing simulated occlusion clamp; test-rig model increasing distal line pressure.");
            twinController?.StepCycle(dataModel.Config.sampleIntervalSeconds);
        }

        public void SelectSelfCalibration()
        {
            AutoResolve();
            if (dataModel == null) return;

            dataModel.CurrentScenario = ScenarioType.SelfCalibration;
            valveController?.SetClampClosed(false);
            sensorSimulator?.OnScenarioChanged(ScenarioType.SelfCalibration);
            calibrationManager?.StartSelfCalibration();

            twinController?.StepCycle(dataModel.Config.sampleIntervalSeconds);
        }

        public void ResetAll()
        {
            AutoResolve();
            if (dataModel == null) return;

            pumpController?.ResetPump();
            sensorSimulator?.ResetSimulation();
            driftDetection?.ResetDetector();
            calibrationManager?.ResetCalibration();
            valveController?.SetClampClosed(false, immediate: true);
            dataModel.ResetToNominal();

            dataModel.LogAlert(
                DeviceHealthState.Healthy,
                "SYSTEM RESET",
                "All scenarios, drift buffers, occlusion clamp, and software calibration offsets restored to normal.");
            twinController?.StepCycle(dataModel.Config.sampleIntervalSeconds);
        }

        public void ToggleDataSourceMode()
        {
            AutoResolve();
            twinController?.ToggleDataSourceMode();
        }
    }
}
