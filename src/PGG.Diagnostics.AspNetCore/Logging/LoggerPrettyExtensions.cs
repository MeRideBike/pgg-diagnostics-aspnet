using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Extensions.Logging;

namespace PGG.Diagnostics.AspNetCore.Logging;

/// <summary>Convenience structured logging extensions with <see cref="ILogger.IsEnabled"/> guards.</summary>
public static partial class LoggerPrettyExtensions
{
    private static readonly JsonSerializerOptions PrettyOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>
    /// Serializes <paramref name="value"/> using source-generated <paramref name="jsonTypeInfo"/> (AOT/trim-safe)
    /// and logs it only when <paramref name="level"/> is enabled.
    /// </summary>
    /// <typeparam name="T">Payload type.</typeparam>
    /// <param name="logger">Target logger.</param>
    /// <param name="level">Log level.</param>
    /// <param name="title">Short descriptive heading (control characters stripped before logging).</param>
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
        string json = JsonSerializer.Serialize(value, jsonTypeInfo);
        LogPrettyMessage(logger, level, safeTitle, json);
    }

    /// <summary>
    /// Serializes <paramref name="value"/> with indented JSON options and logs it only when
    /// <paramref name="level"/> is enabled. Prefer the <see cref="JsonTypeInfo{T}"/> overload for NativeAOT/trimmed apps.
    /// </summary>
    /// <typeparam name="T">Payload type.</typeparam>
    /// <param name="logger">Target logger.</param>
    /// <param name="level">Log level.</param>
    /// <param name="title">Short descriptive heading (control characters stripped before logging).</param>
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
        string json = JsonSerializer.Serialize(value, options ?? PrettyOptions);
        LogPrettyMessage(logger, level, safeTitle, json);
    }

    internal static string SanitizeTitle(string title)
    {
        bool needsClean = false;
        foreach (char c in title)
        {
            if (char.IsControl(c))
            {
                needsClean = true;
                break;
            }
        }

        if (!needsClean)
            return title;

        return string.Create(title.Length, title, static (span, src) =>
        {
            for (int i = 0; i < src.Length; i++)
                span[i] = char.IsControl(src[i]) ? ' ' : src[i];
        });
    }

    [LoggerMessage(EventId = 2001, Message = "{Title}\n{Json}")]
    private static partial void LogPrettyMessage(ILogger logger, LogLevel level, string title, string json);
}
