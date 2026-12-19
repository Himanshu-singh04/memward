# MemWard (Unity package)

Client-side anti-tamper building blocks for Unity 2021.3+:

- `ProtectedInt`, `ProtectedLong`, `ProtectedFloat`, `ProtectedDouble`, `ProtectedBool`,
  `ProtectedString`, `ProtectedVector3`: masked values that report memory edits.
- `SignedStore` with `PlayerPrefsSaveBackend` or `FileSaveBackend`: HMAC-SHA256 signed saves.
- `SpeedhackMonitor`: clock-comparison speed hack detection, optionally checked against server time.
- `DetectionHub` / `IDetectionSink`: one place to receive every detection.

These raise the cost of casual cheating; they do not stop a determined attacker. Full
documentation, threat model and benchmarks:
<https://github.com/amandykovxd/memward#readme>
