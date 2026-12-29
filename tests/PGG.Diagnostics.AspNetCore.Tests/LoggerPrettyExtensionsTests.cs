using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using PGG.Diagnostics.AspNetCore.Logging;
using Xunit;

namespace PGG.Diagnostics.AspNetCore.Tests;

internal sealed record SampleDto(string Name, int Count, string? Optional = null);

[JsonSourceGenerationOptions(WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(SampleDto))]
internal sealed partial class TestJsonContext : JsonSerializerContext;

public sealed class LoggerPrettyExtensionsTests
{
    [Fact]
    public void LogObject_SkipsLogging_WhenLevelDisabled()
    {
        var log = new RecordingLogger<LoggerPrettyExtensionsTests> { MinimumLevel = LogLevel.Warning };
        log.LogObject(LogLevel.Information, "Skipped", new SampleDto("a", 1), TestJsonContext.Default.SampleDto);
        Assert.Empty(log.Entries);
    }

    [Fact]
    public void LogObject_LogsJson_And_SanitizesControlCharsInTitle()
    {
        var log = new RecordingLogger<LoggerPrettyExtensionsTests> { MinimumLevel = LogLevel.Trace };
        log.LogObject(LogLevel.Information, "Bad\r\nTitle", new SampleDto("ok", 42), TestJsonContext.Default.SampleDto);

        CapturedLog entry = Assert.Single(log.Entries);
        Assert.Equal(2001, entry.EventId.Id);
        Assert.DoesNotContain("\r\nTitle", entry.Message, StringComparison.Ordinal);
        Assert.Contains("Bad  Title", entry.Message, StringComparison.Ordinal);
        Assert.Contains("\"Name\": \"ok\"", entry.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SanitizeTitle_ReturnsOriginalWhenClean()
    {
        const string clean = "Clean Title";
        Assert.Same(clean, LoggerPrettyExtensions.SanitizeTitle(clean));
    }
}
