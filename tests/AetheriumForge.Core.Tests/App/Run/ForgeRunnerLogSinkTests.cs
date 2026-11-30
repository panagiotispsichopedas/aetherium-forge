using AetheriumForge.App.Services;
using Serilog.Events;
using Serilog.Parsing;

namespace AetheriumForge.Core.Tests.App.Run;

public sealed class ForgeRunnerLogSinkTests : IDisposable
{
    private readonly ForgeRunnerLogSink _sink = new(TimeProvider.System, TimeSpan.FromHours(1));

    public void Dispose() => _sink.Dispose();

    [Fact]
    public void Emit_StringProperty_RendersWithoutQuotes()
    {
        // Arrange
        var line = EmitOne("Forging {Path} with {Model}", ("Path", @"textures\a.dds"), ("Model", "realesrgan-x4plus"));

        // Assert
        Assert.EndsWith(@"INF Forging textures\a.dds with realesrgan-x4plus", line, StringComparison.Ordinal);
    }

    [Fact]
    public void Emit_NumberProperty_RendersInvariant()
    {
        // Arrange
        var line = EmitOne("Done {Count} in {Seconds}", ("Count", 1234), ("Seconds", 1.5));

        // Assert
        Assert.EndsWith("INF Done 1234 in 1.5", line, StringComparison.Ordinal);
    }

    [Fact]
    public void Emit_AlignedStringProperty_KeepsAlignmentWithoutQuotes()
    {
        // Arrange
        var line = EmitOne("[{Stage,-6}] {Stage,6}|", ("Stage", "tile"));

        // Assert
        Assert.EndsWith("INF [tile  ]   tile|", line, StringComparison.Ordinal);
    }

    [Fact]
    public void Emit_MissingProperty_RendersPlaceholder()
    {
        // Arrange
        var line = EmitOne("Value {Missing}");

        // Assert
        Assert.EndsWith("INF Value {Missing}", line, StringComparison.Ordinal);
    }

    private string EmitOne(string template, params (string Name, object Value)[] properties)
    {
        var lines = new List<string>();
        _sink.LinesReceived += (_, batch) => lines.AddRange(batch);
        var parsed = new MessageTemplateParser().Parse(template);
        var props = properties.Select(p => new LogEventProperty(p.Name, new ScalarValue(p.Value)));
        _sink.Emit(new LogEvent(DateTimeOffset.Now, LogEventLevel.Information, null, parsed, props));
        _sink.Flush();
        return Assert.Single(lines);
    }
}
