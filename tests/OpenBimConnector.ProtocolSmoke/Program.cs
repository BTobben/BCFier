using System;
using System.IO;
using Bcfier.OpenBim.Revit2024;

internal static class Program
{
    private static int Main(string[] args)
    {
        if (args.Length != 1 || !File.Exists(args[0]))
        {
            Console.Error.WriteLine("Pass the full path to the fake MCP executable built from this repository.");
            return 2;
        }
        try
        {
            var paths = new[] { @"C:\Test Model\host.ifc", @"C:\Test Model\bouwkundig-één.ifc" };
            Expect(args[0], paths, "ok", null);
            Expect(args[0], paths, "old", "batch federation");
            Expect(args[0], paths, "error", "synthetic load failure");
            Expect(args[0], paths, "partial", "model list differs");
            LogicTests.Run();
            SourcePreflightTests.Run();
            NativeCacheTests.Run();
            PreflightPerformanceTests.Run();
            DiagnosticTests.Run();
            ExportPolicyTests.Run();
            IfcSetupPolicyTests.Run();
            FederationSmoke.Run(args[0]);
            Console.WriteLine("All protocol and logic smoke tests passed.");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        finally { Environment.SetEnvironmentVariable("BCFIER_FAKE_MODE", null); }
    }

    private static void Expect(string executable, string[] paths, string mode, string expectedError)
    {
        Environment.SetEnvironmentVariable("BCFIER_FAKE_MODE", mode);
        try
        {
            using (var client = new SuiteMcpClient(executable)) client.OpenFederation(paths);
        }
        catch (Exception ex) when (expectedError != null && ex.Message.Contains(expectedError))
        {
            Console.WriteLine("PASS: " + mode);
            return;
        }
        if (expectedError != null) throw new Exception(mode + ": expected an error.");
        Console.WriteLine("PASS: " + mode);
    }
}
