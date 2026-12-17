using System;
using System.Collections.Generic;
using UnityEngine;

namespace InfusionDigitalTwin
{
    /// <summary>
    /// Operating mode for telemetry acquisition.
    /// </summary>
    public enum DataSourceMode
    {
        Simulation = 0,
        RaspberryPi = 1
    }

    /// <summary>
    /// Interactive demonstration scenarios selectable from the dashboard.
    /// </summary>
    public enum ScenarioType
    {
        NormalOperation = 0,
        GradualSensorDrift = 1,
        SuddenSensorFault = 2,
        TubingOcclusion = 3,
        SelfCalibration = 4
    }

    /// <summary>
    /// Overall health classification of the infusion pump / sensors.
    /// </summary>
    public enum DeviceHealthState
    {
        Healthy = 0,
        DriftDetected = 1,
        HardwareFault = 2,
        Occlusion = 3
    }

    /// <summary>
    /// Verification state of the simulated software calibration pipeline.
    /// </summary>
    public enum CalibrationStatus
    {
        Normal = 0,
        Calibrating = 1,
        CalibrationVerified = 2,
        CalibrationRejected = 3
    }

    /// <summary>
    /// Timestamped alert record displayed in the dashboard event history.
    /// </summary>
    [Serializable]
    public struct AlertEntry
    {
        public string Timestamp;
        public DeviceHealthState Severity;
        public string Title;
        public string Message;
    }

    /// <summary>
    /// Shared configuration parameters stored in Assets/Data/DigitalTwinConfig.asset.
    /// </summary>
    [CreateAssetMenu(fileName = "DigitalTwinConfig", menuName = "Digital Twin/Configuration")]
    public class DigitalTwinConfig : ScriptableObject
    {
        [Header("Nominal Pump Parameters (Simulated Lab Model)")]
        public float nominalPressureKpa = 12.0f;
        public float nominalFlowRateMlPerHr = 25.0f;
        public float nominalTemperatureC = 27.0f;
        public float nominalHumidityPercent = 55.0f;

        [Header("Detection & Tolerance Thresholds")]
        [Tooltip("Maximum allowable pressure error before tolerance breach (kPa).")]
        public float toleranceLimitKpa = 1.50f;

        [Tooltip("CUSUM drift allowance slack parameter k (kPa).")]
        public float cusumAllowanceK = 0.12f;

        [Tooltip("CUSUM decision threshold h (kPa*samples) for drift detection.")]
        public float cusumThresholdH = 2.20f;

        [Tooltip("Sudden step or large residual threshold indicating a hardware fault (kPa).")]
        public float faultJumpThresholdKpa = 3.20f;

        [Tooltip("High-pressure threshold across all transducers during occlusion (kPa).")]
        public float occlusionPressureThresholdKpa = 16.5f;

        [Tooltip("Maximum allowed software calibration residual against independent reference (kPa).")]
        public float calibrationVerifyToleranceKpa = 0.30f;

        [Tooltip("Maximum offset magnitude safe for software trim before rejecting calibration (kPa).")]
        public float maxSoftwareCalibrationOffsetKpa = 3.50f;

        [Header("Filtering & Sampling")]
        [Range(3, 30)]
        public int movingAverageWindow = 8;

        [Tooltip("Simulation & telemetry update interval in seconds (10 Hz default).")]
        public float sampleIntervalSeconds = 0.10f;
    }

    /// <summary>
    /// Centralized real-time data model shared by the 3D pump, Digital Twin calculations,
    /// graphs, animations, and dashboard UI so every component stays synchronized.
    /// </summary>
    public class DigitalTwinDataModel : MonoBehaviour
    {
        [Header("Configuration")]
        [SerializeField] private DigitalTwinConfig config;

        [Header("Device Identity & Safety Label")]
        public string deviceName = "Infusion Pump Digital Twin";
        public string safetyDisclaimer = "LAB SIMULATION ONLY - NOT FOR CLINICAL USE";

        // Mode & Scenario
        public DataSourceMode ActiveSourceMode { get; set; } = DataSourceMode.Simulation;
        public DataSourceMode RequestedSourceMode { get; set; } = DataSourceMode.Simulation;
        public bool IsRaspberryPiConnected { get; set; }
        public string ConnectionStatusNote { get; set; } = "Simulation Active (Local Test-Rig)";
        public ScenarioType CurrentScenario { get; set; } = ScenarioType.NormalOperation;
        public DeviceHealthState HealthState { get; set; } = DeviceHealthState.Healthy;
        public CalibrationStatus CalibrationState { get; set; } = CalibrationStatus.Normal;

        // Core Sensor & Twin Pressures (kPa)
        public float PrimaryPressureRaw { get; set; } = 12.0f;
        public float PrimaryPressureFiltered { get; set; } = 12.0f;
        public float PrimaryPressureCorrected { get; set; } = 12.0f;
        public float RedundantPressure { get; set; } = 12.0f;
        public float ReferencePressure { get; set; } = 12.0f;
        public float TwinExpectedPressure { get; set; } = 12.0f;

        /// <summary>
        /// Effective primary pressure displayed after optional verified software correction.
        /// </summary>
        public float ActivePrimaryPressure => IsCorrectionApplied ? PrimaryPressureCorrected : PrimaryPressureFiltered;

        // Derived Digital Twin Metrics
        public float PressureErrorKpa { get; set; }
        public float TwinResidualKpa { get; set; }
        public float DriftPercent { get; set; }
        public float CusumScore { get; set; }
        public float PredictedTimeToBreachSeconds { get; set; } = float.PositiveInfinity;
        public float ExperimentalConfidencePercent { get; set; } = 96.0f;

        // Environment & Actuators
        public float TemperatureC { get; set; } = 27.0f;
        public float HumidityPercent { get; set; } = 55.0f;
        public float FlowRateMlPerHr { get; set; } = 25.0f;
        public float OcclusionRatio { get; set; } // 0 = Open, 1 = Closed
        public float SyringeProgress { get; set; } // 0..1 loop for demo animation

        // Self-Calibration Pipeline State
        public float OriginalOffsetErrorKpa { get; set; }
        public float ProposedCorrectionKpa { get; set; }
        public float AppliedCorrectionKpa { get; set; }
        public bool IsCorrectionApplied { get; set; }
        public string CalibrationNote { get; set; } = "Nominal - No offset correction active.";

        // Alerts & History
        public string ActiveAlertTitle { get; set; } = "System Healthy";
        public string ActiveAlertMessage { get; set; } = "All simulated pressure transducers agree with independent reference.";
        public string MaintenanceRecommendation { get; set; } = "No maintenance required.";

        public readonly List<AlertEntry> AlertHistory = new List<AlertEntry>(64);
        private const int MaxAlertHistory = 24;

        /// <summary>
        /// Fired after each Digital Twin calculation cycle so all listeners refresh synchronously.
        /// </summary>
        public event Action<DigitalTwinDataModel> OnStateUpdated;

        /// <summary>
        /// Fired whenever a new alert entry is added to history.
        /// </summary>
        public event Action<AlertEntry> OnAlertLogged;

        public DigitalTwinConfig Config
        {
            get
            {
                if (config == null)
                {
                    config = ScriptableObject.CreateInstance<DigitalTwinConfig>();
                }
                return config;
            }
            set => config = value;
        }

        public void ResetToNominal()
        {
            float nominal = Config.nominalPressureKpa;
            CurrentScenario = ScenarioType.NormalOperation;
            HealthState = DeviceHealthState.Healthy;
            CalibrationState = CalibrationStatus.Normal;

            PrimaryPressureRaw = nominal;
            PrimaryPressureFiltered = nominal;
            PrimaryPressureCorrected = nominal;
            RedundantPressure = nominal;
            ReferencePressure = nominal;
            TwinExpectedPressure = nominal;

            PressureErrorKpa = 0f;
            TwinResidualKpa = 0f;
            DriftPercent = 0f;
            CusumScore = 0f;
            PredictedTimeToBreachSeconds = float.PositiveInfinity;
            ExperimentalConfidencePercent = 96.0f;

            TemperatureC = Config.nominalTemperatureC;
            HumidityPercent = Config.nominalHumidityPercent;
            FlowRateMlPerHr = Config.nominalFlowRateMlPerHr;
            OcclusionRatio = 0f;

            OriginalOffsetErrorKpa = 0f;
            ProposedCorrectionKpa = 0f;
            AppliedCorrectionKpa = 0f;
            IsCorrectionApplied = false;
            CalibrationNote = "Nominal - No offset correction active.";

            ActiveAlertTitle = "System Healthy";
            ActiveAlertMessage = "All simulated pressure transducers agree with independent reference.";
            MaintenanceRecommendation = "No maintenance required.";
        }

        public void LogAlert(DeviceHealthState severity, string title, string message)
        {
            // Avoid duplicate consecutive identical alerts
            if (AlertHistory.Count > 0)
            {
                AlertEntry latest = AlertHistory[0];
                if (latest.Severity == severity && latest.Title == title && latest.Message == message)
                {
                    return;
                }
            }

            AlertEntry entry = new AlertEntry
            {
                Timestamp = DateTime.Now.ToString("HH:mm:ss"),
                Severity = severity,
                Title = title,
                Message = message
            };

            AlertHistory.Insert(0, entry);
            if (AlertHistory.Count > MaxAlertHistory)
            {
                AlertHistory.RemoveAt(AlertHistory.Count - 1);
            }

            OnAlertLogged?.Invoke(entry);
        }

        public void NotifyStateUpdated()
        {
            OnStateUpdated?.Invoke(this);
        }

        public static string FormatScenarioName(ScenarioType scenario)
        {
            switch (scenario)
            {
                case ScenarioType.NormalOperation: return "NORMAL OPERATION";
                case ScenarioType.GradualSensorDrift: return "GRADUAL SENSOR DRIFT";
                case ScenarioType.SuddenSensorFault: return "SUDDEN SENSOR FAULT";
                case ScenarioType.TubingOcclusion: return "TUBING OCCLUSION";
                case ScenarioType.SelfCalibration: return "SELF-CALIBRATION";
                default: return scenario.ToString().ToUpperInvariant();
            }
        }

        public static string FormatHealthName(DeviceHealthState state)
        {
            switch (state)
            {
                case DeviceHealthState.Healthy: return "HEALTHY";
                case DeviceHealthState.DriftDetected: return "DRIFT DETECTED";
                case DeviceHealthState.HardwareFault: return "FAULT";
                case DeviceHealthState.Occlusion: return "OCCLUSION";
                default: return state.ToString().ToUpperInvariant();
            }
        }

        public static string FormatCalibrationName(CalibrationStatus status)
        {
            switch (status)
            {
                case CalibrationStatus.Normal: return "NORMAL";
                case CalibrationStatus.Calibrating: return "CALIBRATING...";
                case CalibrationStatus.CalibrationVerified: return "CALIBRATION VERIFIED";
                case CalibrationStatus.CalibrationRejected: return "CALIBRATION REJECTED";
                default: return status.ToString().ToUpperInvariant();
            }
        }
    }
}
