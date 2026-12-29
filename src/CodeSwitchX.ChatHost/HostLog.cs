using System.Globalization;

namespace CodeSwitchX.ChatHost;

/// <summary>A file per day, kept for 14 days. A host without a folder to write in runs without one.</summary>
internal sealed class HostLog(string folder, TimeProvider time)
{
    private const int DaysKept = 14;

    private readonly Lock _gate = new();

    public void Write(string text)
    {
        var now = time.GetLocalNow();
        lock (_gate)
        {
            try
            {
                Directory.CreateDirectory(folder);
                using var file = new StreamWriter(new FileStream(FileOf(now), FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete));
                file.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{now:HH:mm:ss.fff} [{Environment.ProcessId}] {text}"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // the chats matter more
            }
        }
    }

    public void RemoveOld()
    {
        try
        {
            var oldest = Path.GetFileName(FileOf(time.GetLocalNow().AddDays(-DaysKept)));
            foreach (var file in Directory.EnumerateFiles(folder, "chathost-*.log").Where(f => string.CompareOrdinal(Path.GetFileName(f), oldest) < 0))
            {
                File.Delete(file);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // tried again at the next start
        }
    }

    private string FileOf(DateTimeOffset day) => Path.Combine(folder, string.Create(CultureInfo.InvariantCulture, $"chathost-{day:yyyyMMdd}.log"));
}
