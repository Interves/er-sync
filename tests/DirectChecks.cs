using Berry;

internal static class DirectChecks
{
    public static async Task Run(Func<string,string> folder, Action<bool,string> check)
    {
        string ip=DirectDevices.Addresses().First();
        var a=folder("mesh-a"); var b=folder("mesh-b"); var c=folder("mesh-c");
        Engine Open(string path)=>new(path,new WindowsStore(path),true);
        using var left=Open(a);
        using var middle=Open(b);
        using var right=Open(c);
        using var home=new DirectDevices(left,a,"Home",38781);
        using var office=new DirectDevices(middle,b,"Office",38782);
        using var phone=new DirectDevices(right,c,"Phone",38783);
        home.Enable(true); office.Enable(true); phone.Enable(true);
        var code=home.Invite(ip);
        var oh=office.Join(code,38781);
        bool used=false;
        try {phone.Join(code,38781);} catch(UnauthorizedAccessException) {used=true;}
        check(used,"direct invitation is single use");
        check(middle.Quick.Labels.Count==1 && middle.Quick.Labels.ContainsKey(oh.Id),"a single direct peer does not create a phantom sync device");
        office.SetSyncPeer("同步手机");
        check(middle.Quick.Labels.Count==2 && middle.Quick.Labels[""]=="同步手机","only paired sync devices count towards folder grouping");
        office.SetSyncPeer("");
        var ph=phone.Join(home.Invite(ip),38781);
        var po=phone.Join(office.Invite(ip),38782);
        var ho=home.Peers.Single(d=>d.Name=="Office");
        var hp=home.Peers.Single(d=>d.Name=="Phone");
        var op=office.Peers.Single(d=>d.Name=="Phone");
        async Task Wait(Func<bool> done,string label)
        {
            for(int i=0;i<80 && !done();i++)
            {
                await Task.Delay(100);
            }
            check(done(),label);
        }
        await Wait(()=>new[]{oh,ph,po,ho,hp,op}.All(p=>p.Online),"three direct links online");
        check(new[]{oh,po,ph}.All(d=>d.Client!.Connected),"all three links negotiated an authenticated live session");
        string path=Path.Combine(folder("mesh-src"),"private.txt");
        File.WriteAllText(path,"for office");
        await left.AddAsync([path]);
        home.Select(ho.Id); office.Select(op.Id); phone.Select(ph.Id);
        var choices=home.Choices("Sync",true);
        check(choices[0].Id==ho.Id && choices[0].Current && !choices.Any(d=>d.Recommended),
            "online default stays first even with several online devices");
        home.Select("");
        choices=home.Choices("Sync",false);
        check(choices[0].Recommended && choices[0].Id==ho.Id && choices.Last().Current && home.Selected=="",
            "recent online default recommended without rerouting the selected offline device");
        home.Select(ho.Id);
        left.Clips.Send(ClipboardRelay.Prepare("office"));
        middle.Clips.Send(ClipboardRelay.Prepare("phone"));
        right.Clips.Send(ClipboardRelay.Prepare("home"));
        home.Select(hp.Id);
        await Wait(()=>left.Clips.Incoming?.Text=="home" && right.Clips.Incoming?.Text=="phone" && middle.Clips.Incoming?.Text=="office",
            "triangle clipboard delivery stays on the original target");
        check(left.Clips.Incoming!.Device==hp.Id && middle.Clips.Incoming!.Device==oh.Id &&
          right.Clips.Incoming!.Device==po.Id && !middle.Rows.Any() && !right.Rows.Any(),"sender attribution and no sync manifest");
        home.Select(ho.Id);
        await left.Quick.SendAsync([path]);
        home.Select(hp.Id);
        await Wait(()=>middle.Quick.Incoming?.Device==oh.Id,"file reaches only intended device");
        phone.Select(po.Id); await right.Quick.SendAsync([path]);
        await Task.Delay(400);
        check(middle.Quick.Incoming!.Device==oh.Id && middle.Quick.Incoming.State==QuickState.Waiting && right.Quick.Incoming==null,"unrelated polls cannot cancel a pending offer");
        middle.Quick.Accept(middle.Quick.Incoming.Id,folder("mesh-recv"));
        await Wait(()=>left.Quick.Outgoing?.State==QuickState.Completed && middle.Quick.Incoming?.Device==op.Id,"second sender waits for first batch");
        check(File.Exists(Path.Combine(folder("mesh-recv"),QuickTools.DeviceFolder("Home",oh.Id),"private.txt")),
            "device folder isolates received files by stable local peer id");
        middle.Quick.Reject(middle.Quick.Incoming!.Id);
        await Wait(()=>right.Quick.Outgoing?.State==QuickState.Rejected,"rejection isolated by sender");
        check(new QuickHistory(b).Items.Any(r=>r.DeviceName=="Home" && r.State==QuickState.Completed),
            "history keeps source names without pairing credentials");
        var receipt=new QuickHistory(b).Items.Single(r=>r.DeviceName=="Home" && r.State==QuickState.Completed);
        office.Rename(oh.Id,"家用电脑");
        office.Rename(op.Id,"Home");
        check(middle.Quick.SourceDevice(receipt)==oh.Id,"retained pictures follow the original device even when the old name is reused");
        office.Rename(op.Id,"Phone");
        office.Rename(oh.Id,"Home");
        check(new[]{oh,po,ph}.All(d=>d.Client!.Connections==1),"direct transfers reused each TLS session without polling assistance");
        office.Enable(false);
        await Wait(()=>!ho.Online,"closed live session stops being recommended immediately");
        home.Select(ho.Id);
        left.Clips.Send(ClipboardRelay.Prepare("held for Office"));
        home.Select(hp.Id);
        left.Clips.Send(ClipboardRelay.Prepare("phone only"));
        await Wait(()=>right.Clips.Incoming?.Text=="phone only" && left.Clips.Pending==null,
            "offline clipboard queue does not block another target");
        check(left.Clips.PendingFor(ho.Id)?.Text=="held for Office" && !right.Clips.Messages.Any(m=>m.Text=="held for Office"),
            "unrelated device cannot consume an offline message");
        left.Reset();
        office.Enable(true);
        await Wait(()=>middle.Clips.Incoming?.Text=="held for Office" && left.Clips.PendingFor(ho.Id)==null,
            "reconnecting recipient gets its own message after sync unpair");
        await Wait(()=>left.Quick.QueueCount==0,"earlier device queues finished");
        office.Enable(false);
        await Wait(()=>!ho.Online,"offline queue target disconnected");
        var heldId=await left.Quick.SendFilesAsync([path],ho.Id);
        var nextId=await left.Quick.SendFilesAsync([path],hp.Id);
        await Wait(()=>right.Quick.Incoming?.Id==nextId,"online peer receives a batch despite another device waiting offline");
        right.Quick.Reject(nextId);
        await Wait(()=>left.Quick.QueueCount==1 && left.Quick.Outgoing!.Id==heldId,"other peer's cancellation cannot remove the offline batch");
        left.Quick.Cancel(heldId);
        office.Enable(true);
        var beforeNetwork=ph.Client!.Connections;
        phone.NetworkChanged();
        await Wait(()=>ph.Client.Connections>beforeNetwork && ph.Online,"LAN change immediately reconnects a live peer");
        home.Rename(hp.Id,"My phone");
        home.SetIcon(hp.Id,2);
        using var restored=new DirectDevices(left,a,"other",38781);
        check(restored.Selected==hp.Id && restored.Name(hp.Id,"")=="My phone" && restored.Peers.Length==2,"device names and selection survive restart");
        check(restored.IconIndex(hp.Id)==2 && restored.Glyph(hp.Id,"My phone")=="🏢","device icons survive restart without changing names");
        var single=restored.Choices("Sync",true);
        check(single[0].Id=="" && single[0].Recommended && restored.Selected==hp.Id,
            "sole online sync device is recommended without changing the saved destination");
        check(!restored.Choices("Sync",false).Any(d=>d.Recommended),"no recommendations when everyone is offline");
        Interlocked.Exchange(ref restored.Peers.Single(d=>d.Id==ho.Id).Seen,DateTime.UtcNow.Ticks);
        check(restored.Choices("Sync",true)[0] is {Recommended:true} best && best.Id==ho.Id,
            "explicit choices survive restart and temporary sends do not change their order");
        home.Forget(hp.Id);
        check(!home.Known(hp.Id) && home.Known(ho.Id) && left.Clips.Incoming==null && left.Rows.Length==1,"forget one direct peer without affecting others");

        // Model a restarted sender before its previous idle TCP session has timed out.
        var guestFolder=folder("mesh-restart");
        using var guest=Open(guestFolder);
        using var first=new DirectDevices(guest,guestFolder,"Guest",38781);
        first.Enable(true);
        var stale=first.Join(home.Invite(ip));
        await Wait(()=>stale.Online,"first guest session connected");
        using var resumed=new DirectDevices(guest,guestFolder,"Guest",38781);
        resumed.Enable(true);
        var active=resumed.Peers.Single();
        await Wait(()=>active.Online && active.Client!.Connected && !stale.Client!.Connected,
            "authenticated reconnect replaces a stale idle connection");
        first.Enable(false);
        home.Select(home.Peers.Single(d=>d.Name=="Guest").Id);
        left.Clips.Send(ClipboardRelay.Prepare("reconnected"));
        await Wait(()=>guest.Clips.Incoming?.Text=="reconnected","replacement receives targeted pushes");

        var key=Transport.Join(home.Invite(ip),"Held",38781).Credential;
        var held=new Transport(key,false,38781);
        var other=new Transport(key,false,38781);
        try
        {
            held.TryLive(()=>{},LiveChannel.Fast,stream=>
            {
                // Wait for the start of the application data, after the control ack.
                BerryLan.Read(stream,4);
                bool busy=false;
                try { other.TryLive(()=>{},LiveChannel.Fast,_=>{}); }
                catch(InvalidOperationException) { busy=true; }
                check(busy && held.Connected,"a reconnect cannot replace an active transfer");
            });
        }
        finally { held.Cancel(); other.Cancel(); }

        // Suspend the listener, fail an actual send, then restart the listener
        // and submit work without waiting for the scheduled retry.
        resumed.Select(active.Id);
        home.Enable(false);
        await Wait(()=>!active.Client!.Connected,"live socket closed while offline");
        guest.Clips.Send(ClipboardRelay.Prepare("pending after disconnect"));
        await Wait(()=>Volatile.Read(ref active.Busy)==0 && active.Failures>0,"offline send schedules a delayed retry");
        home.Enable(true);
        var started=System.Diagnostics.Stopwatch.StartNew();
        await guest.Quick.SendFilesAsync([path],active.Id);
        await Wait(()=>left.Clips.Incoming?.Text=="pending after disconnect" && left.Quick.Incoming?.Device==home.Selected &&
            Volatile.Read(ref active.Busy)==0,
            "new user action skips backoff and delivers the queued message to its original target");
        check(started.ElapsedMilliseconds<3500 && active.Failures==0,"successful reconnect immediately clears offline backoff");
    }
}
