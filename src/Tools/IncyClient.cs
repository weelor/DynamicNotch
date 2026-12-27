using System.Text;

namespace DynamicNotch;

internal enum IncyAction { Open, Connect, Disconnect }

// Only the documented desktop protocol. INCY owns its profiles and connection state.
// https://docs.incy.cc/en/deep-links/
internal sealed class IncyClient(Func<string?>? locate = null, Func<ProcessStartInfo,bool>? execute = null)
{
    [DllImport("shlwapi.dll", CharSet=CharSet.Unicode, ExactSpelling=true)]
    static extern int AssocQueryStringW(uint flags, uint field, string protocol, string verb,
        StringBuilder output, ref uint length);

    static string? Handler()
    {
        const uint IsProtocol=0x1000, Executable=2;
        uint length=32768;
        var buffer=new StringBuilder((int)length);
        if (AssocQueryStringW(IsProtocol,Executable,"incy","open",buffer,ref length)!=0) return null;
        var path=buffer.ToString();
        return IsClient(path) && WinClipboard.Local(path) && File.Exists(path) ? path : null;
    }

    internal static bool IsClient(string path)
    {
        var name=Path.GetFileNameWithoutExtension(path);
        return Path.IsPathFullyQualified(path) && path.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)
            && (name.Equals("incy",StringComparison.OrdinalIgnoreCase)
                || name.Equals("incy-desktop",StringComparison.OrdinalIgnoreCase)
                || name.Equals("incy desktop",StringComparison.OrdinalIgnoreCase)
                || name.Equals("incy_desktop",StringComparison.OrdinalIgnoreCase));
    }

    string? Resolve() => locate != null ? locate() : Handler();
    internal bool Available { get; private set; }
    internal Version? Version { get; private set; }
    internal void Refresh()
    {
        Version=null;
        Available=false;
        try
        {
            var path=Resolve();
            if (path==null) return;
            Available=true;
            var file=FileVersionInfo.GetVersionInfo(path);
            if (file.FileMajorPart>0) Version=new(file.FileMajorPart,file.FileMinorPart,file.FileBuildPart);
        }
        catch { /* The registered protocol can work even without version metadata. */ }
    }

    internal bool Launch(IncyAction action)
    {
        try
        {
            var handler=Resolve();
            if (handler==null) return false;
            var command=action switch
            {
                IncyAction.Connect => new ProcessStartInfo("incy://connect") { UseShellExecute=true },
                IncyAction.Disconnect => new ProcessStartInfo("incy://disconnect") { UseShellExecute=true },
                IncyAction.Open => new ProcessStartInfo(handler)
                    { UseShellExecute=false, WorkingDirectory=Path.GetDirectoryName(handler)! },
                _ => throw new ArgumentOutOfRangeException(nameof(action))
            };
            if (execute!=null) return execute(command);
            // ShellExecute may deliver a URI to an existing instance without a process handle.
            using var process=Process.Start(command);
            return command.UseShellExecute || process!=null;
        }
        catch { return false; }
    }
}
