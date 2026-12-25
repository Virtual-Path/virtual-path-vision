# PLC recipe / alarm handshake protocol

This document describes the protocol-neutral PLC layer under
`VirtualPathVision/Industrial/Plc/`. It includes an in-memory simulator, an
S7.NetPlus adapter (with selectable S7 CPU type), a Modbus RTU adapter, and the
Industrial-page PLC card. Real PLC hardware validation and Snap7 local
integration are still open; the PLC card is localized (EN/中文).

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

## Abstraction and adapters

`IPlcClient` exposes block reads/writes and memory-bit reads/writes, so the
recipe controller does not depend on a vendor SDK.

- `InMemoryPlcClient` — deterministic simulator (DB1/DB2/M10) with optional
  automatic handshake and NG simulation; used by tests and local demos.
- `S7PlcClient` — S7.NetPlus (`S7netplus` 0.20.0) adapter for S7-1200/1500/300/400/200
  (CPU type selected in the Industrial card; rack/slot/port configurable). It shares the
  same DB1/DB2/M10 map. It compiles, but has not been tested against real hardware or a
  Snap7 simulator yet.
- `ModbusRtuPlcClient` — NModbus RTU adapter (serial port + `System.IO.Ports`).
  It maps DB1/DB2 to holding registers, DB3+ to a shared data-block register range and M-bits
  to coils via configurable base addresses (`RecipeRegisterBase`, `AlarmRegisterBase`,
  `DataBlockRegisterBase`/`DataBlockRegisterStride`, `CoilBase`) through `ModbusPlcMapping`. The
  card exposes COM port, baud rate, unit ID and parity (data bits 8 / stop bits 1 defaults); the
  base addresses remain code-level options. It has not been tested against a serial PLC or a
  virtual COM loopback yet (no paired ports/hardware on the build machine).
- `ModbusTcpPlcClient` — NModbus TCP adapter implementing the same `IPlcClient` contract
  (`Industrial/Plc/ModbusTcpPlcClient.cs`, options `Ip`, `Port`, `UnitId`, `TimeoutMilliseconds`,
  register/coil bases). Connect and every request are bounded by `TimeoutMilliseconds`, reads/writes
  are serialised, and it uses the same `ModbusPlcMapping`: DB1 recipe → holding registers 0–15,
  DB2 alarms → 100–107, DB3+ (e.g. order-id/SN words) → 200 + (block−3)×100 + start, memory bits →
  coils from 1000 (M20.0 = coil 1160). It is verified over a real in-process NModbus TCP slave
  (`ModbusLoopbackTests`): `PlcResultPublisher` writes PASS/NG/RECHECK coils + ready latch +
  order-id/SN holding registers and reads them back, a 16-word recipe download and alarm read
  coexist on the same connection, and `ModbusTcpDriver` round-trips registers/coils against the
  same slave.

Planned work:

- Snap7 local integration test for the existing S7 adapter.
- Modbus RTU serial loopback (com0com / hardware) for `ModbusRtuPlcClient`.

## Inspection result binding (PASS / NG / RECHECK)

`InspectionPlcBinding` maps an inspection verdict to configurable PLC points and
`PlcResultPublisher` writes them through any `IPlcClient` (`InMemoryPlcClient`, S7, Modbus
RTU or Modbus TCP). Addresses are protocol-neutral `PlcPoint`s: `PlcPoint.Bit(byte, bit)` for
M bits and `PlcPoint.Word(block, index)` for data-block words, so the same binding works across
adapters. On Modbus, DB3+ word blocks are mapped through `DataBlockRegisterBase` /
`DataBlockRegisterStride` (defaults 200 / 100), so `DB3.DBW0/1/2` land in holding registers
200/201/202 without manual translation.

| Signal | Default point | Notes |
|---|---|---|
| PASS | M20.0 | exactly one verdict bit is active after each publish |
| NG | M20.1 | |
| RECHECK | M20.2 | manual review / recheck required |
| Result ready latch | M20.3 | cleared before the write, set after all points are stable; `ResultReadyBit = null` disables it |
| Order id low/high words | unset | optional `OrderIdLowWord` / `OrderIdHighWord` (16 or 32 bits) |
| SN word range | unset | optional `SnWordStart` + `SnWordCount` (default 8 → up to 16 ASCII chars, 2 chars per word, high byte first, zero padded) |

Publish sequence: auto-connect → clear ready → write the three verdict bits → write order/SN
words (zeroed when absent, so stale values never survive) → set ready → read all points back.
`ReadResult()` returns the readback without writing. Publishes are serialised by a
single-flight gate; order/SN word points must reference blocks that exist on the PLC (seed
`DB3` in the simulator with `SeedBlock(3, new ushort[16])`). `InspectionVerdictExtensions`
parses/formats `PASS`/`NG`/`RECHECK` (aliases `ok`, `fail`, `reject`, `review`, `quarantine`).

The default M20.0–M20.3 bytes and optional DB blocks are disjoint from the recipe/alarm
handshake (DB1, DB2, M10), so `PlcResultPublisher` coexists with `PlcRecipeController` on the
same client. Full protocol notes, binding validation rules and examples: [`FEASIBILITY.md`](FEASIBILITY.md#4-plc-result-binding).
`VirtualPathVision.Tests/PlcResultBindingTests.cs` adds 48 assertions against the in-memory
simulator (verdict sequencing, custom bindings, 32-bit order id, SN packing/truncation,
validation errors, concurrency, recipe coexistence).
`VirtualPathVision.Tests/ModbusLoopbackTests.cs` adds 37 assertions against a **real in-process
NModbus TCP slave** on a loopback socket: `ModbusTcpPlcClient` + `PlcResultPublisher` write
PASS/NG/RECHECK coils, ready latch, order-id words and SN words over Modbus TCP and read them
back, the slave's coil/holding-register store is asserted independently, recipe download +
alarms + heartbeat + result binding coexist on one connection, `ModbusTcpDriver` round-trips
registers/coils, and the in-memory PLC path is checked for parity.

## Industrial-page Modbus TCP enhancements

The same Industrial page hosts a Modbus TCP master (`Industrial/ModbusTcpDriver.cs`), separate
from the Modbus RTU `IPlcClient` adapter:

- **32-bit value layout** — `Industrial/ModbusRegisterOrder.cs` provides
  `ModbusRegisterCodec` with four layouts across two holding registers:
  `BigEndian` (ABCD), `BigEndianByteSwap` (BADC), `LittleEndianByteSwap` (CDAB) and
  `LittleEndian` (DCBA). UInt32, Int32 and Float32 split/combine helpers round-trip in all orders.
- **Driver operations** — single/batch `ReadHoldingRegisters`, `ReadHoldingRegisters32`,
  `ReadFloat32`, `WriteSingleRegister`, `WriteSingleRegister32`, `WriteFloat32`,
  `WriteMultipleRegisters` (FC16, up to 123 registers), `ReadHoldingRegistersBatch` (multiple
  address/count ranges under one lock). The UI supports U16 / U32 / F32 and the four byte
  orders for a single address; batch point tables are an API-level capability.
- Raw Modbus remains unauthenticated/unencrypted by protocol design; isolate it on a trusted
  network.

## Industrial-page OPC UA client enhancements

`Industrial/OpcUaDriver.cs` uses the OPC Foundation .NET Standard client stack:

- **Identity** — `ConfigureSecurity(username, password, policy, mode)`; username and password
  must be supplied together or both omitted. `UserIdentity` is passed when creating the session;
  the password is kept in memory only and is not logged.
- **Security policies** — `None` (default), `Basic128Rsa15`, `Basic256`, `Basic256Sha256`,
  `Aes128_Sha256_RsaOaep`, `Aes256_Sha256_RsaPss`.
- **Security modes** — `None` (default), `Sign`, `SignAndEncrypt`. Invalid names are rejected.
- **Reads/writes** — `ReadNodeAsync` / `WriteNodeAsync` for one node; `ReadNodesAsync` issues one
  batched OPC UA read for many nodes and returns `nodeId → value` strings.
- **Subscriptions** — `SubscribeAsync(nodeIds, publishingIntervalMs, callback)` creates a real
  `Subscription` + `MonitoredItem`s and delivers `(nodeId, DataValue)` changes. Calling it again
  replaces the previous subscription; disconnecting disposes it.
- **Certificate validation** — `AutoAcceptUntrustedCertificates` defaults to `true` for isolated
  line commissioning; set it to `false` to enforce the platform trust chain.
- The Industrial card exposes endpoint, username/password, security policy/mode and single-node
  read/write; batch reads and subscriptions are available through the driver API.
- **Not implemented:** an **OPC UA Server** inside Vision (requires the separate
  `OPCFoundation.NetStandard.Opc.Ua.Server` package, which is not referenced and was not
  available from the configured NuGet source). Secure connections have only been unit-tested
  for configuration validation, not against a live secured OPC UA server.
- **Other PLC protocols not implemented:** EtherNet/IP, PROFINET, Mitsubishi MC Protocol, Omron
  FINS, Beckhoff ADS and SECS/GEM.

## Tests

`VirtualPathVision.Tests/PlcTests.cs` covers the 27 PLC protocol assertions:

- 16-word recipe round-trip, validation and readback mismatch;
- successful download and readback verification;
- NG handshake without retry;
- timeout with retries and request cleanup;
- alarm word/bit parsing;
- heartbeat interval and toggle behavior;
- alarm boundary cases.

`InteropTests.cs` additionally covers the Modbus 32-bit register layouts (all four orders,
UInt32/Int32/Float32 round-trips and order parsing) and OPC UA security configuration validation.
`ModbusLoopbackTests.cs` (37 assertions) covers the real Modbus TCP loopback described above
(37 + 48 + 27 + existing Modbus codec checks in the 932-assertion suite).

Run:

```powershell
dotnet run --project VirtualPathVision.Tests/VirtualPathVision.Tests.csproj
dotnet run --project VirtualPathVision.Tests -- --only modbus   # loopback suite only
```

Current status: **protocol layer + in-memory simulator + S7.NetPlus adapter (CPU selectable) +
Modbus RTU adapter + Modbus TCP adapter (`ModbusTcpPlcClient`, loopback-verified) + Modbus TCP
32-bit/batch helpers + OPC UA client security/batch/subscription APIs + Industrial-page card +
localization + tests done (932 total assertions); real PLC/Snap7 hardware, Modbus RTU serial
loopback, live secure OPC UA server, OPC UA Server and other vendor PLC protocols are not yet
implemented/validated.**
