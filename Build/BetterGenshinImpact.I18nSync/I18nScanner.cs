using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace BetterGenshinImpact.I18nSync;

internal sealed record I18nScanResult(IReadOnlyList<string> Keys, int XamlFileCount, int CodeFileCount);

internal static partial class I18nScanner
{
    [GeneratedRegex(@"\{i18n:T\s+(?<key>[^{}]+?)\}", RegexOptions.CultureInvariant)]
    private static partial Regex I18nKeyRegex();

    [GeneratedRegex(@"I18nService\.Instance\.Translate\(\s*""(?<key>[^""]+)""\s*\)", RegexOptions.CultureInvariant)]
    private static partial Regex CodeTranslationKeyRegex();

    [GeneratedRegex(@"new\s+(?:HotKeySettingModel|StatusItem)\(\s*""(?<key>[^""]+)""", RegexOptions.CultureInvariant)]
    private static partial Regex CodeModelKeyRegex();

    /// <summary>
    /// 独立任务声明：<c>[SoloTaskInfo(TaskId, "显示名", Group = "分组", ...)]</c> 中的全部字符串字面量都是界面文案。
    /// 显示名与分组在菜单、任务计划和一条龙的展示处按当前界面语言翻译，数据层的任务标识与特性原文保持不变。
    /// </summary>
    [GeneratedRegex(@"\[SoloTaskInfo\((?<args>.*?)\)\]", RegexOptions.CultureInvariant | RegexOptions.Singleline)]
    private static partial Regex SoloTaskInfoAttributeRegex();

    [GeneratedRegex("\"(?<key>(?:[^\"\\\\{}]|\\\\.)+)\"", RegexOptions.CultureInvariant)]
    private static partial Regex SoloTaskInfoLiteralRegex();

    /// <summary>
    /// 任务参数与结果字段的中文显示名映射：<c>PuloniaTaskFieldNames.Names</c> 的值是参数编辑器、一条龙设置卡片和运行历史共用的界面文案。
    /// 仅在此文件中匹配 <c>{ "snake_key", "中文显示名" }</c> 形状，避免误收其他字典字面量。
    /// </summary>
    [GeneratedRegex("\\{\\s*\"[a-z][a-z0-9_]*\"\\s*,\\s*\"(?<key>(?:[^\"\\\\{}]|\\\\.)+)\"\\s*\\}", RegexOptions.CultureInvariant)]
    private static partial Regex FieldNameMapLiteralRegex();

    public static I18nScanResult Scan(string projectDirectory)
    {
        var keys = new List<string>();
        var knownKeys = new HashSet<string>(StringComparer.Ordinal);
        var xamlFileCount = 0;
        var codeFileCount = 0;

        foreach (var filePath in Directory
                     .EnumerateFiles(projectDirectory, "*.xaml", SearchOption.AllDirectories)
                     .Where(path => !IsBuildOutput(projectDirectory, path))
                     .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
        {
            xamlFileCount++;
            XDocument document;
            try
            {
                document = XDocument.Load(filePath, LoadOptions.PreserveWhitespace | LoadOptions.SetLineInfo);
            }
            catch (Exception exception)
            {
                throw new InvalidDataException($"解析 XAML 失败：{filePath}", exception);
            }

            foreach (var attribute in document.Descendants().Attributes())
            {
                AddMatches(I18nKeyRegex().Matches(attribute.Value), keys, knownKeys);
            }
        }

        foreach (var filePath in Directory
                     .EnumerateFiles(projectDirectory, "*.cs", SearchOption.AllDirectories)
                     .Where(path => !IsBuildOutput(projectDirectory, path))
                     .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
        {
            codeFileCount++;
            var source = RemoveComments(File.ReadAllText(filePath));
            AddMatches(CodeTranslationKeyRegex().Matches(source), keys, knownKeys, normalizeCSharpEscapes: true);
            AddMatches(CodeModelKeyRegex().Matches(source), keys, knownKeys, normalizeCSharpEscapes: true);
            // 独立任务特性的显示名、分组与说明是界面文案，同样登记为 Key。
            foreach (Match attribute in SoloTaskInfoAttributeRegex().Matches(source))
            {
                AddMatches(SoloTaskInfoLiteralRegex().Matches(attribute.Groups["args"].Value),
                    keys, knownKeys, normalizeCSharpEscapes: true);
            }
            // 任务参数字段显示名映射只存在于 PuloniaTaskFieldNames.cs，按文件名限定。
            if (filePath.EndsWith("PuloniaTaskFieldNames.cs", StringComparison.OrdinalIgnoreCase))
            {
                AddMatches(FieldNameMapLiteralRegex().Matches(source), keys, knownKeys, normalizeCSharpEscapes: true);
            }
        }

        return new I18nScanResult(keys, xamlFileCount, codeFileCount);
    }

    /// <summary>
    /// XAML 键两侧的半角引号是标记扩展的转义写法（键本身含逗号或等号时必须加引号），登记时去掉，只保留键正文。
    /// </summary>
    private static string UnquoteKey(string key)
    {
        key = key.Trim();
        return key.Length >= 2
            && ((key.StartsWith("'", StringComparison.Ordinal) && key.EndsWith("'", StringComparison.Ordinal))
                || (key.StartsWith("\"", StringComparison.Ordinal) && key.EndsWith("\"", StringComparison.Ordinal)))
            ? key[1..^1]
            : key;
    }

    private static void AddMatches(
        MatchCollection matches,
        ICollection<string> keys,
        ISet<string> knownKeys,
        bool normalizeCSharpEscapes = false)
    {
        foreach (Match match in matches)
        {
            var key = UnquoteKey(match.Groups["key"].Value);
            if (normalizeCSharpEscapes)
            {
                key = NormalizeCSharpEscapes(key);
            }

            if (key.Length > 0 && knownKeys.Add(key))
            {
                keys.Add(key);
            }
        }
    }

    private static string NormalizeCSharpEscapes(string key)
    {
        key = Regex.Replace(
            key,
            @"\\u(?<code>[0-9a-fA-F]{4})",
            unicodeMatch => ((char)Convert.ToInt32(unicodeMatch.Groups["code"].Value, 16)).ToString(),
            RegexOptions.CultureInvariant);

        return key
            .Replace("\\n", "\n", StringComparison.Ordinal)
            .Replace("\\r", "\r", StringComparison.Ordinal)
            .Replace("\\t", "\t", StringComparison.Ordinal)
            .Replace("\\\"", "\"", StringComparison.Ordinal)
            .Replace("\\\\", "\\", StringComparison.Ordinal);
    }

    private static string RemoveComments(string source)
    {
        return Regex.Replace(
            source,
            @"//.*?$|/\*.*?\*/",
            string.Empty,
            RegexOptions.Multiline | RegexOptions.Singleline | RegexOptions.CultureInvariant);
    }

    private static bool IsBuildOutput(string projectDirectory, string filePath)
    {
        var relativePath = Path.GetRelativePath(projectDirectory, filePath);
        return relativePath
            .Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries)
            .Any(segment => segment.Equals("bin", StringComparison.OrdinalIgnoreCase)
                            || segment.Equals("obj", StringComparison.OrdinalIgnoreCase));
    }
}
