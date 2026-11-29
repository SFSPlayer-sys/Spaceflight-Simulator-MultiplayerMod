# Protocol comparison: Multiplayer-SFS 0.4.5 vs BetterSFSMultiplayer 0.7.1

## Summary

| Item | This project | BetterSFSMultiplayer 0.7.1 |
|---|---:|---:|
| Mod version | 0.5.0 | 0.7.1 |
| Server version | 0.5.0 | 0.6.3 |
| Protocol version | 7 (server also accepts 4) | 7 |
| Lidgren application ID | `multiplayersfs` | `multiplayersfs` |
| Default port | 9806 | 9806 |
| Minimum SFS version | 1.5.10.2 | 1.5.10.2 |

The two protocols are **not wire-compatible as-is**. The handshake still succeeds because both sides only log a warning on protocol mismatch.

## Packet IDs

IDs `0–29` are identical and retain the same order. BetterSFSMultiplayer appends:

| ID | Packet | Payload |
|---:|---|---|
| 30 | `ResyncRequest` | `i32 RocketId`, `string Reason` |
| 31 | `UpdatePartHeat` | `f64 WorldTime`, `i32 RocketId`, `u16 Count`, repeated `i32 PartId`, `f32 Temperature` |
| 32 | `StructureCheck` | `i32 RocketId`, `u32 Hash` |
| 33 | `WorldManifest` | `u16 Count`, repeated `i32 RocketId` |

## Existing packet change

Only `UpdateRocketPrimary` changed:

```text
This project:
WorldTime, RocketId, NetLocation, Rotation, AngularVelocity

BetterSFSMultiplayer:
WorldTime, RocketId, NetLocation, Rotation, AngularVelocity,
HasPrevious,
[PreviousWorldTime, PreviousLocation, PreviousRotation, PreviousAngularVelocity]
```

`HasPrevious` is always present. A protocol-4 client sending to a protocol-7 server causes the server to read beyond the packet.

All other existing packet payloads are unchanged, including:

- join request/response hail messages
- discovery response
- rocket/part/joint/stage full state
- module updates
- timewarp packets
- planets-pack packets
- chat/player/control packets

## Transport differences

This project sends all normal packets as `ReliableOrdered` on channel `0`.

BetterSFSMultiplayer adds channel `1` and sends these as `UnreliableSequenced`:

- `UpdateRocketPrimary`
- `UpdateRocketSecondary`
- `UpdatePartHeat`
- `StructureCheck`

Everything else remains reliable ordered on channel `0`.

## Behavioral differences

BetterSFSMultiplayer protocol 7 also adds:

- full-world and single-rocket resync
- periodic world manifests
- part structure fingerprints
- live part heat synchronization
- previous primary samples
- adaptive interpolation and starvation recovery
- clock offset/rate trimming instead of hard time assignment
- scene-ready rocket lifecycle guards
- authority hysteresis and unchanged-set suppression

The world-save format, `RocketState`, `PartState`, `NetLocation`, and timewarp voting protocol are otherwise the same.

## Compatibility conclusion

- Updating only `ProtocolVersion = 7` is insufficient.
- Cross-version connections may appear to succeed but will break on primary rocket updates.
- Full protocol-7 support requires the four new packets, the extended primary packet, channel-aware send/relay methods, resync/manifest handlers, and client interpolation/lifecycle changes.
- This project now uses protocol 7 by default and implements a dual-stack server: protocol 4 clients remain supported through per-connection primary-packet conversion, while protocol 7-only packets are withheld from them.
