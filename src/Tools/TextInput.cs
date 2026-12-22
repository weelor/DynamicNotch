using System.Windows.Automation;
using Windows.Media.SpeechSynthesis;
using System.Media;

namespace DynamicNotch;

internal static class TextInput
{
    // Null means the control has no usable text pattern. An empty string is a definite no-selection.
    internal static string? Selected(uint pid)
    {
        try
        {
            var focused = AutomationElement.FocusedElement;
            if (focused == null || focused.Current.ProcessId != pid) return null;
            if (focused.Current.IsPassword) return "";
            if (!focused.TryGetCurrentPattern(TextPattern.Pattern, out var pattern)) return null;
            var ranges = ((TextPattern)pattern).GetSelection();
            if (ranges.Length == 0) return null;
            return string.Join("\n",ranges.Take(16).Select(r=>r.GetText(Translations.Limit + 1))).Trim();
        }
        catch { return null; }
    }

    internal static async Task<string> Selection(ClipboardHub hub, Preferences p, CancellationToken token)
    {
        var target = PasteTarget.Remember();
        if (target.Window == 0) return "";
        try
        {
            using var proc = Process.GetProcessById((int)target.Pid);
            if (WinClipboard.Blocked(proc.ProcessName,p.ClipExcluded)) return "";
            string? selection = null;
            try { selection = await Task.Run(()=>Selected(target.Pid),token).WaitAsync(TimeSpan.FromMilliseconds(550),token); }
            catch (TimeoutException) { }
            token.ThrowIfCancellationRequested();
            if (PasteTarget.Remember() != target) return "";
            if (selection != null) return selection;
            // Deliberate hotkey only. Never read or translate the previous clipboard.
            hub.SelectionInProgress = true;
            try
            {
                uint before = WinClipboard.GetClipboardSequenceNumber();
                for (int i = 0; i < 32; i++)
                {
                    token.ThrowIfCancellationRequested();
                    if (PasteTarget.Remember() != target) return "";
                    if (target.CopySelection()) break;
                    if (i == 31) return "";
                    await Task.Delay(20,token);
                }
                for (int i = 0; i < 30; i++)
                {
                    await Task.Delay(24,token);
                    if (PasteTarget.Remember() != target) return "";
                    var current = WinClipboard.GetClipboardSequenceNumber();
                    if (current == before) continue;
                    var options = new WinClipboard.Options(true,false,false,p.ClipExcluded);
                    var entry = await Task.Run(()=>WinClipboard.Read(current,options,target.Window,token,target.Pid),token);
                    return entry?.Data.Text.Trim() ?? "";
                }
            }
            finally { hub.SelectionInProgress = false; }
        }
        catch (OperationCanceledException) { throw; }
        catch { }
        return "";
    }
}

internal sealed class Voice : IDisposable
{
    SoundPlayer? player;
    int request;
    public async Task Speak(string text,string language,CancellationToken token)
    {
        Dispose();
        var version = request;
        var stream = await Synthesize(text,language,token);
        if (token.IsCancellationRequested || version != request) { stream.Dispose(); return; }
        player = new SoundPlayer(stream);
        player.Play();
    }
    internal static Task<MemoryStream> Synthesize(string text,string language,CancellationToken token) =>
        Task.Run(async () =>
        {
            var code = language == "" ? Languages.Detect(text) : language;
            var match = SpeechSynthesizer.AllVoices.FirstOrDefault(v => v.Language.Split('-')[0] == code);
            if (match == null) throw new TranslationException(T("В Windows нет голоса для этого языка.","No Windows voice for this language."));
            using var synth = new SpeechSynthesizer { Voice = match };
            using var audio = await synth.SynthesizeTextToStreamAsync(text);
            var buffer = new MemoryStream();
            await audio.AsStreamForRead().CopyToAsync(buffer,token);
            buffer.Position = 0;
            return buffer;
        },token);
    public void Dispose()
    {
        request++;
        if (player == null) return;
        player.Stop(); player.Stream?.Dispose(); player.Dispose(); player = null;
    }
}
