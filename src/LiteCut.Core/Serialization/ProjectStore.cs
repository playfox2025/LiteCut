using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using LiteCut.Core.Model;

namespace LiteCut.Core.Serialization;

public enum ProjectErrorCode { Corrupt, SchemaMismatch, UnsupportedVersion, MissingAsset, DuplicateId }

public sealed class ProjectFormatException : Exception
{
    public ProjectErrorCode Code { get; }
    public ProjectFormatException(ProjectErrorCode code, string message) : base(message) => Code = code;
}

public sealed class ProjectLoadResult
{
    public required ProjectDocument Document { get; init; }
    public List<string> Warnings { get; init; } = new();
}

public static class ProjectStore
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        NumberHandling = JsonNumberHandling.AllowReadingFromString
    };

    public static ProjectLoadResult Load(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("path required", nameof(path));
        if (!File.Exists(path)) throw new FileNotFoundException(path);
        var json = File.ReadAllText(path, Encoding.UTF8);
        return Deserialize(json, path);
    }

    public static ProjectLoadResult Deserialize(string json, string sourcePath = "")
    {
        ProjectDocument? doc;
        try
        {
            doc = JsonSerializer.Deserialize<ProjectDocument>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new ProjectFormatException(ProjectErrorCode.Corrupt,
                $"工程文件损坏，无法解析：{ex.Message}");
        }

        if (doc is null) throw new ProjectFormatException(ProjectErrorCode.Corrupt, "工程文件内容为空。");
        return Validate(doc, sourcePath);
    }

    public static ProjectLoadResult Validate(ProjectDocument doc, string sourcePath = "")
    {
        if (!string.Equals(doc.Schema, AppInfo.ProjectSchema, StringComparison.Ordinal))
            throw new ProjectFormatException(ProjectErrorCode.SchemaMismatch,
                $"不是 {AppInfo.Name} 工程（schema={doc.Schema}）。");
        if (doc.SchemaVersion <= 0 || doc.MinReaderVersion <= 0)
            throw new ProjectFormatException(ProjectErrorCode.Corrupt, "工程版本字段非法。");
        if (doc.MinReaderVersion > AppInfo.ProjectSchemaVersion)
            throw new ProjectFormatException(ProjectErrorCode.UnsupportedVersion,
                $"工程需要 {doc.MinReaderVersion} 版读取器，当前程序仅支持 {AppInfo.ProjectSchemaVersion}。");
        if (doc.SchemaVersion > AppInfo.ProjectSchemaVersion)
            throw new ProjectFormatException(ProjectErrorCode.UnsupportedVersion,
                $"工程格式版本 {doc.SchemaVersion} 高于当前程序 {AppInfo.ProjectSchemaVersion}，请升级。");

        doc.Normalize();
        var warnings = new List<string>();

        var assetIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var asset in doc.Assets)
        {
            if (string.IsNullOrWhiteSpace(asset.Id) || !assetIds.Add(asset.Id))
                throw new ProjectFormatException(ProjectErrorCode.DuplicateId, $"素材 ID 重复或为空：{asset.Id}");
            if (string.IsNullOrWhiteSpace(asset.Path))
                throw new ProjectFormatException(ProjectErrorCode.Corrupt, $"素材 {asset.Id} 缺少路径。");
            if (asset.DurationUs < 0) asset.DurationUs = 0;
            asset.Name = string.IsNullOrWhiteSpace(asset.Name) ? Path.GetFileName(asset.Path) : asset.Name;
        }

        foreach (var track in doc.Tracks)
        {
            if (track.Kind == TrackKind.Video)
            {
                foreach (var clip in track.Clips.Where(c => c.Kind == ClipKind.Audio).ToList())
                    throw new ProjectFormatException(ProjectErrorCode.Corrupt, $"视频轨 {track.Id} 不允许音频剪辑 {clip.Id}");
            }
            else
            {
                foreach (var clip in track.Clips.Where(c => c.Kind != ClipKind.Audio).ToList())
                    throw new ProjectFormatException(ProjectErrorCode.Corrupt, $"音频轨 {track.Id} 只允许音频剪辑 {clip.Id}");
            }

            foreach (var clip in track.Clips)
            {
                if (clip.StartUs < 0) clip.StartUs = 0;
                if (clip.DurationUs <= 0) clip.DurationUs = 1;
                if (clip.SourceInUs < 0) clip.SourceInUs = 0;
                if (clip.Kind != ClipKind.Text && !assetIds.Contains(clip.AssetId))
                    throw new ProjectFormatException(ProjectErrorCode.MissingAsset,
                        $"剪辑 {clip.Id} 引用了不存在的素材 {clip.AssetId}");
                if (clip.Kind is ClipKind.Image or ClipKind.Text && clip.SourceInUs != 0) clip.SourceInUs = 0;
            }

            NormalizeOverlaps(track, warnings);
        }

        doc.Project.ModifiedAt = string.IsNullOrWhiteSpace(doc.Project.ModifiedAt)
            ? DateTime.UtcNow.ToString("O")
            : doc.Project.ModifiedAt;
        doc.Project.Name = string.IsNullOrWhiteSpace(doc.Project.Name) ? "未命名" : doc.Project.Name;
        return new ProjectLoadResult { Document = doc, Warnings = warnings };
    }

    /// <summary>同轨重叠按覆盖规则修正：后开始的剪辑左边缘被切掉（§5.2）。</summary>
    private static void NormalizeOverlaps(Track track, List<string> warnings)
    {
        var clips = track.Clips.OrderBy(c => c.StartUs).ThenBy(c => c.Id, StringComparer.Ordinal).ToList();
        var result = new List<Clip>();
        foreach (var clip in clips)
        {
            if (result.Count == 0)
            {
                result.Add(clip);
                continue;
            }

            var prev = result[^1];
            if (clip.StartUs >= prev.End)
            {
                result.Add(clip);
                continue;
            }

            var delta = prev.End - clip.StartUs;
            var originalStart = clip.StartUs;
            var originalDuration = clip.DurationUs;
            if (clip.Kind is ClipKind.Video or ClipKind.Audio) clip.SourceInUs += delta;
            clip.StartUs += delta;
            clip.DurationUs -= delta;
            if (clip.DurationUs <= 0)
            {
                warnings.Add($"轨道 {track.Id} 剪辑 {clip.Id} 完全被覆盖，已删除。");
                continue;
            }

            warnings.Add(
                $"轨道 {track.Id} 剪辑 {clip.Id} 与 {prev.Id} 重叠 {delta} us，已按覆盖修正（start {originalStart}→{clip.StartUs}，duration {originalDuration}→{clip.DurationUs}）。");
            result.Add(clip);
        }

        track.Clips = result;
    }

    public static string Serialize(ProjectDocument doc)
    {
        doc.Normalize();
        doc.Project.ModifiedAt = DateTime.UtcNow.ToString("O");
        return JsonSerializer.Serialize(doc, JsonOptions);
    }

    public static void Save(ProjectDocument doc, string path)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("path required", nameof(path));
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var json = Serialize(doc);
        WriteAtomic(path, json);
    }

    public static void WriteAtomic(string path, string content)
    {
        var full = Path.GetFullPath(path);
        var tmp = full + ".tmp";
        var bak = full + ".bak";
        var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(content);
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024,
                   FileOptions.WriteThrough))
        {
            fs.Write(bytes, 0, bytes.Length);
            fs.Flush(flushToDisk: true);
        }

        if (File.Exists(full))
            File.Replace(tmp, full, bak, ignoreMetadataErrors: true);
        else
            File.Move(tmp, full);
    }
}
