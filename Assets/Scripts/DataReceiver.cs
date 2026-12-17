using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using UnityEngine;

namespace InfusionDigitalTwin
{
    /// <summary>
    /// Serializable telemetry packet matching the Raspberry Pi 4 JSON schema.
    /// Expected JSON format:
    /// {
    ///   "primary_pressure": 12.5,
    ///   "redundant_pressure": 12.0,
    ///   "reference_pressure": 12.0,
    ///   "twin_pressure": 12.0,
    ///   "temperature": 27.0,
    ///   "humidity": 55.0,
    ///   "drift_percent": 4.16,
    ///   "status": "DRIFT"
    /// }
    /// </summary>
    [Serializable]
    public class RaspberryPiTelemetryPacket
    {
        public float primary_pressure;
        public float redundant_pressure;
        public float reference_pressure;
        public float twin_pressure;
        public float temperature;
        public float humidity;
        public float drift_percent;
        public string status;
    }

    /// <summary>
    /// Non-blocking TCP/HTTP-compatible JSON receiver for optional Raspberry Pi 4 hardware integration.
    /// Runs socket I/O on a background thread and marshals parsed packets onto the Unity main thread.
    /// Automatically falls back to Simulation Mode if the Raspberry Pi is disconnected.
    /// </summary>
    public class DataReceiver : MonoBehaviour
    {
        [Header("Raspberry Pi Network Settings")]
        [Tooltip("TCP port to listen on for incoming Raspberry Pi 4 JSON telemetry (newline-delimited or HTTP POST).")]
        [SerializeField] private int listenPort = 5005;

        [Tooltip("Seconds without a Raspberry Pi packet before automatically falling back to Simulation Mode.")]
        [SerializeField] private float disconnectTimeoutSeconds = 3.5f;

        [SerializeField] private bool startListenerOnEnable = true;

        private readonly ConcurrentQueue<string> _incomingJsonQueue = new ConcurrentQueue<string>();
        private TcpListener _tcpListener;
        private Thread _listenerThread;
        private volatile bool _keepRunning;

        private float _lastPacketRealtime = -999f;
        private RaspberryPiTelemetryPacket _latestPacket;

        public int ListenPort => listenPort;
        public bool HasRecentPacket => (Time.realtimeSinceStartup - _lastPacketRealtime) <= disconnectTimeoutSeconds;
        public string LastRawJson { get; private set; } = string.Empty;

        private void OnEnable()
        {
            if (startListenerOnEnable)
            {
                StartListener();
            }
        }

        private void OnDisable()
        {
            StopListener();
        }

        private void OnDestroy()
        {
            StopListener();
        }

        public void StartListener()
        {
            if (_keepRunning) return;

            try
            {
                _keepRunning = true;
                _tcpListener = new TcpListener(IPAddress.Any, listenPort);
                _tcpListener.Start();

                _listenerThread = new Thread(ListenLoop)
                {
                    Name = "RPiTelemetryReceiver",
                    IsBackground = true
                };
                _listenerThread.Start();
            }
            catch (Exception ex)
            {
                _keepRunning = false;
                Debug.LogWarning($"[DataReceiver] Could not bind TCP port {listenPort}: {ex.Message}. Simulation mode remains available.");
            }
        }

        public void StopListener()
        {
            _keepRunning = false;
            try
            {
                _tcpListener?.Stop();
            }
            catch
            {
                // Ignore socket shutdown exceptions
            }
            _tcpListener = null;
        }

        /// <summary>
        /// Allows injecting a JSON payload directly (useful for unit tests or local replay).
        /// </summary>
        public void InjectJsonPacket(string jsonPayload)
        {
            if (!string.IsNullOrWhiteSpace(jsonPayload))
            {
                _incomingJsonQueue.Enqueue(jsonPayload.Trim());
            }
        }

        /// <summary>
        /// Drains any queued packets on the main thread and returns true if fresh Raspberry Pi data is available.
        /// </summary>
        public bool TryGetLatestTelemetry(out RaspberryPiTelemetryPacket packet)
        {
            while (_incomingJsonQueue.TryDequeue(out string rawJson))
            {
                try
                {
                    RaspberryPiTelemetryPacket parsed = JsonUtility.FromJson<RaspberryPiTelemetryPacket>(rawJson);
                    if (parsed != null)
                    {
                        _latestPacket = parsed;
                        LastRawJson = rawJson;
                        _lastPacketRealtime = Time.realtimeSinceStartup;
                    }
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[DataReceiver] Ignored malformed JSON packet: {ex.Message}");
                }
            }

            if (_latestPacket != null && HasRecentPacket)
            {
                packet = _latestPacket;
                return true;
            }

            packet = null;
            return false;
        }

        private void ListenLoop()
        {
            while (_keepRunning && _tcpListener != null)
            {
                try
                {
                    if (!_tcpListener.Pending())
                    {
                        Thread.Sleep(25);
                        continue;
                    }

                    using TcpClient client = _tcpListener.AcceptTcpClient();
                    client.ReceiveTimeout = 1500;
                    HandleClientConnection(client);
                }
                catch (SocketException)
                {
                    if (!_keepRunning) break;
                    Thread.Sleep(50);
                }
                catch (Exception)
                {
                    if (!_keepRunning) break;
                    Thread.Sleep(50);
                }
            }
        }

        private void HandleClientConnection(TcpClient client)
        {
            using NetworkStream stream = client.GetStream();
            using StreamReader reader = new StreamReader(stream, Encoding.UTF8);

            // Support both persistent newline-delimited JSON TCP streams and single HTTP POST JSON requests
            string firstLine = reader.ReadLine();
            if (string.IsNullOrEmpty(firstLine)) return;

            if (firstLine.StartsWith("POST ", StringComparison.OrdinalIgnoreCase) ||
                firstLine.StartsWith("PUT ", StringComparison.OrdinalIgnoreCase))
            {
                int contentLength = 0;
                string headerLine;
                while (!string.IsNullOrEmpty(headerLine = reader.ReadLine()))
                {
                    if (headerLine.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                    {
                        int.TryParse(headerLine.Substring("Content-Length:".Length).Trim(), out contentLength);
                    }
                }

                string body = string.Empty;
                if (contentLength > 0)
                {
                    char[] buf = new char[contentLength];
                    int readTotal = 0;
                    while (readTotal < contentLength)
                    {
                        int count = reader.Read(buf, readTotal, contentLength - readTotal);
                        if (count <= 0) break;
                        readTotal += count;
                    }
                    body = new string(buf, 0, readTotal);
                }
                else
                {
                    body = reader.ReadToEnd();
                }

                EnqueueExtractedJson(body);

                byte[] okResponse = Encoding.UTF8.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 2\r\n\r\nOK");
                stream.Write(okResponse, 0, okResponse.Length);
                return;
            }

            EnqueueExtractedJson(firstLine);

            // Continue reading newline-delimited JSON packets while client stays connected
            while (_keepRunning && client.Connected)
            {
                string line = reader.ReadLine();
                if (line == null) break;
                EnqueueExtractedJson(line);
            }
        }

        private void EnqueueExtractedJson(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return;
            int start = text.IndexOf('{');
            int end = text.LastIndexOf('}');
            if (start >= 0 && end > start)
            {
                _incomingJsonQueue.Enqueue(text.Substring(start, end - start + 1));
            }
        }
    }
}
