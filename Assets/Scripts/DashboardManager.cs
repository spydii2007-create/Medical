using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace InfusionDigitalTwin
{
    /// <summary>
    /// Synchronizes all Canvas & TextMeshPro dashboard elements, Twin comparison panel,
    /// graphs, alerts, event history, and interactive scenario buttons with DigitalTwinDataModel.
    /// </summary>
    public class DashboardManager : MonoBehaviour
    {
        [Header("Core References")]
        [SerializeField] private DigitalTwinDataModel dataModel;
        [SerializeField] private ScenarioManager scenarioManager;

        [Header("Header & Status Bar")]
        [SerializeField] private TextMeshProUGUI deviceNameText;
        [SerializeField] private TextMeshProUGUI safetyBannerText;
        [SerializeField] private TextMeshProUGUI activeScenarioText;
        [SerializeField] private TextMeshProUGUI dataSourceStatusText;
        [SerializeField] private TextMeshProUGUI statusBadgeText;
        [SerializeField] private Image statusBadgeBackground;

        [Header("Telemetry Readouts")]
        [SerializeField] private TextMeshProUGUI primaryPressureText;
        [SerializeField] private TextMeshProUGUI redundantPressureText;
        [SerializeField] private TextMeshProUGUI referencePressureText;
        [SerializeField] private TextMeshProUGUI twinExpectedPressureText;
        [SerializeField] private TextMeshProUGUI pressureErrorText;
        [SerializeField] private TextMeshProUGUI driftPercentText;
        [SerializeField] private TextMeshProUGUI temperatureText;
        [SerializeField] private TextMeshProUGUI humidityText;
        [SerializeField] private TextMeshProUGUI sensorHealthText;
        [SerializeField] private TextMeshProUGUI calibrationStatusText;
        [SerializeField] private TextMeshProUGUI timeToBreachText;
        [SerializeField] private TextMeshProUGUI experimentalConfidenceText;

        [Header("Twin Comparison Panel")]
        [SerializeField] private TextMeshProUGUI twinComparisonText;
        [SerializeField] private TextMeshProUGUI calibrationDetailText;
        [SerializeField] private Image residualBarFill;

        [Header("Maintenance Alerts & History")]
        [SerializeField] private Image activeAlertPanel;
        [SerializeField] private TextMeshProUGUI activeAlertTitleText;
        [SerializeField] private TextMeshProUGUI activeAlertBodyText;
        [SerializeField] private TextMeshProUGUI maintenanceActionText;
        [SerializeField] private TextMeshProUGUI alertHistoryText;

        [Header("Graphs")]
        [SerializeField] private PressureGraph pressureGraph;
        [SerializeField] private PressureGraph driftTrendGraph;

        [Header("Interactive Buttons")]
        [SerializeField] private Button normalButton;
        [SerializeField] private Button driftButton;
        [SerializeField] private Button faultButton;
        [SerializeField] private Button occlusionButton;
        [SerializeField] private Button selfCalibrationButton;
        [SerializeField] private Button resetButton;
        [SerializeField] private Button modeToggleButton;
        [SerializeField] private TextMeshProUGUI modeToggleButtonText;

        private readonly StringBuilder _historyBuilder = new StringBuilder(1024);

        private void Awake()
        {
            if (dataModel == null) dataModel = FindAnyObjectByType<DigitalTwinDataModel>();
            if (scenarioManager == null) scenarioManager = FindAnyObjectByType<ScenarioManager>();
        }

        private void OnEnable()
        {
            if (dataModel != null)
            {
                dataModel.OnStateUpdated += HandleStateUpdated;
                dataModel.OnAlertLogged += HandleAlertLogged;
            }
            BindButtons();
        }

        private void OnDisable()
        {
            if (dataModel != null)
            {
                dataModel.OnStateUpdated -= HandleStateUpdated;
                dataModel.OnAlertLogged -= HandleAlertLogged;
            }
            UnbindButtons();
        }

        private void Start()
        {
            if (dataModel != null)
            {
                RefreshAllUI(dataModel);
                RefreshAlertHistory(dataModel);
            }
        }

        private void BindButtons()
        {
            UnbindButtons();
            if (scenarioManager == null) return;

            if (normalButton != null) normalButton.onClick.AddListener(scenarioManager.SelectNormalOperation);
            if (driftButton != null) driftButton.onClick.AddListener(scenarioManager.SelectGradualDrift);
            if (faultButton != null) faultButton.onClick.AddListener(scenarioManager.SelectSuddenFault);
            if (occlusionButton != null) occlusionButton.onClick.AddListener(scenarioManager.SelectTubingOcclusion);
            if (selfCalibrationButton != null) selfCalibrationButton.onClick.AddListener(scenarioManager.SelectSelfCalibration);
            if (resetButton != null) resetButton.onClick.AddListener(scenarioManager.ResetAll);
            if (modeToggleButton != null) modeToggleButton.onClick.AddListener(scenarioManager.ToggleDataSourceMode);
        }

        private void UnbindButtons()
        {
            if (normalButton != null) normalButton.onClick.RemoveAllListeners();
            if (driftButton != null) driftButton.onClick.RemoveAllListeners();
            if (faultButton != null) faultButton.onClick.RemoveAllListeners();
            if (occlusionButton != null) occlusionButton.onClick.RemoveAllListeners();
            if (selfCalibrationButton != null) selfCalibrationButton.onClick.RemoveAllListeners();
            if (resetButton != null) resetButton.onClick.RemoveAllListeners();
            if (modeToggleButton != null) modeToggleButton.onClick.RemoveAllListeners();
        }

        private void HandleStateUpdated(DigitalTwinDataModel model)
        {
            RefreshAllUI(model);
            pressureGraph?.PushSample(model);
            driftTrendGraph?.PushSample(model);
        }

        private void HandleAlertLogged(AlertEntry _)
        {
            if (dataModel != null)
            {
                RefreshAlertHistory(dataModel);
            }
        }

        public void RefreshAllUI(DigitalTwinDataModel m)
        {
            Color stateColor = PumpAnimator.GetStateColor(m.HealthState);
            string healthLabel = DigitalTwinDataModel.FormatHealthName(m.HealthState);

            if (deviceNameText != null) deviceNameText.text = m.deviceName;
            if (safetyBannerText != null) safetyBannerText.text = m.safetyDisclaimer;
            if (activeScenarioText != null)
                activeScenarioText.text = $"SCENARIO: {DigitalTwinDataModel.FormatScenarioName(m.CurrentScenario)}";

            if (dataSourceStatusText != null)
                dataSourceStatusText.text = m.ConnectionStatusNote;

            if (modeToggleButtonText != null)
                modeToggleButtonText.text = m.RequestedSourceMode == DataSourceMode.Simulation
                    ? "MODE: SIMULATION\n(Click for RPi)"
                    : "MODE: RASPBERRY PI\n(Click for Sim)";

            if (statusBadgeText != null) statusBadgeText.text = healthLabel;
            if (statusBadgeBackground != null) statusBadgeBackground.color = stateColor;

            // Core numeric telemetry
            if (primaryPressureText != null)
            {
                primaryPressureText.text = m.IsCorrectionApplied
                    ? $"{m.PrimaryPressureCorrected:0.00} kPa\n<size=11><color=#94A3B8>(Raw {m.PrimaryPressureFiltered:0.00})</color></size>"
                    : $"{m.PrimaryPressureFiltered:0.00} kPa";
            }

            if (redundantPressureText != null) redundantPressureText.text = $"{m.RedundantPressure:0.00} kPa";
            if (referencePressureText != null) referencePressureText.text = $"{m.ReferencePressure:0.00} kPa";
            if (twinExpectedPressureText != null) twinExpectedPressureText.text = $"{m.TwinExpectedPressure:0.00} kPa";
            if (pressureErrorText != null) pressureErrorText.text = $"{m.PressureErrorKpa:+0.00;-0.00;0.00} kPa";
            if (driftPercentText != null) driftPercentText.text = $"{m.DriftPercent:+0.0;-0.0;0.0} %";
            if (temperatureText != null) temperatureText.text = $"{m.TemperatureC:0.0} C";
            if (humidityText != null) humidityText.text = $"{m.HumidityPercent:0.0} %";

            if (sensorHealthText != null)
            {
                sensorHealthText.text = healthLabel;
                sensorHealthText.color = stateColor;
            }

            if (calibrationStatusText != null)
            {
                calibrationStatusText.text = DigitalTwinDataModel.FormatCalibrationName(m.CalibrationState);
                calibrationStatusText.color = m.CalibrationState == CalibrationStatus.CalibrationVerified
                    ? new Color(0.13f, 0.85f, 0.45f, 1f)
                    : m.CalibrationState == CalibrationStatus.CalibrationRejected
                        ? new Color(0.94f, 0.27f, 0.27f, 1f)
                        : m.CalibrationState == CalibrationStatus.Calibrating
                            ? new Color(0.96f, 0.62f, 0.04f, 1f)
                            : Color.white;
            }

            if (timeToBreachText != null)
            {
                if (float.IsInfinity(m.PredictedTimeToBreachSeconds))
                    timeToBreachText.text = "Stable (>60 s)";
                else if (m.PredictedTimeToBreachSeconds <= 0.1f)
                    timeToBreachText.text = "LIMIT BREACHED";
                else
                    timeToBreachText.text = $"~{m.PredictedTimeToBreachSeconds:0.0} s";
            }

            if (experimentalConfidenceText != null)
            {
                experimentalConfidenceText.text = $"{m.ExperimentalConfidencePercent:0}% (Experimental Rule-Based)";
            }

            // Twin Comparison Panel
            if (twinComparisonText != null)
            {
                string corrLine = m.IsCorrectionApplied
                    ? $"Corrected Primary:  {m.PrimaryPressureCorrected:0.00} kPa (Trim {m.AppliedCorrectionKpa:+0.00;-0.00} kPa)"
                    : $"Raw/Filtered Pri:   {m.PrimaryPressureFiltered:0.00} kPa";

                twinComparisonText.text =
                    $"Actual vs Reference & Twin Model (Simulated Lab Telemetry)\n" +
                    $"{corrLine}   |   Redundant: {m.RedundantPressure:0.00} kPa\n" +
                    $"Independent Ref:    {m.ReferencePressure:0.00} kPa   |   Twin Expected: {m.TwinExpectedPressure:0.00} kPa\n" +
                    $"Twin Residual:      {m.TwinResidualKpa:+0.00;-0.00;0.00} kPa   |   CUSUM Score: {m.CusumScore:0.00} / {m.Config.cusumThresholdH:0.00}";
            }

            if (calibrationDetailText != null)
            {
                calibrationDetailText.text = m.CalibrationNote;
            }

            if (residualBarFill != null)
            {
                float ratio = Mathf.Clamp01(Mathf.Abs(m.PressureErrorKpa) / Mathf.Max(0.5f, m.Config.faultJumpThresholdKpa));
                residualBarFill.fillAmount = ratio;
                residualBarFill.color = stateColor;
            }

            // Alerts & Maintenance
            if (activeAlertPanel != null)
            {
                Color panelTint = stateColor;
                panelTint.a = 0.22f;
                activeAlertPanel.color = panelTint;
            }

            if (activeAlertTitleText != null)
            {
                activeAlertTitleText.text = m.ActiveAlertTitle;
                activeAlertTitleText.color = stateColor;
            }

            if (activeAlertBodyText != null) activeAlertBodyText.text = m.ActiveAlertMessage;
            if (maintenanceActionText != null) maintenanceActionText.text = $"Action: {m.MaintenanceRecommendation}";
        }

        private void RefreshAlertHistory(DigitalTwinDataModel m)
        {
            if (alertHistoryText == null) return;

            _historyBuilder.Clear();
            int limit = Mathf.Min(8, m.AlertHistory.Count);
            for (int i = 0; i < limit; i++)
            {
                AlertEntry entry = m.AlertHistory[i];
                string hex = ColorUtility.ToHtmlStringRGB(PumpAnimator.GetStateColor(entry.Severity));
                _historyBuilder.Append($"<color=#{hex}>[{entry.Timestamp}] {entry.Title}</color>: {entry.Message}\n");
            }
            alertHistoryText.text = _historyBuilder.ToString();
        }
    }
}
