using System.Reflection;
using System.Text.RegularExpressions;
using TodoApp.Services;

namespace JeffBox.Tests;

public partial class LocTests
{
    [GeneratedRegex(@"\{\d+(?:[:,][^}]*)?\}")]
    private static partial Regex FormatPlaceholderRegex();

    static Dictionary<string, string> GetBaseDict(string fieldName)
    {
        var field = typeof(Loc).GetField(fieldName, BindingFlags.Static | BindingFlags.NonPublic);
        Assert.NotNull(field);
        var dict = field!.GetValue(null) as Dictionary<string, string>;
        Assert.NotNull(dict);
        return dict!;
    }

    static IEnumerable<KeyValuePair<string, (string Zh, string En)>> GetExtensionTable(string methodName)
    {
        var method = typeof(Loc).GetMethod(methodName, BindingFlags.Static | BindingFlags.NonPublic);
        Assert.NotNull(method);
        var entries = method!.Invoke(null, null) as IEnumerable<KeyValuePair<string, (string Zh, string En)>>;
        Assert.NotNull(entries);
        return entries!;
    }

    static string[] ExtractPlaceholders(string template) =>
        FormatPlaceholderRegex()
            .Matches(template)
            .Select(m => m.Value)
            .Distinct()
            .OrderBy(s => s, StringComparer.Ordinal)
            .ToArray();

    [Fact]
    public void BaseTables_ZhAndEnKeysMatchExactlyAndAreNonEmpty()
    {
        var zh = GetBaseDict("Zh");
        var en = GetBaseDict("En");

        var missingInEn = zh.Keys.Except(en.Keys).ToList();
        var missingInZh = en.Keys.Except(zh.Keys).ToList();

        Assert.True(missingInEn.Count == 0, "Missing in En: " + string.Join(", ", missingInEn));
        Assert.True(missingInZh.Count == 0, "Missing in Zh: " + string.Join(", ", missingInZh));

        foreach (var key in zh.Keys)
        {
            Assert.False(string.IsNullOrWhiteSpace(zh[key]), $"Empty Zh value for key '{key}'");
            Assert.False(string.IsNullOrWhiteSpace(en[key]), $"Empty En value for key '{key}'");
            Assert.Equal(ExtractPlaceholders(zh[key]), ExtractPlaceholders(en[key]));
        }
    }

    [Fact]
    public void ExtensionTables_HaveUniqueKeysAndBothZhAndEn()
    {
        var zh = GetBaseDict("Zh");
        var en = GetBaseDict("En");
        var seen = new HashSet<string>(zh.Keys, StringComparer.Ordinal);

        var methodNames = new[]
        {
            "ShellStrings",
            "TodoStrings",
            "MdStrings",
            "LauncherStrings",
            "ControlsStrings",
            "BackupStrings",
            "ToolStrings",
        };

        foreach (var methodName in methodNames)
        {
            foreach (var kv in GetExtensionTable(methodName))
            {
                Assert.False(string.IsNullOrWhiteSpace(kv.Key), $"Blank key in {methodName}");
                Assert.False(zh.ContainsKey(kv.Key) || en.ContainsKey(kv.Key),
                    $"Extension key '{kv.Key}' in {methodName} duplicates base table");
                Assert.True(seen.Add(kv.Key), $"Duplicate extension key '{kv.Key}' in {methodName}");
                Assert.False(string.IsNullOrWhiteSpace(kv.Value.Zh), $"Empty Zh for '{kv.Key}' in {methodName}");
                Assert.False(string.IsNullOrWhiteSpace(kv.Value.En), $"Empty En for '{kv.Key}' in {methodName}");
                Assert.Equal(ExtractPlaceholders(kv.Value.Zh), ExtractPlaceholders(kv.Value.En));
            }
        }
    }

    [Fact]
    public void LocGet_ReturnsLocalizedStringsForBothLanguages()
    {
        var prev = Loc.Lang;
        try
        {
            Loc.Init("zh");
            Assert.Equal("添加", Loc.Get("Add"));

            Loc.Init("en");
            Assert.Equal("Add", Loc.Get("Add"));
        }
        finally
        {
            Loc.Init(prev);
        }
    }
}
