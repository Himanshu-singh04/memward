# MemWard

[![CI](https://github.com/amandykovxd/memward/actions/workflows/ci.yml/badge.svg)](https://github.com/amandykovxd/memward/actions/workflows/ci.yml)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)

Client-side anti-tamper building blocks for Unity games, MIT licensed:

- **Protected values** (`ProtectedInt`, `ProtectedLong`, `ProtectedFloat`, `ProtectedDouble`,
  `ProtectedBool`, `ProtectedString`, `ProtectedVector3`). Values are kept masked in memory, and
  editing them with a memory scanner is detected.
- **Signed saves** (`SignedStore`). A key/value store authenticated with HMAC-SHA256, with
  PlayerPrefs or file backends, device-bound keys, schema migrations and optional rollback detection.
- **Speedhack detection** (`SpeedhackDetector`, `SpeedhackMonitor`). Compares the clocks a speed
  hack usually manipulates against the wall clock, with handling for pauses, suspend and NTP steps.
  If your game talks to a server, it can also check the local clock against server timestamps.
- **One detection API** (`DetectionHub`, `IDetectionSink`). Every component reports here, and you
  decide what to do: log it, send it to your server, or ignore it.

> **Status: pre-release (no tagged version yet).** The engine-agnostic core is implemented and
> tested. The Unity layer compiles in CI against hand-written API stubs but **has not yet been run
> inside the Unity editor or a player** ([#4](https://github.com/amandykovxd/memward/issues/4)).
> Please try it, and open an issue if it breaks.

## Why, and what it does not do

Most cheating in small and mid-sized games is casual: someone opens Cheat Engine, searches for
their gold, and changes it, or edits a save file, or turns on a speed hack. MemWard makes each of
those take more than a few minutes, and tells you when someone tries.

**Threat model.** MemWard assumes the attacker:

| Can | Result |
|---|---|
| Scan and edit process memory for known values (exact, increased, decreased) | Plain values are never stored, so those scans fail. A masked field changes on every write. If the attacker finds and edits it anyway, the next read reports `ValueTamper`. |
| Edit, swap, truncate or reorder bytes in a save, or copy it between slots or devices | Rejected (`Tampered`) and reported. |
| Restore an older copy of their own save | Detected only if a rollback anchor is configured *and* not restored too (`RolledBack`). |
| Enable a timer speed hack that hooks QueryPerformanceCounter/GetTickCount (or the platform equivalents) | Detected within about 10 s with the defaults (`SpeedHack`). |
| Speed up every local clock consistently, including the wall clock | Not visible on the client alone. Detected if you feed server timestamps: 1.5x and 2x within 34 s in the simulations below, with 20-150 ms latency (`SpeedHack`, `reference=server`). |

MemWard **does not** protect against an attacker who reads this source code (it is public),
decompiles your game to extract the signing key, attaches a debugger, patches your binary or IL,
hooks every clock consistently (unless you check against server time), or edits values
server-side. **No client-side library can.** If something matters (currency, ranked results,
purchases), the server must be the authority. Treat detections as signals to aggregate on a
server, not as proof to punish on the client. False positives are possible, notably from badly
behaved system clocks.

Other limits:

- A read of a protected value decodes it into a plain local, briefly. `ProtectedString` reads
  allocate a plain `string` that lives until the GC collects it.
- Protected structs are not atomic. A field written on one thread and read on another without a
  lock can be read half-written and report a false tamper. Unity games rarely do this; if yours
  does, lock.
- Values loaded from a `SignedStore` are plain in memory. Copy important ones into protected types.

## Install (Unity 2021.3 or newer)

In **Window > Package Manager > + > Add package from git URL**:

```
https://github.com/amandykovxd/memward.git?path=/Packages/com.amandykovxd.memward
```

or in `Packages/manifest.json`:

```json
"com.amandykovxd.memward": "https://github.com/amandykovxd/memward.git?path=/Packages/com.amandykovxd.memward"
```

There is no tagged release yet. To pin a version, append `#<commit-sha>` to the URL.
The package is not on OpenUPM or NuGet.

## Usage

### Protected values

```csharp
using MemWard;
using UnityEngine;

public class Wallet : MonoBehaviour
{
    [SerializeField] private ProtectedInt _coins = 100;   // shown as a normal int in the inspector
    private ProtectedFloat _speedMultiplier = 1f;

    public void Earn(int amount) => _coins += amount;    // decoded, added, re-masked with a new key
    public bool CanAfford(int price) => _coins >= price;
}
```

Every protected type converts implicitly to and from its plain type, implements equality and
comparison like that type, and serializes its masked fields (Unity serialization, and anything
that honours `[Serializable]`). Additional members:

```csharp
_coins.IsIntact;               // check without reporting
_coins.TryGetValue(out int v); // decode without reporting; false if tampered
_coins.Rekey();                // new key, same value (defeats "unchanged value" scans); refuses if tampered
```

Reading a tampered value through `.Value` or the implicit conversion reports a
`DetectionKind.ValueTamper` to `DetectionHub.Default` and returns the (untrustworthy) decoded
value. It never throws.

### Reacting to detections

```csharp
using MemWard;
using MemWard.Unity;

DetectionHub.Default.Subscribe(new DebugLogSink());                   // log to the console
DetectionHub.Default.Subscribe(d => Analytics.Flag(d.Kind, d.Source)); // your own handling

// Optional: batch detections and send them yourself (no threads or timers are started).
var reporter = new BufferedDetectionReporter(async (batch, ct) =>
{
    foreach (Detection d in batch)
        await MyServer.PostAsync("/telemetry", d.ToJson(), ct);
});
DetectionHub.Default.Subscribe(reporter);
// later, e.g. at the end of a match:
await reporter.FlushAsync();
```

### Signed saves

```csharp
using MemWard;
using MemWard.Unity;
using System.IO;
using UnityEngine;

// Generate once with SigningKey.GenerateBase64() and paste it in. It is extractable from your build.
SigningKey key = UnityDeviceBinding.ForThisDevice(SigningKey.FromBase64("...your key..."));

var save = new SignedStore(
    new PlayerPrefsSaveBackend("save.slot0"),
    key,
    new SignedStoreOptions
    {
        Context = "slot0",
        SchemaVersion = 2,
        Migrations = { new StoreMigration(1, s => { s.SetInt64("coins", s.GetInt32("gold")); s.Remove("gold"); }) },
        RollbackAnchor = new FileSaveBackend(Path.Combine(Application.persistentDataPath, "anchor.bin")),
    });

StoreLoadResult result = save.Load();
switch (result.Status)
{
    case StoreLoadStatus.Loaded:
    case StoreLoadStatus.Empty:
        break;
    case StoreLoadStatus.Tampered:
    case StoreLoadStatus.RolledBack:
        // Already reported to DetectionHub. The store is empty: decide whether to start over,
        // restore from your server, or ask the player.
        break;
}

save.SetInt64("coins", 1500);
save.Save();
```

The format is documented in `SignedStore`'s XML docs, and a test builds a blob from that
description byte for byte. Every load verifies the HMAC before parsing anything.

### Speedhack detection

Add **MemWard/Speedhack Monitor** to a GameObject, or use the core class directly:

```csharp
var detector = new SpeedhackDetector();          // defaults: 5 s windows, ratio 0.85-1.15, 2 strikes
void Update() => detector.Sample(Time.realtimeSinceStartupAsDouble);
void OnApplicationPause(bool paused) => detector.Reset();
```

The detector compares the monotonic clock (and the engine clock you pass in) against
`DateTime.UtcNow` over multi-second windows. Frame hitches, app backgrounding (including mobile
monotonic clocks that stop during sleep), wall-clock steps and NTP slew are handled; the tests
simulate each case without sleeping. A hack toggled every other window evades the default
two-strike rule; `StrikesToDetect = 1` catches it, at the cost of more false-positive risk.

#### Checking against server time

A tool that speeds up every clock on the device, wall clock included, keeps all the local ratios
at 1. Only a clock the player does not control can catch it. If your server sends its time (a
match heartbeat, a ping reply, a state snapshot), pass it in as soon as the message arrives:

```csharp
// serverSeconds: the server's clock when it sent the message, in seconds, any origin.
void OnHeartbeat(double serverSeconds) => detector.AddServerTime(serverSeconds);

// Better, if you measure the round trip of a request the server answered:
void OnPong(double serverSeconds, double roundTripSeconds) =>
    detector.AddServerTime(serverSeconds, roundTripSeconds);
```

`SpeedhackMonitor` has the same two methods. The detector groups server samples into 10-second
windows (`ServerWindowSeconds`), keeps the least-delayed sample of each, and compares how much
monotonic time passed between those samples with how much server time passed. Network delay can
only make a sample look late, so the server time at arrival is taken to be anywhere between the
stamp and the stamp plus the latency bound (the round-trip time if you pass one, otherwise
`ServerLatencySeconds`, 0.5 s). A window only counts as a strike if the ratio is out of range for
every value in that range. Holding packets back cannot hide a speedup; it only makes the client
look further ahead. Server strikes are counted separately from wall-clock strikes but use the same
`MaxRatio`, `MinRatio`, `DetectSlowdown` and `StrikesToDetect`. Detections carry
`reference=server` (wall-clock ones carry `reference=wall`).

Gaps of more than 15 s between server samples (`MaxServerSampleGapSeconds`: lost connection,
suspended app) start over, unless the local clock ran ahead during the gap. Duplicate and
out-of-order samples are ignored. `Reset()` also drops the server reference; call it when the
client switches servers.

Measured by running the network simulator from
[`SpeedhackServerTimeTests`](tests/MemWard.Core.Tests/SpeedhackServerTimeTests.cs) over 200
random seeds per row (default options, one heartbeat per second; the round-trip time is the
one-way delay plus a second delay drawn from the same range). Honest clients, 10 minutes each:

| One-way delay | Detections, no RTT passed | Detections, RTT passed |
|---|---|---|
| 20-150 ms | 0 | 0 |
| 50 ms - 3 s (packets often reordered) | 0 | 0 |
| 50 ms, but every 7th packet 8 s late | 0 | 0 |
| 20-150 ms, 5% of packets 2-10 s late | 0 | 0 |
| 0-5 s | 6 (in 2,000 simulated minutes) | 0 |
| 0-8 s | 83 | 0 |

Time from turning a hack on to the first detection (median / slowest of 200, cut off at 300 s).
The RTT the client passes is measured with its own clock, so the hack inflates it too:

| Hack | 20-150 ms, no RTT | 20-150 ms, RTT | 50 ms - 3 s, no RTT | 50 ms - 3 s, RTT |
|---|---|---|---|---|
| 2x | 28 s / 34 s | 27 s / 34 s | 28 s / 37 s | 31 s / 62 s |
| 1.5x | 29 s / 34 s | 28 s / 34 s | 28 s / 48 s | 38 s / 168 s |
| 1.3x | 31 s / 37 s | 30 s / 36 s | 32 s / 61 s | 192 of 200 found, median 99 s |
| 1.2x | 17 of 200 found | 32 s / 39 s | 195 of 200 found, median 71 s | 18 of 200 found |
| 0.5x (slow motion) | 21 s / 27 s | 21 s / 27 s | 24 s / 32 s | 25 s / 34 s |

Without an RTT the 0.5 s latency assumption is too loose to separate 1.2x from the 1.15x limit
(`MaxRatio`) over a 10 s window. A 1.15x hack sits on that limit and was not detected in any of
the 200 runs with 20-150 ms latency. If your network can delay packets by several seconds, pass
round-trip times; if it is fast, passing them also catches smaller speedups.

### Testing your own responses

`MemWard.Testing` contains `RecordingSink`, `ManualTimeSource` and `TamperSimulator`.
`TamperSimulator` edits a protected value's private fields the way a memory editor would, so you
can unit-test what your game does on a detection.

## What is verified

- **163 tests** (xUnit + FsCheck): 156 for the core and 7 for `ProtectedVector3`. They cover
  property-based round-trips for every type, deterministic detection of any single-field edit,
  an exhaustive single-bit-flip sweep over a signed save, every truncation length, malformed but
  validly signed bodies, rollback, migration, key rotation, and simulated clocks for the speedhack
  detector (hitches, suspend, NTP steps, 1.5x to 1000x speedups, slow motion) and its
  server-time check (latency jitter, reordering, lag spikes, outages, 1.5x/2x/0.5x hacks that
  scale every local clock).
- CI on Ubuntu, Windows and macOS: build with analyzers and warnings as errors, nullable enabled,
  `dotnet format --verify-no-changes`, and a check that every package asset has a `.meta` file.
  Actions are pinned by SHA and run with `permissions: contents: read`.
- **Unity layer:** compiled in CI against hand-written reference stubs of the few
  UnityEngine/UnityEditor members it uses (see
  [`build/UnityCompileCheck`](build/UnityCompileCheck/README.md)), including the editor drawers
  and the sample. This shows the code type-checks against the API *as the stubs describe it*. It
  has **not** been run in the editor, in a player, or with IL2CPP
  ([#4](https://github.com/amandykovxd/memward/issues/4)).

## Performance

Not measured yet. A protected read is a few XORs plus a 32/64-bit hash finalizer, and a write
also draws a key from a per-thread xorshift generator. No numbers are published until they are
measured with BenchmarkDotNet ([#5](https://github.com/amandykovxd/memward/issues/5)).

## Compared with other tools

- **Anti-Cheat Toolkit** (a commercial Unity Asset Store package) and similar paid assets cover a
  broader range of detectors and have years of production use. If you need that breadth and
  support, they are likely the better choice. MemWard is a smaller, MIT-licensed, source-available
  alternative focused on three things: protected values, signed saves and clock-based speedhack
  detection. Its API, names and implementation are its own.
- **Server-side validation** is not an alternative but the real defence. MemWard only makes the
  client a little harder to tamper with and gives you telemetry.
- **Kernel/user-mode anti-cheat** (for example the author's
  [anticheat](https://github.com/amandykovxd/anticheat) telemetry project for Windows) works at the
  OS level and is a different, much heavier category.

## Roadmap

Good first issues and help wanted:

- [#4](https://github.com/amandykovxd/memward/issues/4) Verify in real Unity projects (2021.3 LTS, Unity 6, IL2CPP), *help wanted*
- [#5](https://github.com/amandykovxd/memward/issues/5) BenchmarkDotNet benchmarks, *good first issue*
- [#6](https://github.com/amandykovxd/memward/issues/6) `ProtectedVector2` and `ProtectedQuaternion`, *good first issue*
- [#7](https://github.com/amandykovxd/memward/issues/7) Optional throttling of repeated detections, *good first issue*
- [#8](https://github.com/amandykovxd/memward/issues/8) Unity Test Framework tests, *help wanted*
- [#9](https://github.com/amandykovxd/memward/issues/9) Run core tests on net8.0/Mono, *good first issue*
- [#11](https://github.com/amandykovxd/memward/issues/11) Adapter for the anticheat telemetry receiver

## Building

Requires the .NET 10 SDK (see `global.json`).

```sh
dotnet build MemWard.sln
dotnet test MemWard.sln
dotnet format MemWard.sln --verify-no-changes
python3 tools/unity_meta.py check
```

Core sources live in `Packages/com.amandykovxd.memward/Runtime/Core` and are compiled by both
Unity and `src/MemWard.Core` (`netstandard2.1`, C# 9).

## Contributing and security

See [CONTRIBUTING.md](CONTRIBUTING.md). To report a vulnerability, see [SECURITY.md](SECURITY.md).

## License

[MIT](LICENSE)
