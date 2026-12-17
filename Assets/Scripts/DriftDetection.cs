using System.Collections.Generic;
using UnityEngine;

namespace InfusionDigitalTwin
{
    /// <summary>
    /// Implements rule-based and statistical Digital Twin diagnostic algorithms:
    /// - Moving-average filtering
    /// - CUSUM-style cumulative drift detection
    /// - Threshold & step-jump anomaly detection
    /// - Trend-based estimate of time until tolerance limit breach
    /// - Distinction between sensor drift, hardware fault, and tubing occlusion
    /// - Experimental confidence indicator (explicitly non-ML / rule-based)
    /// </summary>
    public class DriftDetection : MonoBehaviour
    {
        [Header("Shared Data Model")]
        [SerializeField] private DigitalTwinDataModel dataModel;

        private readonly Queue<float> _movingAvgBuffer = new Queue<float>(32);
        private readonly Queue<float> _errorHistory = new Queue<float>(64);
        private readonly Queue<float> _timeHistory = new Queue<float>(64);

        private float _cusumPos;
        private float _cusumNeg;
        private float _previousFilteredPrimary;
        private bool _hasPreviousSample;
        private float _diagnosticClock;

        private void Awake()
        {
            if (dataModel == null) dataModel = FindAnyObjectByType<DigitalTwinDataModel>();
        }

        public void Initialize(DigitalTwinDataModel model)
        {
            dataModel = model;
            ResetDetector();
        }

        public void ResetDetector()
        {
            _movingAvgBuffer.Clear();
            _errorHistory.Clear();
            _timeHistory.Clear();
            _cusumPos = 0f;
            _cusumNeg = 0f;
            _previousFilteredPrimary = 0f;
            _hasPreviousSample = false;
            _diagnosticClock = 0f;
        }

        /// <summary>
        /// Updates moving average, CUSUM, fault detection, occlusion classification,
        /// and time-to-breach prediction on the shared data model.
        /// </summary>
        public void ProcessSample(float sampleInterval)
        {
            if (dataModel == null) return;

            DigitalTwinConfig cfg = dataModel.Config;
            _diagnosticClock += sampleInterval;

            // 1. Moving-average filter on raw primary sensor reading
            int window = Mathf.Max(1, cfg.movingAverageWindow);
            _movingAvgBuffer.Enqueue(dataModel.PrimaryPressureRaw);
            while (_movingAvgBuffer.Count > window)
            {
                _movingAvgBuffer.Dequeue();
            }

            float sum = 0f;
            foreach (float v in _movingAvgBuffer) sum += v;
            float filteredPrimary = sum / _movingAvgBuffer.Count;
            dataModel.PrimaryPressureFiltered = filteredPrimary;

            // Apply software calibration offset if verified (affects measurement pipeline only)
            float activePrimary = dataModel.IsCorrectionApplied
                ? filteredPrimary + dataModel.AppliedCorrectionKpa
                : filteredPrimary;
            dataModel.PrimaryPressureCorrected = filteredPrimary + dataModel.AppliedCorrectionKpa;

            // 2. Residuals and percentage drift against independent reference & twin model
            float reference = Mathf.Max(0.01f, dataModel.ReferencePressure);
            float pressureError = activePrimary - dataModel.ReferencePressure;
            float twinResidual = activePrimary - dataModel.TwinExpectedPressure;
            float driftPercent = (pressureError / reference) * 100f;

            dataModel.PressureErrorKpa = pressureError;
            dataModel.TwinResidualKpa = twinResidual;
            dataModel.DriftPercent = driftPercent;

            // Rate of change of primary sensor vs redundant sensor
            float deltaPrimary = _hasPreviousSample ? Mathf.Abs(filteredPrimary - _previousFilteredPrimary) : 0f;
            _previousFilteredPrimary = filteredPrimary;
            _hasPreviousSample = true;

            float primaryVsRedundant = Mathf.Abs(activePrimary - dataModel.RedundantPressure);
            float redundantVsTwin = Mathf.Abs(dataModel.RedundantPressure - dataModel.TwinExpectedPressure);
            float referenceVsTwin = Mathf.Abs(dataModel.ReferencePressure - dataModel.TwinExpectedPressure);

            // 3. Two-sided CUSUM cumulative drift detector on primary-vs-reference residual
            float k = cfg.cusumAllowanceK;
            _cusumPos = Mathf.Max(0f, _cusumPos + (pressureError - k));
            _cusumNeg = Mathf.Max(0f, _cusumNeg + (-pressureError - k));
            float cusumScore = Mathf.Max(_cusumPos, _cusumNeg);
            dataModel.CusumScore = cusumScore;

            // 4. Record recent error trend for linear time-to-tolerance-breach estimate
            _errorHistory.Enqueue(Mathf.Abs(pressureError));
            _timeHistory.Enqueue(_diagnosticClock);
            while (_errorHistory.Count > 25)
            {
                _errorHistory.Dequeue();
                _timeHistory.Dequeue();
            }

            float slopeKpaPerSec = ComputeErrorSlope();
            float absError = Mathf.Abs(pressureError);
            if (absError >= cfg.toleranceLimitKpa)
            {
                dataModel.PredictedTimeToBreachSeconds = 0f;
            }
            else if (slopeKpaPerSec > 0.015f)
            {
                float remaining = cfg.toleranceLimitKpa - absError;
                dataModel.PredictedTimeToBreachSeconds = Mathf.Clamp(remaining / slopeKpaPerSec, 0f, 999f);
            }
            else
            {
                dataModel.PredictedTimeToBreachSeconds = float.PositiveInfinity;
            }

            // 5. Classification: Occlusion vs Hardware Fault vs Gradual Drift vs Healthy
            bool allSensorsElevated =
                dataModel.ReferencePressure >= cfg.occlusionPressureThresholdKpa &&
                dataModel.RedundantPressure >= cfg.occlusionPressureThresholdKpa &&
                referenceVsTwin >= 2.0f &&
                redundantVsTwin >= 2.0f;

            bool occlusionActive = dataModel.OcclusionRatio > 0.35f || (allSensorsElevated && primaryVsRedundant < 1.2f);

            bool suddenHardwareFault =
                !occlusionActive &&
                (Mathf.Abs(pressureError) >= cfg.faultJumpThresholdKpa ||
                 (deltaPrimary >= 2.2f && primaryVsRedundant >= 2.0f));

            bool persistentDrift =
                !occlusionActive &&
                !suddenHardwareFault &&
                (cusumScore >= cfg.cusumThresholdH || Mathf.Abs(pressureError) >= 0.45f) &&
                primaryVsRedundant >= 0.35f;

            if (occlusionActive)
            {
                dataModel.HealthState = DeviceHealthState.Occlusion;
                dataModel.ExperimentalConfidencePercent = 93.0f;
                dataModel.ActiveAlertTitle = "TUBING OCCLUSION DETECTED";
                dataModel.ActiveAlertMessage =
                    "Simulated downstream occlusion: Primary, Redundant, and Reference pressures elevated uniformly while clamp closed (test-rig model).";
                dataModel.MaintenanceRecommendation =
                    "Inspect simulated distal tubing & release occlusion clamp; verify downstream line patency.";
                dataModel.LogAlert(DeviceHealthState.Occlusion, dataModel.ActiveAlertTitle, dataModel.ActiveAlertMessage);
            }
            else if (suddenHardwareFault)
            {
                dataModel.HealthState = DeviceHealthState.HardwareFault;
                dataModel.ExperimentalConfidencePercent = 91.0f;
                dataModel.ActiveAlertTitle = "SUDDEN PRIMARY SENSOR FAULT";
                dataModel.ActiveAlertMessage =
                    $"Abrupt transducer anomaly ({pressureError:+0.00;-0.00} kPa vs Reference). Redundant sensor remains nominal.";
                dataModel.MaintenanceRecommendation =
                    "Isolate primary pressure transducer, switch monitoring to redundant channel, and schedule sensor replacement.";
                dataModel.LogAlert(DeviceHealthState.HardwareFault, dataModel.ActiveAlertTitle, dataModel.ActiveAlertMessage);
            }
            else if (persistentDrift)
            {
                dataModel.HealthState = DeviceHealthState.DriftDetected;
                float normCusum = Mathf.Clamp01(cusumScore / (cfg.cusumThresholdH * 2f));
                dataModel.ExperimentalConfidencePercent = Mathf.Lerp(74f, 92f, normCusum);
                dataModel.ActiveAlertTitle = "GRADUAL SENSOR DRIFT WARNING";
                string ttbText = float.IsInfinity(dataModel.PredictedTimeToBreachSeconds)
                    ? "Stable"
                    : dataModel.PredictedTimeToBreachSeconds <= 0.1f
                        ? "BREACHED"
                        : $"~{dataModel.PredictedTimeToBreachSeconds:0.0}s";
                dataModel.ActiveAlertMessage =
                    $"CUSUM detected persistent primary drift ({driftPercent:+0.0;-0.0}%). Est. time to limit: {ttbText}.";
                dataModel.MaintenanceRecommendation =
                    "Run software Self-Calibration verification against independent reference or schedule sensor recalibration.";
                dataModel.LogAlert(DeviceHealthState.DriftDetected, dataModel.ActiveAlertTitle,
                    $"CUSUM triggered primary drift warning ({driftPercent:+0.0;-0.0}% vs reference).");
            }
            else
            {
                dataModel.HealthState = DeviceHealthState.Healthy;
                dataModel.ExperimentalConfidencePercent = 96.0f;
                dataModel.ActiveAlertTitle = "System Healthy";
                dataModel.ActiveAlertMessage = dataModel.IsCorrectionApplied
                    ? $"Software offset correction active ({dataModel.AppliedCorrectionKpa:+0.00;-0.00} kPa). Verified against reference."
                    : "All simulated pressure transducers agree with independent reference and Digital Twin model.";
                dataModel.MaintenanceRecommendation = "No maintenance required.";
            }
        }

        private float ComputeErrorSlope()
        {
            int n = _errorHistory.Count;
            if (n < 5) return 0f;

            float[] errs = _errorHistory.ToArray();
            float[] times = _timeHistory.ToArray();

            float meanT = 0f, meanE = 0f;
            for (int i = 0; i < n; i++)
            {
                meanT += times[i];
                meanE += errs[i];
            }
            meanT /= n;
            meanE /= n;

            float num = 0f, den = 0f;
            for (int i = 0; i < n; i++)
            {
                float dt = times[i] - meanT;
                num += dt * (errs[i] - meanE);
                den += dt * dt;
            }

            return den > 0.0001f ? num / den : 0f;
        }
    }
}
