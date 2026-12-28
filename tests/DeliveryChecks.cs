using System;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using DynamicNotch;

internal partial class Checks
{
    static int RunDelivery(bool live)
    {
        var host = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        host.Startup += async (_, _) =>
        {
            try
            {
                if (live) await ObserveDelivery();
                else await CheckDelivery();
                Console.WriteLine($"Passed {checks}");
                host.Shutdown(0);
            }
            catch (Exception e) { Console.Error.WriteLine(e); host.Shutdown(1); }
        };
        return host.Run();
    }

    // Read only app identity and delivery timing. Do not send test messages,
    // render a second banner, request permission or remove a real notification.
    static async Task ObserveDelivery()
    {
        var p = new Preferences { Toasts = true, Private = true };
        using var feed = new Notices(p);
        var first = new TaskCompletionSource<double>(TaskCreationOptions.RunContinuationsAsynchronously);
        feed.Received += n =>
        {
            if (n.Telegram && n.Created is { } time)
                first.TrySetResult((DateTimeOffset.UtcNow - time).TotalMilliseconds);
        };
        Check(await feed.Start(false), "existing Windows notification access");
        Console.WriteLine(feed.Status);
        if (await Task.WhenAny(first.Task, Task.Delay(60000)) == first.Task)
        {
            Console.WriteLine($"Windows creation to feed callback: {first.Task.Result:F0} ms");
            Check(true, "new Telegram notification received");
        }
        else Console.WriteLine("SKIP no new Telegram notification in one minute");
    }

    static async Task CheckDelivery()
    {
        static Notice Telegram(uint id) => new("bell", "", Id: id,
            AppId: "Telegram.TelegramDesktop") { Created = DateTimeOffset.UtcNow };
        var q = new BannerQueue(new Preferences { Seconds = 5 });
        var first = Telegram(1);
        q.Push(first);
        Check(q.Active == first && q.Active.Logo == null, "publish without waiting for icon");
        Check(q.MarkRendered() && q.LastDelayMs >= 0, "latency captured on first frame");
        var stamp = q.LastShown;
        var logo = new DrawingImage();
        q.SetIcon(first, logo);
        Check(q.Active?.Logo == logo && !q.MarkRendered() && stamp == q.LastShown, "icon does not restart display");
        q.Push(Telegram(2));
        Check(q.Active?.Id == 2, "next message bypasses five-second expiry");
        q.SetIcon(first, logo);
        q.Remove(1);
        Check(q.Active is { Id: 2, Logo: null }, "late icon and dismissal ignored");
        q.Push(Telegram(3));
        q.Next();
        Check(q.Active == null, "no stale messages replayed");
        q.Push(new("alarm", ""));
        q.Push(Telegram(4)); q.Push(Telegram(5));
        Check(q.Active?.Icon == "alarm", "timer retains priority");
        q.Next();
        Check(q.Active?.Id == 5, "alarm followed by latest message");
        q.Next();
        var other = new Notice("bell", "", Id: 6, AppId: "Other", AppName: "Telegram");
        q.Push(other); q.MarkRendered();
        q.Push(other with { Id = 7 });
        Check(q.Active == other, "unrelated apps retain FIFO order");
        q.Push(Telegram(8));
        Check(q.Active?.Id == 8, "Telegram appears immediately");
        q.Next();
        Check(q.Active?.Id == 7, "unseen notification remains queued");
        q.Next();
        Check(q.Active == null, "seen notice is not replayed");
        q.Clear();
        var path = @"Software\DynamicNotch-Test-" + Guid.NewGuid().ToString("N");
        using var key = Registry.CurrentUser.CreateSubKey(path, true, RegistryOptions.Volatile);
        try
        {
            int calls = 0;
            using var signal = NotificationSignal.Start(() => calls++, path);
            Check(signal?.Armed == true, "registry change signal registered");
            for (int i = 1; i <= 2; i++)
            {
                var elapsed = Stopwatch.StartNew();
                key.SetValue("test", i);
                while (calls < i && elapsed.ElapsedMilliseconds < 2000) await Task.Delay(10);
                Check(calls == i, $"signal {i} received and rearmed within {elapsed.ElapsedMilliseconds} ms");
            }
            signal!.Dispose();
            key.SetValue("test", 3);
            await Task.Delay(100);
            Check(calls == 2, "disposed signal remains silent");
        }
        finally { Registry.CurrentUser.DeleteSubKey(path, false); }
    }
}
