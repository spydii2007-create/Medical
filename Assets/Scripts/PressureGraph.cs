using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace InfusionDigitalTwin
{
    /// <summary>
    /// High-performance uGUI MaskableGraphic for rendering live scrolling multi-channel
    /// pressure traces and drift trend curves without external charting packages.
    /// </summary>
    [RequireComponent(typeof(CanvasRenderer))]
    public class PressureGraph : MaskableGraphic
    {
        public enum GraphMode
        {
            PressureComparison = 0,
            DriftTrend = 1
        }

        [Header("Graph Configuration")]
        [SerializeField] private GraphMode mode = GraphMode.PressureComparison;
        [SerializeField] private int maxSamples = 90;
        [SerializeField] private float minValue = 0f;
        [SerializeField] private float maxValue = 28f;
        [SerializeField] private float lineThickness = 2.6f;

        [Header("Colors")]
        [SerializeField] private Color gridColor = new Color(1f, 1f, 1f, 0.08f);
        [SerializeField] private Color zeroOrThresholdColor = new Color(0.96f, 0.62f, 0.04f, 0.45f);
        [SerializeField] private Color primaryColor = new Color(0.98f, 0.75f, 0.14f, 1f);    // Gold/Amber
        [SerializeField] private Color redundantColor = new Color(0.38f, 0.65f, 0.98f, 1f);  // Blue
        [SerializeField] private Color referenceColor = new Color(0.13f, 0.85f, 0.45f, 1f);  // Green
        [SerializeField] private Color twinColor = new Color(0.93f, 0.96f, 1f, 0.85f);       // White
        [SerializeField] private Color correctedColor = new Color(0.02f, 0.90f, 0.85f, 1f);  // Bright Cyan

        private readonly List<float> _primarySeries = new List<float>(128);
        private readonly List<float> _redundantSeries = new List<float>(128);
        private readonly List<float> _referenceSeries = new List<float>(128);
        private readonly List<float> _twinSeries = new List<float>(128);
        private readonly List<float> _correctedSeries = new List<float>(128);
        private readonly List<bool> _correctedActiveSeries = new List<bool>(128);
        private readonly List<float> _driftSeries = new List<float>(128);

        private float _driftTolerancePercent = 12.5f;

        public void Configure(GraphMode graphMode, float yMin, float yMax, float driftTolerancePct = 12.5f)
        {
            mode = graphMode;
            minValue = yMin;
            maxValue = yMax;
            _driftTolerancePercent = driftTolerancePct;
            SetVerticesDirty();
        }

        public void PushSample(DigitalTwinDataModel model)
        {
            if (model == null) return;

            if (model.Config != null && model.Config.nominalPressureKpa > 0.01f)
            {
                _driftTolerancePercent = (model.Config.toleranceLimitKpa / model.Config.nominalPressureKpa) * 100f;
            }

            AppendCapped(_primarySeries, model.PrimaryPressureFiltered);
            AppendCapped(_redundantSeries, model.RedundantPressure);
            AppendCapped(_referenceSeries, model.ReferencePressure);
            AppendCapped(_twinSeries, model.TwinExpectedPressure);
            AppendCapped(_correctedSeries, model.PrimaryPressureCorrected);
            AppendCapped(_correctedActiveSeries, model.IsCorrectionApplied);
            AppendCapped(_driftSeries, model.DriftPercent);

            SetVerticesDirty();
        }

        public void ClearSeries()
        {
            _primarySeries.Clear();
            _redundantSeries.Clear();
            _referenceSeries.Clear();
            _twinSeries.Clear();
            _correctedSeries.Clear();
            _correctedActiveSeries.Clear();
            _driftSeries.Clear();
            SetVerticesDirty();
        }

        private void AppendCapped<T>(List<T> list, T value)
        {
            list.Add(value);
            while (list.Count > maxSamples)
            {
                list.RemoveAt(0);
            }
        }

        protected override void OnPopulateMesh(VertexHelper vh)
        {
            vh.Clear();

            Rect rect = GetPixelAdjustedRect();
            if (rect.width <= 4f || rect.height <= 4f) return;

            DrawGrid(vh, rect);

            if (mode == GraphMode.PressureComparison)
            {
                DrawSeries(vh, rect, _twinSeries, twinColor, lineThickness * 0.85f);
                DrawSeries(vh, rect, _referenceSeries, referenceColor, lineThickness);
                DrawSeries(vh, rect, _redundantSeries, redundantColor, lineThickness * 0.9f);
                DrawSeries(vh, rect, _primarySeries, primaryColor, lineThickness * 1.15f);
                DrawConditionalSeries(vh, rect, _correctedSeries, _correctedActiveSeries, correctedColor, lineThickness * 1.15f);
            }
            else
            {
                DrawHorizontalMarker(vh, rect, 0f, new Color(1f, 1f, 1f, 0.25f), 1.4f);
                DrawHorizontalMarker(vh, rect, _driftTolerancePercent, zeroOrThresholdColor, 1.4f);
                DrawHorizontalMarker(vh, rect, -_driftTolerancePercent, zeroOrThresholdColor, 1.4f);
                DrawSeries(vh, rect, _driftSeries, primaryColor, lineThickness * 1.15f);
            }
        }

        private void DrawGrid(VertexHelper vh, Rect rect)
        {
            const int horizontalLines = 4;
            const int verticalLines = 6;

            for (int i = 0; i <= horizontalLines; i++)
            {
                float t = (float)i / horizontalLines;
                float y = Mathf.Lerp(rect.yMin, rect.yMax, t);
                AddLineSegment(vh, new Vector2(rect.xMin, y), new Vector2(rect.xMax, y), gridColor, 1f);
            }

            for (int i = 0; i <= verticalLines; i++)
            {
                float t = (float)i / verticalLines;
                float x = Mathf.Lerp(rect.xMin, rect.xMax, t);
                AddLineSegment(vh, new Vector2(x, rect.yMin), new Vector2(x, rect.yMax), gridColor, 1f);
            }
        }

        private void DrawHorizontalMarker(VertexHelper vh, Rect rect, float value, Color col, float thickness)
        {
            float norm = Mathf.InverseLerp(minValue, maxValue, value);
            float y = Mathf.Lerp(rect.yMin, rect.yMax, norm);
            AddLineSegment(vh, new Vector2(rect.xMin, y), new Vector2(rect.xMax, y), col, thickness);
        }

        private void DrawSeries(VertexHelper vh, Rect rect, List<float> values, Color col, float thickness)
        {
            int count = values.Count;
            if (count < 2) return;

            float xStep = rect.width / Mathf.Max(1, maxSamples - 1);
            int startOffset = maxSamples - count;

            for (int i = 0; i < count - 1; i++)
            {
                Vector2 p0 = ValueToPoint(rect, startOffset + i, xStep, values[i]);
                Vector2 p1 = ValueToPoint(rect, startOffset + i + 1, xStep, values[i + 1]);
                AddLineSegment(vh, p0, p1, col, thickness);
            }
        }

        private void DrawConditionalSeries(VertexHelper vh, Rect rect, List<float> values, List<bool> activeFlags, Color col, float thickness)
        {
            int count = Mathf.Min(values.Count, activeFlags.Count);
            if (count < 2) return;

            float xStep = rect.width / Mathf.Max(1, maxSamples - 1);
            int startOffset = maxSamples - count;

            for (int i = 0; i < count - 1; i++)
            {
                if (!activeFlags[i] || !activeFlags[i + 1]) continue;
                Vector2 p0 = ValueToPoint(rect, startOffset + i, xStep, values[i]);
                Vector2 p1 = ValueToPoint(rect, startOffset + i + 1, xStep, values[i + 1]);
                AddLineSegment(vh, p0, p1, col, thickness);
            }
        }

        private Vector2 ValueToPoint(Rect rect, int xIndex, float xStep, float value)
        {
            float x = rect.xMin + xIndex * xStep;
            float norm = Mathf.InverseLerp(minValue, maxValue, value);
            float y = Mathf.Lerp(rect.yMin + 2f, rect.yMax - 2f, norm);
            return new Vector2(x, y);
        }

        private static void AddLineSegment(VertexHelper vh, Vector2 start, Vector2 end, Color col, float thickness)
        {
            Vector2 dir = end - start;
            float len = dir.magnitude;
            if (len < 0.001f) return;

            Vector2 normal = new Vector2(-dir.y, dir.x) / len * (thickness * 0.5f);

            int baseIdx = vh.currentVertCount;
            UIVertex vert = UIVertex.simpleVert;
            vert.color = col;

            vert.position = start - normal; vh.AddVert(vert);
            vert.position = start + normal; vh.AddVert(vert);
            vert.position = end + normal; vh.AddVert(vert);
            vert.position = end - normal; vh.AddVert(vert);

            vh.AddTriangle(baseIdx, baseIdx + 1, baseIdx + 2);
            vh.AddTriangle(baseIdx + 2, baseIdx + 3, baseIdx);
        }
    }
}
