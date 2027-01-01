using Berry;
using System.Text;

var dir=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"BerryTests-"+Guid.NewGuid().ToString("N"))).FullName;
Console.WriteLine("Test workspace: "+dir);
string Folder(string part)=>Directory.CreateDirectory(Path.Combine(dir,part)).FullName;
var a=Folder("win"); var b=Folder("phone");
var files1=Folder("a"); var files2=Folder("b");
Engine Make(string path,bool pc)=>new(path,new WindowsStore(path),pc);
var win=Make(a,true); var phone=Make(b,false);
int assertions=0;
void Assert(bool ok,string label)
{
    if(!ok) throw new Exception("FAILED: "+label);
    Console.WriteLine("PASS: "+label); assertions++;
}
async Task Reject(Func<Task> task,string label)
{
    try {await task();} catch(IOException) {Assert(true,label); return;}
    throw new Exception("Accepted: "+label);
}
Action<Stream>? testPeer = null;
using var host=new Server(a,s=>{if(testPeer!=null) {testPeer(s);return;} try{win.Serve(s);}catch(Exception ex){Console.WriteLine("SERVER: "+ex.Message+"\n"+ex.StackTrace); throw;}});
host.Start();
var invitation=host.Invite(host.Addresses().First());
if(args.Length==2 && args[0]=="--emulator")
{
    var sample=Path.Combine(files1,"星海笔记.txt");
    var alternate=Path.Combine(files1,"蓝莓书单.md");
    File.WriteAllText(sample,"from Windows"); File.WriteAllText(alternate,"sample");
    await win.AddAsync([sample,alternate]);
    await win.Quick.SendAsync([sample, alternate]);
    var input=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(args[1],
        "-s emulator-5592 shell input text '"+invitation+"'"){UseShellExecute=false});
    input.WaitForExit();
    if(input.ExitCode!=0) throw new IOException("Could not enter the test invitation");
    var until=DateTime.UtcNow.AddMinutes(15);
    string last="";
    bool sentClip=false, sentBackground=false;
    while(!File.Exists(Path.Combine(dir,"finish")) && DateTime.UtcNow<until)
    {
        if(!sentClip && win.Online)
        {
            win.Clips.Send(ClipboardRelay.Prepare("测试文字 · Hello 123 🍓"));
            sentClip=true;
        }
        if(!sentBackground && File.Exists(Path.Combine(dir,"background")) && win.Clips.Pending==null)
        {
            win.Clips.Send(ClipboardRelay.Prepare("后台验证"));
            File.WriteAllText(sample,"background sync");
            sentBackground=true;
        }
        var received=win.Quick.Incoming;
        if(received?.State==QuickState.Waiting) win.Quick.Accept(received.Id,Folder("inbox"));
        bool multi=win.Clips.Incoming?.Text=="后台验证\n测试文字 · Hello 123 🍓";
        var state=$"out: {win.Quick.Outgoing?.State}, in: {received?.State}, bindings: {win.Rows.Length}, text: {win.Clips.Status}, clipboard reply matched: {win.Clips.Incoming?.Text=="测试文字 · Hello 123 🍓"}, multiple: {multi}, auto: {win.Rows.Count(r=>r.Auto)}, synced: {win.Rows.Count(r=>r.Status==Status.Synced)}";
        if(state!=last) Console.WriteLine(last=state);
        await Task.Delay(500);
    }
    host.Forget();
    return;
}
SupportChecks.Run(Assert);
var token=Transport.Pair(invitation,"测试手机");
var link=new Transport(token);
Assert(host.Peer=="测试手机","TLS pairing with persistent device name");
async Task Poll()
{
    try {await phone.PollAsync(link);} catch(Exception ex) {Console.WriteLine("PHONE: "+ex.Message+"\n"+ex.StackTrace); throw;}
    if(!win.Online) throw new Exception("expected peer online");
}
var first=Path.Combine(files1,"蓝莓.txt"); var second=Path.Combine(files2,"不同名称.md");
var textA=ClipboardRelay.Prepare("\r\n手机📱\t" + new string('字', 18888));
var textB=ClipboardRelay.Prepare(new string('a',65536));
win.Clips.Send(textA); phone.Clips.Send(textB);
await Reject(()=>Task.FromResult(ClipboardRelay.Prepare("   ")),"empty clipboard rejected");
await Reject(()=>Task.FromResult(ClipboardRelay.Prepare(new string('x',65537))),"clipboard byte limit enforced");
await Reject(()=>{win.Clips.Send(textB);return Task.CompletedTask;},"pending clipboard message cannot be overwritten");
await Poll(); await Poll();
Assert(phone.Clips.Messages.Single().Text==textA.Text && win.Clips.Messages.Single().Text==textB.Text &&
       phone.Clips.Pending==null && win.Clips.Pending==null && !win.Rows.Any(),"large simultaneous clipboard messages delivered once over paired TLS");
phone.Clips.Remove(textA.Id); win.Clips.Send(textA); await Poll();
Assert(phone.Clips.Incoming==null,"retry after lost clipboard receipt does not restore a removed message");
var cancelText=ClipboardRelay.Prepare("cancel me"); win.Clips.Send(cancelText); win.Clips.Cancel(cancelText.Id); await Poll();
Assert(phone.Clips.Incoming==null,"cancel pending clipboard message");
File.WriteAllText(first,"one"); File.WriteAllText(second,"two");
await win.AddAsync([first]); await Poll();
var id=phone.Rows.Single().Id;
Row P()=>phone.Rows.Single(r=>r.Id==id);
Row W()=>win.Rows.Single(r=>r.Id==id);
Assert(P().Status==Status.Waiting && !P().LocalBound,"remote offer, no unsolicited download");
await phone.BindAsync(id,second); await Poll();
Assert(P().Status==Status.Conflict && W().Status==Status.Conflict,"initial different versions are a conflict");
Assert(await win.BatchAsync(win.Rows,BatchAction.Sync)==0,"batch never auto-resolves a conflict");
await phone.SetAutoAsync(id,true); await Poll();
Assert(W().Auto && File.ReadAllText(first)=="one" && File.ReadAllText(second)=="two","auto never resolves a conflict");
await win.SyncAsync(id, Choice.Both); await Poll();
Assert(P().Status==Status.Synced && File.ReadAllText(second)=="one" && Directory.GetFiles(files2,"*副本*").Any(x=>File.ReadAllText(x)=="two"),"keep both with different names");
Assert(phone.Backups(id).Length==1,"pre-overwrite backup");
await phone.SetAutoAsync(id,false); await Poll();
await phone.RestoreAsync(id,phone.Backups(id).Single()); await Poll();
Assert(W().Status==Status.PhoneNew,"recovery identified as local change");
await phone.SyncAsync(id); await Poll();
Assert(File.ReadAllText(first)=="two" && W().Status==Status.Synced,"manual phone to PC");
File.WriteAllText(first,"next change"); await Poll();
Assert(P().Status==Status.PcNew,"computer change");
await phone.SyncAsync(id); File.WriteAllText(second,"concurrent edit"); await Poll();
Assert(File.ReadAllText(second)=="concurrent edit" && W().Status==Status.Conflict,"stale action cannot overwrite a new edit");
var stale=P();
File.WriteAllText(second,"new conflict"); await Poll();
await Reject(()=>phone.SyncAsync(stale,Choice.UsePc),"an open conflict dialog cannot accept a newer unseen version");
await phone.SyncAsync(P(),Choice.UsePc); await Poll();
Assert(File.ReadAllText(second)=="next change","use PC version");
await win.SetAutoAsync(id,true); await Poll();
File.WriteAllText(first,"auto to phone"); await Poll();
Assert(File.ReadAllText(second)=="auto to phone","automatic PC to phone");
File.WriteAllText(second,"auto to pc"); await Poll();
Assert(File.ReadAllText(first)=="auto to pc","automatic phone to PC");
File.SetAttributes(second,FileAttributes.ReadOnly);
try
{
    File.WriteAllText(first,"auto retry"); await Poll();
    Assert(P().Message!="" && W().Message!="" && File.ReadAllText(second)=="auto to pc","read-only destination never overwritten");
}
finally {File.SetAttributes(second,FileAttributes.Normal);}
await Poll();
Assert(File.ReadAllText(second)=="auto to pc","failed automatic transfers wait for manual retry");
await win.SetAutoAsync(id,false); await Poll();
await phone.SetAutoAsync(id,true); await Poll();
Assert(File.ReadAllText(second)=="auto retry" && W().Status==Status.Synced,"automatic retry after toggling settings on either side");
win.Dispose(); phone.Dispose(); win=Make(a,true); phone=Make(b,false);
File.WriteAllText(first,"restart A"); File.WriteAllText(second,"restart B"); await Poll();
Assert(W().Status==Status.Conflict && W().Auto && P().PcName!=P().PhoneName,"binding, baseline and auto persist across restart");
await win.SyncAsync(id,Choice.UsePhone); await Poll();
Assert(File.ReadAllText(first)=="restart B","use phone version");
File.Delete(second); await Poll();
Assert(P().LocalMissing && !File.Exists(second) && File.Exists(first),"deletion never propagated or auto restored");
await phone.SyncAsync(id); await Poll();
Assert(File.ReadAllText(second)=="restart B","explicit restoration of missing file");
File.WriteAllText(second,"edited together"); File.WriteAllText(first,"edited together"); await Poll();
Assert(W().Status==Status.Synced,"identical independent changes advance common baseline");
await win.SetAutoAsync(id,false); await Poll();
var time=File.GetLastWriteTimeUtc(first);
File.WriteAllText(first,"Edited together"); File.SetLastWriteTimeUtc(first,time);
await win.RefreshAsync(); await Poll();
Assert(P().Status==Status.PcNew,"same timestamp and length, different hash");
await win.SyncAllAsync(); await Poll();
Assert(File.ReadAllText(second)=="Edited together" && phone.Backups(id).Length<=3,"sync all and capped history");
await Reject(()=>phone.AddAsync([second]),"duplicate binding rejected");
await phone.UnbindAsync(id); await Poll(); await Poll();
Assert(!win.Rows.Any() && !phone.Rows.Any() && File.Exists(first) && File.Exists(second),"tombstone unbind leaves originals");
var bulk=Path.Combine(files2,"大文件.bin"); var bytes=new byte[4*1024*1024+39]; new Random(9).NextBytes(bytes);
File.WriteAllBytes(bulk,bytes); File.WriteAllBytes(second,[]);
await phone.AddAsync([bulk,second]); await Poll();
int ticks=0; win.Progress+=(i,n,t)=>ticks++;
long transferred=0;
win.SyncProgress+=(_,n,t,ms)=>{ if(n==t && ms>0) transferred+=n; };
foreach(var row in win.Rows) await win.DownloadAsync(row.Id,files1);
await Poll();
Assert(ticks>=2 && File.ReadAllBytes(Path.Combine(files1,"大文件.bin")).SequenceEqual(bytes) && new FileInfo(Path.Combine(files1,"不同名称.md")).Length==0,"phone offers, multi-file download, binary and empty files, progress");
Assert(transferred==bytes.Length && win.Rows.Concat(phone.Rows).All(r => r.LastSync.Milliseconds>0 &&
    r.LastSync.Bytes==r.PcSize),"sync speed events and per-file timing cover successful transfers in both directions");
var small=win.Rows.Single(row=>row.PcSize==0);
Assert(win.CategorySyncEnabled && phone.CategorySyncEnabled, "category sync defaults to enabled");
await win.SetCategorySyncAsync(false);
await phone.SetCategorySyncAsync(false);
await win.OrganizeAsync(win.Rows,group:"阅读"); await win.OrganizeAsync([small],pinned:true);
await win.SortAsync(ListSort.Largest);
win.Dispose(); win=Make(a,true); await Poll();
Assert(win.Organization.Sort==ListSort.Largest && win.Organization.Order(win.Rows).First().Id==small.Id &&
    win.Rows.All(x=>win.Organization.Group(x.Id)=="阅读") && !phone.Organization.Groups(phone.Rows).Any(),"pin, group and order persist only on local device");
await win.OrganizeAsync([small],pinned:false,group:"");
var folded = new HashSet<string> { "阅读" };
var collapsed = GroupSections.Build(win.Rows, win.Rows, win.Organization, true, false, false, folded);
Assert(collapsed.Single(x=>x.File!=null).File!.Id==small.Id && collapsed.Any(x=>x.Folded), "folded group hides its files");
var searched = GroupSections.Build(win.Rows, win.Rows, win.Organization, true, true, true, folded);
Assert(searched.Count(x=>x.File!=null)==win.Rows.Length && folded.Contains("阅读"), "search reveals matches without resetting folds");
Assert(win.Organization.Order(win.Rows).Last().Id==small.Id && win.Organization.Group(small.Id)=="","unpin and remove group preserve size order");
await Reject(()=>win.OrganizeAsync([small],group:"bad\nname"),"reject invalid group name");
var manualScope = win.Organization.Order(win.Rows).Select(r => r.Id).ToArray();
await win.CreateCategoryAsync("空分类");
await win.MoveInListAsync(manualScope, manualScope[1], manualScope[0], false);
Assert(win.Organization.Sort == ListSort.Manual && win.Organization.Order(win.Rows).Select(r => r.Id).SequenceEqual(manualScope.Reverse()), "first manual move starts from selected sort");
await win.SortAsync(ListSort.NameAsc); await win.SortAsync(ListSort.Manual);
win.Dispose(); win=Make(a,true); await Poll();
Assert(win.Organization.Groups(win.Rows).Contains("空分类") && win.Organization.Order(win.Rows).Select(r => r.Id).SequenceEqual(manualScope.Reverse()) &&
    !phone.Organization.Groups(phone.Rows).Any(), "empty categories and manual order survive restart and stay local");
await win.OrganizeAsync([small], pinned:true);
await Reject(()=>win.MoveInListAsync(manualScope, manualScope[1], manualScope[0], true),"manual reorder cannot cross pin boundary");
 await win.OrganizeAsync([small], pinned:false);
 var categorized = win.Rows.Single(r=>r.Id!=small.Id);
 var peerCategorized = phone.Rows.Single(r=>r.Id==categorized.Id);
 var peerSmall = phone.Rows.Single(r=>r.Id==small.Id);
 await phone.OrganizeAsync([peerCategorized], group:"手机原分类");
 await win.SetCategorySyncAsync(true); await Poll();
 Assert(phone.Organization.Group(categorized.Id)=="手机原分类" && !phone.Organization.Groups(phone.Rows).Contains("空分类") && win.CategoryConflicts.Length==0,
     "category sync requires both devices to opt in");
 await phone.SetCategorySyncAsync(true); await Poll();
 Assert(win.Organization.Groups(win.Rows).Contains("空分类") && phone.Organization.Groups(phone.Rows).Contains("空分类") &&
     win.CategoryConflicts.Single().PhoneGroup=="手机原分类" && phone.CategoryConflicts.Single().PcGroup=="阅读" &&
     win.Organization.Group(categorized.Id)=="阅读" && phone.Organization.Group(categorized.Id)=="手机原分类", "first sync previews conflicts without overwriting existing labels");
 var conflict = win.CategoryConflicts.Single();
 await win.ResolveCategoryAsync(conflict, usePc:false); await Poll();
 Assert(win.Organization.Group(categorized.Id)=="手机原分类" && win.CategoryConflicts.Length==0 && phone.CategoryConflicts.Length==0,
     "both sides converge on the explicitly chosen phone category");
 await Reject(()=>win.ResolveCategoryAsync(conflict, usePc:true), "reject stale category conflict selection");
 await phone.OrganizeAsync([peerSmall], pinned:true, group:"手机新增"); await Poll();
 Assert(win.Organization.Group(small.Id)=="手机新增" && !win.Organization.Pinned(small.Id) && phone.Organization.Pinned(small.Id) &&
     win.Organization.Sort==ListSort.Manual && phone.Organization.Sort != ListSort.Manual, "phone category updates reach PC without copying pins or sort");
 await win.OrganizeAsync([small], group:""); await Poll();
 Assert(phone.Organization.Group(small.Id)=="" && phone.Organization.Pinned(small.Id), "clear category propagates without unpinning");
 await win.OrganizeAsync([small], group:"电脑离线编辑");
 await phone.OrganizeAsync([peerSmall], group:"手机离线编辑");
 win.Dispose(); phone.Dispose(); win=Make(a,true); phone=Make(b,false); await Poll();
 Assert(win.CategorySyncEnabled && phone.CategorySyncEnabled && win.CategoryConflicts.Single().PcGroup=="电脑离线编辑" &&
     phone.CategoryConflicts.Single().PhoneGroup=="手机离线编辑", "restart preserves opt-in and detects concurrent offline edits");
 await phone.ResolveCategoryAsync(phone.CategoryConflicts.Single(), usePc:true); await Poll();
 Assert(phone.Organization.Group(small.Id)=="电脑离线编辑" && win.Organization.Group(small.Id)=="电脑离线编辑", "phone can choose the computer category");
 var localOnlyPath=Path.Combine(files1,"只在电脑的分类测试.txt"); File.WriteAllText(localOnlyPath,"电脑专用");
 await win.AddAsync([localOnlyPath]); await Poll();
 var localOnly=win.Rows.Single(r=>r.LocalPath==localOnlyPath);
 await win.OrganizeAsync([localOnly], group:"本机文件所属"); await Poll();
 Assert(phone.Organization.Group(localOnly.Id)=="" && !phone.Rows.Single(r=>r.Id==localOnly.Id).LocalBound && File.ReadAllText(localOnlyPath)=="电脑专用",
     "category sync neither copies one-sided membership nor creates file transfers");
 await win.UnbindAsync(localOnly.Id); await Poll();
 await phone.SetCategorySyncAsync(false); await win.OrganizeAsync([small], group:"暂停期间修改"); await Poll();
 Assert(phone.Organization.Group(small.Id)=="电脑离线编辑" && win.CategorySyncStatus.Contains("等待另一端"), "pausing stops category sync but not polling");
 await phone.SetCategorySyncAsync(true); await Poll();
 Assert(phone.Organization.Group(small.Id)=="暂停期间修改", "edits made during pause resume syncing");
 Assert(await phone.BatchAsync(phone.Rows,BatchAction.AutoOn)==2,"enable selected auto sync"); await Poll();
Assert(win.Rows.All(x=>x.Auto) && await win.BatchAsync(win.Rows,BatchAction.AutoOff)==2,"batch auto setting propagated"); await Poll();
Assert(phone.Rows.All(x=>!x.Auto),"batch auto off propagated");
File.WriteAllText(second,"update"); await Poll();
Assert(await win.BatchAsync([small],BatchAction.Sync)==0 && await win.BatchAsync(win.Rows,BatchAction.Sync)==1,"batch skips stale snapshots and unchanged files");
await Poll(); Assert(File.ReadAllText(small.LocalPath)=="update","selected batch sync writes only changed file");
File.WriteAllBytes(second,[]); await Poll(); await win.BatchAsync(win.Rows,BatchAction.Sync); await Poll();
var st=new WindowsStore(a);
await Reject(()=>Task.FromResult(st.CreatePath(files1,"../escape.txt")),"reject path traversal");
await Reject(()=>Task.FromResult(st.CreatePath(files1,"NUL.txt")),"reject device name");
await Reject(()=>Task.FromResult(st.Install(first,"",bulk,st.Inspect(bulk).Hash,id)),"refuse blind overwrite of existing destination");
var inbox=Folder("inbox"); var downloads=Folder("downloads");
var oldIds=win.Rows.Select(row=>row.Id).OrderBy(x=>x).ToArray();
bool Unchanged(Engine e)=>e.Rows.Select(row=>row.Id).OrderBy(x=>x).SequenceEqual(oldIds) && e.Rows.All(x=>x.Status==Status.Synced);
await phone.Quick.SendAsync([bulk,second]);
await win.Quick.SendAsync([first]);
await Poll(); await Poll();
var toPc=win.Quick.Incoming!; var toPhone=phone.Quick.Incoming!;
Assert(toPc.State==QuickState.Waiting && toPhone.State==QuickState.Waiting && toPc.Total==bytes.Length &&
       !Directory.EnumerateFiles(inbox).Any() && Unchanged(win) && Unchanged(phone),"one-off offers wait for independent confirmation; no binding");
var queuedId=await win.Quick.SendFilesAsync([first],"");
Assert(win.Quick.PendingJobs.Length==2 && win.Quick.Outgoing!.Id!=queuedId,"queue a second batch behind an active offer");
win.Quick.Cancel(queuedId);
await Reject(()=>{phone.Quick.Accept(toPc.Id,downloads);return Task.CompletedTask;},"stale approvals rejected");
win.Quick.Accept(toPc.Id,files1); phone.Quick.Accept(toPhone.Id,downloads);
await Poll();
Assert(new[]{win.Quick.Incoming,phone.Quick.Incoming,win.Quick.Outgoing,phone.Quick.Outgoing}.All(x=>x?.State==QuickState.Completed && x.Bytes==x.Total),"simultaneous one-off batches in both directions with receipts");
Assert(File.ReadAllBytes(Path.Combine(files1,"大文件 (1).bin")).SequenceEqual(bytes) && new FileInfo(Path.Combine(files1,"不同名称 (1).md")).Length==0 && File.ReadAllText(Path.Combine(downloads,"蓝莓.txt"))==File.ReadAllText(first),"auto-rename, multi-block, empty and UTF-8 filenames");
await Poll();
Assert(Unchanged(win) && Unchanged(phone) && !File.Exists(Path.Combine(files1,"大文件 (2).bin")),"one-off use of bound sources preserves both catalogs and never replays");
var receipts=new QuickHistory(a).Items;
Assert(receipts.Where(r=>r.Incoming).All(r=>r.Stats.Count==2 && r.Stats.Bytes==bytes.Length && r.Stats.Milliseconds>0) &&
       receipts.Single(r=>r.State==QuickState.Cancelled).Stats.Milliseconds==0 &&
       QuickHistory.Totals(receipts,n=>n.ToString()).Contains("已接收 2 个"),
       "batch timing survives reopening history; totals count only completed files");
var legacyFolder=Folder("history-before-stats");
var encodedHistory=File.ReadAllBytes(Path.Combine(a,"quick-history.bin"));
var statsStart = Enumerable.Range(0,encodedHistory.Length-3).Last(i=>BitConverter.ToInt32(encodedHistory,i)==0x51485332);
File.WriteAllBytes(Path.Combine(legacyFolder,"quick-history.bin"),encodedHistory.Take(statsStart).ToArray());
var oldHistory=new QuickHistory(legacyFolder);
var v27Folder=Folder("prior-files");
File.WriteAllBytes(Path.Combine(v27Folder,"quick-history.bin"),encodedHistory.Take(statsStart+4+receipts.Length*20).ToArray());
using(var previous=Make(v27Folder,true))
{
    var oldFiles=previous.Quick.ReceivedFiles(default);
    Assert(oldFiles.Files.Length==2 && oldFiles.Files.All(f=>f.Record.Digest=="") &&
        ReceivedFile.ConfirmRemoval(oldFiles.Files,n=>n.ToString()).Contains("旧记录"),"previous 2.7 receipts remain visible and explicitly marked before deletion");
}
Assert(receipts.Where(r=>r.Incoming).All(r=>r.Digest.Length==64 && r.SavedAt>0),"new receipts persist the local content digest and timestamp");
Assert(!oldHistory.StorageError && oldHistory.Items.Length==receipts.Length && oldHistory.Items.All(r=>r.Stats.Milliseconds==0),
    "history without timing loads with no invented speed or duration");
Assert(receipts.Length==4 && receipts.Count(r=>r.State==QuickState.Cancelled)==1 && receipts.Count(r=>r.State==QuickState.Completed && File.Exists(r.LocalPath))==3 &&
    receipts.Any(r=>r.Incoming && r.Name=="大文件 (1).bin" && r.LocalPath==Path.Combine(files1,r.Name)),"quick history persists real auto-renamed paths and directions");
await phone.Quick.SendAsync([bulk]); await Poll();
win.Quick.Reject(win.Quick.Incoming!.Id); await Poll();
Assert(phone.Quick.Outgoing!.State==QuickState.Rejected,"decline one-off request");
await phone.Quick.SendAsync([bulk]); await Poll();
win.Quick.Accept(win.Quick.Incoming!.Id,inbox); phone.Quick.Cancel(phone.Quick.Outgoing!.Id); await Poll();
Assert(win.Quick.Incoming!.State==QuickState.Cancelled && !Directory.EnumerateFiles(inbox).Any(),"sender cancellation before transfer");
var changed=Path.Combine(files2,"change.txt"); File.WriteAllText(changed,"abc");
await phone.Quick.SendAsync([changed]); await Poll();
win.Quick.Accept(win.Quick.Incoming!.Id,inbox); File.WriteAllText(changed,"def"); await Poll();
Assert(win.Quick.Incoming!.State==QuickState.Failed && phone.Quick.Outgoing!.State==QuickState.Failed && !Directory.EnumerateFiles(inbox).Any(),"changed payload after approval discarded");
var reserved=Path.Combine(files1,"大文件.bin"); File.Delete(reserved);
await phone.Quick.SendAsync([bulk]); await Poll(); win.Quick.Accept(win.Quick.Incoming!.Id,files1); await Poll();
Assert(!File.Exists(reserved) && !File.Exists(Path.Combine(files1,"大文件 (2).bin")) &&
    win.Quick.Incoming!.Files[0].Reused && win.Quick.Incoming.Files[0].LocalPath==Path.Combine(files1,"大文件 (1).bin"),
    "missing bound name stays reserved and the previously received copy is reused");
await ReceivedChecks.Run(win,phone,Poll,Folder,Assert);
await Reject(()=>phone.Quick.SendAsync([new QuickSource("../bad.txt",()=>new MemoryStream())]),"invalid shared leaf rejected");
int opens=0;
await phone.Quick.SendAsync([new QuickSource("shared.bin",()=>{
    if(++opens==2) win.Quick.Cancel(win.Quick.Incoming!.Id);
    return new MemoryStream(bytes);
})]);
await Poll(); win.Quick.Accept(win.Quick.Incoming!.Id,inbox); await Poll();
Assert(phone.Quick.Outgoing!.State==QuickState.Cancelled && !Directory.EnumerateFiles(inbox).Any() && !Directory.EnumerateFiles(a,"*.part").Any(),"cancellation during streaming leaves no partial file");
await phone.Quick.SendAsync([new QuickSource("shared.bin",()=>new MemoryStream(bytes))]);
await Poll(); win.Quick.Accept(win.Quick.Incoming!.Id,inbox); await Poll();
Assert(File.ReadAllBytes(Path.Combine(inbox,"shared.bin")).SequenceEqual(bytes),"external stream source works after cancellation");
Assert(phone.Quick.History.Items.First().LocalPath=="" && win.Quick.History.Items.Any(x=>x.State==QuickState.Rejected) && win.Quick.History.Items.Any(x=>x.State==QuickState.Cancelled),"quick receipts include decisions but never a temporary share path");
win.Quick.History.Clear();
Assert(!new QuickHistory(a).Items.Any() && File.Exists(Path.Combine(inbox,"shared.bin")) && phone.Quick.History.Items.Length>0,"clear local history without deleting files or peer history");
Assert(await phone.BatchAsync(phone.Rows,BatchAction.Unbind)==2,"batch unbind"); await Poll();
Assert(win.Rows.Length==0 && File.Exists(second) && File.Exists(bulk),"batch unbind leaves originals intact");
try
{
    await TextCompareChecks.Run(link, s => testPeer = s, Folder, Assert);
    testPeer = null;
    await CompatibilityChecks.Run(link, s => testPeer = s, Folder, Assert, args);
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex.GetType().Name + ": " + ex.Message);
    Environment.ExitCode = 1;
    return;
}
finally { testPeer = null; }
try
{
link=new Transport(token); // Legacy checks intentionally cache a downgraded protocol.
var preserved=Path.Combine(files1,"保留.txt");
var counterpart=Path.Combine(files2,"保留手机.txt");
File.WriteAllText(preserved,"original"); File.WriteAllText(counterpart,"original");
await win.AddAsync([preserved,first]); await Poll();
var keep=win.Rows.Single(r=>r.LocalPath==preserved);
await phone.BindAsync(keep.Id,counterpart); await Poll();
await win.OrganizeAsync([keep], pinned:true, group:"本地私有");
File.WriteAllText(counterpart,"changed"); await Poll();
await win.SyncAsync(keep.Id); await Poll();
var backup=win.Backups(keep.Id).First();
await win.SetAutoAsync(keep.Id,true); await Poll();
win.Clips.Send(ClipboardRelay.Prepare("ephemeral"));
await win.Quick.SendAsync([first]); await Poll();
host.Forget(); win.Reset(); phone.Reset();
Assert(phone.Clips.Incoming==null && win.Clips.Status=="","forget clears clipboard queue");
Assert(win.Quick.Outgoing==null && phone.Quick.Incoming==null,"forget clears one-off requests");
Assert(host.Peer=="" && File.Exists(first) && File.Exists(second),"forget leaves files intact");
win.Dispose(); phone.Dispose(); win=Make(a,true); phone=Make(b,false);
Assert(win.Rows.Length==2 && phone.Rows.Length==2 && win.Rows.Concat(phone.Rows).All(r=>r.Status==Status.Paused && !r.Auto && !r.Queued && !r.RemoteBound), "unpair keeps paused rows through restart");
Assert(!win.CategorySyncEnabled && !phone.CategorySyncEnabled && win.Organization.Group(keep.Id)=="本地私有" && win.Organization.Pinned(keep.Id) && win.Backups(keep.Id).Contains(backup) && phone.Quick.History.Items.Length>0, "unpair retains local categories, pins, backups and quick history");
await Reject(()=>win.SetAutoAsync(keep.Id,true),"paused row refuses automation");
Assert(await win.BatchAsync(win.Rows,BatchAction.AutoOn)==0,"batch cannot enable paused rows");
Transport Reconnect()=>new(Transport.Pair(host.Invite(host.Addresses().First()),"测试手机"));
link=Reconnect();
using(var other=Make(Folder("unrelated"),false))
{
    await other.PollAsync(link); await other.PollAsync(link);
    Assert(other.Rows.Length==0 && !other.Organization.Groups(other.Rows).Any(),"new phone with same name sees no retained files or groups");
}
host.Forget(); win.Reset(); link=Reconnect();
File.WriteAllText(counterpart,"changed again");
await Poll(); await win.ResumeFilesAsync([win.Rows.Single(r=>r.Id==keep.Id)]); await Poll();
Assert(phone.Rows.All(r=>r.Status==Status.Paused) && !win.Rows.Single(r=>r.Id==keep.Id).RemoteBound,"one-sided consent cannot reactivate peer binding");
await phone.ResumeFilesAsync([phone.Rows.Single(r=>r.Id==keep.Id)]); await Poll(); await Poll();
Assert(win.Rows.Single(r=>r.Id==keep.Id).Status==Status.PhoneNew && File.ReadAllText(preserved)=="changed" && win.Rows.Single(r=>r.Id!=keep.Id).Status==Status.Paused,"selected files restore baseline without overwriting or sharing others");
await win.ResumeFilesAsync([win.Rows.Single(r=>r.Id!=keep.Id)]); await Poll();
Assert(phone.Rows.Single(r=>r.Id!=keep.Id).Status==Status.Waiting,"remote-only placeholder returns on explicit offer");
host.Forget(); win.Reset(clearList:true); phone.Reset();
Assert(!Make(a,true).Rows.Any() && phone.Rows.Length==2 && File.Exists(preserved) && File.Exists(counterpart),"explicit clear affects local list only");
await PairRecoveryChecks.Run(Reconnect(), s => testPeer = s, Folder, Assert);
testPeer = null;
host.Forget();
host.Dispose();
await LiveChecks.Run(Folder,Assert);
await DirectChecks.Run(Folder,Assert);
Console.WriteLine($"{assertions} integration checks passed.");
}
catch(Exception ex) { Console.Error.WriteLine(ex.GetType().Name+": "+ex.Message+" "+ex.StackTrace); Environment.ExitCode=1; }
