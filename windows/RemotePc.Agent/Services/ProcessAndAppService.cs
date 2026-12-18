using System.Diagnostics;

namespace RemotePc.Agent.Services;

public sealed record ProcessInfoDto(
    int Pid,
    string Name,
    string WindowTitle,
    double MemoryMb);

public sealed record AppShortcutDto(
    string Name,
    string Target);

public interface IProcessAndAppService
{
    IReadOnlyList<ProcessInfoDto> ListProcesses();
    ActionResult KillProcess(int pid);
    IReadOnlyList<AppShortcutDto> ListApps();
    ActionResult LaunchApp(string target);
}

public sealed class ProcessAndAppService : IProcessAndAppService
{
    private static readonly AppShortcutDto[] BuiltInApps =
    [
        new("Notepad", "notepad.exe"),
        new("Calculator", "calc.exe"),
        new("Task Manager", "taskmgr.exe"),
        new("File Explorer", "explorer.exe"),
        new("Command Prompt", "cmd.exe"),
        new("PowerShell", "powershell.exe"),
        new("Windows Settings", "ms-settings:"),
        new("Paint", "mspaint.exe")
    ];

    public IReadOnlyList<ProcessInfoDto> ListProcesses()
    {
        var results = new List<ProcessInfoDto>();
        foreach (var process in Process.GetProcesses())
        {
            try
            {
                results.Add(new ProcessInfoDto(
                    process.Id,
                    process.ProcessName,
                    process.MainWindowTitle ?? string.Empty,
                    Math.Round(process.WorkingSet64 / (1024.0 * 1024.0), 1)));
            }
            catch
            {
            }
            finally
            {
                process.Dispose();
            }
        }

        return results
            .OrderByDescending(p => !string.IsNullOrWhiteSpace(p.WindowTitle))
            .ThenByDescending(p => p.MemoryMb)
            .Take(150)
            .ToArray();
    }

    public ActionResult KillProcess(int pid)
    {
        if (pid <= 0 || pid == Environment.ProcessId)
        {
            return new ActionResult(false, "Cannot terminate this process.");
        }

        using var process = Process.GetProcessById(pid);
        var name = process.ProcessName;
        process.Kill(entireProcessTree: true);
        return new ActionResult(true, $"Terminated {name} (PID {pid}).");
    }

    public IReadOnlyList<AppShortcutDto> ListApps()
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var apps = new List<AppShortcutDto>();

        foreach (var builtIn in BuiltInApps)
        {
            if (seen.Add(builtIn.Name))
            {
                apps.Add(builtIn);
            }
        }

        var startMenuFolders = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
            Environment.GetFolderPath(Environment.SpecialFolder.Programs)
        };

        foreach (var folder in startMenuFolders)
        {
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            {
                continue;
            }

            try
            {
                foreach (var lnk in Directory.EnumerateFiles(folder, "*.lnk", SearchOption.AllDirectories))
                {
                    var name = Path.GetFileNameWithoutExtension(lnk);
                    if (name.Contains("Uninstall", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (seen.Add(name))
                    {
                        apps.Add(new AppShortcutDto(name, lnk));
                    }

                    if (apps.Count >= 120)
                    {
                        break;
                    }
                }
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        return apps
            .OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public ActionResult LaunchApp(string target)
    {
        if (string.IsNullOrWhiteSpace(target))
        {
            return new ActionResult(false, "Application target is required.");
        }

        Process.Start(new ProcessStartInfo(target.Trim()) { UseShellExecute = true });
        return new ActionResult(true, $"Launched '{target.Trim()}'.");
    }
}
