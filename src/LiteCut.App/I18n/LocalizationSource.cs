using System.ComponentModel;
using LiteCut.Core.I18n;

namespace LiteCut.App.I18n;

/// <summary>XAML 绑定入口：{Binding Source={x:Static i18n:Loc.Current}, Path=[key]}；语言切换触发 Item[]。</summary>
public sealed class LocalizationSource : INotifyPropertyChanged
{
    private readonly LanguageService _lang;

    public static LocalizationSource Current { get; private set; } = null!;

    public LocalizationSource(LanguageService lang)
    {
        _lang = lang;
        Current = this;
        _lang.Changed += (_, _) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
    }

    public string this[string key] => _lang.Get(key);

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Format(string key, params object?[] args) => _lang.Format(key, args);

    public LanguageService Service => _lang;
}
