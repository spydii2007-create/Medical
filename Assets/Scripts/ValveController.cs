using UnityEngine;

namespace InfusionDigitalTwin
{
    /// <summary>
    /// Animates the physical occlusion clamp/valve jaws on the fluid tubing
    /// and updates the shared occlusion ratio used by the test-rig simulation.
    /// </summary>
    public class ValveController : MonoBehaviour
    {
        [Header("Shared Data Model")]
        [SerializeField] private DigitalTwinDataModel dataModel;

        [Header("Clamp Jaw References")]
        [SerializeField] private Transform upperJaw;
        [SerializeField] private Transform lowerJaw;
        [SerializeField] private Renderer clampStatusIndicator;

        [Header("Jaw Travel Offsets (Local Y)")]
        [SerializeField] private float openJawOffset = 0.085f;
        [SerializeField] private float closedJawOffset = 0.022f;
        [SerializeField] private float actuationSpeed = 2.6f;

        public bool IsClosedCommanded { get; private set; }
        public float CurrentClosureRatio { get; private set; } // 0 = Open, 1 = Closed

        private MaterialPropertyBlock _propBlock;
        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");
        private static readonly int EmissionColorId = Shader.PropertyToID("_EmissionColor");

        private void Awake()
        {
            if (dataModel == null) dataModel = FindAnyObjectByType<DigitalTwinDataModel>();
            _propBlock = new MaterialPropertyBlock();
        }

        public void Initialize(DigitalTwinDataModel model)
        {
            dataModel = model;
            SetClampClosed(false, immediate: true);
        }

        public void SetClampClosed(bool closed, bool immediate = false)
        {
            IsClosedCommanded = closed;
            if (immediate || !Application.isPlaying)
            {
                CurrentClosureRatio = closed ? 1f : 0f;
                ApplyJawTransform();
                UpdateIndicator();
            }
            if (dataModel != null)
            {
                dataModel.OcclusionRatio = CurrentClosureRatio;
            }
        }

        private void Update()
        {
            float target = IsClosedCommanded ? 1f : 0f;
            if (!Mathf.Approximately(CurrentClosureRatio, target))
            {
                CurrentClosureRatio = Mathf.MoveTowards(CurrentClosureRatio, target, actuationSpeed * Time.deltaTime);
                if (dataModel != null)
                {
                    dataModel.OcclusionRatio = CurrentClosureRatio;
                }
            }

            ApplyJawTransform();
            UpdateIndicator();
        }

        private void ApplyJawTransform()
        {
            float yOffset = Mathf.Lerp(openJawOffset, closedJawOffset, CurrentClosureRatio);
            if (upperJaw != null)
            {
                Vector3 pos = upperJaw.localPosition;
                pos.y = yOffset;
                upperJaw.localPosition = pos;
            }
            if (lowerJaw != null)
            {
                Vector3 pos = lowerJaw.localPosition;
                pos.y = -yOffset;
                lowerJaw.localPosition = pos;
            }
        }

        private void UpdateIndicator()
        {
            if (clampStatusIndicator == null) return;
            if (_propBlock == null) _propBlock = new MaterialPropertyBlock();

            Color col = CurrentClosureRatio > 0.35f
                ? new Color(0.66f, 0.33f, 0.97f, 1f) // Purple when clamped
                : new Color(0.13f, 0.77f, 0.37f, 1f); // Green when open

            clampStatusIndicator.GetPropertyBlock(_propBlock);
            _propBlock.SetColor(BaseColorId, col);
            _propBlock.SetColor(EmissionColorId, col * 1.4f);
            clampStatusIndicator.SetPropertyBlock(_propBlock);
        }
    }
}
