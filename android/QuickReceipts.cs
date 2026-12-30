using Android.App;
using Android.Content;

namespace Berry;

// Keep the tap tied to the local receipt, independent of the service, the
// currently selected device, and any newer transfers. No file URI in intents.
internal sealed class QuickReceipts(Context app, MobileSession session)
{
    internal const string Channel = "quick-received";
    const string Prefix = "app.berrysync.mobile.RECEIPT.";
    const string Key = "quick-receipts";
    const int Result = 815, Limit = 24;
    NotificationManager Manager => (NotificationManager)app.GetSystemService(Context.NotificationService)!;

    internal static bool Enabled(Context context)
    {
        var manager=(NotificationManager)context.GetSystemService(Context.NotificationService)!;
        if(!manager.AreNotificationsEnabled()) return false;
        using var channel=new NotificationChannel(Channel,"快传接收完成",NotificationImportance.Default);
        channel.Description="点通知查看本批文件。可在此单独设置快传的声音和振动。";
        // Keep normal visibility for the status icon. Android retains the user's
        // sound and vibration choices once the channel has been created.
        channel.SetSound(null,null);
        channel.EnableVibration(false);
        manager.CreateNotificationChannel(channel);
        return manager.GetNotificationChannel(Channel)?.Importance is > NotificationImportance.None;
    }

    // Only a random, single-use ticket is accepted by the exported activity.
    // A bounded index survives process recreation. The history owns the paths.
    string[] Tickets() => (session.Preferences.GetString(Key,"") ?? "").Split(';',StringSplitOptions.RemoveEmptyEntries);
    void Save(IEnumerable<string> entries) =>
        session.Preferences.Edit()!.PutString(Key,string.Join(";",entries))!.Apply();

    internal void Clear()
    {
        var tickets=Tickets();
        Save([]);
        foreach(var entry in tickets) Manager.Cancel(entry.Split(':')[0],Result);
    }

    internal static bool Matches(string? action) => action?.StartsWith(Prefix,StringComparison.Ordinal)==true;
    internal (QuickNotifications.Operation Op,QuickRecord[] Files)? Take(string action)
    {
        var parts=action[Prefix.Length..].Split('.');
        if(parts.Length!=2 || !Guid.TryParseExact(parts[0],"N",out _) ||
           !Enum.TryParse<QuickNotifications.Operation>(parts[1],out var op) ||
           op is not (QuickNotifications.Operation.Review or QuickNotifications.Operation.Open or QuickNotifications.Operation.Locate))
            return null;
        var tickets=Tickets();
        var entry=tickets.FirstOrDefault(t=>t.StartsWith(parts[0]+":",StringComparison.Ordinal));
        if(entry==null) return null;
        Save(tickets.Where(t=>t!=entry));
        Manager.Cancel(parts[0],Result);
        var fields=entry.Split(':');
        if(fields.Length!=3 || !long.TryParse(fields[2],out var ticks)) return null;
        var files=session.Engine.Quick.History.ReceivedBatch(fields[1]).Where(r=>r.Utc.Ticks==ticks).ToArray();
        return files.Length==0 ? null : (op,files);
    }

    internal void Show(QuickJob job,string? issue)
    {
        if(!session.For(job.Device).Notify && issue==null) return;
        try
        {
            if(issue==null ? !Enabled(app) : !BackgroundService.Allowed(app)) return;
            var files=session.Engine.Quick.History.ReceivedBatch(job.Id);
            if(files.Length==0) return;
            string key=Guid.NewGuid().ToString("N");
            string batch=$":{job.Id}:{files[0].Utc.Ticks}";
            var tickets=Tickets();
            if(tickets.Any(t=>t.EndsWith(batch,StringComparison.Ordinal))) return;

            PendingIntent Tap(QuickNotifications.Operation op)
            {
                using var intent=new Intent(app,typeof(MainActivity));
                intent.SetAction(Prefix+key+"."+op);
                intent.AddFlags(ActivityFlags.ClearTop|ActivityFlags.SingleTop);
                return PendingIntent.GetActivity(app,Result,intent,PendingIntentFlags.Immutable)!;
            }

            using var builder=new Notification.Builder(app,issue==null ? Channel : BackgroundService.Requests);
            builder.SetSmallIcon(Android.Resource.Drawable.StatSysDownloadDone);
            builder.SetVisibility(NotificationVisibility.Private);
            builder.SetLocalOnly(true);
            builder.SetContentTitle(session.DeviceLabel(job.Device)+" · 快传接收完成");
            string name=job.Files.Length==1 ? files[0].Name : $"{files[0].Name} 等 {job.Files.Length} 个文件";
            builder.SetContentText(issue ?? $"{name} · {MainActivity.NoticeSize(job.Total)}");
            builder.SetContentIntent(Tap(QuickNotifications.Operation.Review));
            builder.SetAutoCancel(true);
            void Button(string label,QuickNotifications.Operation op)
            {
                using var action=new Notification.Action.Builder(0,label,Tap(op));
                if(OperatingSystem.IsAndroidVersionAtLeast(31)) action.SetAuthenticationRequired(true);
                builder.AddAction(action.Build());
            }
            if(job.Files.Length==1) Button(MainActivity.IsApk(files[0].LocalPath) ? "安装应用" : "打开文件",QuickNotifications.Operation.Open);
            else Button("查看文件",QuickNotifications.Operation.Review);
            if(!CachedImages.Is(files[0].LocalPath)) Button("定位文件",QuickNotifications.Operation.Locate);
            using var notice=builder.Build();
            Save(tickets.Prepend(key+batch).Take(Limit));
            foreach(var old in tickets.Skip(Limit-1)) Manager.Cancel(old.Split(':')[0],Result);
            Manager.Notify(key,Result,notice);
        }
        catch(Exception)
        {
            // Missing notification permissions must not stop background sync.
            FeedbackUnavailable();
        }
    }

    void FeedbackUnavailable()
    {
        if(session.Visible) Android.Widget.Toast.MakeText(app,"快传已接收，请在快传历史中查看",Android.Widget.ToastLength.Short)?.Show();
    }
}
