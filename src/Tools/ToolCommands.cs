namespace DynamicNotch;

internal enum ToolKind { Translator, Ocr, Vpn }

internal sealed partial class App
{
    internal readonly TranslationHistory Translated = new();
    internal VpnService Vpn = null!;
    CancellationTokenSource? request;
    internal bool Available(ToolKind kind) => !closed && !Sleeping && !locked && kind switch
    {
        ToolKind.Translator => P.Translator, ToolKind.Ocr => P.ScreenOcr, _ => P.Vpn
    };
    void StopRequest()
    {
        request?.Cancel(); request?.Dispose(); request = null;
    }
    Overlay? Host(IslandView? origin = null, Forms.Screen? screen = null)
    {
        var visible = Screens.Where(w=>w.IsVisible).ToArray();
        screen ??= Forms.Screen.FromHandle(Native.Foreground);
        return visible.FirstOrDefault(w=>w.Panel==origin) ?? visible.FirstOrDefault(w=>w.Screen.DeviceName==screen.DeviceName)
            ?? visible.FirstOrDefault();
    }
    void ToolKey(int id)
    {
        if (closed || Sleeping || locked) return;
        if (request!=null) { StopRequest(); return; }
        if (id==5 && P.Translator) TranslateSelected();
        if (id==6 && P.ScreenOcr) Region(false);
        if (id==7 && P.Translator && P.ScreenOcr) Region(true);
        if (id==8 && P.Vpn)
        {
            if (Vpn.CanSwitch) _ = Vpn.Toggle();
            else OpenUtility(ToolKind.Vpn);
        }
    }
    internal void OpenUtility(ToolKind kind, IslandView? origin=null)
    {
        if (!Available(kind)) return;
        var current = Screens.FirstOrDefault(w=>w.Panel.BoardOpen);
        if (current?.Tool?.Kind==kind) { current.CloseBoard(); return; }
        var host = Host(origin);
        current?.CloseBoard(false,true); host?.OpenTool(kind);
    }
    async void TranslateSelected()
    {
        var host = Host();
        if (host == null) return;
        if (Screens.Any(w=>w.Panel.BoardOpen)) { OpenUtility(ToolKind.Translator); return; }
        var task = request = new();
        try
        {
            var text = await TextInput.Selection(Clips,P,task.Token);
            if (task.IsCancellationRequested || !Available(ToolKind.Translator) || !host.IsVisible) return;
            if (host.Panel.BoardOpen) return;
            host.OpenTool(ToolKind.Translator,text,!string.IsNullOrWhiteSpace(text));
        }
        catch (OperationCanceledException) { }
        finally { if (request==task) StopRequest(); }
    }
    internal async void Region(bool translate)
    {
        if (!Available(ToolKind.Ocr)) return;
        if (request!=null) { StopRequest(); return; }
        var operation = request = new();
        var token = operation.Token;
        var screens = Screens.ToArray();
        byte[]? pixels = null;
        Overlay? host = null;
        try
        {
            foreach (var w in screens) { w.CloseBoard(false,true); w.Opacity=0; }
            var bounds = await new SelectionSession().Select(token);
            if (!bounds.HasValue || token.IsCancellationRequested) return;
            host = Host(screen:Forms.Screen.FromRectangle(bounds.Value));
            if (host == null) return;
            pixels = await Task.Run(()=>ScreenReader.Capture(bounds.Value,token),token);
        }
        catch (OperationCanceledException) { return; }
        catch { host ??= Host(); }
        finally
        {
            foreach (var w in screens) if (Screens.Contains(w)) w.Opacity=1;
            if (request==operation) { request=null; operation.Dispose(); }
        }
        if (!token.IsCancellationRequested && Available(ToolKind.Ocr) && host?.IsVisible==true)
            host.OpenTool(ToolKind.Ocr,run: P.Translator && (translate || P.OcrTranslate),image:pixels);
    }
}
