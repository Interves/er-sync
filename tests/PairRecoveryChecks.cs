using Berry;

internal static class PairRecoveryChecks
{
    sealed class CountingStore(string root) : Storage(root)
    {
        public readonly List<string> Reads = new();
        public override string Name(string path) => path;
        public override string Describe(string path) => path;
        protected override Stamp Metadata(string path)
        {
            Reads.Add(path);
            return new Stamp { Size=1, Modified=1 };
        }
        public override Stream OpenRead(string path)
        {
            Reads.Add(path);
            return new MemoryStream([1]);
        }
        protected override string Parent(string path) => throw new NotSupportedException();
        public override string CreatePath(string folder,string name) => throw new NotSupportedException();
        protected override string Publish(string path,string expectedHash,Stream input,string newHash,Action beforePublish)
            => throw new NotSupportedException();
    }

    static async Task ScanChecks(Transport link, Action<Action<Stream>> route, Func<string,string> folder,
        Action<bool,string> check)
    {
        string a=folder("scan-kept"), b=folder("scan-mobile");
        var store=new CountingStore(a);
        using var pc=new Engine(a,store,true);
        using var phone=new Engine(b,new WindowsStore(b),false);
        route(pc.Serve);
        await pc.AddAsync(["private.txt","active.txt"]);
        pc.Reset();
        await pc.ResumeFilesAsync([pc.Rows.Single(row=>row.Name=="active.txt")]);
        store.Reads.Clear();
        await pc.ScanAsync(); await pc.RefreshAsync(); await phone.PollAsync(link);
        check(store.Reads.Contains("active.txt") && !store.Reads.Contains("private.txt") &&
            phone.Rows.Single().Name=="active.txt","paused file receives no metadata or content reads during scan, refresh and live poll");
        await pc.ResumeFilesAsync([pc.Rows.Single(row=>row.Name=="private.txt")]);
        check(store.Reads.Contains("private.txt"),"explicit resume rechecks the file");
    }

    internal static async Task Run(Transport link, Action<Action<Stream>> route, Func<string,string> folder,
        Action<bool,string> check)
    {
        await ScanChecks(link,route,folder,check);
        foreach (bool keepPc in new[] { false, true })
        foreach (string scenario in new[] { "removed", "readded", "offered" })
        {
            string label = (keepPc ? "PC" : "phone") + "-" + scenario;
            string a = folder(label + "-kept"), b = folder(label + "-other");
            string path = Path.Combine(folder(label + "-files"), "保留.txt");
            string source = Path.Combine(folder(label + "-sources"), "另一端.txt");
            File.WriteAllText(path, "before");
            File.WriteAllText(source, "before");
            Engine Open() => new(a, new WindowsStore(a), keepPc);
            var kept = Open();
            using var other = new Engine(b, new WindowsStore(b), !keepPc);
            route(stream => (keepPc ? kept : other).Serve(stream));
            Task Poll() => (keepPc ? other : kept).PollAsync(link);
            void Restart() { kept.Dispose(); kept = Open(); }
            using var guard = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            try
            {
                await other.AddAsync([source]); await Poll();
                string original = kept.Rows.Single().Id;
                await kept.BindAsync(original,path); await Poll();
                File.WriteAllText(source,"updated"); await Poll();
                await kept.SyncAsync(original); await Poll();
                var backup = kept.Backups(original).Single();
                await kept.OrganizeAsync(kept.Rows, pinned:true, group:"私人");
                kept.Reset(); other.Reset(clearList:scenario!="removed");
                Restart();
                if (scenario=="removed")
                {
                    await other.ResumeFilesAsync(other.Rows); await Poll();
                    await other.UnbindAsync(other.Rows.Single().Id);
                    await Poll();
                    check(kept.Rows.Single().Status==Status.Paused, label+" paused deletion ignored");
                    await kept.ResumeFilesAsync(kept.Rows);
                    Restart();
                    await Poll(); await Poll();
                    check(kept.Rows.Length==1 && kept.Rows[0].LocalBound && !kept.Rows[0].RemoteBound &&
                        other.Rows.Length==1 && !other.Rows[0].LocalBound, label+" stale removal cannot erase a recovered file");
                    await other.BindAsync(other.Rows.Single().Id,source);
                }
                else
                {
                    if (scenario=="offered") { await kept.ResumeFilesAsync(kept.Rows); await Poll(); await Poll(); Restart(); }
                    await other.AddAsync([source]); await Poll();
                    var offer = kept.Rows.Single(r=>!r.LocalBound);
                    File.WriteAllText(path,"different");
                    await kept.BindAsync(offer.Id,path); await Poll(); await Poll();
                    check(kept.Rows.Single().Status==Status.Conflict && other.Rows.Single().Status==Status.Conflict &&
                        File.ReadAllText(path)=="different" && File.ReadAllText(source)=="updated",label+" explicit rebind compares without overwriting");
                    await kept.SyncAsync(kept.Rows.Single(),keepPc?Choice.UsePhone:Choice.UsePc);
                }
                await Poll(); await Poll(); Restart(); await Poll();
                var current = kept.Rows.Single();
                check(current.Status==Status.Synced && !current.Auto && kept.Backups(current.Id).Contains(backup) &&
                    kept.Organization.Pinned(current.Id) && kept.Organization.Group(current.Id)=="私人",
                    label+" backup, pin and group survive restart");
                kept.Reset(); other.Reset(); Restart();
                await kept.ResumeFilesAsync(kept.Rows); await other.ResumeFilesAsync(other.Rows);
                await Poll(); await Poll();
                current=kept.Rows.Single();
                check(current.Status==Status.Synced && other.Rows.Single().Status==Status.Synced &&
                    current.Id==original && kept.Backups(current.Id).Contains(backup),label+" repeated recovery preserves both identities");
                var left = kept.Compare.RequestAsync(current,guard.Token);
                var right = other.Compare.RequestAsync(other.Rows.Single(),guard.Token);
                await Poll();
                check((await left).Changes.Length==0 && (await right).Changes.Length==0,label+" TXT comparison works on both sides");
                await kept.SetCategorySyncAsync(true); await other.SetCategorySyncAsync(true); await Poll();
                check(other.Organization.Group(other.Rows.Single().Id)=="私人",label+" category follows new binding");
                await kept.RestoreAsync(current.Id,backup);
                check(File.ReadAllText(path)=="before",label+" can restore original backup");
                if(scenario=="readded")
                {
                    string duplicate=Path.Combine(folder(label+"-more"),"保留.txt");
                    File.WriteAllText(duplicate,"unrelated");
                    await other.AddAsync([duplicate]); await Poll();
                    var extra=kept.Rows.Single(r=>!r.LocalBound);
                    bool rejected=false;
                    try { await kept.BindAsync(extra.Id,path); } catch(IOException) { rejected=true; }
                    check(rejected && kept.Rows.Length==2 && kept.Rows.Single(r=>r.LocalBound).Id==original,
                        label+" matching filenames never replace an active binding");
                    await other.UnbindAsync(other.Rows.Single(r=>r.LocalPath==duplicate).Id);
                    await Poll();
                }
                await other.UnbindAsync(other.Rows.Single().Id); await Poll();
                check(kept.Rows.Length==0 && File.Exists(path),label+" genuine subsequent unbind still applies");
            }
            finally { kept.Dispose(); }
        }
    }
}
