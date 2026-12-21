using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace PotatoVN.Backup.Core.Engine;

public sealed record SavePathSuggestion(string Path, bool IsFile, string Source);

public static partial class SaveArchiveService
{
    private static readonly EnumerationOptions ScanOptions = new()
    {
        AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Offline,
        IgnoreInaccessible = true,
        MatchCasing = MatchCasing.CaseInsensitive
    };

    // 只比较完整名称。不能用游戏名拼接路径，也不能把 game.exe、引擎名等当作游戏身份。
    private static readonly HashSet<string> GenericNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "game", "games", "galgame", "main", "start", "launch", "launcher", "gameplayer", "player", "play",
        "nw", "nwjs", "node", "electron", "unity", "unityplayer", "unitycrashhandler64", "defaultcompany",
        "renpy", "python", "pythonw", "krkr", "krkrz", "kirikiri", "rpgmaker", "rpgmakermv", "rpgmakermz",
        "rpgvxace", "rpgvx", "rpgxp", "rpgrt", "tyranoscript", "tyranobuilder", "config", "settings",
        "test", "demo", "sample", "application", "newproject", "gameproject", "rpgmakervxace", "data", "userdata", "save", "saves", "savedata", "savedgames", "mygames",
        "local", "locallow", "roaming", "appdata", "documents", "programs", "packages", "temp", "cache",
        "microsoft", "windows", "google", "steam", "未命名游戏", "游戏"
    };

    public static IReadOnlyList<SavePathSuggestion> FindSavePathSuggestions(GameIdentity game,
        IEnumerable<string> hostPaths, CancellationToken ct = default, IEnumerable<string>? appDataRoots = null,
        string? documentsRoot = null)
    {
        ct.ThrowIfCancellationRequested();
        var results = new List<SavePathSuggestion>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string path, string source)
        {
            ct.ThrowIfCancellationRequested();
            if (!Path.IsPathFullyQualified(path)) return;
            bool isFile = File.Exists(path);
            if (!isFile && !Directory.Exists(path)) return;
            try
            {
                string full = Path.TrimEndingDirectorySeparator(ValidateTarget(path, game.LocalDirectory));
                if (seen.Add(full)) results.Add(new(full, isFile, source));
            }
            catch (InvalidDataException) { } // 不把宿主提供的安装根目录等受保护位置作为候选。
        }

        foreach (string path in hostPaths) Add(path, "PotatoVN 提供的位置");
        if (!Directory.Exists(game.LocalDirectory)) return results;
        var root = new DirectoryInfo(game.LocalDirectory!);
        var folders = Directories(root);
        var files = Files(root);
        foreach (var folder in folders)
        {
            ct.ThrowIfCancellationRequested();
            string key = Key(folder.Name);
            if (IsSaveFolder(key))
                Add(folder.FullName, "游戏目录内的存档文件夹");
            else if (key is "GAME" or "WWW" or "DATA" or "SAVED" ||
                     folder.Name.EndsWith("_Data", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var child in Directories(folder).Where(d => IsSaveFolder(Key(d.Name))))
                    Add(child.FullName, "游戏子目录内的存档文件夹");
            }
            else if ((key is "USERDATA" or "PROFILE" or "PROFILES") &&
                     Files(folder).Any(IsSaveFile))
                Add(folder.FullName, "发现存档文件的用户数据目录");
        }
        foreach (var file in files.Where(IsSaveFile).OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
            Add(file.FullName, "游戏根目录内的存档文件");

        var names = GetSaveNames(game, root, folders, files);
        appDataRoots ??= UserRoots().Where(r => r.Kind != SaveBaseKind.Documents).Select(r => r.Root);
        foreach (var path in FindNamedFolders(root, names, appDataRoots, false, ct))
            Add(path, "AppData 中与游戏名称匹配的目录");
        documentsRoot ??= Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        foreach (var path in FindNamedFolders(root, names, [documentsRoot], true, ct))
            Add(path, "文档中与游戏名称匹配的目录");
        return results;
    }

    private static bool IsSaveFolder(string key) => key is
        "SAVE" or "SAVES" or "NANINOVELDATA" or "SAVEDATA" or "SAVEDATAS" or "SAVEGAME" or "SAVEGAMES" or
        "SAVEDGAMES" or "SAVEFILE" or "SAVEFILES" or "存档" or "セーブ" or "セーブデータ";

    private static bool IsSaveFile(FileInfo file)
    {
        string ext = file.Extension.ToLowerInvariant();
        if (ext is ".sav" or ".save" or ".rpgsave" or ".rmmzsave" or ".ksd" or ".es3" or ".nson") return true;
        // RPG Maker 旧版及通用数据格式只接受明确的存档名，避免选入资源、脚本、引擎快照。
        if (ext is not (".rxdata" or ".rvdata" or ".rvdata2" or ".lsd" or ".dat" or ".bin" or ".json")) return false;
        string stem = Key(Path.GetFileNameWithoutExtension(file.Name)).TrimEnd("0123456789".ToCharArray());
        return stem is "SAVE" or "SAVEDATA" or "SAVEGAME" or "SAVEFILE" or "AUTOSAVE" or "QUICKSAVE" or "SYSTEMSAVE";
    }

    private static string Key(string name)
    {
        try
        {
            string normalized = name.Normalize(NormalizationForm.FormKC);
            return string.Concat(normalized.Where(char.IsLetterOrDigit)).ToUpperInvariant();
        }
        catch (ArgumentException) { return ""; } // 文件系统可能包含孤立的 UTF-16 代理字符。
    }

    private static HashSet<string> GetSaveNames(GameIdentity game, DirectoryInfo root,
        DirectoryInfo[] folders, FileInfo[] files)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void AddName(string? name)
        {
            if (string.IsNullOrWhiteSpace(name) || name.Length > 512 || name.Contains('\uFFFD')) return;
            name = name.Trim();
            AddKey(name);
            // 只剥离显式的版本标记，保留标题中的续作编号。
            int version = name.LastIndexOf(" v", StringComparison.OrdinalIgnoreCase);
            if (version <= 0) return;
            string suffix = name[(version + 2)..];
            if (suffix.StartsWith("er", StringComparison.OrdinalIgnoreCase)) suffix = suffix[2..];
            suffix = suffix.TrimStart('.', ' ');
            if (suffix.Length > 0 && char.IsAsciiDigit(suffix[0]) && suffix.All(c => char.IsAsciiDigit(c) || c == '.'))
                AddKey(name[..version]);
        }

        void AddKey(string name)
        {
            string key = Key(name);
            if (key.Length >= 2 && key.Any(char.IsLetter) && !GenericNames.Contains(key)) names.Add(key);
        }

        AddName(game.Name);
        foreach (var name in game.LocalSaveNames) AddName(name);
        AddName(root.Name);

        var executables = files.Where(file => file.Extension.Equals(".exe", StringComparison.OrdinalIgnoreCase)).ToArray();
        string? exe = game.LocalExecutablePath;
        if (string.IsNullOrWhiteSpace(exe)) exe = executables.Length == 1 ? executables[0].FullName : null;
        if (exe != null && string.Equals(Path.GetExtension(exe), ".exe", StringComparison.OrdinalIgnoreCase))
        {
            AddName(Path.GetFileNameWithoutExtension(exe));
            // 只读游戏根目录内已枚举到的启动程序的版本资源，不运行程序。
            var local = executables.FirstOrDefault(f => f.FullName.Equals(exe, StringComparison.OrdinalIgnoreCase)
                || f.Name.Equals(exe, StringComparison.OrdinalIgnoreCase));
            if (local != null)
            {
                try
                {
                    var info = FileVersionInfo.GetVersionInfo(local.FullName);
                    AddName(info.ProductName);
                    AddName(info.FileDescription);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { }
            }
        }

        // Game.exe 常由引擎提供。读取游戏项目自己的标题，不把包名或引擎名当作作品名。
        if (ReadMetadata(root, "Game.ini", 64 * 1024) is { } ini)
        {
            foreach (string line in ini.Split('\n'))
            {
                int separator = line.IndexOf('=');
                if (separator <= 0 || !line[..separator].Trim().Equals("Title", StringComparison.OrdinalIgnoreCase)) continue;
                AddName(line[(separator + 1)..].Trim().Trim('"'));
                break;
            }
        }
        ReadTitle(root, "package.json", "window", "title");
        foreach (var folder in folders)
        {
            // Unity 的启动器、项目名和实际产品名可以完全不同，app.info 第二行是产品名。
            if (folder.Name.EndsWith("_Data", StringComparison.OrdinalIgnoreCase))
            {
                string? info = ReadMetadata(folder, "app.info", 4096);
                if (info != null) AddName(info.Split('\n').ElementAtOrDefault(1));
            }
            if (folder.Name.Equals("data", StringComparison.OrdinalIgnoreCase))
                ReadTitle(folder, "System.json", "gameTitle");
            if (folder.Name.Equals("www", StringComparison.OrdinalIgnoreCase))
            {
                ReadTitle(folder, "package.json", "window", "title");
                foreach (var data in Directories(folder).Where(d => d.Name.Equals("data", StringComparison.OrdinalIgnoreCase)))
                    ReadTitle(data, "System.json", "gameTitle");
            }
        }
        return names;

        void ReadTitle(DirectoryInfo parent, string file, params string[] properties)
        {
            string? json = ReadMetadata(parent, file, 1024 * 1024);
            if (json == null) return;
            try
            {
                using var document = JsonDocument.Parse(json);
                var value = document.RootElement;
                foreach (string property in properties)
                    if (value.ValueKind != JsonValueKind.Object || !value.TryGetProperty(property, out value)) return;
                if (value.ValueKind == JsonValueKind.String) AddName(value.GetString());
            }
            catch (JsonException) { } // 加密或非标准资源不影响其他规则。
        }
    }

    private static string? ReadMetadata(DirectoryInfo parent, string fileName, int limit)
    {
        try
        {
            var file = new FileInfo(Path.Combine(parent.FullName, fileName));
            if (!file.Exists || (file.Attributes & ScanOptions.AttributesToSkip) != 0 || file.Length > limit) return null;
            return File.ReadAllText(file.FullName);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public static IEnumerable<string> FindAppDataSaveDirectories(GameIdentity game, IEnumerable<string>? appDataRoots = null)
    {
        if (!Directory.Exists(game.LocalDirectory)) return [];
        var root = new DirectoryInfo(game.LocalDirectory!);
        var names = GetSaveNames(game, root, Directories(root), Files(root));
        appDataRoots ??= UserRoots().Where(r => r.Kind != SaveBaseKind.Documents).Select(r => r.Root);
        return FindNamedFolders(root, names, appDataRoots, false, CancellationToken.None);
    }

    private static IEnumerable<string> FindNamedFolders(DirectoryInfo installation, HashSet<string> names,
        IEnumerable<string> roots, bool documents, CancellationToken ct)
    {
        if (names.Count == 0) yield break;
        foreach (string path in roots.Where(Directory.Exists))
        {
            foreach (var folder in Directories(new DirectoryInfo(path)))
            {
                ct.ThrowIfCancellationRequested();
                string parent = Key(folder.Name);
                if (parent is "PROGRAMS" or "PACKAGES" or "TEMP" or "MICROSOFT" or "WINDOWS" or "GOOGLE" or "CACHE") continue;
                if (names.Contains(parent) && SelectSaveDirectory(installation, folder) is string direct)
                    yield return direct;

                // AppData 仅再查一级工作室目录。文档不遍历个人子目录，仅展开常见游戏容器。
                if (documents && parent is not ("MYGAMES" or "SAVEDGAMES" or "GAMES")) continue;
                foreach (var child in Directories(folder))
                {
                    ct.ThrowIfCancellationRequested();
                    string key = Key(child.Name);
                    // Ren'Py 常在游戏名后附加数字 ID。只在 RenPy 下移除该后缀，保留标题中的数字。
                    int dash = child.Name.LastIndexOf('-');
                    if (parent == "RENPY" && dash > 0 && child.Name.Length - dash > 6 &&
                        child.Name[(dash + 1)..].All(char.IsAsciiDigit) && !names.Contains(key))
                        key = Key(child.Name[..dash]);
                    if (names.Contains(key) && SelectSaveDirectory(installation, child) is string nested)
                        yield return nested;
                }
            }
        }
    }

    private static string? SelectSaveDirectory(DirectoryInfo installation, DirectoryInfo candidate)
    {
        // 游戏本身可能装在文档或 AppData 中。既不能建议其上级，也不能误选同名安装目录。
        string root = Path.TrimEndingDirectorySeparator(installation.FullName) + Path.DirectorySeparatorChar;
        string path = candidate.FullName + Path.DirectorySeparatorChar;
        if (root.StartsWith(path, StringComparison.OrdinalIgnoreCase) || path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return null;
        var folders = Directories(candidate);
        var naninovel = folders.FirstOrDefault(d => d.Name.Equals("NaninovelData", StringComparison.OrdinalIgnoreCase));
        if (naninovel != null) return naninovel.FullName;
        var saved = folders.FirstOrDefault(d => d.Name.Equals("Saved", StringComparison.OrdinalIgnoreCase));
        if (saved != null && Directories(saved).FirstOrDefault(d => Key(d.Name) == "SAVEGAMES") is { } saveGames)
            return saveGames.FullName;

        var files = Files(candidate);
        if (files.Any(f => f.Extension.Equals(".exe", StringComparison.OrdinalIgnoreCase))) return null;
        // Unity 即使没有产生文件存档，也会创建日志、统计和许可文件。
        if (files.Length + folders.Length > 0 &&
            files.All(f => f.Extension.Equals(".log", StringComparison.OrdinalIgnoreCase) ||
                           f.Name.Equals("license.dat", StringComparison.OrdinalIgnoreCase)) &&
            folders.All(d => Key(d.Name) is "UNITY" or "CRASHES" or "CACHE" or "ANALYTICS")) return null;
        return candidate.FullName;
    }

    // 目录可能在扫描中消失或拒绝访问，局部失败不丢弃其余候选。
    private static DirectoryInfo[] Directories(DirectoryInfo parent)
    {
        try { return parent.GetDirectories("*", ScanOptions); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    private static FileInfo[] Files(DirectoryInfo parent)
    {
        try { return parent.GetFiles("*", ScanOptions); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }
}
