using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using MemWard.Testing;
using Xunit;

namespace MemWard.Tests
{
    /// <summary>
    /// Server-time reference tests. A simulated server stamps a heartbeat every second with true time;
    /// each heartbeat reaches the client after a random delay (so packets can arrive late or out of
    /// order). The client's clocks run at <c>rate</c> times true time: a speed hack that scales every
    /// local clock consistently, which the wall-clock check cannot see. Nothing sleeps.
    /// </summary>
    public sealed class SpeedhackServerTimeTests
    {
        private const double ServerEpoch = 1_767_225_600; // 2026-01-01 in Unix seconds: large values must not cost precision
        private const double Frame = 1.0 / 30;

        private readonly ManualTimeSource _clock = new ManualTimeSource();
        private readonly DetectionHub _hub = new DetectionHub();
        private readonly RecordingSink _sink = new RecordingSink();
        private readonly List<(double Arrival, double Stamp, double Latency)> _inFlight = new List<(double, double, double)>();
        private double _now;        // true time, seconds
        private double _nextStamp;  // true time of the next heartbeat

        public SpeedhackServerTimeTests() => _hub.Subscribe(_sink);

        private SpeedhackDetector Create(Action<SpeedhackDetectorOptions>? configure = null)
        {
            var options = new SpeedhackDetectorOptions();
            configure?.Invoke(options);
            return new SpeedhackDetector(options, _clock, _hub);
        }

        /// <summary>
        /// Simulates <paramref name="seconds"/> of true time in 30 fps frames and returns the results of
        /// every <see cref="SpeedhackDetector.AddServerTime(double)"/> call.
        /// </summary>
        /// <param name="detector">The detector under test.</param>
        /// <param name="seconds">True seconds to simulate.</param>
        /// <param name="rate">How fast every local clock runs relative to true time.</param>
        /// <param name="delay">One-way network delay per heartbeat; default 40 ms.</param>
        /// <param name="passRoundTrip">Pass a round-trip time (one-way delay plus a return delay, as measured by the client's clock) as the latency bound.</param>
        /// <param name="sampleFrames">Also call <see cref="SpeedhackDetector.Sample()"/> every frame.</param>
        private List<SpeedhackSampleResult> Run(
            SpeedhackDetector detector,
            double seconds,
            double rate = 1.0,
            Func<double>? delay = null,
            bool passRoundTrip = false,
            bool sampleFrames = false)
        {
            delay ??= () => 0.04;
            var results = new List<SpeedhackSampleResult>();
            double end = _now + seconds;
            while (_now < end)
            {
                while (_nextStamp <= _now + Frame)
                {
                    double oneWay = delay();
                    // The client times the round trip with its own clock, so a speed hack scales it too.
                    double latency = passRoundTrip ? (oneWay + delay()) * rate : double.NaN;
                    _inFlight.Add((_nextStamp + oneWay, _nextStamp, latency));
                    _nextStamp += 1.0;
                }

                Advance(Frame, rate);
                if (sampleFrames)
                {
                    detector.Sample();
                }

                foreach (var packet in _inFlight.Where(p => p.Arrival <= _now).OrderBy(p => p.Arrival).ToList())
                {
                    _inFlight.Remove(packet);
                    double stamp = ServerEpoch + packet.Stamp;
                    results.Add(double.IsNaN(packet.Latency)
                        ? detector.AddServerTime(stamp)
                        : detector.AddServerTime(stamp, packet.Latency));
                }
            }

            return results;
        }

        /// <summary>The app is suspended or offline: heartbeats sent meanwhile never arrive.</summary>
        private void Outage(double seconds, double monotonicRate)
        {
            Advance(seconds, monotonicRate, wallRate: 1.0);
            _inFlight.Clear();
            _nextStamp = Math.Ceiling(_now);
        }

        private void Advance(double seconds, double rate, double? wallRate = null)
        {
            _now += seconds;
            _clock.Advance(
                TimeSpan.FromTicks((long)(seconds * (wallRate ?? rate) * TimeSpan.TicksPerSecond)),
                TimeSpan.FromTicks((long)(seconds * rate * TimeSpan.TicksPerSecond)));
        }

        private static double Uniform(Random rng, double min, double max) => min + (rng.NextDouble() * (max - min));

        private IEnumerable<Detection> ServerDetections =>
            _sink.Detections.Where(d => d.Data.TryGetValue("reference", out string? r) && r == "server");

        // ---- Honest clients ---------------------------------------------------------------

        [Fact]
        public void Honest_client_with_typical_latency_raises_nothing()
        {
            var rng = new Random(1);
            SpeedhackDetector detector = Create();
            List<SpeedhackSampleResult> results = Run(detector, 600, delay: () => Uniform(rng, 0.02, 0.15));

            Assert.Equal(0, _sink.Count);
            Assert.DoesNotContain(SpeedhackSampleResult.Strike, results);
            Assert.Contains(SpeedhackSampleResult.WindowOk, results);
            Assert.InRange(detector.LastServerRatio, 0.99, 1.01);
        }

        [Fact]
        public void Honest_client_with_heavy_jitter_and_reordering_raises_nothing()
        {
            // Delays up to 3 s with a heartbeat every second: packets regularly arrive out of order.
            var rng = new Random(2);
            SpeedhackDetector detector = Create();
            List<SpeedhackSampleResult> results = Run(detector, 600, delay: () => Uniform(rng, 0.05, 3.0));

            Assert.Equal(0, _sink.Count);
            Assert.DoesNotContain(SpeedhackSampleResult.Strike, results);
            Assert.Contains(SpeedhackSampleResult.Ignored, results);
        }

        [Fact]
        public void Honest_client_with_lag_spikes_raises_nothing()
        {
            // Mostly 50 ms, but every 7th heartbeat is stuck for 8 s (a retransmit, a congested link).
            int n = 0;
            SpeedhackDetector detector = Create();
            List<SpeedhackSampleResult> results = Run(detector, 600, delay: () => ++n % 7 == 0 ? 8.0 : 0.05);

            Assert.Equal(0, _sink.Count);
            Assert.DoesNotContain(SpeedhackSampleResult.Strike, results);
        }

        [Fact]
        public void Honest_client_whose_latency_shifts_for_good_raises_nothing()
        {
            // Wi-Fi to mobile data: the base latency jumps from 30 ms to 900 ms and stays there.
            var rng = new Random(3);
            SpeedhackDetector detector = Create();
            Run(detector, 120, delay: () => Uniform(rng, 0.02, 0.04));
            Run(detector, 120, delay: () => Uniform(rng, 0.9, 1.0));
            Run(detector, 120, delay: () => Uniform(rng, 0.02, 0.04));

            Assert.Equal(0, _sink.Count);
        }

        [Fact]
        public void Honest_client_passing_round_trip_times_raises_nothing()
        {
            var rng = new Random(4);
            SpeedhackDetector detector = Create();
            List<SpeedhackSampleResult> results = Run(detector, 600, delay: () => Uniform(rng, 0.02, 1.5), passRoundTrip: true);

            Assert.Equal(0, _sink.Count);
            Assert.DoesNotContain(SpeedhackSampleResult.Strike, results);
        }

        [Fact]
        public void Suspended_app_with_the_monotonic_clock_stopped_raises_nothing()
        {
            // iOS/Android: no heartbeats arrive and the monotonic clock stops while the device sleeps.
            SpeedhackDetector detector = Create();
            Run(detector, 30);
            Outage(600, monotonicRate: 0);
            List<SpeedhackSampleResult> results = Run(detector, 60);

            Assert.Equal(SpeedhackSampleResult.Discontinuity, results[0]);
            Assert.Equal(0, _sink.Count);
        }

        [Fact]
        public void Lost_connection_with_the_monotonic_clock_running_raises_nothing()
        {
            SpeedhackDetector detector = Create();
            Run(detector, 30);
            Outage(45, monotonicRate: 1);
            List<SpeedhackSampleResult> results = Run(detector, 60);

            Assert.Equal(SpeedhackSampleResult.Discontinuity, results[0]);
            Assert.Equal(0, _sink.Count);
        }

        // ---- Speed hacks ------------------------------------------------------------------

        [Theory]
        [InlineData(1.5)]
        [InlineData(2.0)]
        [InlineData(0.5)]
        public void Consistent_speed_hack_is_invisible_to_the_wall_clock_but_caught_by_server_time(double rate)
        {
            // The hack scales the wall clock too, so the existing clock-ratio check sees nothing.
            var rng = new Random(5);
            SpeedhackDetector detector = Create();
            Run(detector, 60, rate, delay: () => Uniform(rng, 0.02, 0.3), sampleFrames: true);

            Assert.True(detector.LastMonotonicRatio is > 0.999 and < 1.001);
            Assert.NotEmpty(_sink.Detections);
            Assert.All(_sink.Detections, d =>
            {
                Assert.Equal(DetectionKind.SpeedHack, d.Kind);
                Assert.Equal("server", d.Data["reference"]);
                Assert.Equal("monotonic", d.Data["clock"]);
                double ratio = double.Parse(d.Data["ratio"], CultureInfo.InvariantCulture);
                Assert.InRange(ratio, rate * 0.95, rate * 1.05);
            });
        }

        [Theory]
        [InlineData(1.5, false)]
        [InlineData(2.0, false)]
        [InlineData(1.5, true)]
        [InlineData(2.0, true)]
        public void Speed_hack_is_detected_through_heavy_jitter(double rate, bool passRoundTrip)
        {
            // Round-trip times of up to 6 s loosen the bounds, so this can take a few minutes.
            var rng = new Random(6);
            SpeedhackDetector detector = Create();
            Run(detector, 180, rate, delay: () => Uniform(rng, 0.05, 3.0), passRoundTrip: passRoundTrip);

            Assert.NotEmpty(ServerDetections);
        }

        [Theory]
        [InlineData(1.5)]
        [InlineData(2.0)]
        public void Speed_hack_cannot_hide_by_delaying_heartbeats(double rate)
        {
            // Holding packets back only makes local time look further ahead of the server.
            var rng = new Random(7);
            SpeedhackDetector detector = Create();
            Run(detector, 60, rate, delay: () => Uniform(rng, 0, 5.0));

            Assert.NotEmpty(ServerDetections);
        }

        [Fact]
        public void Speed_hack_turned_on_mid_match_is_detected_within_about_forty_seconds()
        {
            var rng = new Random(8);
            SpeedhackDetector detector = Create();
            Run(detector, 120, delay: () => Uniform(rng, 0.02, 0.15));
            Assert.Equal(0, _sink.Count);

            double hackedAt = _now;
            List<SpeedhackSampleResult> results = Run(detector, 40, 1.5, delay: () => Uniform(rng, 0.02, 0.15));

            Assert.Contains(SpeedhackSampleResult.Detected, results);
            Assert.True(_now - hackedAt <= 40.1);
        }

        [Fact]
        public void Slowdown_is_ignored_when_disabled()
        {
            SpeedhackDetector detector = Create(o => o.DetectSlowdown = false);
            Run(detector, 120, 0.5);
            Assert.Equal(0, _sink.Count);
        }

        [Fact]
        public void Local_clock_running_ahead_across_a_long_gap_is_kept_as_evidence()
        {
            SpeedhackDetector detector = Create();
            Assert.Equal(SpeedhackSampleResult.Baseline, detector.AddServerTime(ServerEpoch));
            _clock.Advance(TimeSpan.FromSeconds(1));
            Assert.Equal(SpeedhackSampleResult.Accumulating, detector.AddServerTime(ServerEpoch + 1));

            // 20 server seconds pass (over the 15 s gap limit) while the local clock moves 60.
            _clock.Advance(TimeSpan.FromSeconds(60));
            Assert.NotEqual(SpeedhackSampleResult.Discontinuity, detector.AddServerTime(ServerEpoch + 21));
        }

        // ---- Bookkeeping ------------------------------------------------------------------

        [Fact]
        public void Duplicate_and_reordered_samples_are_ignored_and_a_restarted_server_starts_over()
        {
            SpeedhackDetector detector = Create();
            detector.AddServerTime(ServerEpoch + 100);
            _clock.Advance(TimeSpan.FromSeconds(1));
            Assert.Equal(SpeedhackSampleResult.Accumulating, detector.AddServerTime(ServerEpoch + 101));
            Assert.Equal(SpeedhackSampleResult.Ignored, detector.AddServerTime(ServerEpoch + 101));
            Assert.Equal(SpeedhackSampleResult.Ignored, detector.AddServerTime(ServerEpoch + 99.5));
            Assert.Equal(SpeedhackSampleResult.Discontinuity, detector.AddServerTime(ServerEpoch));
        }

        [Fact]
        public void Server_strikes_are_separate_from_wall_clock_strikes_and_reset_clears_them()
        {
            SpeedhackDetector detector = Create();
            Run(detector, 25, 2.0, sampleFrames: true);
            Assert.Equal(1, detector.ServerStrikes);
            Assert.Equal(0, detector.Strikes);

            detector.Reset();
            Assert.Equal(0, detector.ServerStrikes);
            Assert.Equal(SpeedhackSampleResult.Baseline, detector.AddServerTime(ServerEpoch + 1000));
        }

        [Fact]
        public void Server_ratio_is_nan_until_two_windows_complete()
        {
            SpeedhackDetector detector = Create();
            Assert.True(double.IsNaN(detector.LastServerRatio));
            Run(detector, 15);
            Assert.True(double.IsNaN(detector.LastServerRatio));
            Run(detector, 15);
            Assert.InRange(detector.LastServerRatio, 0.99, 1.01);
        }

        [Fact]
        public void Detected_event_fires_for_server_detections()
        {
            SpeedhackDetector detector = Create();
            Detection? fromEvent = null;
            detector.Detected += d => fromEvent = d;
            Run(detector, 60, 2.0);
            Assert.NotNull(fromEvent);
            Assert.Contains(fromEvent!, _sink.Detections);
        }

        [Fact]
        public void Wall_clock_detections_are_tagged_with_their_reference()
        {
            var detector = new SpeedhackDetector(null, _clock, _hub);
            detector.Sample();
            for (int i = 0; i < 30 * 12; i++)
            {
                _clock.Advance(TimeSpan.FromSeconds(Frame), TimeSpan.FromSeconds(Frame * 2));
                detector.Sample();
            }

            Assert.Equal("wall", Assert.Single(_sink.Detections).Data["reference"]);
        }

        [Fact]
        public void Invalid_server_samples_and_options_are_rejected()
        {
            SpeedhackDetector detector = Create();
            Assert.Throws<ArgumentOutOfRangeException>(() => detector.AddServerTime(double.NaN));
            Assert.Throws<ArgumentOutOfRangeException>(() => detector.AddServerTime(double.PositiveInfinity));
            Assert.Throws<ArgumentOutOfRangeException>(() => detector.AddServerTime(1, -0.1));
            Assert.Throws<ArgumentOutOfRangeException>(() => detector.AddServerTime(1, double.NaN));
            Assert.Throws<ArgumentOutOfRangeException>(() => new SpeedhackDetector(new SpeedhackDetectorOptions { ServerWindowSeconds = 0 }));
            Assert.Throws<ArgumentOutOfRangeException>(() => new SpeedhackDetector(new SpeedhackDetectorOptions { ServerLatencySeconds = -1 }));
            Assert.Throws<ArgumentOutOfRangeException>(() => new SpeedhackDetector(new SpeedhackDetectorOptions { MaxServerSampleGapSeconds = double.PositiveInfinity }));
        }
    }
}
