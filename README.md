# AI-Powered Self-Calibrating Infusion Pump – 3D Digital Twin

**TECHgium Project:** *Self-Calibrating and Healing Medical Devices Using AI and Digital Twins*  
**Platform:** Unity 6 (`6000.5.7f1`) with Universal Render Pipeline (URP) & TextMeshPro (`com.unity.ugui`)

> **LABORATORY DEMONSTRATION DISCLAIMER:**  
> This software is a laboratory prototype and simulation environment only. It is **not** a patient-connected medical device. All simulated pressure readings, drift trajectories, occlusion responses, and software calibration offsets are labelled as simulated and **never** control real medication delivery or an actual pump delivery-rate controller.

---

## 1. How to Open and Run the Prototype

1. Open **Unity Hub** and open the project folder `c:\Medical` using **Unity 6 (`6000.5.7f1`)**.
2. In the Unity **Project** window, open `Assets/Scenes/MainDashboard.unity`.
3. Press the **Play** button in the Unity Editor toolbar.
4. Observe the 3D Infusion Pump + Digital Twin projection on the left side of the viewport and the live monitoring dashboard on the right.
5. Use the bottom control bar buttons to demonstrate each workflow:
   - **1. NORMAL OPERATION**
   - **2. GRADUAL DRIFT**
   - **3. SUDDEN FAULT**
   - **4. TUBING OCCLUSION**
   - **5. SELF-CALIBRATION**
   - **RESET**
   - **MODE: SIMULATION / RASPBERRY PI**

*(Optional)* If you ever want to regenerate the scene, URP materials, or prefabs from code, use the Unity top menu:  
`Digital Twin -> Build Complete Prototype` or `Digital Twin -> Verify Scenarios (Batchmode)`.

---

## 2. Implemented Features

### 3D Infusion Pump & Digital Twin Visualization (`InfusionPump3D.prefab`)
- **Rectangular Infusion Pump Body:** White medical housing, light grey bezel/trim, dark blue base plinth, and status LED.
- **Front Digital Display:** Recessed dark LCD bezel with live World-Space TextMeshPro telemetry (`FLOW`, `PRI`, `REF`, `STAT`).
- **Power & Control Buttons:** Power, Start/Pause, Up, Down, and Bolus 3D tactile controls.
- **Syringe / Pumping Mechanism:** Translucent syringe barrel with animated metallic plunger & drive head.
- **Transparent Fluid Tubing & Flow Visualization:** Routed translucent tubing with animated cyan fluid markers and a labelled **Patient-End Tubing Marker**.
- **Primary & Redundant Pressure Sensors:** Inline sensor housings with glowing health domes (Green = Healthy, Amber = Drift, Red = Fault, Purple = Occlusion).
- **Reference Pressure Gauge:** Dial gauge with tick marks and animated needle driven by the independent reference reading.
- **Occlusion Clamp / Valve:** Dual-jaw mechanical clamp (`ValveController.cs`) that closes smoothly during Tubing Occlusion.
- **3D Digital Twin Virtual Overlay:** Translucent cyan holographic frame above the pump showing live Twin Expected vs. Actual pressure, error, and drift percentage.

### Synchronized Dashboard UI & Live Graphs (`DashboardManager.cs`, `PressureGraph.cs`)
- **Centralized Shared Data Model (`DigitalTwinDataModel.cs`):** All 3D visuals, Twin calculations, graphs, and UI readouts subscribe to one real-time shared state.
- **Telemetry Readouts:** Device name, Primary/Redundant/Reference/Twin Expected pressures (kPa), Pressure Error, Drift %, Temperature (°C), Humidity (%), Sensor Health, Calibration Status, Predicted Time to Tolerance Breach, and Experimental Confidence Indicator (explicitly labelled experimental rule-based).
- **Twin Comparison Panel:** Side-by-side comparison of Actual vs. Reference vs. Twin Expected, CUSUM score, residual bar, and software calibration details.
- **Live Scrolling Graphs:**
  - **Pressure Comparison Graph (`0–28 kPa`):** Primary, Redundant, Reference, Twin Expected, and Corrected readings.
  - **Drift Trend Graph (`-25% to +75%`):** Live drift percentage with `±12.5%` tolerance limit markers.
- **Alert Banner & Timestamped History:** Color-coded alerts (`[HH:mm:ss]`) and maintenance recommendations.

### AI & Digital Twin Diagnostic Logic (`DriftDetection.cs`, `CalibrationManager.cs`)
- **Moving-Average Filtering:** Smooths high-frequency sensor noise before evaluation.
- **CUSUM Cumulative Drift Detection:** Detects persistent gradual primary sensor drift against the Digital Twin & reference baseline.
- **Threshold & Step-Jump Anomaly Detection:** Distinguishes sudden transducer faults from gradual drift and from downstream tubing occlusion (where all transducers rise together while the clamp closes).
- **Trend-Based Time-to-Breach Estimation:** Estimates remaining seconds until the `±1.50 kPa` tolerance limit is crossed.
- **Software Self-Calibration Verification:** Demonstrates an artificial offset, computes a proposed software trim, applies it **only** to the simulated measurement-processing pipeline, and verifies against the independent reference (`CALIBRATION VERIFIED`). Triggering Self-Calibration during an unstable hardware fault demonstrates `CALIBRATION REJECTED`.

---

## 3. Project Organization

```text
Assets/
  Data/
    DigitalTwinConfig.asset         # Shared thresholds, nominal values & CUSUM parameters
    sample_rpi_telemetry.json       # Example Raspberry Pi 4 JSON payload
  Materials/                        # URP Lit & Transparent medical/status materials
  Models/                           # Reserved for external CAD/FBX imports if added later
  Prefabs/
    InfusionPump3D.prefab           # Complete 3D pump + sensors + gauge + tubing + twin overlay
    PressureSensorNode.prefab       # Reusable inline pressure transducer node
    OcclusionClamp.prefab           # Animated mechanical occlusion clamp
  Scenes/
    MainDashboard.unity             # Primary demonstration scene (Build Index 0)
  Scripts/
    DigitalTwinDataModel.cs         # Centralized real-time state, alerts & config
    PumpController.cs               # Mathematical Digital Twin pump pressure/flow model
    SensorSimulator.cs              # Multi-channel sensor simulation & scenario waveforms
    DriftDetection.cs               # Moving average, CUSUM, fault/occlusion/drift logic
    CalibrationManager.cs           # Software offset estimation & reference verification
    ScenarioManager.cs              # 5 interactive scenarios + full Reset
    DigitalTwinController.cs        # Main Digital Twin loop & Simulation/RPi mode switching
    DataReceiver.cs                 # Non-blocking background TCP/HTTP JSON receiver
    ValveController.cs              # Occlusion clamp jaw animation & state
    PumpAnimator.cs                 # Plunger, fluid flow, gauge needle, node colors & LCD
    PressureGraph.cs                # Custom uGUI MaskableGraphic live scrolling charts
    DashboardManager.cs             # TMP dashboard UI synchronization & button bindings
    Editor/
      DigitalTwinSceneBuilder.cs    # Automated scene/prefab/UI builder & batch verification
  UI/                               # Reserved for custom UI theme/sprite assets
```

---

## 4. Raspberry Pi 4 Integration (`DataReceiver.cs`)

`DataReceiver.cs` runs a non-blocking background TCP listener on port **`5005`** (configurable in the Inspector on `DigitalTwinSystem`) and accepts either **newline-delimited JSON** over TCP or **HTTP POST** requests with a JSON body.

- Switch between **SIMULATION MODE** and **RASPBERRY PI MODE** using the `MODE` toggle button on the dashboard.
- If no valid Raspberry Pi packet is received within `3.5s`, the system automatically continues in **Simulation Mode** (`RPi Disconnected — Simulation Fallback Active`).

### Expected JSON Schema
```json
{
  "primary_pressure": 12.5,
  "redundant_pressure": 12.0,
  "reference_pressure": 12.0,
  "twin_pressure": 12.0,
  "temperature": 27.0,
  "humidity": 55.0,
  "drift_percent": 4.16,
  "status": "DRIFT"
}
```

### Quick Local Test (Python 3)
```python
import json, socket, time

sock = socket.create_connection(("127.0.0.1", 5005))
payload = {
    "primary_pressure": 12.5,
    "redundant_pressure": 12.0,
    "reference_pressure": 12.0,
    "twin_pressure": 12.0,
    "temperature": 27.0,
    "humidity": 55.0,
    "drift_percent": 4.16,
    "status": "DRIFT"
}
for _ in range(10):
    sock.sendall((json.dumps(payload) + "\n").encode("utf-8"))
    time.sleep(0.2)
sock.close()
```
