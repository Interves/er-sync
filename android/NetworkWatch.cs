using Android.Content;
using Android.Net;

namespace Berry;

internal sealed partial class MobileSession
{
    LanCallback? networkWatch;
    int networkRevision;
    bool reconnect;
    sealed class LanCallback(MobileSession owner) : ConnectivityManager.NetworkCallback
    {
        string? last;
        readonly HashSet<Network> available = new();
        internal volatile bool Disconnected;
        public override void OnAvailable(Network network)
        {
            available.Add(network);
            Disconnected = false;
        }
        readonly long registered=Android.OS.SystemClock.ElapsedRealtime();
        public override void OnLinkPropertiesChanged(Network network,LinkProperties links)
        {
            var signature=network+"|"+string.Join(",",links.LinkAddresses!.Select(a=>a.Address?.HostAddress).OrderBy(s=>s));
            var previous=last;
            last=signature;
            if(previous!=signature && (previous!=null || Android.OS.SystemClock.ElapsedRealtime()-registered>1000)) owner.main.Post(()=>owner.NetworkChanged(this));
        }
        public override void OnLost(Network network)
        {
            available.Remove(network);
            Disconnected = available.Count == 0;
            last = "";
        }
    }

    void MonitorNetwork(bool active)
    {
        try
        {
            var manager=(ConnectivityManager)application.GetSystemService(Context.ConnectivityService)!;
            if(active && networkWatch==null)
            {
                using var builder=new NetworkRequest.Builder();
                builder.AddTransportType(TransportType.Wifi);
                builder.AddTransportType(TransportType.Ethernet);
                var callback=new LanCallback(this);
                manager.RegisterNetworkCallback(builder.Build()!,callback);
                networkWatch=callback;
            }
            else if(!active && networkWatch!=null)
            {
                var watcher=networkWatch;
                networkWatch=null;
                manager.UnregisterNetworkCallback(watcher);
            }
        }
        catch(Exception) { /* Periodic reconnection remains available. */ }
    }

    async void NetworkChanged(LanCallback source)
    {
        int revision=++networkRevision;
        await Task.Delay(400);
        if(networkWatch!=source || revision!=networkRevision || timer==null || current!=this) return;
        Engine.Devices.NetworkChanged();
        if(Peer!=null)
        {
            reconnect=true;
            failures=0;
            await Poll();
        }
    }
}
