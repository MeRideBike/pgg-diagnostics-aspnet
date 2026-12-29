using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Extensions.Logging;

namespace PGG.Diagnostics.AspNetCore.Logging;

/// <summary>Convenience structured logging extensions with <see cref="ILogger.IsEnabled"/> guards and control-character sanitization.</summary>
public static partial class LoggerPrettyExtensions
{
    private const int MaxTitleLength = 256;
    private const int MaxJsonLength = 64 * 1024;

    private static readonly JsonSerializerOptions PrettyOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>
    /// Serializes <paramref name="value"/> using source-generated <paramref name="jsonTypeInfo"/> (AOT/trim-safe)
    /// and logs it only when <paramref name="level"/> is enabled. Formatting (indentation, null handling) is controlled by
    /// <paramref name="jsonTypeInfo"/> (for example via <see cref="JsonSourceGenerationOptionsAttribute"/>).
    /// Do not pass unredacted secrets or sensitive PII.
    /// </summary>
    /// <typeparam name="T">Payload type.</typeparam>
    /// <param name="logger">Target logger.</param>
    /// <param name="level">Log level.</param>
    /// <param name="title">Short descriptive heading (sanitized and capped at 256 characters).</param>
    /// <param name="value">Object to serialize.</param>
    /// <param name="jsonTypeInfo">Source-generated JSON type metadata.</param>
    public static void LogObject<T>(
        this ILogger logger,
        LogLevel level,
        string title,
        T value,
        JsonTypeInfo<T> jsonTypeInfo)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(jsonTypeInfo);

        if (!logger.IsEnabled(level))
            return;

        string safeTitle = SanitizeTitle(title);
        string rawJson = JsonSerializer.Serialize(value, jsonTypeInfo);
        string safeJson = SanitizeJson(rawJson);
        LogPrettyMessage(logger, level, safeTitle, safeJson);
    }

    /// <summary>
    /// Serializes <paramref name="value"/> with indented JSON options and logs it only when
    /// <paramref name="level"/> is enabled. Prefer the <see cref="JsonTypeInfo{T}"/> overload for NativeAOT/trimmed apps.
    /// Do not pass unredacted secrets or sensitive PII.
    /// </summary>
    /// <typeparam name="T">Payload type.</typeparam>
    /// <param name="logger">Target logger.</param>
    /// <param name="level">Log level.</param>
    /// <param name="title">Short descriptive heading (sanitized and capped at 256 characters).</param>
    /// <param name="value">Object to serialize.</param>
    /// <param name="options">Optional serializer options (defaults to indented, ignore-null).</param>
    [RequiresUnreferencedCode("JSON serialization via reflection may break when trimming. Use the JsonTypeInfo<T> overload for AOT/trim compatibility.")]
    [RequiresDynamicCode("JSON serialization via reflection requires dynamic code generation. Use the JsonTypeInfo<T> overload for NativeAOT compatibility.")]
    public static void LogObject<T>(
        this ILogger logger,
        LogLevel level,
        string title,
        T value,
        JsonSerializerOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(title);

        if (!logger.IsEnabled(level))
            return;

        string safeTitle = SanitizeTitle(title);
        string rawJson = JsonSerializer.Serialize(value, options ?? PrettyOptions);
        string safeJson = SanitizeJson(rawJson);
        LogPrettyMessage(logger, level, safeTitle, safeJson);
    }

    internal static string SanitizeTitle(string title) =>
        LogSanitizer.Sanitize(title, MaxTitleLength, allowNewlines: false);

    private static string SanitizeJson(string json)
    {
        string sanitized = LogSanitizer.Sanitize(json, MaxJsonLength, allowNewlines: true);
        return json.Length > MaxJsonLength ? sanitized + "…(truncated)" : sanitized;
    }

    [LoggerMessage(EventId = 2001, EventName = "PrettyObject", Message = "{Title}\n{Json}")]
    private static partial void LogPrettyMessage(ILogger logger, LogLevel level, string title, string json);
}
