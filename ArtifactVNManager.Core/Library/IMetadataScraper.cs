using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace ArtifactVNManager.Core.Library;

public interface IMetadataScraper
{
    /// <summary>来源 ID 用于配置和入库记录。更改它会影响已有记录的来源关联。</summary>
    string Id { get; }
    string Name { get; }
    Task<ScraperSearchResult> SearchAsync(string title, CancellationToken cancellationToken);
    Task<byte[]> DownloadImageAsync(Uri address, bool original, CancellationToken cancellationToken);
}

public interface IMetadataScraperWithDetails : IMetadataScraper
{
    Task<ScrapedGame> ReadDetailsAsync(ScrapedGame game, CancellationToken cancellationToken);
}

/// <summary>More 为 true 表示当前列表未列全，调用方可提示用户缩小搜索范围。</summary>
public sealed record ScraperSearchResult(IReadOnlyList<ScrapedGame> Games, bool More = false);
