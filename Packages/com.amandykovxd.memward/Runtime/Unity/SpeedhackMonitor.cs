#nullable enable
using System;
using UnityEngine;
using UnityEngine.Events;

namespace MemWard.Unity
{
    /// <summary>
    /// Runs a <see cref="SpeedhackDetector"/> every frame, comparing the monotonic clock and
    /// <c>Time.realtimeSinceStartupAsDouble</c> against the wall clock. Detections go to
    /// <see cref="DetectionHub.Default"/>, the <see cref="Detected"/> C# event and the
    /// <see cref="OnSpeedhackDetected"/> UnityEvent (which receives the measured ratio). If the game
    /// receives server timestamps, pass them to <see cref="AddServerTime(double)"/> so the monotonic
    /// clock is also checked against server time.
    /// </summary>
    /// <remarks>
    /// The detector is reset when the application is paused or resumed (mobile backgrounding), when
    /// the component is enabled, and whenever settings are applied. Settings are read in
    /// <c>OnEnable</c>; call <see cref="ApplySettings"/> after changing them at runtime.
    /// </remarks>
    [DisallowMultipleComponent]
    [AddComponentMenu("MemWard/Speedhack Monitor")]
    public sealed class SpeedhackMonitor : MonoBehaviour
    {
        [Header("Thresholds")]
        [Tooltip("Wall-clock seconds per comparison window.")]
        [Min(0.5f)]
        [SerializeField]
        private float _windowSeconds = 5f;

        [Tooltip("A clock running faster than this multiple of the wall clock counts as a strike.")]
        [Min(1.01f)]
        [SerializeField]
        private float _maxRatio = 1.15f;

        [Tooltip("A clock running slower than this multiple of the wall clock counts as a strike (if slowdown detection is on).")]
        [Range(0.05f, 0.99f)]
        [SerializeField]
        private float _minRatio = 0.85f;

        [Tooltip("Also flag slow-motion cheats.")]
        [SerializeField]
        private bool _detectSlowdown = true;

        [Tooltip("Consecutive suspicious windows needed before reporting.")]
        [Min(1)]
        [SerializeField]
        private int _strikesToDetect = 2;

        [Tooltip("Gaps between frames longer than this are treated as pauses/hitches, unless a game clock ran ahead of the wall clock.")]
        [Min(0.1f)]
        [SerializeField]
        private float _maxSampleGapSeconds = 2f;

        [Header("Server time")]
        [Tooltip("Server seconds per server-time comparison window.")]
        [Min(1f)]
        [SerializeField]
        private float _serverWindowSeconds = 10f;

        [Tooltip("Assumed worst-case delay of a server timestamp when no round-trip time is passed.")]
        [Min(0f)]
        [SerializeField]
        private float _serverLatencySeconds = 0.5f;

        [Header("Clocks")]
        [Tooltip("Also compare Unity's realtime clock, not just the OS monotonic clock.")]
        [SerializeField]
        private bool _compareEngineClock = true;

        [Header("Events")]
        [Tooltip("Invoked with the measured clock ratio when a speed hack is detected.")]
        [SerializeField]
        private SpeedhackDetectedEvent _onSpeedhackDetected = new SpeedhackDetectedEvent();

        private SpeedhackDetector? _detector;

        /// <summary>Raised on the main thread after a detection has been reported to the hub.</summary>
        public event Action<Detection>? Detected;

        /// <summary>UnityEvent invoked with the measured ratio when a speed hack is detected.</summary>
        public SpeedhackDetectedEvent OnSpeedhackDetected => _onSpeedhackDetected;

        /// <summary>The underlying detector, or null before the component has been enabled.</summary>
        public SpeedhackDetector? Detector => _detector;

        /// <summary>Rebuilds the detector from the serialized settings, discarding its current state.</summary>
        public void ApplySettings()
        {
            if (_detector != null)
            {
                _detector.Detected -= HandleDetected;
            }

            _detector = new SpeedhackDetector(new SpeedhackDetectorOptions
            {
                WindowSeconds = _windowSeconds,
                MaxRatio = _maxRatio,
                MinRatio = _minRatio,
                DetectSlowdown = _detectSlowdown,
                StrikesToDetect = _strikesToDetect,
                MaxSampleGapSeconds = _maxSampleGapSeconds,
                ServerWindowSeconds = _serverWindowSeconds,
                ServerLatencySeconds = _serverLatencySeconds,
            });
            _detector.Detected += HandleDetected;
        }

        /// <summary>
        /// Feeds a trusted server timestamp, in seconds, as soon as the message carrying it arrives.
        /// Ignored until the component has been enabled.
        /// </summary>
        public SpeedhackSampleResult AddServerTime(double serverSeconds) =>
            _detector?.AddServerTime(serverSeconds) ?? SpeedhackSampleResult.Ignored;

        /// <summary>
        /// Feeds a trusted server timestamp together with the measured round-trip time of the request
        /// it answered. Ignored until the component has been enabled.
        /// </summary>
        public SpeedhackSampleResult AddServerTime(double serverSeconds, double roundTripSeconds) =>
            _detector?.AddServerTime(serverSeconds, roundTripSeconds) ?? SpeedhackSampleResult.Ignored;

        private void OnEnable()
        {
            ApplySettings();
        }

        private void OnDisable()
        {
            _detector?.Reset();
        }

        private void Update()
        {
            if (_detector is null)
            {
                return;
            }

            if (_compareEngineClock)
            {
                _detector.Sample(Time.realtimeSinceStartupAsDouble);
            }
            else
            {
                _detector.Sample();
            }
        }

        private void OnApplicationPause(bool paused)
        {
            _detector?.Reset();
        }

        private void HandleDetected(Detection detection)
        {
            Detected?.Invoke(detection);
            float ratio = float.NaN;
            if (detection.Data.TryGetValue("ratio", out string? text))
            {
                float.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out ratio);
            }

            _onSpeedhackDetected.Invoke(ratio);
        }
    }

    /// <summary>UnityEvent carrying the measured clock ratio.</summary>
    [Serializable]
    public sealed class SpeedhackDetectedEvent : UnityEvent<float>
    {
    }
}
