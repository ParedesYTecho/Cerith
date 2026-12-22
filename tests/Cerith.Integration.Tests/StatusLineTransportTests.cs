#nullable enable

using System;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Cerith.Core;
using Cerith.TelemetryService;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cerith.Integration.Tests;

[TestClass]
public sealed class StatusLineTransportTests
{
    [TestMethod]
    [DataRow(false, false, false)]
    [DataRow(true, true, false)]
    [DataRow(false, false, true)]
    public async Task SilentConnectionNeverWithdrawsOrRefreshesTheLastReading(bool agy, bool waitForTimeout, bool oversized)
    {
        var route = agy ? StatusLineRelay.Antigravity : StatusLineRelay.Claude;
        var local = Directory.CreateTempSubdirectory("cerith-relay-transport-").FullName;
        var endpoint = "cerith-relay-transport-" + Guid.NewGuid().ToString("N");
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(25));
        using var bus = new MetricBus(2);
        SourcePermissions.Load(local).Save([route.Grant]);
        var now = DateTimeOffset.UtcNow;
        var input = agy ? """{"product":"antigravity","version":"1.5.30","agent_state":"idle","quota":{"gemini-5h":{"remaining_fraction":0.5}}}"""u8.ToArray() :
            JsonSerializer.SerializeToUtf8Bytes(new { rate_limits = new { five_hour = new { used_percentage = 50, resets_at = now.AddMinutes(2).ToUnixTimeSeconds() } } });
        using var raw = JsonDocument.Parse(input);
        using var wire = JsonDocument.Parse(route.Filter(raw.RootElement, now));
        var id = route.Project(wire.RootElement, now, now, new()).Single(s => s.MetricId.Value.EndsWith(".remaining", StringComparison.Ordinal)).MetricId;
        var run = route.RunAsync(new(), bus, local, stop.Token, endpoint);
        try
        {
            await using var readings = bus.Subscribe(id, stop.Token).GetAsyncEnumerator();
            var initial = readings.MoveNextAsync();
            using var first = new MemoryStream(input);
            Assert.AreEqual(0, await route.ForwardAsync(first, endpoint));
            Assert.IsTrue(await initial);
            while (readings.Current.Value is null) Assert.IsTrue(await readings.MoveNextAsync());
            var original = readings.Current;
            Assert.AreEqual(MetricState.Stale, original.State);
            Assert.AreEqual(50d, original.Value!.Value.AsDouble());

            using (var peer = new NamedPipeClientStream(".", endpoint, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
            {
                await peer.ConnectAsync(2000, stop.Token);
                var ack = new byte[1];
                await peer.ReadExactlyAsync(ack, stop.Token);
                Assert.AreEqual((byte)1, ack[0]);
                if (waitForTimeout) Assert.AreEqual(0, await peer.ReadAsync(ack, stop.Token));
            }
            // Reconnection serializes after the silent peer. An ordinary identical redraw is not a new observation.
            using var same = new MemoryStream(input);
            Assert.AreEqual(0, await route.ForwardAsync(same, endpoint));
            for (var tick = 0; tick < 2; tick++)
            {
                Assert.IsTrue(await readings.MoveNextAsync());
                Assert.AreSame(original, readings.Current, "No payload means no observation, not an invalid or refreshed quota.");
            }

            // A partial document or an oversized frame is input and must invalidate the prior value.
            using (var peer = new NamedPipeClientStream(".", endpoint, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
            {
                await peer.ConnectAsync(2000, stop.Token);
                await peer.ReadExactlyAsync(new byte[1], stop.Token);
                await peer.WriteAsync(oversized ? new byte[2049] : "{"u8.ToArray(), stop.Token);
                if (waitForTimeout) Assert.AreEqual(0, await peer.ReadAsync(new byte[1], stop.Token));
            }
            do { Assert.IsTrue(await readings.MoveNextAsync()); }
            while (ReferenceEquals(original, readings.Current));
            Assert.AreEqual("callback_invalid", readings.Current.ErrorCode);
            Assert.IsNull(readings.Current.Value);
        }
        finally
        {
            await stop.CancelAsync();
            try { await run.WaitAsync(TimeSpan.FromSeconds(3)); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            Directory.Delete(local, true);
        }
    }
}
