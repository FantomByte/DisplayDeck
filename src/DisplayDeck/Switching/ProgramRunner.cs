using System.Diagnostics;
using DisplayDeck.Config;

namespace DisplayDeck.Switching;

/// <summary>Runs a profile's start command after switching to it, and its stop command (or closes what it started) when switching away.</summary>
public static class ProgramRunner
{
    public const string SteamBigPictureStart = "steam://open/bigpicture";
    public const string SteamBigPictureStop = "steam://close/bigpicture";

    sealed record StartedProgram(int Pid, string Name, DateTime At);
    static readonly Dictionary<string, StartedProgram> Started = new(StringComparer.OrdinalIgnoreCase);

    public static void OnEnter(Profile p)
    {
        if (string.IsNullOrWhiteSpace(p.StartCommand)) return;
        try
        {
            var psi = Parse(p.StartCommand);
            var at = DateTime.Now;
            var proc = Process.Start(psi);
            if (proc is not null)
            {
                Started[p.Id] = new StartedProgram(proc.Id, Path.GetFileNameWithoutExtension(psi.FileName), at);
                proc.Dispose();
            }
            Log.Info($"Started for '{p.Name}': {p.StartCommand}");
        }
        catch (Exception ex) { Log.Warn($"Start command for '{p.Name}' failed: {ex.Message}"); throw; }
    }

    public static void OnLeave(Profile p)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(p.StopCommand))
            {
                Process.Start(Parse(p.StopCommand))?.Dispose();
                Log.Info($"Ran stop command for '{p.Name}': {p.StopCommand}");
            }
            else if (p.CloseOnLeave && Started.TryGetValue(p.Id, out var sp)) Close(sp, p.Name);
        }
        catch (Exception ex) { Log.Warn($"Stop command for '{p.Name}' failed: {ex.Message}"); }
        finally { Started.Remove(p.Id); }
    }

    static void Close(StartedProgram sp, string profile)
    {
        var targets = new List<Process>();
        try { var p = Process.GetProcessById(sp.Pid); if (!p.HasExited) targets.Add(p); else p.Dispose(); } catch { /* gone */ }
        if (targets.Count == 0 && sp.Name.Length > 0)
        {
            // Many programs start through a launcher that exits at once (Windows 11 Notepad, Steam, …).
            // Fall back to processes of the same name that started within a few seconds of the launch.
            foreach (var p in Process.GetProcessesByName(sp.Name))
            {
                DateTime t;
                try { t = p.StartTime; } catch { p.Dispose(); continue; }
                if (t >= sp.At.AddSeconds(-1) && t <= sp.At.AddSeconds(20)) targets.Add(p); else p.Dispose();
            }
        }
        if (targets.Count == 0) { Log.Info($"Nothing to close for '{profile}': the program it started has already exited."); return; }
        foreach (var proc in targets)
            using (proc)
            {
                try
                {
                    var name = proc.ProcessName;
                    if (proc.CloseMainWindow() && proc.WaitForExit(5000)) { Log.Info($"Closed {name} (started by '{profile}')."); continue; }
                    proc.Kill(entireProcessTree: true);
                    Log.Info($"Ended {name} (started by '{profile}').");
                }
                catch (Exception ex) { Log.Warn($"Couldn't close a program started by '{profile}': {ex.Message}"); }
            }
    }

    /// <summary>The process name a command starts ("C:\x\Code.exe" → "Code"); null for URLs and shortcuts.</summary>
    public static string? ProgramNameOf(string command)
    {
        if (string.IsNullOrWhiteSpace(command) || command.Contains("://")) return null;
        try
        {
            var file = Parse(command).FileName;
            var ext = Path.GetExtension(file);
            return ext.Length == 0 || ext.Equals(".exe", StringComparison.OrdinalIgnoreCase) ? Path.GetFileNameWithoutExtension(file) : null;
        }
        catch { return null; }
    }

    /// <summary>Accepts a URL (steam://…), a path, a quoted path followed by arguments, or a path followed by arguments.</summary>
    public static ProcessStartInfo Parse(string command)
    {
        var cmd = command.Trim();
        string file, args = "";
        if (cmd.StartsWith('"'))
        {
            int end = cmd.IndexOf('"', 1);
            file = end > 0 ? cmd[1..end] : cmd.Trim('"');
            args = end > 0 ? cmd[(end + 1)..].Trim() : "";
        }
        else if (cmd.Contains("://") || File.Exists(cmd) || Directory.Exists(cmd)) file = cmd;
        else
        {
            // Unquoted path with arguments: take the longest prefix that is an existing file.
            file = cmd;
            for (int i = cmd.Length - 1; i > 0; i--)
            {
                if (cmd[i] != ' ') continue;
                var candidate = cmd[..i];
                if (File.Exists(candidate)) { file = candidate; args = cmd[(i + 1)..].Trim(); break; }
            }
            if (file == cmd && cmd.Contains(' ') && !File.Exists(cmd))
            {
                int sp = cmd.IndexOf(' ');
                file = cmd[..sp]; args = cmd[(sp + 1)..].Trim();   // e.g. "notepad file.txt"
            }
        }
        var psi = new ProcessStartInfo(file, args) { UseShellExecute = true };
        if (Path.IsPathRooted(file) && File.Exists(file)) psi.WorkingDirectory = Path.GetDirectoryName(file)!;
        return psi;
    }
}
