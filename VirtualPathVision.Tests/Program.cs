using System;

namespace VirtualPathVision.Tests
{
    /// <summary>
    /// 产线链路测试入口。
    /// </summary>
    /// <remarks>
    /// 刻意不使用 xunit：本工程的测试针对的是时序与协议行为，
    /// 用裸断言 + 明确的退出码更便于在 CI 与本地直接跑
    /// （<c>dotnet run --project VirtualPathVision.Tests</c>）。
    /// <para>可选参数 <c>--only load|modbus|ui|localization</c> 只运行指定补充套件（供
    /// <c>scripts/verify-camerabridge-load.ps1</c> 等按需调用）；不带参数时运行全部套件。</para>
    /// </remarks>
    internal static class Program
    {
        private static int Main(string[] args)
        {
            string? only = null;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--only" && i + 1 < args.Length) only = args[i + 1];
                else if (args[i].StartsWith("--only=", StringComparison.Ordinal)) only = args[i]["--only=".Length..];
            }

            if (only != null)
            {
                switch (only.Trim().ToLowerInvariant())
                {
                    case "load":
                    case "camerabridgeload":
                    case "camerabridgeloadtests":
                        Console.WriteLine("=== camera bridge sustain / load tests only (--only load) ===");
                        return CameraBridgeLoadTests.Run();
                    case "modbus":
                    case "modbusloopback":
                    case "modbusloopbacktests":
                        return ModbusLoopbackTests.Run();
                    case "ui":
                    case "uismoke":
                    case "uismoketests":
                        return UiSmokeTests.Run();
                    case "loc":
                    case "localization":
                    case "localizationparity":
                    case "localizationparitytests":
                        return LocalizationParityTests.Run();
                    default:
                        Console.WriteLine($"Unknown --only suite '{only}'. Supported: load, modbus, ui, localization.");
                        return 2;
                }
            }

            Console.WriteLine("=== production line pipeline tests ===");
            return ProductionLineTests.Run() | InspectionTests.Run() | ImageProcessingTests.Run()
                | PlcTests.Run() | Vision3DTests.Run()
                | IntegrationTests.Run() | InteropTests.Run() | CloudTests.Run()
                | CameraBridgeTests.Run() | FeasibilityTests.Run() | PlcResultBindingTests.Run() | MultiCameraTests.Run()
                | LiveCameraBridgeTests.Run() | CameraBridgeLoadTests.Run() | ModbusLoopbackTests.Run()
                | UiControllersTests.Run() | UiSmokeTests.Run() | LocalizationParityTests.Run();
        }
    }
}
