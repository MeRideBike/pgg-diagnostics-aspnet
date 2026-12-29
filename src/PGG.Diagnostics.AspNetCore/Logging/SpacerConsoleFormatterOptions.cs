using Microsoft.Extensions.Logging.Console;

namespace PGG.Diagnostics.AspNetCore.Logging;

/// <summary>Configuration options for <see cref="SpacerConsoleFormatter"/>.</summary>
public sealed class SpacerConsoleFormatterOptions : ConsoleFormatterOptions
{
    /// <summary>Gets or sets whether to prefix timestamps with the calendar date (<c>yyyy-MM-dd</c>).</summary>
    public bool ShowDate { get; set; }

    /// <summary>Gets or sets an explicit timestamp format string overriding <see cref="ConsoleFormatterOptions.TimestampFormat"/> and <see cref="ShowDate"/>.</summary>
    public string? TimeFormat { get; set; }

    /// <summary>Gets or sets the number of trailing dotted category segments to display (<c>0</c> displays the full category).</summary>
    public int TailSegments { get; set; } = 1;

    /// <summary>Gets or sets exact or suffix-matched category names that always display in full regardless of <see cref="TailSegments"/>.</summary>
    public string[] CategoryWhitelist { get; set; } = [];

    /// <summary>Gets or sets whether to emit a blank spacer line after each formatted log entry.</summary>
    public bool AddBlankSpacerLine { get; set; } = true;

    /// <summary>Gets or sets extra leading spaces added to continuation lines after header alignment.</summary>
    public int ContinuationIndentExtra { get; set; }

    /// <summary>Gets or sets additional spaces used to indent reflowed key-value pairs and separator chunks.</summary>
    public int NestedIndent { get; set; } = 2;

    /// <summary>Gets or sets whether messages containing <c>key=value</c> tokens reflow across multiple indented lines.</summary>
    public bool AutoMultilineKeyValues { get; set; } = true;

    /// <summary>Gets or sets the minimum number of <c>key=value</c> pairs required to trigger <see cref="AutoMultilineKeyValues"/>.</summary>
    public int AutoMultilineMinPairs { get; set; } = 2;

    /// <summary>Gets or sets whether to append <c>[EventId]</c> after the category name.</summary>
    public bool ShowEventId { get; set; } = true;

    /// <summary>Gets or sets whether to emit ANSI color escapes around log level tags (disabled by default for clean log files).</summary>
    public bool UseAnsiColors { get; set; }

    /// <summary>Gets or sets category names or suffixes that split single-line messages on <see cref="ForceMultilineSeparators"/>.</summary>
    public string[] ForceMultilineCategories { get; set; } = [];

    /// <summary>Gets or sets separators used when <see cref="ForceMultilineCategories"/> matches a category.</summary>
    public string[] ForceMultilineSeparators { get; set; } = [" - ", " | ", " • "];
}
