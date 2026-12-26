#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using Cerith.Core;
using Cerith.WidgetHost;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cerith.Integration.Tests;

[TestClass]
public sealed class PcGlanceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);
    private readonly Dictionary<string, (MetricDescriptor Descriptor, MetricSnapshot Snapshot)> _readings = [];
    private readonly Dictionary<string, MetricSparklineSequence> _trends = [];
    private readonly HashSet<string> _enabled = ["hardware", "gaming"];
    private MetricConnectionState _silent = MetricConnectionState.Waiting;

    private void Read(string id, MetricValue? value, string? unit, string semantic = "rate", MetricState state = MetricState.Fresh)
    {
        var kind = value?.Kind ?? MetricValueKind.Double;
        _readings[id] = (new(new(id), "Sensor " + id, semantic, kind, unit: unit),
            new(new(id), value, Now, state, value is null ? MetricConfidence.Unknown : MetricConfidence.Measured, "synthetic"));
    }

    [TestMethod]
    public void ANetworkCardHasTheNameOfItsAdapterOnceItIsKnown()
    {
        string[] ids = ["network.7.download.bytes_per_second", "network.7.upload.bytes_per_second"];
        Assert.AreEqual("Network 7", Cards(ids).Single().Title);
        foreach (var id in ids)
            _readings[id] = (new(new(id), "Ethernet 2 " + id.Split('.')[2], "rate", MetricValueKind.Double, unit: "B/s"),
                new(new(id), MetricValue.From(1024d), Now, MetricState.Fresh, MetricConfidence.Measured, "synthetic"));

        var card = Cards(ids).Single();
        Assert.AreEqual("Ethernet 2", card.Title);
        CollectionAssert.AreEqual(new[] { "Download", "Upload" }, card.Meters.Select(m => m.Label).ToArray());
    }

    private void Percent(string id, double value) => Read(id, MetricValue.From(value), "%", "percentage");

    private void Game(MetricState state)
    {
        foreach (var id in MetricComposition.Default.Rows.Select(r => r.Id).Where(id => id.StartsWith("game.", StringComparison.Ordinal)))
            Read(id, null, id.Contains("fps", StringComparison.Ordinal) ? "FPS" : "ms", state: state);
    }

    private GlanceCard[] Cards(params string[] ids) => PcGlance.Create(ids.Select(id => new CompositionRow(CompositionKind.Text, id, "0.0")),
        _enabled, id => _readings.TryGetValue(id, out var r)
            ? new(r.Descriptor, r.Snapshot, MetricConnectionState.Connected, _trends.GetValueOrDefault(id)) : new(null, null, _silent), Now).ToArray();

    private GlanceCard[] StartingCards() => Cards(WidgetWorkspaceProjection.Create(MetricComposition.Default, WidgetWorkspace.Game)
        .Overview.Select(r => r.Id).ToArray());

    [TestMethod]
    public void TheStartingLayoutShowsThePcTheGraphicsCardAndTheGameWithoutRepeatingAReading()
    {
        Percent("cpu.total.usage", 36);
        Percent("ram.usage", 72);
        Percent("gpu.0.usage", 97);
        Read("gpu.0.vram.used.bytes", MetricValue.From(6d * 1024 * 1024 * 1024), "B", "bytes");
        Read("gpu.0.vram.total.bytes", MetricValue.From(12d * 1024 * 1024 * 1024), "B", "bytes");
        Read("gpu.0.temperature.core", MetricValue.From(64d), "°C", "temperature");
        Read("gpu.0.clock.core", MetricValue.From(2610d), "MHz", "frequency");
        Game(MetricState.Stopped);

        var cards = StartingCards();

        CollectionAssert.AreEqual(new[] { "PC", "GPU", "Game" }, cards.Select(c => c.Title).ToArray());
        CollectionAssert.AreEqual(new[] { CardArea.Hardware, CardArea.Hardware, CardArea.Game }, cards.Select(c => c.Area).ToArray());
        CollectionAssert.AreEqual(new[] { "CPU", "RAM" }, cards[0].Meters.Select(m => m.Label).ToArray());
        CollectionAssert.AreEqual(new[] { "Usage", "Memory", "Temperature", "Clock" }, cards[1].Meters.Select(m => m.Label).ToArray());
        var memory = cards[1].Meters[1];
        Assert.AreEqual(("6.0", " GB", "of 12.0 GB", 50d), (memory.Value, memory.Unit, memory.Reset, memory.Percent));
        StringAssert.Contains(memory.AccessibleName, "of 12.0 GB");
        Assert.IsNull(cards[1].Meters[2].Percent, "a temperature has no share to draw");
        Assert.AreEqual(("No full-screen game", 0), (cards[2].Status, cards[2].Meters.Length));
    }

    [TestMethod]
    public void RamSaysItsUsedAndTotalAmountsOnlyWhileBothAreFresh()
    {
        const double GiB = 1024d * 1024 * 1024;
        string[] ids = ["ram.usage", "ram.used.bytes", "ram.total.bytes"];
        Percent("ram.usage", 48);
        Read("ram.used.bytes", MetricValue.From(15.3 * GiB), "B", "bytes");
        Read("ram.total.bytes", MetricValue.From(31.9 * GiB), "B", "bytes");

        var meter = Cards(ids).Single().Meters.Single();
        Assert.AreEqual(("RAM", "48.0", "15.3 of 31.9 GB", 48d), (meter.Label, meter.Value, meter.Reset, meter.Percent));

        foreach (var state in new[] { MetricState.Stale, MetricState.Unavailable })
        {
            Read("ram.total.bytes", state == MetricState.Stale ? MetricValue.From(31.9 * GiB) : null, "B", "bytes", state);
            meter = Cards(ids).Single().Meters.Single();
            Assert.IsNull(meter.Reset, $"no amounts while the total is {state}");
        }
    }

    [TestMethod]
    public void AnUneditedLayoutOfTheEarlierRowsGainsTheAmountsOfRam()
    {
        var former = new MetricComposition(MetricComposition.Default.Rows.Where(r => r.Id is not ("ram.used.bytes" or "ram.total.bytes")));
        Assert.AreEqual(14, former.Rows.Length);
        CollectionAssert.AreEqual(MetricComposition.Default.Rows.ToArray(), former.OrCurrentDefault().Rows.ToArray());
    }

    [TestMethod]
    public void ARunningGameGoesFirstUnderItsOwnName()
    {
        Percent("cpu.total.usage", 36);
        Game(MetricState.Unavailable);
        // Windows names a process without its extension, so a dot belongs to the name.
        Read("game.session.application", MetricValue.From("Example.Game"), null, "text");
        var waiting = StartingCards()[0];
        Assert.AreEqual(("Example.Game", "Unavailable", 4), (waiting.Title, waiting.Status, waiting.Meters.Length));
        Assert.IsTrue(waiting.Meters.All(m => m.State == MetricState.Unavailable && m.Value == "—"));

        Read("game.fps.display.interval", MetricValue.From(143.6), "FPS");
        Read("game.frametime.display.interval", MetricValue.From(6.9), "ms");
        Read("game.frametime.display.interval.max", MetricValue.From(16.7), "ms");
        var game = StartingCards()[0];
        Assert.AreEqual(("Example.Game", "Frame rate", "143.6", " FPS"), (game.Title, game.Meters[0].Label, game.Meters[0].Value, game.Meters[0].Unit));
        CollectionAssert.AreEqual(new[] { true, false, false, false }, game.Meters.Select(m => m.Lead).ToArray());
        // The 1% low needs ten seconds of frames: only that reading may say it is not there yet.
        Assert.AreEqual(("Fresh", "Unavailable"), (game.Status, game.Meters.Single(m => m.Status != game.Status).Status));

        Game(MetricState.Unavailable);
        Read("game.session.application", MetricValue.From("Example.Game"), null, "text");
        Assert.IsTrue(waiting.Shows(StartingCards()[0]), "A gap must neither collapse the card nor retain a previous reading.");

        Game(MetricState.Stopped);
        Assert.AreEqual("PC", StartingCards()[0].Title);
    }

    [TestMethod]
    public void ASourceThatIsOffSaysSoInsteadOfWaiting()
    {
        _enabled.Remove("gaming");
        var cards = StartingCards();
        CollectionAssert.AreEqual(new[] { "Waiting for readings", "Waiting for readings", "Off in Sources" }, cards.Select(c => c.Status).ToArray());
        Assert.IsTrue(cards.All(c => c.Meters.IsEmpty));

        _silent = MetricConnectionState.Unavailable;
        CollectionAssert.AreEqual(new[] { "Service not connected", "Service not connected", "Off in Sources" }, StartingCards().Select(c => c.Status).ToArray());
    }

    [TestMethod]
    public void AConfiguredReadingThatDoesNotArriveKeepsItsPlaceAndSaysWhy()
    {
        Percent("cpu.total.usage", 36);
        var cards = StartingCards();
        Assert.IsNull(cards[0].Status, "a card with one reading of two is not simply fresh");
        Assert.AreEqual(("RAM", "—", "Not reported by this PC", MetricState.Unavailable),
            (cards[0].Meters[1].Label, cards[0].Meters[1].Value, cards[0].Meters[1].Status, cards[0].Meters[1].State));
        Assert.AreEqual(("GPU", "Not reported by this PC", 0), (cards[1].Title, cards[1].Status, cards[1].Meters.Length),
            "sensors are announced together, so a missing graphics card is not on its way");

        // Announced but silent, such as a frame rate two seconds after the last frame.
        var descriptor = new MetricDescriptor(new("ram.usage"), "RAM", "percentage", MetricValueKind.Double, unit: "%");
        var quiet = PcGlance.Create(new[] { new CompositionRow(CompositionKind.Text, "ram.usage", "0") }, _enabled,
            _ => new(descriptor, null, MetricConnectionState.Waiting), Now).Single();
        Assert.AreEqual("Waiting for readings", quiet.Status);
    }

    [TestMethod]
    public void ThePanelLeavesOutRowsThatOnlyExplainAnother()
    {
        var rows = WidgetWorkspaceProjection.Create(MetricComposition.Default, WidgetWorkspace.Game).Details;
        var own = PcGlance.Readings(rows).Select(r => r.Id).ToArray();
        CollectionAssert.AreEquivalent(new[] { "game.session.application", "gpu.0.vram.total.bytes", "ram.used.bytes", "ram.total.bytes" }, rows.Select(r => r.Id).Except(own).ToArray());
        Assert.AreEqual(1, PcGlance.Readings(new[] { new CompositionRow(CompositionKind.Text, "gpu.0.vram.total.bytes", "0") }).Length);
    }

    [TestMethod]
    public void AMissingOrImpossibleTotalLeavesTheAmountWithoutABar()
    {
        string[] ids = ["gpu.1.vram.used.bytes", "gpu.1.vram.total.bytes"];
        Read(ids[0], MetricValue.From(6d * 1024), "B", "bytes");
        Read(ids[1], null, "B", "bytes", MetricState.Error);
        var card = Cards(ids).Single();
        Assert.AreEqual("GPU 1", card.Title);
        Assert.AreEqual((null, null, 1), (card.Meters[0].Percent, card.Meters[0].Reset, card.Meters.Length));

        foreach (var total in new[] { 0d, 1024d })
        {
            Read(ids[1], MetricValue.From(total), "B", "bytes");
            Assert.IsNull(Cards(ids).Single().Meters[0].Percent, $"{total}");
        }
        Read(ids[1], MetricValue.From(6d * 1024), "B/s", "bytes");
        Assert.AreEqual((null, null), (Cards(ids).Single().Meters[0].Percent, Cards(ids).Single().Meters[0].Reset), "different units");
        // Alone, a total is a reading like any other.
        Assert.AreEqual("Memory total", Cards(ids[1]).Single().Meters.Single().Label);
    }

    [TestMethod]
    public void ANewSampleRedrawsTheLineEvenWhenTheNumberStaysTheSame()
    {
        const string id = "cpu.total.usage";
        _trends[id] = new(new(new(new(id), "0.0"), 0, 100), overview: true);
        Percent(id, 36);
        _trends[id].Apply(_readings[id].Descriptor, _readings[id].Snapshot);
        var before = Cards(id).Single();
        Assert.IsTrue(before.Shows(Cards(id).Single()));

        _trends[id].Apply(_readings[id].Descriptor, new(new(id), MetricValue.From(36d), Now.AddSeconds(1), MetricState.Fresh,
            MetricConfidence.Measured, "synthetic"));
        var after = Cards(id).Single();
        Assert.AreEqual(before.Meters[0].Value, after.Meters[0].Value);
        Assert.IsFalse(before.Shows(after));

        Read("gpu.0.temperature.core", MetricValue.From(64d), "°C", "temperature");
        Assert.IsNull(Cards("gpu.0.temperature.core").Single().Meters[0].Trend, "only a 0–100% share has a fixed scale");
    }

    [TestMethod]
    [DataRow(0d, "B", "0 B")]
    [DataRow(1023d, "B", "1023 B")]
    [DataRow(1536d, "B/s", "1.5 KB/s")]
    [DataRow(1_048_575d, "B", "1.0 MB")]
    [DataRow(17_179_869_184d, "B", "16.0 GB")]
    [DataRow(4_398_046_511_104d, "B", "4.0 TB")]
    public void ByteAmountsUseTheStepsWindowsShows(double bytes, string unit, string expected)
    {
        Read("ram.used.bytes", MetricValue.From(bytes), unit, "bytes");
        var (descriptor, snapshot) = _readings["ram.used.bytes"];
        Assert.AreEqual(expected, MetricPresentation.Create(new(descriptor.Id, "0.0"), descriptor, snapshot).ValueText);
        var parts = MetricPresentation.SplitUnit(expected, unit);
        Assert.AreEqual(expected, parts.Number + parts.Unit);
        Assert.IsTrue(double.TryParse(parts.Number, System.Globalization.CultureInfo.InvariantCulture, out _));
    }

    [TestMethod]
    [DataRow("36.0 %", "%", "36.0", " %")]
    [DataRow("5 USD per day", "USD per day", "5", " USD per day")]
    [DataRow("—", "%", "—", "")]
    [DataRow("1 d 10 h", "s", "1 d 10 h", "")]
    [DataRow("Example B", null, "Example B", "")]
    public void OnlyARealUnitIsSplitFromItsNumber(string text, string? unit, string number, string rest) =>
        Assert.AreEqual((number, rest), MetricPresentation.SplitUnit(text, unit));

    [TestMethod]
    public void AnUneditedOldLayoutFollowsTheCurrentStartingRows()
    {
        foreach (var game in new[] { new[] { "game.fps.display" }, ["game.fps.display.interval", "game.frametime.display.interval"] })
        {
            CompositionRow[] old =
            [
                new(CompositionKind.Text, "cpu.total.usage", "0.0"), new(CompositionKind.Bar, "cpu.total.usage", "0.0", 0, 100),
                new(CompositionKind.Ring, "cpu.total.usage", "0.0", 0, 100), new(CompositionKind.Text, "ram.usage", "0.0"),
                .. game.Select(id => new CompositionRow(CompositionKind.Text, id, "0.0")),
                new(CompositionKind.Text, "ai.codex.quota.primary.remaining", "0.0"),
                new(CompositionKind.Bar, "ai.codex.quota.primary.remaining", "0.0", 0, 100)
            ];
            Assert.AreEqual(MetricComposition.Default.Serialize(), new MetricComposition(old).OrCurrentDefault().Serialize());

            var edited = new MetricComposition(old.Reverse());
            Assert.AreSame(edited, edited.OrCurrentDefault(), "any change is the user's own layout");
        }
        Assert.AreEqual(MetricComposition.Default.Rows.Length, MetricComposition.Default.OverviewRows().Length, "nothing twice");
    }
}
