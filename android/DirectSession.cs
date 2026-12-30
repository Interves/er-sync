using Android.Content;
using Android.OS;

namespace Berry;

internal sealed partial class MobileSession
{
    readonly Handler main=new(Looper.MainLooper!);
    readonly Dictionary<string,ReceiveOptions> directOptions=new();
    readonly Dictionary<string,QuickJob?> seenJob=new();
    readonly Dictionary<string,Guid> seenText=new();
    readonly HashSet<string> processingDirect=new(), pendingDirect=new();
    internal bool HasDevices=>Peer!=null || Engine.Devices.HasPeers;
    internal object? Link(string id)=>id=="" ? Peer : Engine.Devices.Peers.FirstOrDefault(d=>d.Id==id);
    internal string DeviceLabel(string id)=>Engine.Devices.Name(id,Peer==null?"":"同步电脑");
    internal bool AnyAutoFolder(string tree)=>Engine.Devices.Peers.Select(d=>For(d.Id)).Append(Options)
        .Any(o=>o.Files && o.Folder.StartsWith(tree+"/",StringComparison.Ordinal));
    ISharedPreferences SettingsFor(string id)=>id==""?Preferences:application.GetSharedPreferences("direct-"+id,FileCreationMode.Private)!;
    internal ReceiveOptions For(string id)
    {
        if(id=="") return Options;
        if(!Engine.Devices.Known(id)) return new(Notify:false);
        if(!directOptions.TryGetValue(id,out var o)) directOptions[id]=o=ReceiveOptions.Load(SettingsFor(id));
        return o;
    }
    internal void RemoveOptions(string id)
    {
        SettingsFor(id).Edit()!.Clear()!.Apply();
        directOptions.Remove(id);seenJob.Remove(id);seenText.Remove(id);
        Updated?.Invoke();
    }

    internal bool Processing(string id)=>processingDirect.Contains(id);
    void DirectUpdate(string id)=>main.Post(()=>ObserveDirect(id));
    async void ObserveDirect(string id)
    {
        if(current!=this || timer==null || Link(id) is not { } target) return;
        if(!processingDirect.Add(id)) {pendingDirect.Add(id);return;}
        try
        {
            seenJob.TryGetValue(id,out var before);
            var job=Engine.Quick.Incoming;
            if(job?.Device==id) seenJob[id]=job;
            var last=Engine.Clips.ReceivedFrom(id);
            bool fresh=last!=Guid.Empty && (!seenText.TryGetValue(id,out var old) || old!=last);
            seenText[id]=last;
            var options=For(id);
            await HandleIncoming(target,options,before,fresh?[]:Engine.Clips.Messages,copyRevision,timer.Token,id);
        }
        catch(System.OperationCanceledException) { }
        catch(Exception){Feedback("自动处理未完成，请查看快传或收件箱",true);}
        finally
        {
            processingDirect.Remove(id);
            if(pendingDirect.Remove(id)) DirectUpdate(id);
            if(current==this) Updated?.Invoke();
        }
    }
}
