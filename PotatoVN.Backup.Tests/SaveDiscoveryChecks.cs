using System.Text.Json;
using PotatoVN.Backup.Core;
using PotatoVN.Backup.Core.Engine;

internal static partial class EngineTests
{
    private static Task SaveFolderCandidatesAsync()
    {
        string root = Work();
        string[] relative = ["SaveData", "Save_Data", "Save Data", "SAVES", "SaveGames", "www/save", "game/saves",
            "data/save", "Sample_Data/SaveData", "Saved/SaveGames", "UserData"];
        var expected = relative.Select(path => Directory.CreateDirectory(Path.Combine(root, path)).FullName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        File.WriteAllText(Path.Combine(root, "UserData", "slot.sav"), "save");
        foreach (var path in new[] { "SaveAssets", "Profile", "www/img/save", "backup/save", "game/scripts" })
            Directory.CreateDirectory(Path.Combine(root, path));
        string host = Path.Combine(root, "SaveData");
        var found = SaveArchiveService.FindSavePathSuggestions(Game(directory: root),
            [host + Path.DirectorySeparatorChar, host, root, Path.Combine(root, "missing")], appDataRoots: [], documentsRoot: "");
        Check(found.Count == expected.Count && found.All(item => !item.IsFile && expected.Contains(item.Path)),
            "仅建议游戏专用存档目录，去除宿主重复、失效路径和安装根目录。");
        Check(found[0].Path == host && found[0].Source.Contains("PotatoVN"), "宿主同一候选应优先保留。");
        return Task.CompletedTask;
    }

    private static async Task LooseSaveCandidatesAsync()
    {
        string root = Work();
        var game = Game(directory: root);
        string[] files = ["demo_sf.sav", "demo_tyrano_auto_save.sav", "demo_tyrano_data.SAV", "chapter.save",
            "Save01.rvdata2", "Save10.rxdata", "Save02.lsd", "save_1.dat", "systemsave.bin", "global.rmmzsave"];
        foreach (string file in files.Concat(["Game.exe", "icudtl.dat", "snapshot_blob.bin", "SaveTool.exe",
            "SaveData.rar", "System.json", "Actors.rvdata2", "slot.sav.bak", "slot.sav.dll"]))
            File.WriteAllText(Path.Combine(root, file), "synthetic");
        var found = SaveArchiveService.FindSavePathSuggestions(game, [], appDataRoots: [], documentsRoot: "");
        Check(found.Count == files.Length && found.All(item => item.IsFile && files.Contains(Path.GetFileName(item.Path))),
            "根目录文件候选混入了资源或缺少实际存档。");
        var locations = found.Select(item => SaveArchiveService.Describe(item.Path, root, item.IsFile)).ToArray();
        Check(locations.All(item => item.IsFile && item.BaseKind == SaveBaseKind.GameRoot &&
            files.Contains(item.RelativePath)), "散存档必须保存为独立游戏相对路径。");
        var prepared = await SaveArchiveService.PrepareAsync(game, locations, Guid.NewGuid());
        Check(prepared?.Manifest.Files.Count == files.Length &&
            prepared.Manifest.Files.All(item => files.Contains(Path.GetFileName(item.Path))), "备份应只采集确认的文件。");
        var linked = Game(directory: Work());
        Check(locations.All(item => SaveArchiveService.Resolve(item, linked) == Path.Combine(linked.LocalDirectory!, item.RelativePath)),
            "换机器后散存档应定位到新游戏目录。");
    }

    private static Task NamedSaveCandidatesAsync()
    {
        string root = Directory.CreateDirectory(Path.Combine(Work(), "Folder Title")).FullName;
        var game = Game(directory: root);
        game.Name = "作品中文名";
        game.LocalSaveNames = ["Ｇｉｒｌ’ｓ　Ｓｔｏｒｙ！", "空の彼方", null, " ", "——"];
        game.LocalExecutablePath = Path.Combine(root, "Game.exe");
        File.WriteAllText(game.LocalExecutablePath, "");
        File.WriteAllText(Path.Combine(root, "Helper.exe"), "");
        string local = Work(), docs = Work();
        var expected = new[] { "Studio/Girls_Story", "空の彼方", "作品中文名", "folder-title", "RenPy/GirlsStory-123456789" }
            .Select(path => Directory.CreateDirectory(Path.Combine(local, path)).FullName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        expected.Add(Directory.CreateDirectory(Path.Combine(docs, "My Games", "GirlsStory")).FullName);
        foreach (string path in new[] { "game", "Studio/Game", "Studio/Helper", "Other/GirlsStory2", "Games/GirlsStory-trial",
            "Other/GirlsStory-123456789", "Other/TooDeep/GirlsStory", "Programs/GirlsStory", "Other/Girls" })
            Directory.CreateDirectory(Path.Combine(local, path));
        Directory.CreateDirectory(Path.Combine(docs, "Private", "GirlsStory"));
        var found = SaveArchiveService.FindSavePathSuggestions(game, [], appDataRoots: [local], documentsRoot: docs);
        Check(found.Count == expected.Count && found.All(item => expected.Contains(item.Path)),
            "通用 EXE 应使用标题、原名、中文名和目录名，允许标点和全半角差异，排除泛名、相似前缀与深层目录。");
        game.LocalExecutablePath = null;
        Check(expected.SetEquals(SaveArchiveService.FindSavePathSuggestions(game, [], appDataRoots: [local], documentsRoot: docs)
            .Select(item => item.Path)), "未指定且存在多个 EXE 时仍应按游戏名称查找。");
        Check(!JsonSerializer.SerializeToElement(game).TryGetProperty(nameof(GameIdentity.LocalSaveNames), out _),
            "本机检测别名不得进入备份身份。");
        return Task.CompletedTask;
    }

    private static Task EngineTitleCandidatesAsync()
    {
        string root = Work(), local = Work();
        var game = Game(directory: root);
        string unity = Directory.CreateDirectory(Path.Combine(root, "Player_Data")).FullName;
        File.WriteAllText(Path.Combine(unity, "app.info"), "ExampleStudio\r\nThe Real Title\r\n");
        string data = Directory.CreateDirectory(Path.Combine(root, "www", "data")).FullName;
        File.WriteAllText(Path.Combine(data, "System.json"), """{"gameTitle":"Another Story Ver1.02"}""");
        File.WriteAllText(Path.Combine(root, "Game.ini"), "[Game]\nTitle = Fantasy Island\n");
        File.WriteAllText(Path.Combine(root, "package.json"), """{"name":"engine","window":{"title":"Moon Festival"}}""");
        string ini = Directory.CreateDirectory(Path.Combine(local, "FantasyIsland")).FullName;
        string package = Directory.CreateDirectory(Path.Combine(local, "Moon-Festival")).FullName;
        Directory.CreateDirectory(Path.Combine(local, "engine"));
        string first = Directory.CreateDirectory(Path.Combine(local, "ExampleStudio", "TheRealTitle", "NaninovelData")).FullName;
        File.WriteAllText(Path.Combine(first, "GlobalSave.nson"), "save");
        string second = Directory.CreateDirectory(Path.Combine(local, "Another Story", "Saved", "SaveGames")).FullName;
        string logs = Directory.CreateDirectory(Path.Combine(local, "Other", "The Real Title")).FullName;
        Directory.CreateDirectory(Path.Combine(logs, "Unity"));
        File.WriteAllText(Path.Combine(logs, "Player.log"), "");
        File.WriteAllText(Path.Combine(logs, "license.dat"), "");
        Check(new HashSet<string> { first, second, ini, package }.SetEquals(SaveArchiveService.FindAppDataSaveDirectories(game, [local])),
            "应通过引擎元数据找到实际存档子目录，排除仅含日志、统计和许可的目录。");
        File.WriteAllText(Path.Combine(data, "System.json"), "invalid");
        File.WriteAllText(Path.Combine(root, "package.json"), """{"window":false}""");
        File.WriteAllText(Path.Combine(root, "Game.ini"), "Title=Game");
        Check(SaveArchiveService.FindAppDataSaveDirectories(game, [local]).SequenceEqual([first]),
            "格式异常的项目文件不应中断其他匹配。");
        return Task.CompletedTask;
    }
}
