using System.Text.RegularExpressions;

namespace ArtifactVNManager.Core.Library;

/// <summary>VNDB 简介里的标注不属于正文。SPOILER 只去掉标签、保留正文；来源标注整段去掉。</summary>
public static partial class DescriptionText
{
    // "Taken from"/"Edited from" 内部常嵌 [URL=...]…[/URL]，允许一层嵌套括号。
    [GeneratedRegex(@"\[(?:taken?\s*from|edited\s*from)(?:[^\[\]]|\[[^\[\]]*\])*\]", RegexOptions.IgnoreCase)]
    private static partial Regex SourceBlock();

    [GeneratedRegex(@"\[/?(?:spoiler|url)[^\]]*\]", RegexOptions.IgnoreCase)]
    private static partial Regex LeftoverTag();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex BlankLines();

    public static string? Clean(string? text)
    {
        if (text is null)
            return null;

        string cleaned = SourceBlock().Replace(text, string.Empty);
        cleaned = LeftoverTag().Replace(cleaned, string.Empty);
        cleaned = BlankLines().Replace(cleaned, "\n\n");
        return cleaned.Trim();
    }
}
