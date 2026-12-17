using System.Collections.Generic;
using TMPro;
using UnityEngine;

namespace InfusionDigitalTwin
{
    /// <summary>
    /// Synchronizes all 3D physical pump animations and virtual Digital Twin visual elements
    /// with the centralized DigitalTwinDataModel:
    /// - Syringe plunger stroke
    /// - Fluid flow markers moving through transparent tubing
    /// - Reference pressure gauge needle rotation
    /// - Primary & redundant sensor node health colors
    /// - Front pump LCD display text & Twin hologram indicators
    /// </summary>
    public class PumpAnimator : MonoBehaviour
    {
        [Header("Shared Data Model")]
        [SerializeField] private DigitalTwinDataModel dataModel;

        [Header("Syringe & Pump Drive")]
        [SerializeField] private Transform syringePlunger;
        [SerializeField] private float plungerStartLocalX = -0.34f;
        [SerializeField] private float plungerEndLocalX = -0.02f;

        [Header("Reference Pressure Gauge Needle")]
        [SerializeField] private Transform gaugeNeedlePivot;
        [SerializeField] private float gaugeMinPressureKpa = 0f;
        [SerializeField] private float gaugeMaxPressureKpa = 30f;
        [SerializeField] private float needleMinAngleDeg = 125f;
        [SerializeField] private float needleMaxAngleDeg = -125f;

        [Header("Health Indicator Renderers")]
        [SerializeField] private Renderer primarySensorNode;
        [SerializeField] private Renderer redundantSensorNode;
        [SerializeField] private Renderer pumpStatusLed;
        [SerializeField] private Renderer digitalTwinAuraRenderer;

        [Header("Front Pump Screen & Twin Label")]
        [SerializeField] private TextMeshPro frontDisplayText;
        [SerializeField] private TextMeshPro twinHoloText;
        [SerializeField] private TextMeshPro patientEndLabelText;

        [Header("Fluid Flow Markers Along Tubing")]
        [SerializeField] private List<Transform> fluidFlowMarkers = new List<Transform>();
        [SerializeField] private List<Transform> tubingWaypoints = new List<Transform>();

        private float _needleCurrentAngle = 25f;
        private float _flowOffset;
        private MaterialPropertyBlock _propBlock;

        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        private static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");

        // Status palette matching Dashboard UI
        private static readonly Color ColorHealthy = new Color(0.13f, 0.77f, 0.37f, 1f);   // Green
        private static readonly Color ColorDrift = new Color(0.96f, 0.62f, 0.04f, 1f);     // Amber
        private static readonly Color ColorFault = new Color(0.94f, 0.27f, 0.27f, 1f);     // Red
        private static readonly Color ColorOcclusion = new Color(0.66f, 0.33f, 0.97f, 1f); // Purple
        private static readonly Color ColorTwinCyan = new Color(0.06f, 0.78f, 0.95f, 0.35f);

        private void Awake()
        {
            if (dataModel == null) dataModel = FindAnyObjectByType<DigitalTwinDataModel>();
            _propBlock = new MaterialPropertyBlock();
        }

        private void Update()
        {
            if (dataModel == null) return;

            AnimateSyringePlunger();
            AnimatePressureGaugeNeedle();
            AnimateFluidFlow();
            UpdateIndicatorColors();
            UpdateWorldDisplays();
        }

        private void AnimateSyringePlunger()
        {
            if (syringePlunger == null) return;

            Vector3 pos = syringePlunger.localPosition;
            pos.x = Mathf.Lerp(plungerStartLocalX, plungerEndLocalX, dataModel.SyringeProgress);
            syringePlunger.localPosition = pos;
        }

        private void AnimatePressureGaugeNeedle()
        {
            if (gaugeNeedlePivot == null) return;

            float norm = Mathf.InverseLerp(gaugeMinPressureKpa, gaugeMaxPressureKpa, dataModel.ReferencePressure);
            float targetAngle = Mathf.Lerp(needleMinAngleDeg, needleMaxAngleDeg, norm);
            _needleCurrentAngle = Mathf.Lerp(_needleCurrentAngle, targetAngle, Time.deltaTime * 9f);
            gaugeNeedlePivot.localRotation = Quaternion.Euler(0f, 0f, _needleCurrentAngle);
        }

        private void AnimateFluidFlow()
        {
            if (fluidFlowMarkers == null || fluidFlowMarkers.Count == 0 ||
                tubingWaypoints == null || tubingWaypoints.Count < 2)
            {
                return;
            }

            float flowSpeed = (1f - 0.92f * Mathf.Clamp01(dataModel.OcclusionRatio)) * 0.28f;
            _flowOffset = Mathf.Repeat(_flowOffset + Time.deltaTime * flowSpeed, 1f);

            int count = fluidFlowMarkers.Count;
            for (int i = 0; i < count; i++)
            {
                Transform marker = fluidFlowMarkers[i];
                if (marker == null) continue;

                float t = Mathf.Repeat(_flowOffset + (float)i / count, 1f);
                marker.position = SamplePolyline(t);
            }
        }

        private Vector3 SamplePolyline(float t)
        {
            int segCount = tubingWaypoints.Count - 1;
            if (segCount <= 0) return tubingWaypoints[0].position;

            float scaled = Mathf.Clamp01(t) * segCount;
            int idx = Mathf.Min(Mathf.FloorToInt(scaled), segCount - 1);
            float localT = scaled - idx;

            Vector3 a = tubingWaypoints[idx].position;
            Vector3 b = tubingWaypoints[idx + 1].position;
            return Vector3.Lerp(a, b, localT);
        }

        private void UpdateIndicatorColors()
        {
            Color healthColor = GetStateColor(dataModel.HealthState);

            // Primary sensor node shows active health state (pulse slightly on fault/drift)
            float pulse = dataModel.HealthState == DeviceHealthState.Healthy
                ? 1.2f
                : 1.0f + 0.65f * Mathf.Abs(Mathf.Sin(Time.time * 4.5f));

            SetRendererGlow(primarySensorNode, healthColor, pulse);

            // Redundant sensor node stays healthy unless whole-line occlusion occurs
            Color redundantColor = dataModel.HealthState == DeviceHealthState.Occlusion
                ? ColorOcclusion
                : ColorHealthy;
            SetRendererGlow(redundantSensorNode, redundantColor, 1.2f);

            SetRendererGlow(pumpStatusLed, healthColor, pulse);

            if (digitalTwinAuraRenderer != null)
            {
                Color aura = Color.Lerp(ColorTwinCyan, healthColor,
                    dataModel.HealthState == DeviceHealthState.Healthy ? 0.15f : 0.45f);
                aura.a = 0.28f;
                SetRendererGlow(digitalTwinAuraRenderer, aura, 0.8f);
            }
        }

        private void UpdateWorldDisplays()
        {
            if (frontDisplayText != null)
            {
                string statusWord = DigitalTwinDataModel.FormatHealthName(dataModel.HealthState);
                frontDisplayText.text =
                    $"INFUSION PUMP [SIM]\n" +
                    $"FLOW: {dataModel.FlowRateMlPerHr:0.0} mL/h\n" +
                    $"PRI:  {dataModel.ActivePrimaryPressure:0.00} kPa\n" +
                    $"REF:  {dataModel.ReferencePressure:0.00} kPa\n" +
                    $"STAT: {statusWord}";
                frontDisplayText.color = GetStateColor(dataModel.HealthState);
            }

            if (twinHoloText != null)
            {
                twinHoloText.text =
                    $"DIGITAL TWIN MODEL\n" +
                    $"Expected: {dataModel.TwinExpectedPressure:0.00} kPa\n" +
                    $"Actual:   {dataModel.ActivePrimaryPressure:0.00} kPa\n" +
                    $"Error:    {dataModel.PressureErrorKpa:+0.00;-0.00} kPa\n" +
                    $"Drift:    {dataModel.DriftPercent:+0.0;-0.0}%";
            }

            if (patientEndLabelText != null)
            {
                patientEndLabelText.text = dataModel.OcclusionRatio > 0.35f
                    ? "PATIENT-END (OCCLUDED)"
                    : "PATIENT-END (SIM FLOW)";
            }
        }

        private void SetRendererGlow(Renderer rend, Color color, float emissionScale)
        {
            if (rend == null) return;
            if (_propBlock == null) _propBlock = new MaterialPropertyBlock();

            rend.GetPropertyBlock(_propBlock);
            _propBlock.SetColor(BaseColorId, color);
            _propBlock.SetColor(EmissionColorId, color * emissionScale);
            rend.SetPropertyBlock(_propBlock);
        }

        public static Color GetStateColor(DeviceHealthState state)
        {
            switch (state)
            {
                case DeviceHealthState.Healthy: return ColorHealthy;
                case DeviceHealthState.DriftDetected: return ColorDrift;
                case DeviceHealthState.HardwareFault: return ColorFault;
                case DeviceHealthState.Occlusion: return ColorOcclusion;
                default: return ColorHealthy;
            }
        }
    }
}
