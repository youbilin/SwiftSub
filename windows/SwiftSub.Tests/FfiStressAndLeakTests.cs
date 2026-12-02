using System.Diagnostics;
using SwiftSub.Native;
using SwiftSub.Native.Models;
using Xunit;
using Xunit.Abstractions;

namespace SwiftSub.Tests;

/// <summary>
/// M2-4 stress &amp; leak verification: 1,000 consecutive FFI roundtrip calls and callback emissions,
/// verifying handle count and working-set memory remain bounded without leaks.
/// </summary>
[Collection("RustEngine")]
public sealed class FfiStressAndLeakTests(ITestOutputHelper output)
{
    [Fact]
    public void Stress_1000FfiRoundtrips_And_Callbacks_NoHandleOrMemoryLeak()
    {
        var dataDir = Path.Combine(Path.GetTempPath(), $"swiftsub-m2-stress-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dataDir);

        try
        {
            using var client = new RustEngineClient();
            long callbackCount = 0;
            client.EventReceived += (_, _) => Interlocked.Increment(ref callbackCount);

            client.Start(new EngineBootOptions(
                DataDir: dataDir,
                ExePath: Path.Combine(dataDir, "swiftsub.exe"),
                DemoMode: false,
                AppVersion: "2.0.0-stress"));

            client.AddSubscriptionOrNodes(new AddSourceInput(
                "trojan://pass1@hk1.example.com:443#HK-01\ntrojan://pass2@jp1.example.com:443#JP-01",
                "Stress Batch"));

            // Warm-up pass so one-time allocations/caches settle before measuring deltas
            for (int w = 0; w < 20; w++)
            {
                _ = client.GetGeneratorSnapshot();
                _ = client.GetNodesSnapshot();
                _ = client.GetGenerationPreview();
            }

            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            using var proc = Process.GetCurrentProcess();
            proc.Refresh();
            var handlesBefore = proc.HandleCount;
            var privateBytesBefore = proc.PrivateMemorySize64;
            var sw = Stopwatch.StartNew();

            // 1,000 consecutive FFI roundtrips across read, mutation, search, QR, and preview paths
            for (int i = 0; i < 1000; i++)
            {
                switch (i % 5)
                {
                    case 0:
                        var ws = client.GetGeneratorSnapshot();
                        Assert.NotEmpty(ws.Groups);
                        break;
                    case 1:
                        var nodes = client.GetNodesSnapshot(i % 2 == 0 ? "HK" : null);
                        Assert.Equal(2u, nodes.TotalCount);
                        break;
                    case 2:
                        client.SetUiPreference("ui_stress_counter", i.ToString(System.Globalization.CultureInfo.InvariantCulture));
                        break;
                    case 3:
                        var catalog = client.SearchRuleCatalog("PROXY", null, "google");
                        Assert.NotNull(catalog);
                        break;
                    case 4:
                        var preview = client.GetGenerationPreview();
                        Assert.Equal(2u, preview.ProxyCount);
                        break;
                }
            }

            sw.Stop();
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            proc.Refresh();
            var handlesAfter = proc.HandleCount;
            var privateBytesAfter = proc.PrivateMemorySize64;

            var handleDelta = handlesAfter - handlesBefore;
            var memoryDeltaMb = (privateBytesAfter - privateBytesBefore) / (1024.0 * 1024.0);

            output.WriteLine(
                $"M2-4 Stress Benchmark: 1000 FFI roundtrips in {sw.ElapsedMilliseconds} ms " +
                $"({sw.Elapsed.TotalMilliseconds / 1000.0:F3} ms/call), callbacks={callbackCount}, " +
                $"handleDelta={handleDelta} ({handlesBefore}->{handlesAfter}), " +
                $"privateMemDelta={memoryDeltaMb:F2} MB");

            Assert.True(handleDelta < 64, $"Expected bounded OS handle delta (<64), got {handleDelta}");
            Assert.True(memoryDeltaMb < 64.0, $"Expected bounded private memory growth (<64 MB), got {memoryDeltaMb:F2} MB");

            client.PrepareClose();
            client.Shutdown();
        }
        finally
        {
            try
            {
                if (Directory.Exists(dataDir))
                {
                    Directory.Delete(dataDir, recursive: true);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
