# PLC recipe / alarm handshake protocol

This document describes the protocol-neutral PLC layer added under
`VirtualPathVision/Industrial/Plc/`. It is implemented and tested against an
in-memory PLC simulator; a real S7 or Modbus RTU adapter is the next step.

## Memory layout (S7-style)

| Area | Address | Length | Purpose |
|---|---|---|---|
| DB1 | word 0 | 1 | Recipe ID |
| DB1 | word 1 | 1 | Recipe version |
| DB1 | words 2..15 | 14 | Recipe parameters |
| DB2 | words 0..7 | 8 | Alarm words; bit `word * 16 + bit` is the alarm code |
| M10.0 | bit 0 | 1 | Request (vision → PLC) |
| M10.1 | bit 1 | 1 | Acknowledge (PLC → vision) |
| M10.2 | bit 2 | 1 | Complete (PLC → vision) |
| M10.3 | bit 3 | 1 | NG (PLC → vision) |
| M10.4 | bit 4 | 1 | Heartbeat toggle (vision → PLC) |

Constants are in `PlcMemoryMap`; the alarm code mapping is implemented by
`PlcAlarmSnapshot.FromWords`.

## Recipe download sequence

1. Validate the 16-word recipe (`RecipeId`, `Version`, 14 parameters).
2. Write DB1 words 0..15.
3. Set `M10.0` (Request).
4. Wait for `M10.1` (Acknowledge) and either `M10.2` (Complete) or `M10.3` (NG).
5. On Complete, read DB1 back and compare all 16 words.
6. Clear `M10.0`.
7. On timeout, clear the request, wait for idle bits, and retry up to
   `MaxAttempts`. On NG, fail without retrying.

`PlcRecipeController.DownloadRecipeAsync` implements this flow with:
- handshake timeout / poll interval / idle timeout;
- retry on timeout or transport exceptions;
- readback verification (`PlcCycleOutcome.RecipeMismatch`);
- a single-flight gate (`PlcCycleOutcome.Busy`) so two recipes cannot overlap;
- best-effort request cleanup on cancellation and error paths.

`ReadAlarms()` reads DB2 and returns the active alarm bits. `HeartbeatTick()`
toggles `M10.4` at most once per configured heartbeat interval.

## Abstraction

`IPlcClient` exposes block reads/writes and memory-bit reads/writes, so the
recipe controller does not depend on a vendor SDK. Current implementations:

- `InMemoryPlcClient` — deterministic simulator (DB1/DB2/M10) with optional
  automatic handshake and NG simulation; used by tests and local demos.

Planned adapters:

- S7 (S7.NetPlus or Sharp7) with Snap7 simulator on a development machine;
- Modbus RTU via NModbus + SerialPort.

## Tests

`VirtualPathVision.Tests/PlcTests.cs` covers:

- 16-word recipe round-trip, validation and readback mismatch;
- successful download and readback verification;
- NG handshake without retry;
- timeout with retries and request cleanup;
- alarm word/bit parsing;
- heartbeat interval and toggle behavior.

Run:

```powershell
dotnet run --project VirtualPathVision.Tests/VirtualPathVision.Tests.csproj
```

Current status: **protocol layer + simulator + tests done; real S7/RTU adapter
and UI tab are not yet implemented.**
