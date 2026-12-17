using System.Collections.Generic;
using UnityEngine;

namespace InfusionDigitalTwin
{
    /// <summary>
    /// Manages simulated software self-calibration of the primary pressure measurement pipeline.
    /// Demonstrates offset estimation, verification against the independent reference gauge,
    /// and acceptance/rejection without ever modifying any pump delivery-rate controller.
    /// </summary>
    public class CalibrationManager : MonoBehaviour
    {
        [Header("Shared Data Model")]
        [SerializeField] private DigitalTwinDataModel dataModel;

        [Header("Self-Calibration Timing")]
        [Tooltip("Duration to display original sensor error before applying software correction (seconds).")]
        [SerializeField] private float estimationDurationSeconds = 1.5f;

        private bool _isCalibrationRunning;
        private float _calibrationTimer;
        private readonly List<float> _errorSamples = new List<float>(32);
        private float _maxAbsSampleDiff;
        private float _lastErrorSample;
        private bool _hasLastSample;

        private void Awake()
        {
            if (dataModel == null) dataModel = FindAnyObjectByType<DigitalTwinDataModel>();
        }

        public void Initialize(DigitalTwinDataModel model)
        {
            dataModel = model;
            ResetCalibration();
        }

        public void ResetCalibration()
        {
            _isCalibrationRunning = false;
            _calibrationTimer = 0f;
            _errorSamples.Clear();
            _maxAbsSampleDiff = 0f;
            _hasLastSample = false;

            if (dataModel != null)
            {
                dataModel.CalibrationState = CalibrationStatus.Normal;
                dataModel.OriginalOffsetErrorKpa = 0f;
                dataModel.ProposedCorrectionKpa = 0f;
                dataModel.AppliedCorrectionKpa = 0f;
                dataModel.IsCorrectionApplied = false;
                dataModel.CalibrationNote = "Nominal - No software offset correction active.";
            }
        }

        /// <summary>
        /// Starts the self-calibration sequence on the simulated measurement pipeline.
        /// </summary>
        public void StartSelfCalibration()
        {
            if (dataModel == null) return;

            _isCalibrationRunning = true;
            _calibrationTimer = 0f;
            _errorSamples.Clear();
            _maxAbsSampleDiff = 0f;
            _hasLastSample = false;

            // Clear prior correction so original uncalibrated error is clearly visible first
            dataModel.IsCorrectionApplied = false;
            dataModel.AppliedCorrectionKpa = 0f;
            dataModel.CalibrationState = CalibrationStatus.Calibrating;

            float initialError = dataModel.PrimaryPressureFiltered - dataModel.ReferencePressure;
            dataModel.OriginalOffsetErrorKpa = initialError;
            dataModel.ProposedCorrectionKpa = -initialError;
            dataModel.CalibrationNote =
                $"Measuring uncalibrated error ({initialError:+0.00;-0.00} kPa vs Reference). Computing software trim...";

            dataModel.LogAlert(
                DeviceHealthState.DriftDetected,
                "SELF-CALIBRATION STARTED",
                $"Original simulated error: {initialError:+0.00;-0.00} kPa. Evaluating software correction against reference.");
        }

        /// <summary>
        /// Advances active self-calibration sampling and verifies the proposed correction against reference.
        /// </summary>
        public void StepCalibration(float deltaTime)
        {
            if (!_isCalibrationRunning || dataModel == null) return;

            _calibrationTimer += deltaTime;
            float currentError = dataModel.PrimaryPressureFiltered - dataModel.ReferencePressure;

            // Allow moving-average filter to settle during the first 45% of the window before collecting offset samples
            if (_calibrationTimer >= estimationDurationSeconds * 0.45f)
            {
                _errorSamples.Add(currentError);

                if (_hasLastSample)
                {
                    float diff = Mathf.Abs(currentError - _lastErrorSample);
                    if (diff > _maxAbsSampleDiff) _maxAbsSampleDiff = diff;
                }
                _lastErrorSample = currentError;
                _hasLastSample = true;
            }

            float previewMean = _errorSamples.Count > 0 ? ComputeMean(_errorSamples) : currentError;
            dataModel.OriginalOffsetErrorKpa = previewMean;
            dataModel.ProposedCorrectionKpa = -previewMean;
            dataModel.CalibrationNote =
                $"Original Error: {previewMean:+0.00;-0.00} kPa | Proposed Software Trim: {dataModel.ProposedCorrectionKpa:+0.00;-0.00} kPa";

            if (_calibrationTimer >= estimationDurationSeconds)
            {
                EvaluateAndApplyCalibration();
            }
        }

        private void EvaluateAndApplyCalibration()
        {
            _isCalibrationRunning = false;
            DigitalTwinConfig cfg = dataModel.Config;

            float meanError = ComputeMean(_errorSamples);
            float proposedCorrection = -meanError;
            dataModel.OriginalOffsetErrorKpa = meanError;
            dataModel.ProposedCorrectionKpa = proposedCorrection;

            float redundantVsRef = Mathf.Abs(dataModel.RedundantPressure - dataModel.ReferencePressure);
            float candidateCorrected = dataModel.PrimaryPressureFiltered + proposedCorrection;
            float verifiedResidual = Mathf.Abs(candidateCorrected - dataModel.ReferencePressure);

            bool withinSafeTrimRange = Mathf.Abs(meanError) <= cfg.maxSoftwareCalibrationOffsetKpa;
            bool signalStable = _maxAbsSampleDiff < 1.25f;
            bool referenceAgreedByRedundant = redundantVsRef <= 0.65f;
            bool passesReferenceVerification = verifiedResidual <= cfg.calibrationVerifyToleranceKpa;

            if (withinSafeTrimRange && signalStable && referenceAgreedByRedundant && passesReferenceVerification)
            {
                // Apply to measurement pipeline ONLY (never modifies pump delivery rate)
                dataModel.AppliedCorrectionKpa = proposedCorrection;
                dataModel.IsCorrectionApplied = true;
                dataModel.PrimaryPressureCorrected = candidateCorrected;
                dataModel.PressureErrorKpa = candidateCorrected - dataModel.ReferencePressure;
                dataModel.TwinResidualKpa = candidateCorrected - dataModel.TwinExpectedPressure;
                dataModel.DriftPercent = (dataModel.PressureErrorKpa / Mathf.Max(0.01f, dataModel.ReferencePressure)) * 100f;
                dataModel.HealthState = DeviceHealthState.Healthy;
                dataModel.CalibrationState = CalibrationStatus.CalibrationVerified;
                dataModel.CalibrationNote =
                    $"CALIBRATION VERIFIED (Simulated): Applied {proposedCorrection:+0.00;-0.00} kPa to measurement pipeline. Residual vs Ref: {verifiedResidual:0.00} kPa.";

                dataModel.LogAlert(
                    DeviceHealthState.Healthy,
                    "CALIBRATION VERIFIED",
                    $"Simulated offset ({meanError:+0.00;-0.00} kPa) corrected in measurement pipeline; verified residual {verifiedResidual:0.00} kPa vs reference.");
            }
            else
            {
                dataModel.AppliedCorrectionKpa = 0f;
                dataModel.IsCorrectionApplied = false;
                dataModel.CalibrationState = CalibrationStatus.CalibrationRejected;

                string reason = !withinSafeTrimRange
                    ? $"offset |{meanError:0.00}| kPa exceeds safe software trim limit ({cfg.maxSoftwareCalibrationOffsetKpa:0.00} kPa)"
                    : !signalStable
                        ? "unstable/erratic sensor readings indicate hardware fault"
                        : !referenceAgreedByRedundant
                            ? "redundant channel disagrees with reference (possible occlusion or multi-fault)"
                            : $"residual {verifiedResidual:0.00} kPa exceeded verification tolerance";

                dataModel.CalibrationNote =
                    $"CALIBRATION REJECTED (Simulated): Correction withheld because {reason}. Hardware inspection required.";

                dataModel.LogAlert(
                    DeviceHealthState.HardwareFault,
                    "CALIBRATION REJECTED",
                    $"Software correction rejected: {reason}.");
            }
        }

        private static float ComputeMean(List<float> values)
        {
            if (values == null || values.Count == 0) return 0f;
            float sum = 0f;
            for (int i = 0; i < values.Count; i++) sum += values[i];
            return sum / values.Count;
        }
    }
}
