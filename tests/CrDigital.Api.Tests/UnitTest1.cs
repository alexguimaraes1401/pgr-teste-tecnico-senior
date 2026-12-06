using CrDigital.Api.Contracts;

namespace CrDigital.Api.Tests;

public class PaginationTests
{
    [Fact]
    public void PageRequest_UsesDefaultAndAcceptsMaximum()
    {
        Assert.True(PageRequest.TryCreate(null, null, out var defaultPage));
        Assert.Equal(50, defaultPage.PageSize);
        Assert.Null(defaultPage.Cursor);

        Assert.True(PageRequest.TryCreate(200, null, out var maximumPage));
        Assert.Equal(200, maximumPage.PageSize);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(201)]
    public void PageRequest_RejectsOutOfRangeSizes(int pageSize)
    {
        Assert.False(PageRequest.TryCreate(pageSize, null, out _));
    }

    [Fact]
    public void PageRequest_RejectsOversizedCursor()
    {
        Assert.False(PageRequest.TryCreate(10, new string('a', 513), out _));
    }

    [Fact]
    public void IdCursor_RoundTripsAndIsBoundToFilters()
    {
        var fingerprint = CursorCodec.Fingerprint(12, "N2", "A");
        var cursor = CursorCodec.EncodeId(1234567890123, fingerprint);

        Assert.True(CursorCodec.TryDecodeId(cursor, fingerprint, out var id));
        Assert.Equal(1234567890123, id);
        Assert.False(CursorCodec.TryDecodeId(cursor, CursorCodec.Fingerprint(12, "N3", "A"), out _));
    }

    [Fact]
    public void SnapshotCursor_RoundTripsCompositeOrderingKey()
    {
        var fingerprint = CursorCodec.Fingerprint(3, 14);
        var cursor = CursorCodec.EncodeSnapshot(new DateOnly(2026, 12, 31), 987, fingerprint);

        Assert.True(CursorCodec.TryDecodeSnapshot(cursor, fingerprint, out var period, out var id));
        Assert.Equal(new DateOnly(2026, 12, 31), period);
        Assert.Equal(987, id);
        Assert.False(CursorCodec.TryDecodeSnapshot(cursor, CursorCodec.Fingerprint(3, 15), out _, out _));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-a-cursor")]
    public void CursorDecoders_RejectMalformedValues(string cursor)
    {
        var fingerprint = CursorCodec.Fingerprint("filter");

        Assert.False(CursorCodec.TryDecodeId(cursor, fingerprint, out _));
        Assert.False(CursorCodec.TryDecodeSnapshot(cursor, fingerprint, out _, out _));
    }
}

public class KpiMetricsTests
{
    [Theory]
    [InlineData("OEE", 85, "VERDE")]
    [InlineData("OEE", 75, "AMARELO")]
    [InlineData("OEE", 65, "VERMELHO")]
    [InlineData("Delay", 15, "VERDE")]
    [InlineData("Delay", 25, "AMARELO")]
    [InlineData("Delay", 35, "VERMELHO")]
    public void TrafficLight_UsesMetricDirection(string name, double value, string expected)
    {
        var (greenLimit, yellowLimit) = name == "OEE" ? (80d, 70d) : (20d, 30d);
        var metrics = new KpiMetrics(value, null, null, null, "DIA", "SISTEMA", greenLimit, yellowLimit);

        Assert.Equal(expected, metrics.TrafficLight(name));
    }

    [Fact]
    public void EffectiveValue_PrefersOverrideAndTrafficLightUsesIt()
    {
        var metrics = new KpiMetrics(85, 90, 65, 80, "DIA", "MANUAL", 80, 70);

        Assert.Equal(65, metrics.EffectiveValue);
        Assert.Equal("VERMELHO", metrics.TrafficLight("OEE"));
    }

    [Fact]
    public void EffectiveValue_FallsBackToMeasurementWhenOverrideIsAbsent()
    {
        var metrics = new KpiMetrics(75, 90, null, 80, "DIA", "SISTEMA", 80, 70);

        Assert.Equal(75, metrics.EffectiveValue);
        Assert.Equal("AMARELO", metrics.TrafficLight("OEE"));
    }
}
