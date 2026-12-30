using Berry;
using System.Reflection;
using System.Text;

internal static class CompatibilityChecks
{
    // Frozen peers speak the original formats, not the production capability mapper.
    static void Legacy(Stream stream, bool pc, int version, int? offer = null)
    {
        using var r = new BinaryReader(stream, Encoding.UTF8, true);
        using var w = new BinaryWriter(stream, Encoding.UTF8, true);
        void Expect(bool ok) { if (!ok) throw new InvalidDataException("Unexpected legacy frame"); }
        if (offer.HasValue)
        {
            w.Write(0x42535935); w.Write(offer.Value); w.Flush();
            Expect(r.ReadInt32() == 0x42535935 && r.ReadInt32() == version);
            if (version == 0) return;
        }
        void Send() { if (!offer.HasValue) w.Write(version); w.Write(0); w.Flush(); }
        if (!pc) Send();
        if (!offer.HasValue) Expect(r.ReadInt32() == version);
        Expect(r.ReadInt32() == 0);
        if (pc) Send();
        void EmptyPhase()
        {
            if (pc) { w.Write(0); w.Flush(); }
            Expect(r.ReadInt32() == 0);
            if (!pc) { w.Write(0); w.Flush(); }
        }
        if (offer.HasValue ? (version & 4) != 0 : version == 0x42535934) EmptyPhase();
        byte[] plan = Encoding.ASCII.GetBytes("E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855");
        w.Write(plan); w.Flush(); Expect(r.ReadBytes(64).SequenceEqual(plan));
        if (offer.HasValue ? (version & 2) != 0 : version != 0x42535932) EmptyPhase();
        w.Write((byte)1); w.Flush(); Expect(r.ReadByte() == 1);
    }

    // A 1.0 peer offering one file. It has neither clipboard nor quick-transfer
    // framing between the manifest, plan, file bytes and final receipt.
    static void SyncOnly(Stream stream, bool pc, byte[] payload)
    {
        using var r = new BinaryReader(stream, Encoding.UTF8, true);
        using var w = new BinaryWriter(stream, Encoding.UTF8, true);
        string id = new('a',32), binding = new('b',32), hash = Catalog.Hash(payload);
        void Send()
        {
            using var buf = new MemoryStream();
            using var m = new BinaryWriter(buf,Encoding.UTF8,true);
            m.Write(id); m.Write(false); m.Write(false); m.Write(0L); m.Write(""); m.Write(""); m.Write("");
            m.Write("legacy.txt"); m.Write(hash); m.Write((long)payload.Length); m.Write(0L);
            m.Write(""); m.Write(binding); m.Write(""); m.Flush();
            w.Write(0x42535932); w.Write((int)buf.Length); w.Write(buf.ToArray()); w.Flush();
        }
        if (!pc) Send();
        if (r.ReadInt32()!=0x42535932) throw new InvalidDataException();
        int length = r.ReadInt32();
        string plan = "";
        if (length != 0)
        {
            using var record = new BinaryReader(new MemoryStream(r.ReadBytes(length)));
            if (record.ReadString()!=id) throw new InvalidDataException();
            record.ReadBoolean(); record.ReadBoolean(); record.ReadInt64(); record.ReadString(); record.ReadString();
            string request=record.ReadString();
            if (!request.StartsWith(pc ? "P" : "F")) throw new InvalidDataException();
            plan = id+request;
        }
        if (pc) Send();
        string digest=Catalog.Hash(Encoding.ASCII.GetBytes(plan));
        w.Write(Encoding.ASCII.GetBytes(digest)); w.Flush();
        if (Encoding.ASCII.GetString(r.ReadBytes(64))!=digest) throw new InvalidDataException();
        if (plan != "")
        {
            w.Write(0); w.Write(payload); w.Write(0); w.Flush();
            if (r.ReadInt32()!=0) throw new InvalidDataException();
        }
        w.Write((byte)1); w.Flush();
        if (r.ReadByte()!=1) throw new InvalidDataException();
    }

    internal static async Task Run(Transport link, Action<Action<Stream>> route, Func<string,string> folder,
        Action<bool,string> check, string[] args)
    {
        Engine Make(string name, bool pc)
        {
            string root = folder(name);
            return new Engine(root, new WindowsStore(root), pc);
        }
        using var desktop = Make("compat-win", true);
        using var mobile = Make("compat-phone", false);
        route(desktop.Serve);
        desktop.Clips.Send(ClipboardRelay.Prepare("not supported"));
        await desktop.Quick.SendAsync([new QuickSource("queued.txt", () => new MemoryStream([1]))]);
        foreach (int v in new[]{0x42535932,0x42535933,0x42535934})
        {
            link.Call(s => Legacy(s, false, v));
            check(desktop.Online && (desktop.Quick.Restriction != "") == (v == 0x42535932) &&
                (desktop.Clips.Restriction != "") == (v != 0x42535934), $"legacy phone {v:X} uses exact feature set");
            if (v != 0x42535932) continue;
            check(desktop.Quick.Outgoing?.State == QuickState.Failed && desktop.Clips.Pending == null,
                "unsupported queued requests end without sending");
            bool read = false, blocked = false;
            try { await desktop.Quick.SendAsync([new QuickSource("no.txt",()=>{read=true; return new MemoryStream();})]); }
            catch (IOException) { blocked = true; }
            check(blocked && !read,"unsupported quick send blocked before source read");
            blocked = false;
            try { desktop.Clips.Send(ClipboardRelay.Prepare("not sent")); } catch (IOException) { blocked = true; }
            check(blocked,"unsupported clipboard blocked");
        }
        link.Call(s => Legacy(s, false, 5, 0x40000005));
        check(desktop.Quick.Restriction != "" && desktop.Clips.Restriction == "", "ignore unknown optional bits, support non-contiguous features");
        link.Call(s => Legacy(s, false, 0, 6));
        check(SpinWait.SpinUntil(()=>desktop.Incompatible && !desktop.Online,2000),"reject peer without base sync");
        await mobile.PollAsync(link);
        check(desktop.Online && !desktop.Incompatible && desktop.Compatibility == "" && mobile.Compatibility == "" &&
            mobile.Clips.Incoming == null && mobile.Quick.Incoming == null, "upgrade restores features without re-pair or stale sends");

        int calls = 0;
        foreach (int v in new[]{0x42535934,0x42535933,0x42535932})
        {
            route(s => { Interlocked.Increment(ref calls); Legacy(s,true,v); });
            await mobile.PollAsync(link);
            int before = calls;
            await mobile.PollAsync(link);
            check(mobile.Online && calls == before+1 && (mobile.Quick.Restriction != "") == (v == 0x42535932) &&
                (mobile.Clips.Restriction != "") == (v != 0x42535934), $"legacy PC {v:X}: fallback then single cached poll");
        }
        calls = 0;
        route(s => { Interlocked.Increment(ref calls); BerryLan.Read(s,4); s.WriteByte(1); s.Flush(); });
        try { await mobile.PollAsync(link); throw new Exception("accepted truncated response"); } catch (IOException) { }
        check(calls == 1 && !mobile.Online,"no replay after partial response");
        calls = 0;
        route(s => { Interlocked.Increment(ref calls); BerryLan.Read(s,4); var w=new BinaryWriter(s); w.Write(0x42535939); w.Flush(); });
        try { await mobile.PollAsync(link); throw new Exception("accepted invalid protocol"); } catch (IOException) { }
        check(calls == 1 && mobile.Incompatible && !mobile.Online,"explicit mismatch is not a network retry");
        mobile.Reset();
        check(!mobile.Incompatible && mobile.Quick.Restriction == "" && mobile.Clips.Restriction == "", "forget clears capability state");
        foreach (bool oldPc in new[]{false,true})
        {
            byte[] payload = Encoding.UTF8.GetBytes("跨版本同步 1.0");
            using var current = Make("legacy-sync-"+oldPc,!oldPc);
            if (oldPc) route(s=>SyncOnly(s,true,payload)); else route(current.Serve);
            Task Poll() => oldPc ? current.PollAsync(link) : Task.Run(()=>link.Call(s=>SyncOnly(s,false,payload)));
            await Poll();
            string destination = folder("legacy-download-"+oldPc);
            await current.DownloadAsync(current.Rows.Single().Id,destination);
            await Poll();
            check(current.Rows.Single().Status==Status.Synced && File.ReadAllBytes(Path.Combine(destination,"legacy.txt")).SequenceEqual(payload),
                "1.0 file sync with legacy "+(oldPc ? "PC" : "phone"));
        }
        if (args.FirstOrDefault() == "--legacy-engines")
            foreach (string path in args.Skip(1)) await Archived(path, link, route, folder, check);
    }

    // Optional local fixtures: load only the project's trusted, previously built
    // assemblies. Use their shared engine, never their app, server, or data folder.
    static async Task Archived(string path, Transport link, Action<Action<Stream>> route,
        Func<string,string> folder, Action<bool,string> check)
    {
        var assembly = Assembly.Load(File.ReadAllBytes(path));
        var version = System.Diagnostics.FileVersionInfo.GetVersionInfo(path).ProductVersion;
        // This fixture replaces the PC behind the same test link. Don't carry a
        // legacy-only PC's one-minute protocol cache over to a negotiated peer.
        typeof(Transport).GetField("probeAgain",BindingFlags.NonPublic|BindingFlags.Instance)!.SetValue(link,DateTime.MinValue);
        foreach (bool oldPc in new[]{true,false})
        {
            string label = $"{version} old {(oldPc ? "PC" : "phone")}";
            string dir = folder(label), oldRoot = folder(label+"/old"), newRoot = folder(label+"/new");
            var store = Activator.CreateInstance(assembly.GetType("Berry.WindowsStore",true)!,oldRoot)!;
            var type = assembly.GetType("Berry.Engine",true)!;
            using var old = (IDisposable)Activator.CreateInstance(type,oldRoot,store,oldPc)!;
            using var current = new Engine(newRoot,new WindowsStore(newRoot),!oldPc);
            var method = type.GetMethod("Exchange",BindingFlags.NonPublic|BindingFlags.Instance)!;
            Action<Stream> exchange;
            if (method.GetParameters().Length == 2)
            {
                var negotiated = (Action<Stream,int>)method.CreateDelegate(typeof(Action<Stream,int>),old);
                exchange = s => negotiated(s,oldPc ? 0 : Wire.Negotiated);
            }
            else exchange = (Action<Stream>)method.CreateDelegate(typeof(Action<Stream>),old);
            if (oldPc) route(exchange); else route(current.Serve);
            Task Poll() => oldPc ? current.PollAsync(link) : Task.Run(()=>link.Call(exchange));
            string source = Path.Combine(dir,"旧端文件.txt");
            File.WriteAllText(source,"original");
            await (Task)type.GetMethod("AddAsync")!.Invoke(old,[new[]{source}])!;
            await Poll();
            var row = current.Rows.Single();
            string target = folder(label+"/received");
            await current.DownloadAsync(row.Id,target); await Poll();
            string copy = Path.Combine(target,Path.GetFileName(source));
            check(File.ReadAllText(copy)=="original" && current.Online,label+" download");
            check((current.Compare.Restriction == "") == (type.GetProperty("Compare") != null), label+" comparison availability");
            File.WriteAllText(copy,"returned"); await Poll();
            await current.SyncAsync(row.Id); await Poll();
            check(File.ReadAllText(source)=="returned",label+" reverse sync");
            var quick = type.GetProperty("Quick")?.GetValue(old);
            if (quick != null)
            {
                await current.Quick.SendAsync([copy]); await Poll();
                var job = quick.GetType().GetProperty("Incoming")!.GetValue(quick)!;
                var destination = folder(label+"/quick");
                quick.GetType().GetMethod("Accept")!.Invoke(quick,[job.GetType().GetProperty("Id")!.GetValue(job),destination]);
                await Poll();
                check(current.Quick.Outgoing?.State==QuickState.Completed && File.ReadAllText(Directory.GetFiles(destination).Single())=="returned",label+" quick transfer");
            }
            var clips = type.GetProperty("Clips")?.GetValue(old);
            check((current.Clips.Restriction == "") == (clips != null), label+" clipboard availability");
            if (clips != null)
            {
                current.Clips.Send(ClipboardRelay.Prepare("compatibility")); await Poll();
                var item = clips.GetType().GetProperty("Incoming")!.GetValue(clips)!;
                check((string)item.GetType().GetProperty("Text")!.GetValue(item)! == "compatibility",label+" clipboard receipt");
            }
        }
    }
}
