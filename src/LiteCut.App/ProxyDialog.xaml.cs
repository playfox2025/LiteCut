using System.Windows;

namespace LiteCut.App;

public partial class ProxyDialog : Window
{
    private readonly CancellationTokenSource _cts = new();

    public CancellationToken Token => _cts.Token;

    public event EventHandler? CancelRequested;

    public ProxyDialog(string title, string cancelText, string fileName)
    {
        InitializeComponent();
        Title = title;
        TitleText.Text = title;
        FileNameText.Text = fileName;
        CancelButton.Content = cancelText;
    }

    public void UpdateProgress(string fileName, double fraction)
    {
        FileNameText.Text = fileName;
        var clamped = Math.Clamp(fraction, 0, 1);
        Progress.Value = clamped;
        PercentText.Text = $"{(int)Math.Round(clamped * 100)}%";
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        CancelButton.IsEnabled = false;
        _cts.Cancel();
        CancelRequested?.Invoke(this, EventArgs.Empty);
    }
}