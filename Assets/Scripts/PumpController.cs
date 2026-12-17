using UnityEngine;

namespace InfusionDigitalTwin
{
    /// <summary>
    /// Mathematical model of the laboratory infusion pump test-rig.
    /// Computes the Digital Twin's expected nominal line pressure and simulated flow rate.
    /// SAFETY NOTE: This is a laboratory simulation only and never controls real medication delivery.
    /// </summary>
    public class PumpController : MonoBehaviour
    {
        [Header("Shared Data Model")]
        [SerializeField] private DigitalTwinDataModel dataModel;

        [Header("Pump Mechanical Parameters (Simulated)")]
        [SerializeField] private float strokeFrequencyHz = 0.65f;
        [SerializeField] private float strokePulseAmplitudeKpa = 0.08f;
        [SerializeField] private float fluidResistanceFactor = 0.48f; // kPa per (mL/h)

        public float TargetFlowRateMlPerHr { get; private set; } = 25.0f;
        public bool IsPumpRunning { get; private set; } = true;

        private float _elapsedTime;

        private void Awake()
        {
            if (dataModel == null)
            {
                dataModel = FindAnyObjectByType<DigitalTwinDataModel>();
            }
        }

        public void Initialize(DigitalTwinDataModel model)
        {
            dataModel = model;
            ResetPump();
        }

        public void ResetPump()
        {
            if (dataModel != null)
            {
                TargetFlowRateMlPerHr = dataModel.Config.nominalFlowRateMlPerHr;
            }
            IsPumpRunning = true;
            _elapsedTime = 0f;
        }

        /// <summary>
        /// Advances the mathematical Digital Twin pump model for the given delta time.
        /// Note: Software sensor calibration never modifies TargetFlowRateMlPerHr.
        /// </summary>
        public float ComputeExpectedTwinPressure(float deltaTime, float occlusionRatio)
        {
            _elapsedTime += deltaTime;

            float basePressure = dataModel != null
                ? dataModel.Config.nominalPressureKpa
                : TargetFlowRateMlPerHr * fluidResistanceFactor;

            // Gentle periodic micro-pulsation from the syringe/peristaltic mechanism
            float pulse = IsPumpRunning
                ? Mathf.Sin(_elapsedTime * Mathf.PI * 2f * strokeFrequencyHz) * strokePulseAmplitudeKpa
                : 0f;

            // Effective simulated flow drops when the occlusion clamp closes
            float effectiveFlow = TargetFlowRateMlPerHr * (1f - 0.92f * Mathf.Clamp01(occlusionRatio));

            if (dataModel != null)
            {
                dataModel.FlowRateMlPerHr = effectiveFlow;
                // Advance syringe plunger cycle proportionally to effective flow
                dataModel.SyringeProgress = Mathf.Repeat(
                    dataModel.SyringeProgress + deltaTime * (effectiveFlow / 25.0f) * 0.04f,
                    1.0f);
            }

            // Expected healthy open-line pressure remains near nominal (12.0 kPa)
            return basePressure + pulse;
        }
    }
}
