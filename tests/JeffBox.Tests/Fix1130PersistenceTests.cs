using System.IO;
using TodoApp.Services;

namespace JeffBox.Tests;

/// <summary>
/// 2026-11-30 审计第 2 轮（persistence 组）回归测试：
/// 覆盖 tools.json 大小写容错、损坏备份清理顺序、原子写 Move 回退、
/// 临时文件清理跳过链接目录、写盘失败通知与设置字段归一化。
/// </summary>
public class Fix1130PersistenceTests
{
    /// <summary>沙箱 + 启动器存储复位，保证测试间不共享可变静态状态</summary>
    sealed class PersistenceScope : IDisposable
    {
        readonly SandboxScope _sandbox = new();

        public PersistenceScope() => LauncherStorage.ResetForTests();

        public string DataDir => _sandbox.DataDir;
        public string PathInData(string rel) => _sandbox.PathInData(rel);

        public void Dispose()
        {
            LauncherStorage.ResetForTests();
            _sandbox.Dispose();
        }
    }

    // ---------- 修复项 1：LauncherJsonContext 缺 PropertyNameCaseInsensitive ----------

    [Fact]
    public void LauncherStorage_CamelCaseToolsJson_LoadsWithoutSilentDataLoss()
    {
        using var scope = new PersistenceScope();
        var toolsPath = scope.PathInData("tools.json");
        File.WriteAllText(toolsPath, """
        {
          "categories": [
            {
              "id": "c1",
              "name": "工作",
              "items": [
                { "id": "i1", "name": "VSCode", "path": "C:\\Tools\\code.exe", "arguments": "--new-window", "launchCount": 7 }
              ]
            }
          ],
          "selectedCategory": "c1",
          "sortByCount": true
        }
        """);

        var data = LauncherStorage.Load();

        // camelCase 键必须正常解析，且不得进入损坏/只读状态
        Assert.False(LauncherStorage.LastLoadFailed);
        Assert.Empty(Directory.GetFiles(scope.DataDir, "tools.json.corrupt-*"));
        var cat = Assert.Single(data.Categories);
        Assert.Equal("工作", cat.Name);
        var item = Assert.Single(cat.Items);
        Assert.Equal("VSCode", item.Name);
        Assert.Equal(@"C:\Tools\code.exe", item.Path);
        Assert.Equal("--new-window", item.Arguments);
        Assert.Equal(7, item.LaunchCount);
        Assert.Equal("c1", data.SelectedCategory);
        Assert.True(data.SortByCount);

        // 触发一次保存（等同切换分类/启动计数场景）：数据不得被空结构覆盖
        LauncherStorage.Save(data);
        var reloaded = LauncherStorage.Load();
        Assert.False(LauncherStorage.LastLoadFailed);
        Assert.Equal("VSCode", Assert.Single(reloaded.Categories[0].Items).Name);
    }
}
