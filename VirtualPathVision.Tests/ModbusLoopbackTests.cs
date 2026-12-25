using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using NModbus;
using NModbus.Data;
using VirtualPathVision.Industrial;
using VirtualPathVision.Industrial.Plc;

namespace VirtualPathVision.Tests
{
    /// <summary>
    /// Real Modbus TCP loopback tests for the PLC result binding: an in-process NModbus TCP
    /// slave listens on 127.0.0.1, and <see cref="ModbusTcpPlcClient"/> talks to it over a real TCP
    /// socket with Modbus wire frames. Verifies <see cref="PlcResultPublisher"/> writes PASS/NG/RECHECK
    /// coils, the ready latch, order-id words and SN words to the slave's data store and reads them
    /// back, recipe/alarm blocks coexist on the same link, and <see cref="ModbusTcpDriver"/> (the
    /// Industrial-page master) round-trips registers/coils against the same slave.
    /// </summary>
    internal static class ModbusLoopbackTests
    {
        private const byte UnitId = 1;

        private static int _passed;
        private static int _failed;

        public static int Run()
        {
            Console.WriteLine("=== Modbus TCP loopback tests (real NModbus slave) ===");
            _passed = 0;
            _failed = 0;

            Case("address mapping", Mapping_DefaultsAndBounds);
            Case("client options / guard states", Options_AndGuardStates);
            Case("result binding over Modbus TCP", ResultBinding_WritesAndReadsBackOverWire);
            Case("recipe + alarms + result binding on one link", RecipeAlarmsAndBinding_CoexistOnWire);
            Case("ModbusTcpDriver loopback", IndustrialModbusTcpDriver_RoundTripsOverWire);
            Case("memory PLC parity", MemoryPlc_BindingPathParity);
            Case("unreachable slave fails gracefully", UnreachableSlave_FailsGracefully);

            Console.WriteLine($"=== Modbus TCP loopback tests: {_passed} passed, {_failed} failed ===");
            return _failed == 0 ? 0 : 1;
        }

        // ───────────────────────────── harness ─────────────────────────────

        private static void Case(string label, Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                Check($"{label}: completed without exception", false, $"{ex.GetType().Name}: {ex.Message}");
            }
        }

        private static void Check(string name, bool condition, string detail = "")
        {
            if (condition)
            {
                _passed++;
                Console.WriteLine($"  PASS  {name}" + (detail.Length > 0 ? $"  ({detail})" : ""));
            }
            else
            {
                _failed++;
                Console.WriteLine($"  FAIL  {name}" + (detail.Length > 0 ? $"  ({detail})" : ""));
            }
        }

        private static bool Throws<T>(Action action) where T : Exception
        {
            try
            {
                action();
                return false;
            }
            catch (T)
            {
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static void Await(Task task) => task.ConfigureAwait(false).GetAwaiter().GetResult();
        private static T Await<T>(Task<T> task) => task.ConfigureAwait(false).GetAwaiter().GetResult();

        // ───────────────────────────── in-process Modbus TCP slave ─────────────────────────────

        /// <summary>NModbus TCP slave listening on an ephemeral loopback port with an inspectable data store.</summary>
        private sealed class ModbusTcpLoopbackSlave : IDisposable
        {
            private readonly TcpListener _listener;
            private readonly IModbusTcpSlaveNetwork _network;
            private readonly CancellationTokenSource _cts = new();
            private readonly Task _listenTask;
            private bool _disposed;

            public int Port { get; }
            public DefaultSlaveDataStore Store { get; } = new();

            public ModbusTcpLoopbackSlave(byte unitId = UnitId)
            {
                _listener = new TcpListener(IPAddress.Loopback, 0);
                _listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                _listener.Start();
                Port = ((IPEndPoint)_listener.LocalEndpoint).Port;

                var factory = new ModbusFactory();
                _network = factory.CreateSlaveNetwork(_listener);
                _network.AddSlave(factory.CreateSlave(unitId, Store));
                _listenTask = Task.Run(async () =>
                {
                    try { await _network.ListenAsync(_cts.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { }
                    catch (ObjectDisposedException) { }
                    catch (SocketException) { }
                });
            }

            public bool Coil(ushort address) => Store.CoilDiscretes.ReadPoints(address, 1)[0];

            public bool[] Coils(ushort address, ushort count) => Store.CoilDiscretes.ReadPoints(address, count);

            public ushort Register(ushort address) => Store.HoldingRegisters.ReadPoints(address, 1)[0];

            public ushort[] Registers(ushort address, ushort count) => Store.HoldingRegisters.ReadPoints(address, count);

            public void SeedRegisters(ushort address, params ushort[] words)
                => Store.HoldingRegisters.WritePoints(address, words);

            public void SeedCoil(ushort address, bool value)
                => Store.CoilDiscretes.WritePoints(address, new[] { value });

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                try { _cts.Cancel(); } catch { }
                try { _listener.Stop(); } catch { }
                try { _network.Dispose(); } catch { }
                try { _listenTask.Wait(3000); } catch { }
                try { _cts.Dispose(); } catch { }
            }
        }

        // Addresses derived from the defaults: M20.0..M20.3 = coils 1160..1163, DB1 = 0..15, DB2 = 100..107, DB3 = 200+.
        private const ushort PassCoil = 1160;
        private const ushort NgCoil = 1161;
        private const ushort RecheckCoil = 1162;
        private const ushort ReadyCoil = 1163;
        private const ushort OrderLowRegister = 200;
        private const ushort OrderHighRegister = 201;
        private const ushort SnStartRegister = 202;

        private static InspectionPlcBinding OrderSnBinding() => new()
        {
            OrderIdLowWord = PlcPoint.Word(3, 0),
            OrderIdHighWord = PlcPoint.Word(3, 1),
            SnWordStart = PlcPoint.Word(3, 2),
            SnWordCount = 8
        };

        private static ModbusTcpPlcClientOptions ClientOptions(int port) => new()
        {
            Ip = "127.0.0.1",
            Port = port,
            UnitId = UnitId,
            TimeoutMilliseconds = 3000
        };

        // ───────────────────────────── cases ─────────────────────────────

        private static void Mapping_DefaultsAndBounds()
        {
            Check("map: DB1 recipe -> holding registers 0..15",
                ModbusPlcMapping.BlockAddress(1, 0, 16, 0, 100) == 0 &&
                ModbusPlcMapping.BlockAddress(1, 5, 2, 0, 100) == 5);
            Check("map: DB2 alarms -> holding registers 100..107",
                ModbusPlcMapping.BlockAddress(2, 0, 8, 0, 100) == 100 &&
                ModbusPlcMapping.BlockAddress(2, 3, 1, 0, 100) == 103);
            Check("map: DB3+ data blocks use dataBlockRegisterBase + stride",
                ModbusPlcMapping.BlockAddress(3, 0, 8, 0, 100) == 200 &&
                ModbusPlcMapping.BlockAddress(3, 2, 8, 0, 100) == 202 &&
                ModbusPlcMapping.BlockAddress(4, 0, 1, 0, 100) == 300,
                $"DB3={ModbusPlcMapping.BlockAddress(3, 0, 8, 0, 100)} DB4={ModbusPlcMapping.BlockAddress(4, 0, 1, 0, 100)}");
            Check("map: custom bases/strides are honoured",
                ModbusPlcMapping.BlockAddress(3, 1, 2, 1000, 1100, 2000, 16) == 2001 &&
                ModbusPlcMapping.BlockAddress(5, 0, 1, 1000, 1100, 2000, 16) == 2032);
            Check("map: M20.0 -> coil 1160, M20.3 -> 1163, M10.0 -> 1080, M255.7 -> 3047",
                ModbusPlcMapping.CoilAddress(20, 0) == 1160 && ModbusPlcMapping.CoilAddress(20, 3) == 1163 &&
                ModbusPlcMapping.CoilAddress(10, 0) == 1080 && ModbusPlcMapping.CoilAddress(255, 7) == 3047);
            Check("map: invalid blocks/ranges/bits rejected",
                Throws<ArgumentOutOfRangeException>(() => ModbusPlcMapping.BlockAddress(0, 0, 1, 0, 100)) &&
                Throws<ArgumentOutOfRangeException>(() => ModbusPlcMapping.BlockAddress(-1, 0, 1, 0, 100)) &&
                Throws<ArgumentOutOfRangeException>(() => ModbusPlcMapping.BlockAddress(1, -1, 1, 0, 100)) &&
                Throws<ArgumentOutOfRangeException>(() => ModbusPlcMapping.BlockAddress(1, 0, 1, 65535, 100)) &&
                Throws<ArgumentOutOfRangeException>(() => ModbusPlcMapping.BlockAddress(3, 0, 1, 0, 100, 200, 0)) &&
                Throws<ArgumentOutOfRangeException>(() => ModbusPlcMapping.CoilAddress(256, 0)) &&
                Throws<ArgumentOutOfRangeException>(() => ModbusPlcMapping.CoilAddress(20, 8)) &&
                Throws<ArgumentOutOfRangeException>(() => ModbusPlcMapping.CoilAddress(-1, 0)));
        }

        private static void Options_AndGuardStates()
        {
            Check("options: valid defaults pass; TCP IP/port/timeout/stride validated",
                !Throws<Exception>(() => new ModbusTcpPlcClientOptions().Validate()) &&
                Throws<ArgumentException>(() => new ModbusTcpPlcClientOptions { Ip = "not-an-ip" }.Validate()) &&
                Throws<ArgumentOutOfRangeException>(() => new ModbusTcpPlcClientOptions { Port = 0 }.Validate()) &&
                Throws<ArgumentOutOfRangeException>(() => new ModbusTcpPlcClientOptions { Port = 70000 }.Validate()) &&
                Throws<ArgumentOutOfRangeException>(() => new ModbusTcpPlcClientOptions { TimeoutMilliseconds = 0 }.Validate()) &&
                Throws<ArgumentOutOfRangeException>(() => new ModbusTcpPlcClientOptions { DataBlockRegisterStride = 0 }.Validate()));
            Check("options: RTU options expose the same DB1/DB2/DB3+ and coil defaults",
                new ModbusRtuPlcClientOptions().RecipeRegisterBase == 0 &&
                new ModbusRtuPlcClientOptions().AlarmRegisterBase == 100 &&
                new ModbusRtuPlcClientOptions().DataBlockRegisterBase == 200 &&
                new ModbusRtuPlcClientOptions().DataBlockRegisterStride == 100 &&
                new ModbusRtuPlcClientOptions().CoilBase == 1000 &&
                Throws<ArgumentOutOfRangeException>(() => new ModbusRtuPlcClientOptions { DataBlockRegisterStride = 0 }.Validate()));

            using var client = new ModbusTcpPlcClient(new ModbusTcpPlcClientOptions { Port = 502, TimeoutMilliseconds = 200 });
            Check("guard: op before connect throws InvalidOperationException",
                client.State == DeviceDriverState.Disconnected &&
                Throws<InvalidOperationException>(() => client.ReadBlock(1, 0, 1)) &&
                Throws<InvalidOperationException>(() => client.ReadBit(20, 0)) &&
                Throws<InvalidOperationException>(() => client.WriteBit(20, 0, true)));
            client.Dispose();
            Check("guard: disposed client rejects connect/reads",
                Throws<ObjectDisposedException>(() => Await(client.ConnectAsync())) &&
                Throws<ObjectDisposedException>(() => client.ReadBlock(1, 0, 1)));
        }

        private static void ResultBinding_WritesAndReadsBackOverWire()
        {
            using var slave = new ModbusTcpLoopbackSlave();
            var binding = OrderSnBinding().Validate();
            using var client = new ModbusTcpPlcClient(ClientOptions(slave.Port));
            var publisher = new PlcResultPublisher(client, binding);

            var states = new List<DeviceDriverState>();
            client.OnStateChanged += s => { lock (states) states.Add(s); };

            // ── PASS with order id + SN ──
            PlcPublishedResult pass = Await(publisher.PublishAsync(InspectionVerdict.Pass, 0x00012345, "SN-ABC123"));
            Check("wire pass: connect + publish reaches Connected and returns verified readback",
                client.State == DeviceDriverState.Connected && pass.Readback.Verdict == InspectionVerdict.Pass &&
                pass.Readback.HasSingleVerdict && pass.Readback.Ready &&
                pass.Readback.OrderId == 0x00012345 && pass.Readback.Sn == "SN-ABC123" && pass.WriteOperations == 8,
                $"writes={pass.WriteOperations} order=0x{pass.Readback.OrderId:X} sn={pass.Readback.Sn}");
            Check("wire pass: slave coils hold PASS=1, NG=0, RECHECK=0, READY=1",
                slave.Coils(PassCoil, 4).SequenceEqual(new[] { true, false, false, true }),
                string.Join(",", slave.Coils(PassCoil, 4)));
            ushort[] snWords = InspectionPlcBinding.EncodeSn("SN-ABC123", 8).Select(w => w).ToArray();
            Check("wire pass: slave holding registers hold order id words 0x2345/0x0001 and SN words",
                slave.Register(OrderLowRegister) == 0x2345 && slave.Register(OrderHighRegister) == 0x0001 &&
                slave.Registers(SnStartRegister, 8).SequenceEqual(snWords) &&
                slave.Register(SnStartRegister) == 0x534E && slave.Register(SnStartRegister + 1) == 0x2D41,
                $"reg200=0x{slave.Register(OrderLowRegister):X4} reg201=0x{slave.Register(OrderHighRegister):X4} sn0=0x{slave.Register(SnStartRegister):X4}");
            Check("wire pass: state events observed Connecting then Connected",
                states.SequenceEqual(new[] { DeviceDriverState.Connecting, DeviceDriverState.Connected }),
                string.Join(",", states));

            // ── NG without order/SN clears stale words ──
            PlcPublishedResult ng = Await(publisher.PublishAsync(InspectionVerdict.Ng));
            Check("wire ng: slave coils flip to NG with READY kept set",
                slave.Coils(PassCoil, 4).SequenceEqual(new[] { false, true, false, true }) &&
                ng.Readback.Verdict == InspectionVerdict.Ng && !ng.Readback.PassBit && ng.Readback.NgBit &&
                !ng.Readback.RecheckBit && ng.Readback.Ready);
            Check("wire ng: absent order/SN zero the previous holding-register words",
                slave.Registers(OrderLowRegister, 2).All(w => w == 0) &&
                slave.Registers(SnStartRegister, 8).All(w => w == 0) &&
                ng.Readback.OrderId == 0 && ng.Readback.Sn == "",
                $"order={ng.Readback.OrderId} sn='{ng.Readback.Sn}'");

            // ── RECHECK with 32-bit order id (high word) and one-character SN ──
            PlcPublishedResult recheck = Await(publisher.PublishAsync(InspectionVerdict.Recheck, 0x00020003, "Z"));
            ushort[] zWords = InspectionPlcBinding.EncodeSn("Z", 8);
            Check("wire recheck: slave coils show RECHECK only, ready set",
                slave.Coils(PassCoil, 4).SequenceEqual(new[] { false, false, true, true }) &&
                recheck.Readback.Verdict == InspectionVerdict.Recheck &&
                recheck.Readback.ActiveVerdictBits == 1);
            Check("wire recheck: 32-bit order id splits across low/high registers and SN is padded",
                slave.Register(OrderLowRegister) == 0x0003 && slave.Register(OrderHighRegister) == 0x0002 &&
                slave.Registers(SnStartRegister, 8).SequenceEqual(zWords) &&
                slave.Register(SnStartRegister) == 0x5A00 &&
                recheck.Readback.OrderId == 0x00020003 && recheck.Readback.Sn == "Z");

            // ── fresh publisher + fresh connection reads the same state back over the wire ──
            Check("wire: ReadResult matches the last publish readback",
                publisher.ReadResult() == recheck.Readback);
            using (var secondClient = new ModbusTcpPlcClient(ClientOptions(slave.Port)))
            {
                var secondPublisher = new PlcResultPublisher(secondClient, binding);
                Await(secondClient.ConnectAsync());
                Check("wire: a second connection reads back the same verdict/order/SN",
                    secondPublisher.ReadResult() == recheck.Readback);
            }

            // ── direct IPlcClient block/bit writes over the wire are visible in the slave store ──
            client.WriteBlock(3, 10, new ushort[] { 0xBEEF, 0xCAFE });
            client.WriteBit(30, 5, true);
            Check("wire: raw block/bit writes land at mapped registers/coils",
                slave.Registers(210, 2).SequenceEqual(new ushort[] { 0xBEEF, 0xCAFE }) &&
                ModbusPlcMapping.CoilAddress(30, 5) == 1245 && slave.Coil(1245) &&
                client.ReadBlock(3, 10, 2).SequenceEqual(new ushort[] { 0xBEEF, 0xCAFE }) &&
                client.ReadBit(30, 5));
        }

        private static void RecipeAlarmsAndBinding_CoexistOnWire()
        {
            using var slave = new ModbusTcpLoopbackSlave();
            // PLC-side ladder for the M10 handshake: ack+complete while M10.0 is set, clear when released.
            using var ladderCts = new CancellationTokenSource();
            Task ladder = Task.Run(async () =>
            {
                ushort request = ModbusPlcMapping.CoilAddress(PlcMemoryMap.HandshakeByte, PlcMemoryMap.RequestBit);
                ushort ack = ModbusPlcMapping.CoilAddress(PlcMemoryMap.HandshakeByte, PlcMemoryMap.AcknowledgeBit);
                ushort complete = ModbusPlcMapping.CoilAddress(PlcMemoryMap.HandshakeByte, PlcMemoryMap.CompleteBit);
                ushort ng = ModbusPlcMapping.CoilAddress(PlcMemoryMap.HandshakeByte, PlcMemoryMap.NgBit);
                while (!ladderCts.IsCancellationRequested)
                {
                    bool requested = slave.Coil(request);
                    if (requested && !slave.Coil(ack))
                    {
                        slave.SeedCoil(ack, true);
                        slave.SeedCoil(ng, false);
                        slave.SeedCoil(complete, true);
                    }
                    else if (!requested && (slave.Coil(ack) || slave.Coil(complete) || slave.Coil(ng)))
                    {
                        slave.SeedCoil(ack, false);
                        slave.SeedCoil(complete, false);
                        slave.SeedCoil(ng, false);
                    }
                    try { await Task.Delay(5, ladderCts.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { break; }
                }
            });

            using (var client = new ModbusTcpPlcClient(ClientOptions(slave.Port)))
            {
                var controller = new PlcRecipeController(client, new PlcRecipeControllerOptions
                {
                    HandshakeTimeout = TimeSpan.FromSeconds(3),
                    PollInterval = TimeSpan.FromMilliseconds(20),
                    IdleTimeout = TimeSpan.FromMilliseconds(500),
                    MaxAttempts = 1,
                    HeartbeatInterval = TimeSpan.FromMilliseconds(50)
                });

                var recipe = new PlcRecipe("wire-recipe", 42, 7, Enumerable.Range(100, PlcMemoryMap.RecipeParameterCount).Select(i => (ushort)i));
                PlcCycleResult result = Await(controller.DownloadRecipeAsync(recipe));
                Check("recipe wire: 16-word recipe downloads over DB1 holding registers and verifies",
                    result.Success && result.Outcome == PlcCycleOutcome.Ok && result.Attempts == 1 &&
                    recipe.MatchesRegisters(result.ReadBackWords) &&
                    slave.Registers(0, 16).SequenceEqual(recipe.ToRegisters()),
                    $"outcome={result.Outcome} attempts={result.Attempts}");
                Check("recipe wire: M10.0 coil returns to 0 and PLC ladder cleared ack/complete",
                    !client.ReadBit(PlcMemoryMap.HandshakeByte, PlcMemoryMap.RequestBit) &&
                    !slave.Coil(ModbusPlcMapping.CoilAddress(PlcMemoryMap.HandshakeByte, PlcMemoryMap.AcknowledgeBit)) &&
                    !slave.Coil(ModbusPlcMapping.CoilAddress(PlcMemoryMap.HandshakeByte, PlcMemoryMap.CompleteBit)));

                slave.SeedRegisters(100, 0x0009, 0x8000); // DB2 alarms: bits 0 and 3 -> codes 0,3; bit 15 of word 1 -> code 31
                PlcAlarmSnapshot alarms = controller.ReadAlarms();
                Check("alarm wire: DB2 holding registers decode to active alarm bits",
                    alarms.ActiveCount == 3 && alarms.Active.Select(a => a.Code).OrderBy(c => c).SequenceEqual(new[] { 0, 3, 31 }),
                    $"codes={string.Join(",", alarms.Active.Select(a => a.Code))}");

                Check("heartbeat wire: M10.4 toggles on the real coil map",
                    controller.HeartbeatTick() && slave.Coil(ModbusPlcMapping.CoilAddress(PlcMemoryMap.HandshakeByte, PlcMemoryMap.HeartbeatBit)) &&
                    !controller.HeartbeatTick() &&
                    controller.HeartbeatTick(DateTimeOffset.UtcNow.AddMilliseconds(200)) &&
                    !slave.Coil(ModbusPlcMapping.CoilAddress(PlcMemoryMap.HandshakeByte, PlcMemoryMap.HeartbeatBit)));

                var binding = OrderSnBinding().Validate();
                var publisher = new PlcResultPublisher(client, binding);
                PlcPublishedResult published = Await(publisher.PublishAsync(InspectionVerdict.Ng, 0x00ABCDEF, "SN-COEXIST"));
                Check("coexist wire: result publish after recipe download writes coils + DB3 words",
                    published.Readback.Verdict == InspectionVerdict.Ng &&
                    published.Readback.OrderId == 0x00ABCDEF && published.Readback.Sn == "SN-COEXIST" &&
                    slave.Coils(PassCoil, 4).SequenceEqual(new[] { false, true, false, true }) &&
                    slave.Register(OrderLowRegister) == 0xCDEF && slave.Register(OrderHighRegister) == 0x00AB,
                    $"order=0x{published.Readback.OrderId:X} sn={published.Readback.Sn}");
                Check("coexist wire: DB1 recipe words and DB2 alarm words are untouched by the result publish",
                    slave.Registers(0, 16).SequenceEqual(recipe.ToRegisters()) && controller.ReadRecipe().MatchesRegisters(recipe.ToRegisters()) &&
                    slave.Register(100) == 0x0009 && slave.Register(101) == 0x8000);
            }

            ladderCts.Cancel();
            try { ladder.Wait(2000); } catch { }
        }

        private static void IndustrialModbusTcpDriver_RoundTripsOverWire()
        {
            using var slave = new ModbusTcpLoopbackSlave();
            using var driver = new ModbusTcpDriver("127.0.0.1", slave.Port, UnitId) { TimeoutMilliseconds = 3000 };
            Check("driver: connects over loopback", Await(driver.ConnectAsync()) && driver.State == DeviceDriverState.Connected);

            driver.WriteMultipleRegisters(500, new ushort[] { 0x1234, 0xABCD, 0x0001 });
            Check("driver: FC16 multiple write lands in the slave holding registers",
                slave.Registers(500, 3).SequenceEqual(new ushort[] { 0x1234, 0xABCD, 0x0001 }));
            Check("driver: FC03 read returns the same registers and 32-bit word orders decode on the wire",
                driver.ReadHoldingRegisters(500, 3).SequenceEqual(new ushort[] { 0x1234, 0xABCD, 0x0001 }) &&
                driver.ReadHoldingRegisters32(500, ModbusRegisterOrder.BigEndian) == 0x1234ABCD &&
                driver.ReadHoldingRegisters32(500, ModbusRegisterOrder.LittleEndian) == 0xCDAB3412 &&
                driver.ReadHoldingRegisters32(500, ModbusRegisterOrder.BigEndianByteSwap) == 0x3412CDAB &&
                driver.ReadHoldingRegisters32(500, ModbusRegisterOrder.LittleEndianByteSwap) == 0xABCD1234);

            driver.WriteFloat32(510, 12.5f, ModbusRegisterOrder.LittleEndian);
            driver.WriteSingleRegister(520, 0xFFFF);
            Check("driver: float32 and single-register writes round-trip over the wire",
                Math.Abs(driver.ReadFloat32(510, ModbusRegisterOrder.LittleEndian) - 12.5f) < 1e-6f &&
                driver.ReadHoldingRegisters(520, 1)[0] == 0xFFFF);

            driver.WriteSingleCoil(1160, true);
            driver.WriteSingleCoil(1161, false);
            Check("driver: coil write/read visible in slave store (same map as PLC result binding)",
                slave.Coil(1160) && !slave.Coil(1161) &&
                driver.ReadCoils(1160, 2).SequenceEqual(new[] { true, false }));

            ushort[][] batch = driver.ReadHoldingRegistersBatch(new (ushort, ushort)[] { (500, 2), (520, 1) });
            Check("driver: batch read returns each requested range",
                batch.Length == 2 && batch[0].SequenceEqual(new ushort[] { 0x1234, 0xABCD }) && batch[1][0] == 0xFFFF);

            driver.Disconnect();
            Check("driver: disconnect flips state and rejects later reads",
                driver.State == DeviceDriverState.Disconnected && Throws<InvalidOperationException>(() => driver.ReadHoldingRegisters(500, 1)));
        }

        private static void MemoryPlc_BindingPathParity()
        {
            // The in-memory simulator path stays covered by PlcResultBindingTests (48 assertions);
            // here we assert it still produces the same verdict/order/SN semantics as the wire test.
            using var plc = new InMemoryPlcClient();
            plc.SeedBlock(3, new ushort[16]);
            var publisher = new PlcResultPublisher(plc, OrderSnBinding().Validate());
            PlcPublishedResult wired = PlcPublishedResultForMemoryPublisher(publisher);
            Check("memory parity: in-memory PLC yields the same readback semantics as the Modbus TCP slave",
                wired.Verdict == InspectionVerdict.Pass && wired.Readback.Verdict == InspectionVerdict.Pass &&
                wired.Readback.OrderId == 0x00012345 && wired.Readback.Sn == "SN-ABC123" &&
                wired.Readback.Ready && wired.WriteOperations == 8 && plc.ReadBit(20, 0) && plc.ReadBit(20, 3) && !plc.ReadBit(20, 1));
        }

        private static PlcPublishedResult PlcPublishedResultForMemoryPublisher(PlcResultPublisher publisher)
            => publisher.Publish(InspectionVerdict.Pass, 0x00012345, "SN-ABC123");

        private static void UnreachableSlave_FailsGracefully()
        {
            // Port 1 on loopback is closed: connect must fail within the short timeout without throwing.
            using var client = new ModbusTcpPlcClient(new ModbusTcpPlcClientOptions { Ip = "127.0.0.1", Port = 1, TimeoutMilliseconds = 600 });
            var errors = new List<string>();
            var states = new List<DeviceDriverState>();
            client.OnError += m => { lock (errors) errors.Add(m); };
            client.OnStateChanged += s => { lock (states) states.Add(s); };

            var sw = System.Diagnostics.Stopwatch.StartNew();
            bool connected = Await(client.ConnectAsync());
            sw.Stop();
            Check("failure: refused connection returns false quickly, state Failed and OnError raised",
                !connected && client.State == DeviceDriverState.Failed && sw.ElapsedMilliseconds < 5000 &&
                errors.Count == 1 && states.Contains(DeviceDriverState.Connecting) && states[^1] == DeviceDriverState.Failed,
                $"ms={sw.ElapsedMilliseconds} state={client.State} errors={errors.Count}");
            Check("failure: publisher surfaces connect failure as InvalidOperationException",
                Throws<InvalidOperationException>(() => publisherConnect(client)));
        }

        private static void publisherConnect(ModbusTcpPlcClient client)
        {
            var publisher = new PlcResultPublisher(client, OrderSnBinding().Validate());
            publisher.Publish(InspectionVerdict.Pass);
        }
    }
}
