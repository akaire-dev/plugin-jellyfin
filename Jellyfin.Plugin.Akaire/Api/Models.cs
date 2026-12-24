using System;
using System.Collections.Generic;

namespace Jellyfin.Plugin.Akaire.Api;

// The parts of akaire's public API objects the plugin reads (`src/lib/public-api/spec.ts`).

public sealed record AnimeSummary(string Id, string Title, string? TitleOriginal);

public sealed record TeamSummary(string Id, string Slug, string Name, bool Verified);

public sealed record UserSummary(string Id, string Username, string Name);

public sealed record ReleaseFiles(string Ass, string Srt, string Vtt);

public sealed record Release(
    string Id,
    AnimeSummary Anime,
    double? Episode,
    string? Label,
    TeamSummary? Team,
    UserSummary? Uploader,
    int Version,
    DateTime PublishedAt,
    int DownloadCount,
    int ThankCount,
    ReleaseFiles Files)
{
    /// <summary>Gets who made the release: the team, else the uploader.</summary>
    public string Author => Team?.Name ?? Uploader?.Name ?? Uploader?.Username ?? "akaire";
}

public sealed record Anime(string Id, string Title, string? TitleOriginal, string? TitleEnglish);

public sealed record Pagination(string? NextCursor);

public sealed record Page<T>(IReadOnlyList<T> Data, Pagination? Pagination);

public sealed record One<T>(T Data);

public sealed record Problem(string? Code, string? Message);

public sealed record ErrorBody(Problem? Error);
