using Berry;

// Use the real TLS listener. No fallback polling in the push tests: if a
// signal is missed, the test fails instead of being rescued by a timer.
internal static class LiveChecks
{
    sealed class InterruptedFile(byte[] bytes,Action interrupt) : MemoryStream(bytes)
    {
        public override int Read(byte[] buffer,int offset,int count)
        {
            if(Position>=1024*1024) interrupt();
            return base.Read(buffer,offset,count);
        }
    }
    internal static async Task Run(Func<string,string> folder, Action<bool,string> check)
    {
        var a=folder("live-pc");
        var b=folder("live-phone");
        using var host=new Engine(a,new WindowsStore(a),true);
        using var client=new Engine(b,new WindowsStore(b),false);
        using var server=new Server(a,host);
        server.Start();
        var token=Transport.Pair(server.Invite(server.Addresses().First()),"Live");
        var link=new Transport(token);
        var wake=new SemaphoreSlim(0);
        void Signal()=>wake.Release();
        async Task Push()
        {
            if(!await wake.WaitAsync(2500)) throw new Exception("live notification missing");
            await client.PollConnectedAsync(link,Signal,true);
        }
        try
        {
            check(new[]{1,2,3,4,12}.Select(n=>ConnectionTiming.RetrySeconds(n,false))
                .SequenceEqual(new[]{4,8,16,30,30}) && ConnectionTiming.RetrySeconds(7,true)==8,
                "offline devices back off independently with a shorter cap for queued work");
            check(ConnectionTiming.PrimarySeconds(0,false,true,false)==12 &&
                ConnectionTiming.PrimarySeconds(0,false,true,true)==5 &&
                ConnectionTiming.PrimarySeconds(0,true,true,false)==5 &&
                ConnectionTiming.PrimarySeconds(0,false,false,false)==5 &&
                ConnectionTiming.DirectSeconds(0,false,false)==4 &&
                ConnectionTiming.DirectSeconds(0,false,true)==12,
                "slow idle checks require push support and keep foreground and legacy checks responsive");
            await client.PollConnectedAsync(link,Signal);
            check(link.Connected && link.Connections==1,"primary TLS stays open between rounds");
            var path=Path.Combine(folder("live-source"),"sample.txt");
            File.WriteAllText(path,"one");
            await host.AddAsync([path]);
            host.Clips.Send(ClipboardRelay.Prepare("push"));
            await Push();
            check(client.Clips.Incoming?.Text=="push" && !client.Rows.Any(),"server pushes clipboard without a catalog scan");
            await client.PollConnectedAsync(link,Signal);
            check(client.Rows.Single().Name=="sample.txt","regular file sync still runs on the warm link");
            await host.Quick.SendAsync([path]);
            await Push();
            var offer=client.Quick.Incoming!;
            client.Quick.Accept(offer.Id,folder("live-inbox"));
            await client.PollConnectedAsync(link,Signal,true);
            check(host.Quick.Outgoing?.State==QuickState.Completed &&
                File.ReadAllText(Path.Combine(folder("live-inbox"),"sample.txt"))=="one","signalled quick transfer completes");
            await client.Quick.SendAsync([path]);
            await client.PollConnectedAsync(link,Signal,true);
            host.Quick.Accept(host.Quick.Incoming!.Id,folder("live-return"));
            await Push();
            check(client.Quick.Outgoing?.State==QuickState.Completed,"server acceptance wakes sender without another poll");
            var cache=Path.Combine(folder("live-cache"),"snapshot");
            var bytes=new byte[150001];
            new Random(17).NextBytes(bytes);
            Stamp stamp;
            using(var input=new MemoryStream(bytes))
            using(var output=new FileStream(cache,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                long available=bytes.Length;
                stamp=Storage.ReadHash(input,output,new byte[65536],n=>available-=n);
                // The staged file is exclusively locked. Preparing this offer cannot reopen it.
                await client.Quick.SendAsync([QuickSource.Cached("photo.png",cache,stamp)]);
                check(available==0 && stamp.Size==bytes.Length && stamp.Hash==Storage.ReadHash(new MemoryStream(bytes)).Hash,
                    "snapshot size and digest computed during the copy without rereading the staged file");
            }
            var saved=folder("live-photos");
            async Task ReceivePhoto()
            {
                await client.PollConnectedAsync(link,Signal,true);
                host.Quick.Accept(host.Quick.Incoming!.Id,saved);
                await Push();
            }
            await ReceivePhoto();
            check(File.ReadAllBytes(Path.Combine(saved,"photo.png")).SequenceEqual(bytes) &&
                  client.Quick.History.Items.First().LocalPath=="","cached image preserved byte for byte without retaining its private path");
            await client.Quick.SendAsync([QuickSource.Cached("modified.png",cache,stamp)]);
            bytes[42]^=1;
            File.WriteAllBytes(cache,bytes);
            await ReceivePhoto();
            check(client.Quick.Outgoing?.State==QuickState.Failed && !File.Exists(Path.Combine(saved,"modified.png")),
                "receiver rejects changed cache contents even when length is unchanged");
            using(var output=new MemoryStream())
            {
                bool stopped=false;
                try { Storage.ReadHash(new MemoryStream(bytes),output,new byte[65536],n=>{
                    if(output.Length+n>65536) throw new IOException();
                }); }
                catch(IOException) { stopped=true; }
                check(stopped && output.Length==65536,"snapshot limit checked before writing each block");
            }
            var data=new byte[3*1024*1024+71];
            new Random(77).NextBytes(data);
            int opens=0;
            bool earlyClient=false,earlyHost=false;
            host.Clips.PriorityUpdated+=(_,id)=>earlyHost=id!=Guid.Empty && host.Quick.Incoming!.State==QuickState.Transferring;
            client.Clips.PriorityUpdated+=(_,id)=>earlyClient=id!=Guid.Empty && client.Quick.Outgoing!.Bytes<data.Length;
            await client.Quick.SendAsync([new QuickSource("multi.bin",()=>{
                if(++opens==2)
                {
                    host.Clips.Send(ClipboardRelay.Prepare("return mid-transfer"));
                    client.Clips.Send(ClipboardRelay.Prepare("send mid-transfer"));
                }
                return new MemoryStream(data);
            })]);
            await ReceivePhoto();
            check(earlyHost && earlyClient && host.Clips.Incoming!.Text=="send mid-transfer" &&
                client.Clips.Incoming!.Text=="return mid-transfer" && File.ReadAllBytes(Path.Combine(saved,"multi.bin")).SequenceEqual(data),
                "clipboard delivered both ways before a large file finishes without altering its bytes");

            check(QuickTools.WebAddress("https://example.com/path?a=1")?.IdnHost=="example.com" &&
                new[]{"javascript:alert(1)","file:///windows","https://name@host.example/","http://a b/","hello https://example.com"}.All(t=>QuickTools.WebAddress(t)==null),
                "web links require a single HTTP/S address with no credentials or embedded text");
            var album=folder("temporary-images");
            host.Quick.UseImageCache(album);
            QuickSource Source(string name)=>new(name,()=>new MemoryStream(bytes));
            await client.Quick.SendAsync([Source("original.png"),Source("doc.txt"),Source("original.png")]);
            await client.Quick.SendAsync([Source("second.JPG")]);
            await client.Quick.SendAsync([Source("third.webp")]);
            check(client.Quick.QueueCount==3,"three consecutive batches are enqueued");
            await ReceivePhoto();
            string image=host.Quick.Incoming!.Files[0].LocalPath;
            string duplicate=host.Quick.Incoming.Files[2].LocalPath;
            check(duplicate!=image && File.Exists(duplicate) && File.ReadAllBytes(duplicate).SequenceEqual(bytes),
                "multiple cached pictures with duplicate names remain independently accessible");
            check(image.StartsWith(album) && File.ReadAllBytes(image).SequenceEqual(bytes) &&
                File.Exists(Path.Combine(saved,"doc.txt")) && !File.Exists(Path.Combine(saved,"original.png")),
                "mixed batch sends only pictures to cache and keeps ordinary files in the chosen directory");
            await client.PollConnectedAsync(link,Signal,true);
            check(host.Quick.Incoming!.CacheOnly && host.Quick.Incoming.Files[0].Name=="second.JPG","next scheduled image respects submission order");
            host.Quick.Accept(host.Quick.Incoming.Id,"");
            await Push();
            var second=host.Quick.Incoming!.Files[0].LocalPath;
            await ReceivePhoto();
            var third=host.Quick.Incoming!.Files[0].LocalPath;
            check(client.Quick.QueueCount==0 && File.Exists(third) && File.Exists(second) && third.EndsWith("third.webp"),"queue drains after each acceptance without requiring a picture folder");
            var selected=new ClipPiece[]{new("第二句"),new(bytes,".png"),new("第一句"),new(bytes,".jpg")};
            bool changed=false;
            try {await ClipSelection.Send(client,"",selected,()=>false);} catch(IOException){changed=true;}
            check(changed && client.Quick.QueueCount==0 && client.Clips.Pending==null,"changed clipboard destination refuses the entire selection");
            await ClipSelection.Send(client,"",selected,()=>true);
            await ReceivePhoto();
            check(host.Clips.Incoming?.Text=="第二句\n第一句" && host.Quick.Incoming is {State: QuickState.Completed, Files.Length:2} parts &&
                parts.Files.All(f=>File.ReadAllBytes(f.LocalPath).SequenceEqual(bytes)) && parts.Files[0].Name.EndsWith(".png") &&
                parts.Files[1].Name.EndsWith(".jpg"),"multiple pictures and text arrive in selection order as a single picture batch and one message");
            bool tooLarge=false;
            try {await ClipSelection.Send(client,"",[new(new string('x',40000)),new(new string('z',40000)),new(bytes,".png")],()=>true);}
            catch(IOException){tooLarge=true;}
            check(tooLarge && client.Quick.QueueCount==0 && client.Clips.Pending==null,"too-long combined text leaves no partial image offer");
            var extra=Path.Combine(Path.GetDirectoryName(image)!,"unrelated.png");
            File.WriteAllText(extra,"keep");
            File.WriteAllText(second,"edited");
            int seen = -1;
            var history = host.Quick.History;
            var snapshot = history.Changes(ref seen)!;
            check(snapshot.Length>0 && history.Changes(ref seen)==null,"unchanged history skips repeated snapshots");
            var search = new HistorySearch(snapshot);
            check(search.Filter("  ").Length==snapshot.Length && search.Filter("ORIGINAL　图片").Select(r=>r.LocalPath).Distinct().Single()==image &&
                search.Filter("original 文档").Length==0 && search.Filter("doc.txt\t文档").Length==1,
                "history search combines name, type, whitespace and case without stale results");
            check(snapshot.Any(r=>r.Reused && r.LocalPath==image) &&
                host.Quick.ReceivedFiles(default).Files.Count(f=>f.Path==image)==1,
                "a re-sent cached picture keeps two receipts but one managed file");
            var retained=host.Quick.Retain(image,saved,"original.png");
            check(!host.Quick.ReceivedFiles(default).Files.Any(f=>f.Path==retained || f.Path==image),
                "all receipts of a permanently retained image leave file management");
            check(history.Changes(ref seen)?.Any(r=>r.LocalPath==retained)==true && history.Changes(ref seen)==null,
                "retention refreshes recent history exactly once");
            check(new HistorySearch(host.Quick.History.Items).Filter("今天 图片 original").Any(r=>r.LocalPath==retained) &&
                new QuickHistory(a).Items.Any(r=>r.LocalPath==retained),"retention updates searchable history and persists the new path");
            host.Quick.Cache!.Clean(DateTime.UtcNow.AddDays(6));
            check(File.Exists(image),"unexpired cached images remain available");
            host.Quick.Cache.Clean(DateTime.UtcNow.AddDays(8));
            check(File.ReadAllBytes(retained).SequenceEqual(bytes) && !File.Exists(image) && !File.Exists(duplicate) && !File.Exists(third) && File.ReadAllText(second)=="edited" &&
               File.Exists(extra) && File.Exists(Path.Combine(saved,"doc.txt")),"expiration preserves edited photos, foreign files, and normal downloads");

            await client.Quick.SendPackageAsync("资料",[new PackageEntry("资料/空目录",null),new PackageEntry("资料/文件.txt",()=>new MemoryStream(bytes))],"");
            await ReceivePhoto();
            using(var zip=new System.IO.Compression.ZipArchive(File.OpenRead(Path.Combine(saved,"资料.zip"))))
            using(var input=zip.GetEntry("资料/文件.txt")!.Open())
                check(zip.GetEntry("资料/空目录/")!=null && Storage.ReadHash(input).Hash==Storage.ReadHash(new MemoryStream(bytes)).Hash,
                    "UTF-8 folder ZIP preserves hierarchy, empty directories and content");
            bool blocked=false;
            try {await client.Quick.SendPackageAsync("unsafe",[new PackageEntry("../escape",null)],"");}catch(IOException){blocked=true;}
            check(blocked && client.Quick.QueueCount==0,"archive rejects traversal before enqueue");
            string syncFile=Path.Combine(folder("live-source"),"large-sync.bin");
            File.WriteAllBytes(syncFile,data);
            await host.AddAsync([syncFile]);
            await client.PollConnectedAsync(link,Signal);
            await client.DownloadAsync(client.Rows.Single(row=>row.Name=="large-sync.bin").Id,saved);
            await client.PollConnectedAsync(link,Signal);
            check(File.ReadAllBytes(Path.Combine(saved,"large-sync.bin")).SequenceEqual(data),"sync payload with priority checkpoints is byte exact");
            for(int i=0;i<12;i++)
            {
                host.Clips.Send(ClipboardRelay.Prepare("a"+i));
                client.Clips.Send(ClipboardRelay.Prepare("b"+i));
                await client.PollConnectedAsync(link,Signal,i%2==0);
                if(client.Clips.Incoming?.Text!="a"+i || host.Clips.Incoming?.Text!="b"+i)
                    throw new Exception("simultaneous clipboard delivery incomplete");
            }
            check(link.Connections==1,"concurrent wake and scheduled polls share a single TLS stream");
            link.Cancel();
            await client.PollConnectedAsync(link,Signal);
            check(link.Connections==2,"explicit cancellation and reconnect use a fresh TLS session");
            // Use fresh content so this test still exercises installing the resumed file.
            data[0]^=1;
            bytes[0]^=1;
            int opened=0;
            MemoryStream? tail=null;
            await client.Quick.SendAsync([Source("start.txt"),new QuickSource("resume.bin",()=>++opened switch
            {
                1=>new MemoryStream(data),
                2=>new InterruptedFile(data,link.Cancel),
                _=>tail=new MemoryStream(data)
            })]);
            await client.PollConnectedAsync(link,Signal,true);
            var resumable=host.Quick.Incoming!;
            host.Quick.Accept(resumable.Id,saved);
            try {await client.PollConnectedAsync(link,Signal,true);}catch(Exception) when(!link.Connected){}
            for(int n=0;n<100 && host.Quick.Incoming?.Interrupted!=true;n++) await Task.Delay(20);
            check(client.Quick.Outgoing?.Interrupted==true && host.Quick.Incoming!.Files[1].Saved==1024*1024 &&
                !File.Exists(Path.Combine(saved,"resume.bin")),"disconnected quick transfer keeps a private complete-block checkpoint");
            long elapsedBeforeResume=client.Quick.Outgoing!.ElapsedMs;
            await client.PollConnectedAsync(link,Signal);
            check(elapsedBeforeResume>0 && client.Quick.Outgoing!.Stats.Milliseconds>=elapsedBeforeResume &&
                client.Quick.Outgoing.Stats.Bytes==bytes.Length+data.Length && host.Quick.Incoming!.Stats.Count==2,
                "resume preserves active time and counts each payload byte once");
            check(host.Quick.Incoming?.State==QuickState.Completed && tail!=null && client.Quick.Outgoing!.Skipped==1024*1024+bytes.Length &&
                File.ReadAllBytes(Path.Combine(saved,"resume.bin")).SequenceEqual(data) &&
                Directory.GetFiles(saved,"start*.txt").Length==1,"reconnection skips installed files and verified prefix, with no duplicates");
            server.Forget();
            for(int i=0;i<50 && link.Connected;i++) await Task.Delay(30);
            check(!link.Connected,"unpair closes idle live connection");
            // A completely unpaired listener closes connections before authentication.
            // Pair a replacement so we can assert explicit rejection of the old token.
            Transport.Pair(server.Invite(server.Addresses().First()),"Replacement");
            bool denied=false;
            try { await client.PollConnectedAsync(link,Signal); } catch(UnauthorizedAccessException){denied=true;}
            check(denied,"revoked credentials cannot reopen a live or legacy connection");
            server.Forget();
            server.Dispose();
            using var legacy=new Server(a,host.Serve);
            legacy.Start();
            link=new Transport(Transport.Pair(legacy.Invite(legacy.Addresses().First()),"Fallback"));
            host.Clips.Send(ClipboardRelay.Prepare("legacy"));
            await client.PollConnectedAsync(link,Signal);
            check(!link.Connected && client.Clips.Incoming?.Text=="legacy","legacy listener rejects extension and falls back before sending data");
        }
        finally {link.Cancel();}
    }
}
