#nullable enable

using System;
using System.IO;
using System.Linq;
using Cerith.TelemetryService;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Cerith.Telemetry.Tests;

[TestClass]
public sealed class CodexQuotaLocalFileTests
{
    // A rotating file can become longer or shorter between Length and the last read.
    [TestMethod]
    [DataRow(24, 23)]
    [DataRow(24, 25)]
    public void ChangedLengthRejectsTheReadAndWipesPartialBytes(int advertised, int actual)
    {
        using var stream = new FixtureStream(actual, advertised);
        Assert.ThrowsExactly<InvalidDataException>(() => CodexQuotaAuthReader.ReadBounded(stream));
        Assert.IsNotNull(stream.LastBuffer);
        Assert.IsTrue(stream.LastBuffer.All(value => value == 0));
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(24)]
    [DataRow(CodexQuotaAuthReader.MaxFileBytes)]
    public void StableFilesReturnEveryByteOnce(int size)
    {
        using var stream = new FixtureStream(size, size);
        var result = CodexQuotaAuthReader.ReadBounded(stream);
        Assert.AreEqual(size, result.Length);
        Assert.IsTrue(result.All(value => value == 0x3f));
        if (size != 0) Assert.AreSame(result, stream.LastBuffer);
    }

    [TestMethod]
    public void OversizeReportedFileIsRejectedWithoutReading()
    {
        using var stream = new FixtureStream(17, CodexQuotaAuthReader.MaxFileBytes + 1);
        Assert.ThrowsExactly<InvalidDataException>(() => CodexQuotaAuthReader.ReadBounded(stream));
        Assert.IsNull(stream.LastBuffer);
        Assert.AreEqual(0L, stream.Position);
    }

    [TestMethod]
    public void MidReadFailureWipesThePartWeAlreadyRead()
    {
        using var stream = new FixtureStream(6000, 6000, failAfterFirstRead: true);
        Assert.ThrowsExactly<IOException>(() => CodexQuotaAuthReader.ReadBounded(stream));
        Assert.IsNotNull(stream.LastBuffer);
        Assert.IsTrue(stream.LastBuffer.All(value => value == 0));
        Assert.IsTrue(stream.Position > 0);
    }

    private sealed class FixtureStream(int actual, int advertised, bool failAfterFirstRead = false)
        : MemoryStream(Enumerable.Repeat((byte)0x3f, actual).ToArray())
    {
        public override long Length => advertised;
        public byte[]? LastBuffer { get; private set; }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (failAfterFirstRead && Position != 0) throw new IOException();
            LastBuffer = buffer;
            return base.Read(buffer, offset, Math.Min(count, 3072));
        }
    }
}
