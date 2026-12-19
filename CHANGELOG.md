# Changelog

All notable changes to this project are documented here. The format follows
[Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and the project aims to follow
[Semantic Versioning](https://semver.org/) once released.

## [Unreleased]

### Added
- Protected value types `ProtectedInt`, `ProtectedLong`, `ProtectedFloat`, `ProtectedDouble`,
  `ProtectedBool`, `ProtectedString` (core) and `ProtectedVector3` (Unity): masked storage with
  a per-instance random key, a checksum, a fresh key on every write, and `ValueTamper` detection.
- `DetectionHub`, `IDetectionSink`, `Detection` (with dependency-free JSON) and
  `BufferedDetectionReporter` as an optional reporting hook.
- `SignedStore`: HMAC-SHA256 signed key/value store with a versioned binary format, per-context
  MAC, constant-time tag comparison, schema migrations, key rotation, device-bound keys and an
  optional signed rollback anchor. In-memory, file and PlayerPrefs backends.
- `SpeedhackDetector` and the `SpeedhackMonitor` MonoBehaviour: clock-ratio speedhack detection
  that tolerates hitches, suspend/backgrounding, wall-clock steps and NTP slew.
- `SpeedhackDetector.AddServerTime` (and the same on `SpeedhackMonitor`): checks the monotonic
  clock against trusted server timestamps, with latency bounds and a least-delayed-sample filter,
  so hacks that scale every local clock can be detected (#10). Speedhack detections now carry a
  `reference` entry (`wall` or `server`).
- Test helpers in `MemWard.Testing`: `RecordingSink`, `ManualTimeSource`, `TamperSimulator`.
- UPM package `com.amandykovxd.memward` with asmdefs, `.meta` files, inspector drawers for all
  protected types and a Quick Start sample.
- CI on Linux, Windows and macOS; the Unity layer is compiled against hand-written API stubs.

### Known limitations
- The Unity layer has not been run inside the Unity editor, a player or IL2CPP (#4).
- No benchmarks yet (#5).

### Changed
- Run the core test project on both .NET 8 and .NET 10 (#9).

[Unreleased]: https://github.com/amandykovxd/memward/commits/main
