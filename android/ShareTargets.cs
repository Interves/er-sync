using Android.Content;
using Android.Content.PM;
using Android.Graphics.Drawables;

namespace Berry;

public sealed partial class MainActivity
{
    const string TargetKey="android.intent.extra.shortcut.ID";
    string ShortcutKey(string device)
    {
        if(device!="") return "send-"+device;
        var key=preferences.GetString("share-id",null);
        if(key==null) preferences.Edit()!.PutString("share-id",key=Guid.NewGuid().ToString("N"))!.Apply();
        return "send-"+key;
    }

    // Android can limit or omit the suggested row. The ordinary share entry
    // always offers the same destinations, without editing the saved default.
    void PublishTargets()
    {
        if(!OperatingSystem.IsAndroidVersionAtLeast(29)) return;
        try
        {
            var manager=(ShortcutManager)GetSystemService(ShortcutService)!;
            var choices=Targets().OrderByDescending(d=>d.Current).Take(manager.MaxShortcutCountPerActivity).ToArray();
            var ids=choices.Select(d=>ShortcutKey(d.Id)).ToArray();
            var old=manager.DynamicShortcuts!;
            var obsolete=old.Where(s=>!ids.Contains(s.Id)).Select(s=>s.Id!).ToList();
            if(obsolete.Count>0) manager.RemoveDynamicShortcuts(obsolete);
            if(old.Count==choices.Length && choices.Select((d,i)=>old.Any(s=>s.Id==ids[i] && s.ShortLabel==d.Display && s.Rank==i)).All(x=>x)) return;
            using var icon=Icon.CreateWithResource(this,Resource.Drawable.berry)!;
            using var open=new Intent(this,typeof(MainActivity));
            open.SetAction(Intent.ActionView);
            var list=new List<ShortcutInfo>();
            for(int i=0;i<choices.Length;i++)
            {
                using var builder=new ShortcutInfo.Builder(this,ids[i]);
                builder.SetShortLabel(choices[i].Display);
                builder.SetIcon(icon);
                builder.SetRank(i);
                builder.SetCategories(new HashSet<string>{"app.berrysync.mobile.TRANSFER"});
                builder.SetIntent(open);
                list.Add(builder.Build());
            }
            manager.SetDynamicShortcuts(list);
        }
        catch(Exception) { /* The local destination picker remains available. */ }
    }

    void SharePicker(Android.Net.Uri[] uris,string[] names)
    {
        var panel=Description(names.Length==1 ? names[0] : $"{names[0]} 等 {names.Length} 个文件");
        var dialog=Sheet("选择设备并发送",panel);
        foreach(var d in Targets())
        {
            var paired=session.Link(d.Id);
            Option(panel,dialog,d.Caption,()=>{
                if(paired==null || paired!=session.Link(d.Id)) { Notice("配对已变化，请重新分享");return; }
                ConfirmQuick(names,()=>CacheAndSend(uris,names,d.Id),true,d.Id);
            },d.Current);
        }
        Option(panel,dialog,"取消",()=>{});
    }
}
