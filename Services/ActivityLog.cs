using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Text;
using System.Windows.Threading;

namespace Z407Control.Services;

public sealed class ActivityLog
{
    private readonly Dispatcher _dispatcher;
    private readonly object _fileLock = new();
    public ObservableCollection<LogEntry> Entries { get; } = new();

    public ActivityLog(Dispatcher dispatcher)
    {
        _dispatcher = dispatcher;
    }

    public static string LogFolder
    {
        get
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Z407Studio", "logs");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public void Add(LogLevel level, string message)
    {
        var entry = new LogEntry(DateTime.Now, level, message);

        void Ui()
        {
            Entries.Insert(0, entry);
            while (Entries.Count > 80)
                Entries.RemoveAt(Entries.Count - 1);
        }

        if (_dispatcher.CheckAccess())
            Ui();
        else
            _dispatcher.BeginInvoke(Ui);

        try
        {
            var line = $"{entry.Time:yyyy-MM-dd HH:mm:ss.fff} [{entry.LevelText}] {message}{Environment.NewLine}";
            var path = Path.Combine(LogFolder, $"{DateTime.Now:yyyy-MM-dd}.log");
            lock (_fileLock)
                File.AppendAllText(path, line, Encoding.UTF8);
        }
        catch
        {
            // el log visual sigue funcionando aunque no se pueda escribir
        }
    }

    public string BuildPlainText()
    {
        var sb = new StringBuilder();
        foreach (var e in Entries)
            sb.AppendLine($"{e.Time:yyyy-MM-dd HH:mm:ss.fff} [{e.LevelText}] {e.Message}");
        return sb.ToString();
    }
}
