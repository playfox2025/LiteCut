namespace LiteCut.Core;

public static class AppInfo
{
    public const string Name = "LiteCut";
    public const string Version = "Alpha_v0.9.6-01021644";
    public const string ProjectSchema = "litecut.project";
    public const string PreferencesSchema = "litecut.preferences";
    public const string LanguageSchema = "litecut.lang";
    public const string SkinSchema = "litecut.skin";

    /// <summary>当前程序能写入的工程格式版本。</summary>
    public const int ProjectSchemaVersion = 1;

    /// <summary>当前程序能读懂的最低工程格式版本。</summary>
    public const int MinReaderVersion = 1;
}
