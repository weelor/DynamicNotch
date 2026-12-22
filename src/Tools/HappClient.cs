namespace DynamicNotch;

// The desktop release notes document a connection request, not a toggle or
// a status response: https://github.com/Happ-proxy/happ-desktop/releases/tag/4.6.1
internal static class HappClient
{
    internal static readonly string Executable = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "FlyFrogLLC", "Happ", "Happ.exe");
    internal static bool Installed => File.Exists(Executable);
    internal static Version? ReadVersion()
    {
        try
        {
            var file = FileVersionInfo.GetVersionInfo(Executable);
            return new Version(file.FileMajorPart, file.FileMinorPart, file.FileBuildPart);
        }
        catch { return null; }
    }

    internal static bool SupportsConnect(Version? version) => version >= new Version(4, 6, 1);

    // Pass the same single argument as the Windows protocol handler directly
    // to the installed client. Never dispatch a URI to an unrelated handler.
    internal static ProcessStartInfo? Command(bool connect, Version? version)
    {
        if (connect && !SupportsConnect(version)) return null;
        var command = new ProcessStartInfo(Executable)
        {
            UseShellExecute = false,
            WorkingDirectory = Path.GetDirectoryName(Executable)!
        };
        if (connect) command.ArgumentList.Add("happ://open");
        return command;
    }

    internal static bool Launch(bool connect)
    {
        try
        {
            if (!Installed) return false;
            var command = Command(connect, connect ? ReadVersion() : null);
            if (command == null) return false;
            using var process = Process.Start(command);
            return process != null;
        }
        catch { return false; }
    }
}
