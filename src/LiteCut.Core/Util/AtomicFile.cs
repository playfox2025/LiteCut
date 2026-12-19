using System.Text;

namespace LiteCut.Core.Util;

public static class AtomicFile
{
    /// <summary>tmp → Flush(true) → File.Replace（目标不存在时 Move）；失败保留 tmp 与 bak（SPEC §5.3）。</summary>
    public static void WriteAtomic(string path, string content)
    {
        var full = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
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
