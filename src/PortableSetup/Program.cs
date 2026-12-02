using System.Diagnostics;

namespace FridaPortableSetup;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args is ["--extract-to", var directory])
        {
            try { EmbeddedPackage.Extract(directory); return 0; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                Console.Error.WriteLine(ex.Message);
                return 1;
            }
        }

        ApplicationConfiguration.Initialize();
        Application.Run(new SetupForm());
        return 0;
    }
}

internal sealed class SetupForm : Form
{
    private const string FolderName = "Frida Portable 2.10.0";
    private readonly TextBox _directory = new() { Dock = DockStyle.Fill, BackColor = Color.FromArgb(34, 42, 55), ForeColor = Color.White };
    private readonly Label _status = new() { AutoSize = true, ForeColor = Color.FromArgb(180, 197, 219) };
    private readonly ProgressBar _progress = new() { Dock = DockStyle.Fill, Visible = false };
    private readonly Button _choose = MakeButton("Обзор…", false);
    private readonly Button _primary = MakeButton("Распаковать", true);
    private string? _launchPath;
    private bool _busy;

    public SetupForm()
    {
        Text = "Фрида Portable";
        Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath!);
        Font = new Font("Segoe UI", 10);
        BackColor = Color.FromArgb(19, 25, 36);
        ForeColor = Color.White;
        ClientSize = new Size(550, 267);
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(24, 20, 24, 14), ColumnCount = 2, RowCount = 6 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 112));
        foreach (int height in new[] { 41, 34, 39, 23, 48, 40 })
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
        Controls.Add(layout);

        AddWide(new Label { Text = "Фрида Portable", AutoSize = true, Font = new Font("Segoe UI", 24, FontStyle.Bold) }, 0);
        AddWide(new Label { Text = "Выбери папку для Фриды и её настроек.", AutoSize = true, Anchor = AnchorStyles.Left }, 1);
        _directory.AccessibleName = "Папка для Фриды";
        _directory.Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), FolderName);
        _directory.Margin = new Padding(2, 6, 8, 2);
        layout.Controls.Add(_directory, 0, 2);
        layout.Controls.Add(_choose, 1, 2);
        AddWide(_progress, 3);
        AddWide(_status, 4);
        _status.Text = "Требуется около 1,4 ГБ свободного места.";
        _primary.Anchor = AnchorStyles.Right;
        _primary.Width = 164;
        AddWide(_primary, 5);
        AcceptButton = _primary;
        _choose.Click += ChooseFolder;
        _primary.Click += RunSetup;
        FormClosing += (_, e) => { if (_busy) e.Cancel = true; };

        void AddWide(Control control, int row)
        {
            layout.Controls.Add(control, 0, row);
            layout.SetColumnSpan(control, 2);
        }
    }

    private void ChooseFolder(object? sender, EventArgs e)
    {
        using var picker = new FolderBrowserDialog { Description = "Выбери, где разместить папку Фриды", UseDescriptionForTitle = true };
        if (picker.ShowDialog(this) == DialogResult.OK)
            _directory.Text = Path.Combine(picker.SelectedPath, FolderName);
    }

    private async void RunSetup(object? sender, EventArgs e)
    {
        if (_launchPath is { } executable)
        {
            try
            {
                Process.Start(new ProcessStartInfo(executable) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(executable)! });
                Close();
            }
            catch (System.ComponentModel.Win32Exception ex) { _status.Text = ex.Message; }
            return;
        }

        string destination = _directory.Text.Trim();
        if (!Path.IsPathFullyQualified(destination))
        {
            _status.Text = "Укажи полный путь к новой папке.";
            return;
        }

        _busy = true;
        _primary.Enabled = _choose.Enabled = _directory.Enabled = false;
        _progress.Visible = true;
        _progress.Value = 0;
        _status.Text = "Проверяем и распаковываем файлы…";
        IProgress<int> progress = new Progress<int>(value => _progress.Value = value);
        try
        {
            await Task.Run(() => EmbeddedPackage.Extract(destination, progress.Report));
            _launchPath = Path.GetFullPath(Path.Combine(destination, "FridayAssistant.exe"));
            _primary.Text = "Запустить Фриду";
            _status.Text = "Фрида готова к запуску. Настройки сохранятся в этой папке.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            _status.Text = ex.Message;
            _choose.Enabled = _directory.Enabled = true;
            _progress.Visible = false;
        }
        finally
        {
            _busy = false;
            _primary.Enabled = true;
        }
    }

    private static Button MakeButton(string text, bool primary) => new()
    {
        Text = text,
        Size = new Size(108, 34),
        FlatStyle = FlatStyle.Flat,
        BackColor = primary ? Color.FromArgb(31, 95, 188) : Color.FromArgb(38, 51, 72),
        ForeColor = Color.White,
        UseVisualStyleBackColor = false
    };
}
