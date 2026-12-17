using UnityEngine;

namespace InfusionDigitalTwin
{
    /// <summary>
    /// Generates simulated physical readings for the primary pressure sensor, redundant pressure sensor,
    /// independent reference gauge, temperature, and humidity across all 5 demonstration scenarios.
    /// </summary>
    public class SensorSimulator : MonoBehaviour
    {
        [Header("Dependencies")]
        [SerializeField] private DigitalTwinDataModel dataModel;
        [SerializeField] private PumpController pumpController;

        [Header("Drift & Fault Simulation Tuning")]
        [Tooltip("Rate of gradual primary sensor offset increase in kPa/sec.")]
        [SerializeField] private float gradualDriftRateKpaPerSec = 0.24f;

        [Tooltip("Maximum gradual drift offset in kPa.")]
        [SerializeField] private float maxGradualDriftKpa = 3.20f;

        [Tooltip("Sudden fault offset jump in kPa.")]
        [SerializeField] private float suddenFaultOffsetKpa = 7.40f;

        [Tooltip("Simulated line back-pressure added when occlusion clamp closes (kPa).")]
        [SerializeField] private float occlusionExtraPressureKpa = 11.50f;

        [Tooltip("Artificial offset demonstrated during Self-Calibration scenario (kPa).")]
        [SerializeField] private float selfCalibrationDemoOffsetKpa = 1.85f;

        public float ScenarioElapsed { get; private set; }
        public float CurrentArtificialOffsetKpa { get; private set; }

        private float _occlusionLinePressureDelta;
        private float _noiseSeed;

        private void Awake()
        {
            if (dataModel == null) dataModel = FindAnyObjectByType<DigitalTwinDataModel>();
            if (pumpController == null) pumpController = FindAnyObjectByType<PumpController>();
            _noiseSeed = Random.Range(10f, 100f);
        }

        public void Initialize(DigitalTwinDataModel model, PumpController pump)
        {
            dataModel = model;
            pumpController = pump;
            ResetSimulation();
        }

        public void ResetSimulation()
        {
            ScenarioElapsed = 0f;
            CurrentArtificialOffsetKpa = 0f;
            _occlusionLinePressureDelta = 0f;
        }

        public void OnScenarioChanged(ScenarioType scenario)
        {
            ScenarioElapsed = 0f;
            if (scenario == ScenarioType.NormalOperation)
            {
                CurrentArtificialOffsetKpa = 0f;
            }
            else if (scenario == ScenarioType.SelfCalibration)
            {
                // Apply a known artificial offset only if there isn't already a larger fault/drift offset
                if (Mathf.Abs(CurrentArtificialOffsetKpa) < 0.5f)
                {
                    CurrentArtificialOffsetKpa = selfCalibrationDemoOffsetKpa;
                }
            }
        }

        /// <summary>
        /// Steps the simulated physical sensors and writes raw simulated telemetry into the shared model.
        /// </summary>
        public void StepSimulation(float deltaTime, float occlusionRatio)
        {
            if (dataModel == null || pumpController == null) return;

            ScenarioElapsed += deltaTime;
            float twinExpected = pumpController.ComputeExpectedTwinPressure(deltaTime, occlusionRatio);
            dataModel.TwinExpectedPressure = twinExpected;

            // Smooth deterministic-ish micro noise using PerlinNoise + subtle jitter
            float t = Time.time + _noiseSeed;
            float refNoise = (Mathf.PerlinNoise(t * 2.1f, 0.3f) - 0.5f) * 0.10f;
            float redNoise = (Mathf.PerlinNoise(t * 2.7f, 1.7f) - 0.5f) * 0.12f;
            float priNoise = (Mathf.PerlinNoise(t * 3.1f, 3.9f) - 0.5f) * 0.14f;

            // Simple test-rig occlusion pressure model:
            // When clamp closes, simulated line back-pressure rises smoothly across ALL transducers;
            // when clamp opens, trapped line pressure vents rapidly back to baseline.
            float targetOcclusionDelta = occlusionRatio > 0.25f ? occlusionExtraPressureKpa * occlusionRatio : 0f;
            float moveRate = targetOcclusionDelta >= _occlusionLinePressureDelta
                ? occlusionExtraPressureKpa * 0.45f * deltaTime
                : occlusionExtraPressureKpa * 2.50f * deltaTime;
            _occlusionLinePressureDelta = Mathf.MoveTowards(
                _occlusionLinePressureDelta,
                targetOcclusionDelta,
                moveRate);

            float trueLinePressure = twinExpected + _occlusionLinePressureDelta;

            // Scenario-specific primary sensor offset behavior
            switch (dataModel.CurrentScenario)
            {
                case ScenarioType.NormalOperation:
                    CurrentArtificialOffsetKpa = Mathf.MoveTowards(CurrentArtificialOffsetKpa, 0f, deltaTime * 4f);
                    break;

                case ScenarioType.GradualSensorDrift:
                    CurrentArtificialOffsetKpa = Mathf.Min(
                        maxGradualDriftKpa,
                        CurrentArtificialOffsetKpa + gradualDriftRateKpaPerSec * deltaTime);
                    break;

                case ScenarioType.SuddenSensorFault:
                    // Sudden abnormal step + erratic transducer jitter
                    float faultFlutter = Mathf.Sin(ScenarioElapsed * 11f) * 0.65f;
                    CurrentArtificialOffsetKpa = suddenFaultOffsetKpa + faultFlutter;
                    break;

                case ScenarioType.TubingOcclusion:
                    // Sensors remain accurate; actual line pressure rises due to downstream clamp
                    CurrentArtificialOffsetKpa = Mathf.MoveTowards(CurrentArtificialOffsetKpa, 0f, deltaTime * 3f);
                    break;

                case ScenarioType.SelfCalibration:
                    // Hold the known artificial offset steady while CalibrationManager estimates & corrects it
                    break;
            }

            dataModel.ReferencePressure = trueLinePressure + refNoise;
            dataModel.RedundantPressure = trueLinePressure + redNoise;
            dataModel.PrimaryPressureRaw = trueLinePressure + CurrentArtificialOffsetKpa + priNoise;

            // Simulated environmental telemetry
            float baseTemp = dataModel.Config.nominalTemperatureC;
            float baseHumidity = dataModel.Config.nominalHumidityPercent;
            dataModel.TemperatureC = baseTemp + (Mathf.PerlinNoise(t * 0.15f, 5.2f) - 0.5f) * 0.6f;
            dataModel.HumidityPercent = baseHumidity + (Mathf.PerlinNoise(t * 0.12f, 8.4f) - 0.5f) * 1.6f;
        }
    }
}
