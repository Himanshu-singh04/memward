#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;

namespace MemWard
{
    /// <summary>Tuning for <see cref="SpeedhackDetector"/>.</summary>
    public sealed class SpeedhackDetectorOptions
    {
        /// <summary>Wall-clock seconds accumulated before clock rates are compared. Default 5.</summary>
        public double WindowSeconds { get; set; } = 5.0;

        /// <summary>A suspect clock running faster than this multiple of the wall clock is a strike. Default 1.15.</summary>
        public double MaxRatio { get; set; } = 1.15;

        /// <summary>
        /// A suspect clock running slower than this multiple of the wall clock is a strike, when
        /// <see cref="DetectSlowdown"/> is enabled. Default 0.85.
        /// </summary>
        public double MinRatio { get; set; } = 0.85;

        /// <summary>Whether slow-motion cheats (ratio below <see cref="MinRatio"/>) are detected. Default true.</summary>
        public bool DetectSlowdown { get; set; } = true;

        /// <summary>Consecutive suspicious windows required before a detection is raised. Default 2.</summary>
        public int StrikesToDetect { get; set; } = 2;

        /// <summary>
        /// If any clock advances more than this between two samples, the gap is treated as a pause,
        /// suspend, hitch or clock step and the current window is discarded, unless a suspect clock
        /// ran ahead of the wall clock during the gap. Must be larger than the interval between
        /// <see cref="SpeedhackDetector.Sample()"/> calls. Default 2.
        /// </summary>
        public double MaxSampleGapSeconds { get; set; } = 2.0;

        /// <summary>
        /// Server seconds spanned by one server-time comparison window (see
        /// <see cref="SpeedhackDetector.AddServerTime(double)"/>). Longer windows tolerate more latency
        /// jitter but detect later. Default 10.
        /// </summary>
        public double ServerWindowSeconds { get; set; } = 10.0;

        /// <summary>
        /// How far the server clock may have moved on between stamping a sample and the client
        /// receiving it, used when no round-trip time is passed. Default 0.5.
        /// </summary>
        public double ServerLatencySeconds { get; set; } = 0.5;

        /// <summary>
        /// If two consecutive server samples are further apart than this (in server time), the gap is
        /// treated as lost connectivity or a suspended app and the server window is discarded, unless
        /// the local clock ran ahead of the server during the gap. Default 15.
        /// </summary>
        public double MaxServerSampleGapSeconds { get; set; } = 15.0;

        internal SpeedhackDetectorOptions Validate()
        {
            if (!(WindowSeconds > 0) || double.IsInfinity(WindowSeconds))
            {
                throw new ArgumentOutOfRangeException(nameof(WindowSeconds), "Window must be a positive number of seconds.");
            }

            if (!(MaxRatio > 1) || double.IsInfinity(MaxRatio))
            {
                throw new ArgumentOutOfRangeException(nameof(MaxRatio), "MaxRatio must be greater than 1.");
            }

            if (!(MinRatio > 0 && MinRatio < 1))
            {
                throw new ArgumentOutOfRangeException(nameof(MinRatio), "MinRatio must be between 0 and 1.");
            }

            if (StrikesToDetect < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(StrikesToDetect), "At least one strike is required.");
            }

            if (!(MaxSampleGapSeconds > 0) || double.IsInfinity(MaxSampleGapSeconds))
            {
                throw new ArgumentOutOfRangeException(nameof(MaxSampleGapSeconds), "Gap must be a positive number of seconds.");
            }

            if (!(ServerWindowSeconds > 0) || double.IsInfinity(ServerWindowSeconds))
            {
                throw new ArgumentOutOfRangeException(nameof(ServerWindowSeconds), "Server window must be a positive number of seconds.");
            }

            if (!(ServerLatencySeconds >= 0) || double.IsInfinity(ServerLatencySeconds))
            {
                throw new ArgumentOutOfRangeException(nameof(ServerLatencySeconds), "Server latency must be zero or a positive number of seconds.");
            }

            if (!(MaxServerSampleGapSeconds > 0) || double.IsInfinity(MaxServerSampleGapSeconds))
            {
                throw new ArgumentOutOfRangeException(nameof(MaxServerSampleGapSeconds), "Server gap must be a positive number of seconds.");
            }

            return new SpeedhackDetectorOptions
            {
                WindowSeconds = WindowSeconds,
                MaxRatio = MaxRatio,
                MinRatio = MinRatio,
                DetectSlowdown = DetectSlowdown,
                StrikesToDetect = StrikesToDetect,
                MaxSampleGapSeconds = MaxSampleGapSeconds,
                ServerWindowSeconds = ServerWindowSeconds,
                ServerLatencySeconds = ServerLatencySeconds,
                MaxServerSampleGapSeconds = MaxServerSampleGapSeconds,
            };
        }
    }

    /// <summary>What a single <see cref="SpeedhackDetector.Sample()"/> call concluded.</summary>
    public enum SpeedhackSampleResult
    {
        /// <summary>First sample after construction or <see cref="SpeedhackDetector.Reset"/>; only a baseline was recorded.</summary>
        Baseline = 0,

        /// <summary>Time was added to the current window.</summary>
        Accumulating = 1,

        /// <summary>A pause, suspend, hitch or clock step was seen; the window and strikes were discarded.</summary>
        Discontinuity = 2,

        /// <summary>A window completed and the clocks agreed.</summary>
        WindowOk = 3,

        /// <summary>A window completed with a suspicious ratio, but not enough consecutive strikes yet.</summary>
        Strike = 4,

        /// <summary>A window completed and the strike limit was reached; a detection was reported.</summary>
        Detected = 5,

        /// <summary>
        /// A server sample was not newer than the previous one (duplicate or out-of-order packet) and
        /// was ignored. Only returned by <see cref="SpeedhackDetector.AddServerTime(double)"/>.
        /// </summary>
        Ignored = 6,
    }

    /// <summary>
    /// Detects speed hacks by comparing how fast several clocks advance: a monotonic clock
    /// (<see cref="System.Diagnostics.Stopwatch"/>) and, optionally, an engine clock you pass in
    /// (e.g. Unity's <c>Time.realtimeSinceStartupAsDouble</c>) are each compared against the wall
    /// clock (<see cref="DateTime.UtcNow"/>) over windows of several seconds. If the game talks to a
    /// server, timestamps fed through <see cref="AddServerTime(double)"/> are used as a second,
    /// trusted reference for the monotonic clock.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Typical speed hacks hook the high-resolution timers a game uses (QueryPerformanceCounter,
    /// GetTickCount, mach_absolute_time, clock_gettime) but leave the wall clock alone, so the ratio
    /// between them drifts far from 1. A tool that scales every clock consistently is not detectable
    /// on the client; feed server timestamps to <see cref="AddServerTime(double)"/> to catch those.
    /// </para>
    /// <para>
    /// Server check: each server sample pairs a server timestamp with the local monotonic clock at the
    /// moment it was received. Samples are grouped into windows of
    /// <see cref="SpeedhackDetectorOptions.ServerWindowSeconds"/> server seconds, and the least-delayed
    /// sample of each window (smallest local-minus-server offset plus latency bound) is compared with
    /// the least-delayed sample of the previous window, so a single late packet does not matter.
    /// Network latency only delays a sample, so the server clock at receipt is somewhere between the
    /// stamp and the stamp plus the latency bound (the round-trip time if you pass one, otherwise
    /// <see cref="SpeedhackDetectorOptions.ServerLatencySeconds"/>); a window is a strike only if the
    /// ratio is outside the limits for every server time inside those bounds. Server strikes are
    /// counted separately from wall-clock strikes, with the same ratio limits and strike count.
    /// </para>
    /// <para>
    /// False-positive handling: frame hitches advance every clock together and are ignored; gaps larger
    /// than <see cref="SpeedhackDetectorOptions.MaxSampleGapSeconds"/> where no suspect clock ran ahead of
    /// the wall clock (app backgrounded, device suspended, NTP step forward) discard the window; the wall
    /// clock going backwards discards the window; gradual NTP slewing (well under 1%) stays inside the
    /// ratio limits; and a detection requires <see cref="SpeedhackDetectorOptions.StrikesToDetect"/>
    /// consecutive suspicious windows.
    /// </para>
    /// <para>All members are thread-safe, but call <see cref="Sample()"/> from one place, typically once per frame.</para>
    /// </remarks>
    public sealed class SpeedhackDetector
    {
        private const double TicksPerSecond = TimeSpan.TicksPerSecond;
        private const double GapSlackSeconds = 0.05;

        private readonly object _gate = new object();
        private readonly SpeedhackDetectorOptions _options;
        private readonly ITimeSource _time;
        private readonly DetectionHub _hub;

        private bool _hasBaseline;
        private long _prevUtc;
        private long _prevMonotonic;
        private double _prevEngine;

        private double _windowReference;
        private double _windowMonotonic;
        private double _windowEngine;
        private bool _windowHasEngine;
        private int _strikes;
        private double _lastMonotonicRatio = double.NaN;
        private double _lastEngineRatio = double.NaN;

        // Server series: origin of the offsets, the newest sample, the current window and the
        // least-delayed sample of the current and the previous window.
        private bool _hasServerOrigin;
        private double _serverOrigin;
        private long _serverOriginMonotonic;
        private double _serverLatest;
        private long _serverLatestMonotonic;
        private double _serverWindowStart;
        private ServerPoint _serverBest;
        private ServerPoint _serverPrevBest;
        private bool _hasServerPrevBest;
        private int _serverStrikes;
        private double _lastServerRatio = double.NaN;

        /// <summary>Creates a detector.</summary>
        /// <param name="options">Tuning; copied and validated. <c>null</c> uses defaults.</param>
        /// <param name="timeSource">Clocks to read; <c>null</c> uses <see cref="SystemTimeSource.Instance"/>.</param>
        /// <param name="hub">Where detections are reported; <c>null</c> uses <see cref="DetectionHub.Default"/>.</param>
        public SpeedhackDetector(SpeedhackDetectorOptions? options = null, ITimeSource? timeSource = null, DetectionHub? hub = null)
        {
            _options = (options ?? new SpeedhackDetectorOptions()).Validate();
            _time = timeSource ?? SystemTimeSource.Instance;
            _hub = hub ?? DetectionHub.Default;
        }

        /// <summary>Raised after a detection has been reported to the hub. Runs on the thread that called <see cref="Sample()"/>.</summary>
        public event Action<Detection>? Detected;

        /// <summary>Monotonic/wall ratio of the last completed window, or NaN if none completed yet.</summary>
        public double LastMonotonicRatio
        {
            get
            {
                lock (_gate)
                {
                    return _lastMonotonicRatio;
                }
            }
        }

        /// <summary>Engine/wall ratio of the last completed window, or NaN if not available.</summary>
        public double LastEngineRatio
        {
            get
            {
                lock (_gate)
                {
                    return _lastEngineRatio;
                }
            }
        }

        /// <summary>
        /// Monotonic/server ratio of the last completed server window, or NaN if none completed yet.
        /// </summary>
        public double LastServerRatio
        {
            get
            {
                lock (_gate)
                {
                    return _lastServerRatio;
                }
            }
        }

        /// <summary>Current number of consecutive suspicious server windows.</summary>
        public int ServerStrikes
        {
            get
            {
                lock (_gate)
                {
                    return _serverStrikes;
                }
            }
        }

        /// <summary>Current number of consecutive suspicious windows.</summary>
        public int Strikes
        {
            get
            {
                lock (_gate)
                {
                    return _strikes;
                }
            }
        }

        /// <summary>Samples the monotonic and wall clocks only.</summary>
        public SpeedhackSampleResult Sample() => SampleCore(double.NaN);

        /// <summary>Samples the clocks, including an engine clock in seconds (any origin; only differences matter).</summary>
        public SpeedhackSampleResult Sample(double engineSeconds)
        {
            if (double.IsInfinity(engineSeconds))
            {
                throw new ArgumentOutOfRangeException(nameof(engineSeconds), "Engine time must be finite.");
            }

            return SampleCore(engineSeconds);
        }

        /// <summary>
        /// Adds a trusted server timestamp, in seconds (any origin; only differences matter), using
        /// <see cref="SpeedhackDetectorOptions.ServerLatencySeconds"/> as the latency bound. Call it as
        /// soon as a message carrying the server's clock arrives, e.g. a match heartbeat.
        /// </summary>
        /// <param name="serverSeconds">The server's clock when it sent the message.</param>
        public SpeedhackSampleResult AddServerTime(double serverSeconds) =>
            AddServerTime(serverSeconds, _options.ServerLatencySeconds);

        /// <summary>
        /// Adds a trusted server timestamp with a measured latency bound, typically the round-trip
        /// time of the request the server answered. Tighter bounds allow a more precise comparison.
        /// </summary>
        /// <param name="serverSeconds">The server's clock when it sent the message, in seconds (any origin).</param>
        /// <param name="latencySeconds">Upper bound on how long the message took to arrive, e.g. the measured round-trip time.</param>
        public SpeedhackSampleResult AddServerTime(double serverSeconds, double latencySeconds)
        {
            if (double.IsNaN(serverSeconds) || double.IsInfinity(serverSeconds))
            {
                throw new ArgumentOutOfRangeException(nameof(serverSeconds), "Server time must be finite.");
            }

            if (!(latencySeconds >= 0) || double.IsInfinity(latencySeconds))
            {
                throw new ArgumentOutOfRangeException(nameof(latencySeconds), "Latency must be zero or a positive number of seconds.");
            }

            Detection? detection = null;
            SpeedhackSampleResult result;
            lock (_gate)
            {
                result = AddServerTimeLocked(serverSeconds, latencySeconds, ref detection);
            }

            Publish(detection);
            return result;
        }

        /// <summary>
        /// Forgets the baseline, the current windows and the strike counts, including the server
        /// reference. Call it when you know time is about to jump, e.g. when the app is paused or
        /// resumed, or when the client reconnects to a different server.
        /// </summary>
        public void Reset()
        {
            lock (_gate)
            {
                _hasBaseline = false;
                _strikes = 0;
                ClearWindow();
                _hasServerOrigin = false;
                _hasServerPrevBest = false;
                _serverStrikes = 0;
            }
        }

        private SpeedhackSampleResult SampleCore(double engineSeconds)
        {
            Detection? detection = null;
            SpeedhackSampleResult result;
            lock (_gate)
            {
                result = SampleLocked(engineSeconds, ref detection);
            }

            Publish(detection);
            return result;
        }

        private void Publish(Detection? detection)
        {
            if (detection != null)
            {
                _hub.Report(detection);
                Detected?.Invoke(detection);
            }
        }

        private SpeedhackSampleResult AddServerTimeLocked(double server, double latency, ref Detection? detection)
        {
            long monotonic = _time.MonotonicTicks;
            if (!_hasServerOrigin)
            {
                StartServerSeries(server, latency, monotonic);
                return SpeedhackSampleResult.Baseline;
            }

            double dServer = server - _serverLatest;
            if (dServer < -_options.MaxServerSampleGapSeconds)
            {
                // Far older than anything seen: a different server or a restarted server clock.
                return ServerDiscontinuity(server, latency, monotonic);
            }

            if (dServer <= 0)
            {
                // Duplicate or reordered packet. It says nothing new, so leave the window alone.
                return SpeedhackSampleResult.Ignored;
            }

            double dLocal = (monotonic - _serverLatestMonotonic) / TicksPerSecond;
            _serverLatest = server;
            _serverLatestMonotonic = monotonic;
            if (dLocal < 0)
            {
                return ServerDiscontinuity(server, latency, monotonic);
            }

            if (dServer > _options.MaxServerSampleGapSeconds)
            {
                // Lost connectivity or a suspended app: on mobile the monotonic clock stops while the
                // device sleeps and no heartbeats arrive. That makes the local clock fall behind, never
                // run ahead, so a local clock ahead of the server is still evidence.
                double allowed = ((dServer + latency) * _options.MaxRatio) + GapSlackSeconds;
                if (dLocal <= allowed)
                {
                    return ServerDiscontinuity(server, latency, monotonic);
                }
            }

            ServerPoint point = MakeServerPoint(server, latency, monotonic);
            if (server - _serverWindowStart < _options.ServerWindowSeconds)
            {
                if (point.Offset + point.Latency < _serverBest.Offset + _serverBest.Latency)
                {
                    _serverBest = point;
                }

                return SpeedhackSampleResult.Accumulating;
            }

            // This sample opens the next window. Judge the window that just closed against the one
            // before it, using the least-delayed sample of each. Which samples are compared does not
            // affect soundness (every pair is judged within its own latency bounds); picking the
            // tightest ones only makes detection more sensitive.
            ServerPoint closed = _serverBest;
            bool hadPrevious = _hasServerPrevBest;
            ServerPoint previous = _serverPrevBest;
            _serverPrevBest = closed;
            _hasServerPrevBest = true;
            _serverWindowStart = server;
            _serverBest = point;

            double span = closed.Server - previous.Server;
            if (!hadPrevious || span < _options.ServerWindowSeconds / 2)
            {
                // The two best samples are too close together to say much; wait for the next window.
                return SpeedhackSampleResult.Accumulating;
            }

            double local = (closed.Monotonic - previous.Monotonic) / TicksPerSecond;
            double ratio = local / span;
            _lastServerRatio = ratio;

            // Latency only delays a sample, so the server clock at receipt lies in
            // [stamp, stamp + latency]; the true server span lies in
            // [span - previous.Latency, span + closed.Latency]. Strike only outside all of it.
            double longest = span + closed.Latency;
            double shortest = span - previous.Latency;
            bool tooFast = local > longest * _options.MaxRatio;
            bool tooSlow = _options.DetectSlowdown && shortest > 0 && local < shortest * _options.MinRatio;
            if (!tooFast && !tooSlow)
            {
                _serverStrikes = 0;
                return SpeedhackSampleResult.WindowOk;
            }

            _serverStrikes++;
            if (_serverStrikes < _options.StrikesToDetect)
            {
                return SpeedhackSampleResult.Strike;
            }

            _serverStrikes = 0;
            var data = new Dictionary<string, string>(4, StringComparer.Ordinal)
            {
                ["clock"] = "monotonic",
                ["reference"] = "server",
                ["ratio"] = ratio.ToString("0.###", CultureInfo.InvariantCulture),
                ["windowSeconds"] = span.ToString("0.###", CultureInfo.InvariantCulture),
            };
            detection = new Detection(
                DetectionKind.SpeedHack,
                nameof(SpeedhackDetector),
                string.Format(
                    CultureInfo.InvariantCulture,
                    "The monotonic clock ran at {0:0.###}x server-time speed for {1} consecutive windows.",
                    ratio,
                    _options.StrikesToDetect),
                new DateTime(_time.UtcTicks, DateTimeKind.Utc),
                data);
            return SpeedhackSampleResult.Detected;
        }

        private SpeedhackSampleResult ServerDiscontinuity(double server, double latency, long monotonic)
        {
            _serverStrikes = 0;
            StartServerSeries(server, latency, monotonic);
            return SpeedhackSampleResult.Discontinuity;
        }

        private void StartServerSeries(double server, double latency, long monotonic)
        {
            _hasServerOrigin = true;
            _serverOrigin = server;
            _serverOriginMonotonic = monotonic;
            _serverLatest = server;
            _serverLatestMonotonic = monotonic;
            _serverWindowStart = server;
            _serverBest = MakeServerPoint(server, latency, monotonic);
            _hasServerPrevBest = false;
        }

        // Offsets are relative to the series origin so that large server epochs (e.g. Unix time)
        // do not cost precision.
        private ServerPoint MakeServerPoint(double server, double latency, long monotonic) =>
            new ServerPoint(
                server,
                latency,
                monotonic,
                ((monotonic - _serverOriginMonotonic) / TicksPerSecond) - (server - _serverOrigin));

        private SpeedhackSampleResult SampleLocked(double engineSeconds, ref Detection? detection)
        {
            long utc = _time.UtcTicks;
            long monotonic = _time.MonotonicTicks;

            if (!_hasBaseline)
            {
                SetBaseline(utc, monotonic, engineSeconds);
                return SpeedhackSampleResult.Baseline;
            }

            double dRef = (utc - _prevUtc) / TicksPerSecond;
            double dMono = (monotonic - _prevMonotonic) / TicksPerSecond;
            double dEngine = engineSeconds - _prevEngine; // NaN if either sample lacks an engine time
            SetBaseline(utc, monotonic, engineSeconds);

            // Clocks going backwards: wall clock stepped back (NTP, user changed the time), engine
            // clock restarted, or a broken monotonic source. None of these can be judged; start over.
            if (dRef < 0 || dMono < 0 || dEngine < 0)
            {
                return Discontinuity();
            }

            double gap = _options.MaxSampleGapSeconds;
            if (dRef > gap || dMono > gap || dEngine > gap)
            {
                // A legitimate pause never makes a suspect clock run ahead of the wall clock: on
                // suspend the monotonic/engine clocks stop or keep pace, and an NTP step forward only
                // moves the wall clock. A suspect clock jumping ahead is evidence, so keep it.
                double allowed = (dRef * _options.MaxRatio) + GapSlackSeconds;
                bool suspectAhead = dMono > allowed || dEngine > allowed;
                if (!suspectAhead)
                {
                    return Discontinuity();
                }
            }

            _windowReference += dRef;
            _windowMonotonic += dMono;
            if (double.IsNaN(dEngine))
            {
                _windowHasEngine = false;
            }
            else
            {
                _windowEngine += dEngine;
            }

            if (_windowReference < _options.WindowSeconds)
            {
                return SpeedhackSampleResult.Accumulating;
            }

            return EvaluateWindow(ref detection);
        }

        private SpeedhackSampleResult EvaluateWindow(ref Detection? detection)
        {
            double monoRatio = _windowMonotonic / _windowReference;
            double engineRatio = _windowHasEngine ? _windowEngine / _windowReference : double.NaN;
            double seconds = _windowReference;
            _lastMonotonicRatio = monoRatio;
            _lastEngineRatio = engineRatio;
            ClearWindow();

            string? clock = null;
            double ratio = double.NaN;
            if (IsSuspicious(monoRatio))
            {
                clock = "monotonic";
                ratio = monoRatio;
            }
            else if (IsSuspicious(engineRatio))
            {
                clock = "engine";
                ratio = engineRatio;
            }

            if (clock is null)
            {
                _strikes = 0;
                return SpeedhackSampleResult.WindowOk;
            }

            _strikes++;
            if (_strikes < _options.StrikesToDetect)
            {
                return SpeedhackSampleResult.Strike;
            }

            _strikes = 0;
            var data = new Dictionary<string, string>(6, StringComparer.Ordinal)
            {
                ["clock"] = clock,
                ["reference"] = "wall",
                ["ratio"] = ratio.ToString("0.###", CultureInfo.InvariantCulture),
                ["monotonicRatio"] = monoRatio.ToString("0.###", CultureInfo.InvariantCulture),
                ["windowSeconds"] = seconds.ToString("0.###", CultureInfo.InvariantCulture),
            };
            if (!double.IsNaN(engineRatio))
            {
                data["engineRatio"] = engineRatio.ToString("0.###", CultureInfo.InvariantCulture);
            }

            detection = new Detection(
                DetectionKind.SpeedHack,
                nameof(SpeedhackDetector),
                string.Format(
                    CultureInfo.InvariantCulture,
                    "The {0} clock ran at {1:0.###}x wall-clock speed for {2} consecutive windows.",
                    clock,
                    ratio,
                    _options.StrikesToDetect),
                new DateTime(_prevUtc, DateTimeKind.Utc),
                data);
            return SpeedhackSampleResult.Detected;
        }

        private bool IsSuspicious(double ratio) =>
            !double.IsNaN(ratio) &&
            (ratio > _options.MaxRatio || (_options.DetectSlowdown && ratio < _options.MinRatio));

        private SpeedhackSampleResult Discontinuity()
        {
            _strikes = 0;
            ClearWindow();
            return SpeedhackSampleResult.Discontinuity;
        }

        private void SetBaseline(long utc, long monotonic, double engineSeconds)
        {
            if (!_hasBaseline)
            {
                ClearWindow();
            }

            _hasBaseline = true;
            _prevUtc = utc;
            _prevMonotonic = monotonic;
            _prevEngine = engineSeconds;
        }

        private void ClearWindow()
        {
            _windowReference = 0;
            _windowMonotonic = 0;
            _windowEngine = 0;
            _windowHasEngine = true;
        }

        /// <summary>One server sample: when the client received it and how delayed it could have been.</summary>
        private readonly struct ServerPoint
        {
            public ServerPoint(double server, double latency, long monotonic, double offset)
            {
                Server = server;
                Latency = latency;
                Monotonic = monotonic;
                Offset = offset;
            }

            public double Server { get; }

            public double Latency { get; }

            public long Monotonic { get; }

            /// <summary>Local minus server elapsed time since the series origin; network delay only increases it.</summary>
            public double Offset { get; }
        }
    }
}
