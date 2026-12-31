using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LukaDownloader.Core.Engine;

public sealed class BatchEntry
{
    public string Url { get; set; } = string.Empty;
    public string? Referer { get; set; }
    public string? Cookies { get; set; }
    public string? UserAgent { get; set; }
    public string? Username { get; set; }
    public string? Password { get; set; }
    public string? FileName { get; set; }
}

public static partial class BatchListService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    /// <summary>
    /// Expands wildcard patterns such as https://example.com/file_[01-10].zip or https://example.com/part_[a-d].bin
    /// </summary>
    public static List<string> ExpandPattern(string pattern, int maxResults = 5000)
    {
        if (string.IsNullOrWhiteSpace(pattern)) return [];
        var results = new List<string> { pattern.Trim() };

        while (results.Count < maxResults)
        {
            var expandedAny = false;
            var next = new List<string>();

            foreach (var current in results)
            {
                var numMatch = NumericRangeRegex().Match(current);
                if (numMatch.Success)
                {
                    expandedAny = true;
                    var startStr = numMatch.Groups[1].Value;
                    var endStr = numMatch.Groups[2].Value;
                    if (int.TryParse(startStr, out var start) && int.TryParse(endStr, out var end))
                    {
                        var width = startStr.Length;
                        var step = start <= end ? 1 : -1;
                        for (var i = start; step > 0 ? i <= end : i >= end; i += step)
                        {
                            if (next.Count >= maxResults) break;
                            var replacement = i.ToString().PadLeft(width, '0');
                            next.Add(string.Concat(current.AsSpan(0, numMatch.Index), replacement, current.AsSpan(numMatch.Index + numMatch.Length)));
                        }
                    }
                    else
                    {
                        next.Add(current);
                    }
                    continue;
                }

                var alphaMatch = AlphaRangeRegex().Match(current);
                if (alphaMatch.Success)
                {
                    expandedAny = true;
                    var cStart = alphaMatch.Groups[1].Value[0];
                    var cEnd = alphaMatch.Groups[2].Value[0];
                    var step = cStart <= cEnd ? 1 : -1;
                    for (var c = (int)cStart; step > 0 ? c <= cEnd : c >= cEnd; c += step)
                    {
                        if (next.Count >= maxResults) break;
                        next.Add(string.Concat(current.AsSpan(0, alphaMatch.Index), ((char)c).ToString(), current.AsSpan(alphaMatch.Index + alphaMatch.Length)));
                    }
                    continue;
                }

                next.Add(current);
            }

            results = next;
            if (!expandedAny) break;
        }

        return results.Distinct(StringComparer.OrdinalIgnoreCase).Take(maxResults).ToList();
    }

    public static List<BatchEntry> ParseText(string content)
    {
        var entries = new List<BatchEntry>();
        foreach (var raw in content.Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            foreach (var expanded in ExpandPattern(line))
            {
                if (Uri.TryCreate(expanded, UriKind.Absolute, out _))
                    entries.Add(new BatchEntry { Url = expanded });
            }
        }
        return entries;
    }

    public static List<BatchEntry> ParseEf2(string content)
    {
        var entries = new List<BatchEntry>();
        var blocks = Ef2BlockRegex().Matches(content);
        foreach (Match block in blocks)
        {
            var lines = block.Groups[1].Value
                .Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries)
                .Select(l => l.Trim())
                .Where(l => l.Length > 0)
                .ToList();

            if (lines.Count == 0) continue;
            var entry = new BatchEntry { Url = lines[0] };
            for (var i = 1; i < lines.Count; i++)
            {
                var line = lines[i];
                if (line.StartsWith("referer:", StringComparison.OrdinalIgnoreCase))
                    entry.Referer = line[8..].Trim();
                else if (line.StartsWith("cookie:", StringComparison.OrdinalIgnoreCase))
                    entry.Cookies = line[7..].Trim();
                else if (line.StartsWith("User-Agent:", StringComparison.OrdinalIgnoreCase))
                    entry.UserAgent = line[11..].Trim();
                else if (line.StartsWith("username:", StringComparison.OrdinalIgnoreCase))
                    entry.Username = line[9..].Trim();
                else if (line.StartsWith("password:", StringComparison.OrdinalIgnoreCase))
                    entry.Password = line[9..].Trim();
                else if (line.StartsWith("filename:", StringComparison.OrdinalIgnoreCase))
                    entry.FileName = line[9..].Trim();
            }
            if (Uri.TryCreate(entry.Url, UriKind.Absolute, out _))
                entries.Add(entry);
        }
        return entries;
    }

    public static string ExportEf2(IEnumerable<BatchEntry> entries)
    {
        var sb = new StringBuilder();
        foreach (var e in entries)
        {
            sb.AppendLine("<");
            sb.AppendLine(e.Url);
            if (!string.IsNullOrWhiteSpace(e.Referer)) sb.AppendLine($"referer: {e.Referer}");
            if (!string.IsNullOrWhiteSpace(e.Cookies)) sb.AppendLine($"cookie: {e.Cookies}");
            if (!string.IsNullOrWhiteSpace(e.UserAgent)) sb.AppendLine($"User-Agent: {e.UserAgent}");
            if (!string.IsNullOrWhiteSpace(e.Username)) sb.AppendLine($"username: {e.Username}");
            if (!string.IsNullOrWhiteSpace(e.Password)) sb.AppendLine($"password: {e.Password}");
            if (!string.IsNullOrWhiteSpace(e.FileName)) sb.AppendLine($"filename: {e.FileName}");
            sb.AppendLine(">");
        }
        return sb.ToString();
    }

    public static List<BatchEntry> ParseJson(string content)
        => JsonSerializer.Deserialize<List<BatchEntry>>(content, JsonOptions) ?? [];

    public static string ExportJson(IEnumerable<BatchEntry> entries)
        => JsonSerializer.Serialize(entries.ToList(), JsonOptions);

    public static string ExportText(IEnumerable<BatchEntry> entries)
        => string.Join(Environment.NewLine, entries.Select(e => e.Url));

    public static async Task<List<BatchEntry>> ImportFileAsync(string path)
    {
        var content = await File.ReadAllTextAsync(path).ConfigureAwait(false);
        var ext = Path.GetExtension(path).ToLowerInvariant();
        return ext switch
        {
            ".ef2" => ParseEf2(content),
            ".json" => ParseJson(content),
            _ => ParseText(content)
        };
    }

    public static async Task ExportFileAsync(string path, IEnumerable<BatchEntry> entries)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        var output = ext switch
        {
            ".ef2" => ExportEf2(entries),
            ".json" => ExportJson(entries),
            _ => ExportText(entries)
        };
        await File.WriteAllTextAsync(path, output, Encoding.UTF8).ConfigureAwait(false);
    }

    [GeneratedRegex(@"\[(\d+)\s*-\s*(\d+)\]")]
    private static partial Regex NumericRangeRegex();

    [GeneratedRegex(@"\[([A-Za-z])\s*-\s*([A-Za-z])\]")]
    private static partial Regex AlphaRangeRegex();

    [GeneratedRegex(@"<\s*(.*?)\s*>", RegexOptions.Singleline)]
    private static partial Regex Ef2BlockRegex();
}
