using System.Diagnostics;

namespace RemotePc.Agent.Services;

public sealed record FileEntryDto(
    string Name,
    string FullPath,
    bool IsDirectory,
    long SizeBytes,
    DateTimeOffset LastModifiedUtc);

public sealed record FileListResult(
    string CurrentPath,
    string? ParentPath,
    IReadOnlyList<FileEntryDto> Entries);

public sealed record FileDownloadResult(byte[] Content, string FileName);

public interface IFileBrowserService
{
    FileListResult List(string? path);
    ActionResult OpenOnPc(string path);
    FileDownloadResult Download(string path, int maxBytes);
    ActionResult Upload(string directoryPath, string fileName, byte[] content);
    ActionResult CreateDirectory(string parentPath, string name);
    ActionResult Rename(string path, string newName);
    ActionResult Delete(string path);
}

public sealed class FileBrowserService : IFileBrowserService
{
    public FileListResult List(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            var drives = DriveInfo.GetDrives()
                .Where(d => d.IsReady)
                .Select(d => new FileEntryDto(
                    string.IsNullOrWhiteSpace(d.VolumeLabel) ? d.Name : $"{d.Name} ({d.VolumeLabel})",
                    d.RootDirectory.FullName,
                    IsDirectory: true,
                    SizeBytes: d.TotalSize,
                    LastModifiedUtc: DateTimeOffset.UtcNow))
                .ToArray();
            return new FileListResult(string.Empty, null, drives);
        }

        var fullPath = Path.GetFullPath(path);
        if (!Directory.Exists(fullPath))
        {
            throw new DirectoryNotFoundException($"Directory not found: {fullPath}");
        }

        var dirInfo = new DirectoryInfo(fullPath);
        var entries = new List<FileEntryDto>();

        foreach (var subDir in dirInfo.EnumerateDirectories())
        {
            try
            {
                entries.Add(new FileEntryDto(
                    subDir.Name,
                    subDir.FullName,
                    IsDirectory: true,
                    SizeBytes: 0,
                    LastModifiedUtc: new DateTimeOffset(subDir.LastWriteTimeUtc, TimeSpan.Zero)));
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
            {
            }
        }

        foreach (var file in dirInfo.EnumerateFiles())
        {
            try
            {
                entries.Add(new FileEntryDto(
                    file.Name,
                    file.FullName,
                    IsDirectory: false,
                    SizeBytes: file.Length,
                    LastModifiedUtc: new DateTimeOffset(file.LastWriteTimeUtc, TimeSpan.Zero)));
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
            {
            }
        }

        var sorted = entries
            .OrderByDescending(e => e.IsDirectory)
            .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return new FileListResult(fullPath, dirInfo.Parent?.FullName ?? string.Empty, sorted);
    }

    public ActionResult OpenOnPc(string path)
    {
        var fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath) && !Directory.Exists(fullPath))
        {
            return new ActionResult(false, "Path does not exist.");
        }

        Process.Start(new ProcessStartInfo(fullPath) { UseShellExecute = true });
        return new ActionResult(true, $"Opened {Path.GetFileName(fullPath)} on PC.");
    }

    public FileDownloadResult Download(string path, int maxBytes)
    {
        var fullPath = Path.GetFullPath(path);
        var info = new FileInfo(fullPath);
        if (!info.Exists)
        {
            throw new FileNotFoundException("File not found.", fullPath);
        }

        if (info.Length > maxBytes)
        {
            throw new InvalidOperationException($"File exceeds maximum download size ({maxBytes / (1024 * 1024)} MiB).");
        }

        var bytes = File.ReadAllBytes(fullPath);
        return new FileDownloadResult(bytes, info.Name);
    }

    public ActionResult Upload(string directoryPath, string fileName, byte[] content)
    {
        var fullDir = Path.GetFullPath(directoryPath);
        if (!Directory.Exists(fullDir))
        {
            return new ActionResult(false, "Target directory does not exist.");
        }

        var safeName = Path.GetFileName(fileName);
        if (string.IsNullOrWhiteSpace(safeName) || safeName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            return new ActionResult(false, "Invalid file name.");
        }

        var targetPath = Path.Combine(fullDir, safeName);
        File.WriteAllBytes(targetPath, content);
        return new ActionResult(true, $"Uploaded {safeName} ({content.Length} bytes).");
    }

    public ActionResult CreateDirectory(string parentPath, string name)
    {
        if (string.IsNullOrWhiteSpace(parentPath) || string.IsNullOrWhiteSpace(name))
        {
            return new ActionResult(false, "Parent path and folder name are required.");
        }

        var fullParent = Path.GetFullPath(parentPath);
        if (!Directory.Exists(fullParent))
        {
            return new ActionResult(false, "Parent directory does not exist.");
        }

        var safeName = Path.GetFileName(name.Trim());
        if (string.IsNullOrWhiteSpace(safeName) ||
            safeName != name.Trim() ||
            safeName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            return new ActionResult(false, "Invalid folder name.");
        }

        var target = Path.Combine(fullParent, safeName);
        Directory.CreateDirectory(target);
        return new ActionResult(true, $"Created folder '{safeName}'.");
    }

    public ActionResult Rename(string path, string newName)
    {
        if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(newName))
        {
            return new ActionResult(false, "Path and new name are required.");
        }

        var fullPath = Path.GetFullPath(path);
        var safeName = Path.GetFileName(newName.Trim());
        if (string.IsNullOrWhiteSpace(safeName) ||
            safeName != newName.Trim() ||
            safeName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            return new ActionResult(false, "Invalid new name.");
        }

        var parent = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrEmpty(parent))
        {
            return new ActionResult(false, "Cannot rename a drive root.");
        }

        var destination = Path.Combine(parent, safeName);
        if (File.Exists(fullPath))
        {
            File.Move(fullPath, destination, overwrite: false);
            return new ActionResult(true, $"Renamed to '{safeName}'.");
        }

        if (Directory.Exists(fullPath))
        {
            Directory.Move(fullPath, destination);
            return new ActionResult(true, $"Renamed to '{safeName}'.");
        }

        return new ActionResult(false, "Path does not exist.");
    }

    public ActionResult Delete(string path)
    {
        var fullPath = Path.GetFullPath(path);
        var root = Path.GetPathRoot(fullPath);
        if (string.Equals(fullPath.TrimEnd('\\'), root?.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
        {
            return new ActionResult(false, "Cannot delete a drive root.");
        }

        if (File.Exists(fullPath))
        {
            File.Delete(fullPath);
            return new ActionResult(true, $"Deleted '{Path.GetFileName(fullPath)}'.");
        }

        if (Directory.Exists(fullPath))
        {
            Directory.Delete(fullPath, recursive: true);
            return new ActionResult(true, $"Deleted folder '{Path.GetFileName(fullPath)}'.");
        }

        return new ActionResult(false, "Path does not exist.");
    }
}
