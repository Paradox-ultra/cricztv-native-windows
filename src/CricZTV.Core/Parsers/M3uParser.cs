using System.Text.RegularExpressions;
using CricZTV.Core.Models;

namespace CricZTV.Core.Parsers;

public sealed record M3uParseResult(
    IReadOnlyList<ChannelItem> Channels,
    IReadOnlyList<string> Groups);

/// <summary>
/// Full M3U/M3U8 playlist parser supporting #EXTINF attributes, #EXTGRP, #EXTVLCOPT, and pipe headers.
/// </summary>
public static partial class M3uParser
{
    [GeneratedRegex(@"([a-zA-Z0-9\-_]+)\s*=\s*""([^""]*)""", RegexOptions.Compiled)]
    private static partial Regex AttributeRegex();

    public static M3uParseResult Parse(string content, string categoryName = "Playlist")
    {
        var channels = new List<ChannelItem>();
        var groupsSet = new LinkedHashSetCompat();

        if (string.IsNullOrWhiteSpace(content))
        {
            return new M3uParseResult(channels, Array.Empty<string>());
        }

        string? pendingName = null;
        string pendingLogo = string.Empty;
        string pendingGroup = "Uncategorized";
        string? pendingUa = null;
        string? pendingReferer = null;
        string? pendingOrigin = null;
        string? pendingCookie = null;

        using var reader = new StringReader(content);
        string? rawLine;
        while ((rawLine = reader.ReadLine()) != null)
        {
            var line = rawLine.Trim();
            if (string.IsNullOrEmpty(line)) continue;

            if (line.StartsWith("#EXTM3U", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (line.StartsWith("#EXTINF:", StringComparison.OrdinalIgnoreCase))
            {
                pendingLogo = string.Empty;
                pendingGroup = "Uncategorized";
                pendingUa = null;
                pendingReferer = null;
                pendingOrigin = null;
                pendingCookie = null;

                var commaIdx = FindMetadataCommaIndex(line);
                var metaPart = commaIdx >= 0 ? line[..commaIdx] : line;
                pendingName = commaIdx >= 0 && commaIdx + 1 < line.Length
                    ? line[(commaIdx + 1)..].Trim()
                    : "Channel";

                foreach (Match match in AttributeRegex().Matches(metaPart))
                {
                    var key = match.Groups[1].Value.ToLowerInvariant();
                    var val = match.Groups[2].Value.Trim();
                    switch (key)
                    {
                        case "tvg-logo":
                            pendingLogo = val;
                            break;
                        case "group-title":
                            if (!string.IsNullOrWhiteSpace(val)) pendingGroup = val;
                            break;
                        case "tvg-name":
                            if (string.IsNullOrWhiteSpace(pendingName) && !string.IsNullOrWhiteSpace(val))
                                pendingName = val;
                            break;
                        case "user-agent":
                            pendingUa = val;
                            break;
                        case "referer":
                        case "referrer":
                            pendingReferer = val;
                            break;
                    }
                }
                continue;
            }

            if (line.StartsWith("#EXTGRP:", StringComparison.OrdinalIgnoreCase))
            {
                var grp = line[8..].Trim();
                if (!string.IsNullOrWhiteSpace(grp)) pendingGroup = grp;
                continue;
            }

            if (line.StartsWith("#EXTVLCOPT:", StringComparison.OrdinalIgnoreCase))
            {
                var opt = line[11..].Trim();
                if (opt.StartsWith("http-user-agent=", StringComparison.OrdinalIgnoreCase))
                    pendingUa = opt[16..].Trim();
                else if (opt.StartsWith("http-referrer=", StringComparison.OrdinalIgnoreCase))
                    pendingReferer = opt[14..].Trim();
                else if (opt.StartsWith("http-origin=", StringComparison.OrdinalIgnoreCase))
                    pendingOrigin = opt[12..].Trim();
                continue;
            }

            if (line.StartsWith('#'))
            {
                continue;
            }

            // Stream URL line
            var finalUrl = line;
            if (!line.Contains('|') && (pendingUa != null || pendingCookie != null || pendingReferer != null || pendingOrigin != null))
            {
                finalUrl = StreamHeaderParser.BuildPipeUrl(line, pendingUa, pendingCookie, pendingReferer, pendingOrigin);
            }

            var groupTitle = string.IsNullOrWhiteSpace(pendingGroup) ? "Uncategorized" : pendingGroup;
            groupsSet.Add(groupTitle);

            channels.Add(new ChannelItem
            {
                Name = string.IsNullOrWhiteSpace(pendingName) ? $"Channel {channels.Count + 1}" : pendingName,
                LogoUrl = pendingLogo,
                StreamUrl = finalUrl,
                CategoryName = categoryName,
                GroupTitle = groupTitle,
                LinkNames = new List<string>()
            });

            pendingName = null;
            pendingLogo = string.Empty;
            pendingGroup = "Uncategorized";
            pendingUa = null;
            pendingReferer = null;
            pendingOrigin = null;
            pendingCookie = null;
        }

        return new M3uParseResult(channels, groupsSet.Items);
    }

    private static int FindMetadataCommaIndex(string extinfLine)
    {
        var inQuotes = false;
        for (var i = 0; i < extinfLine.Length; i++)
        {
            var ch = extinfLine[i];
            if (ch == '"') inQuotes = !inQuotes;
            else if (ch == ',' && !inQuotes) return i;
        }
        return -1;
    }

    private sealed class LinkedHashSetCompat
    {
        private readonly HashSet<string> _seen = new(StringComparer.OrdinalIgnoreCase);
        public List<string> Items { get; } = new();

        public void Add(string value)
        {
            if (_seen.Add(value)) Items.Add(value);
        }
    }
}
