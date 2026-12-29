using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using PGG.Diagnostics.AspNetCore.Logging;
using Xunit;

namespace PGG.Diagnostics.AspNetCore.Tests;

internal sealed record SampleDto(string Name, int Count, string? Optional = null);

[JsonSourceGenerationOptions(WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(SampleDto))]
internal sealed partial class TestJsonContext : JsonSerializerContext;

[JsonSerializable(typeof(SampleDto))]
internal sealed partial class CompactJsonContext : JsonSerializerContext;

public sealed class LoggerPrettyExtensionsTests
{
    [Fact]
    public void LogObject_SkipsLogging_WhenLevelDisabled()
    {
        var log = new RecordingLogger<LoggerPrettyExtensionsTests> { MinimumLevel = LogLevel.Warning };
        log.LogObject(LogLevel.Information, "Skipped", new SampleDto("a", 1), TestJsonContext.Default.SampleDto);
        log.LogObject(LogLevel.Information, "SkippedRefl", new SampleDto("a", 1));
        Assert.Empty(log.Entries);
    }

    [Fact]
    public void LogObject_SourceGen_SanitizesTitleAndJson_And_CapsSizes()
    {
        var log = new RecordingLogger<LoggerPrettyExtensionsTests> { MinimumLevel = LogLevel.Trace };
        string longTitle = new string('T', 300);
        string bigJsonValue = new('X', 70_000);
        log.LogObject(LogLevel.Information, longTitle + "\x1b[31m\u202e", new SampleDto(bigJsonValue, 42), TestJsonContext.Default.SampleDto);

        CapturedLog entry = Assert.Single(log.Entries);
        Assert.Equal(2001, entry.EventId.Id);
        Assert.Equal("PrettyObject", entry.EventId.Name);
        Assert.DoesNotContain('\x1b', entry.Message);
        Assert.DoesNotContain('\u202e', entry.Message);
        Assert.Contains("…(truncated)", entry.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(new string('T', 257), entry.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void LogObject_ReflectionOverload_UsesDefaultAndCustomOptions()
    {
        var log = new RecordingLogger<LoggerPrettyExtensionsTests>();
        log.LogObject(LogLevel.Information, "Bad\r\nTitle", new SampleDto("ok", 42));
        log.LogObject(LogLevel.Information, "Compact", new SampleDto("ok", 7, "v"), new JsonSerializerOptions { WriteIndented = false });
        log.LogObject(LogLevel.Information, "CompactSrcGen", new SampleDto("c", 9), CompactJsonContext.Default.SampleDto);

        CapturedLog[] entries = [.. log.Entries];
        Assert.Equal(3, entries.Length);
        Assert.Contains("Bad  Title", entries[0].Message, StringComparison.Ordinal);
        Assert.Contains("\"Name\": \"ok\"", entries[0].Message, StringComparison.Ordinal);
        Assert.DoesNotContain("\"Optional\"", entries[0].Message, StringComparison.Ordinal);
        Assert.Contains("{\"Name\":\"ok\",\"Count\":7,\"Optional\":\"v\"}", entries[1].Message, StringComparison.Ordinal);
        Assert.Contains("{\"Name\":\"c\",\"Count\":9,\"Optional\":null}", entries[2].Message, StringComparison.Ordinal);
    }

    [Fact]
    public void LogObject_NullGuards_And_SanitizeTitleClean()
    {
        var log = new RecordingLogger<LoggerPrettyExtensionsTests>();
        Assert.Throws<ArgumentNullException>(() => LoggerPrettyExtensions.LogObject(null!, LogLevel.Information, "t", new SampleDto("a", 1), TestJsonContext.Default.SampleDto));
        Assert.Throws<ArgumentNullException>(() => log.LogObject(LogLevel.Information, null!, new SampleDto("a", 1), TestJsonContext.Default.SampleDto));
        Assert.Throws<ArgumentNullException>(() => log.LogObject(LogLevel.Information, "t", new SampleDto("a", 1), (System.Text.Json.Serialization.Metadata.JsonTypeInfo<SampleDto>)null!));
        Assert.Throws<ArgumentNullException>(() => LoggerPrettyExtensions.LogObject(null!, LogLevel.Information, "t", new SampleDto("a", 1)));
        Assert.Throws<ArgumentNullException>(() => log.LogObject(LogLevel.Information, null!, new SampleDto("a", 1)));

        const string clean = "Clean Title";
        Assert.Same(clean, LoggerPrettyExtensions.SanitizeTitle(clean));
    }
}
