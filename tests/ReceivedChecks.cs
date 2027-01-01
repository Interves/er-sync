namespace Berry;

internal static class ReceivedChecks
{
    internal static async Task Run(Engine win,Engine phone,Func<Task> poll,Func<string,string> folder,Action<bool,string> check)
    {
        var dest=folder("managed");
        var elsewhere=folder("different");
        var original=Path.Combine(dest,"sample.bin");
        File.WriteAllText(original,"same");
        async Task<QuickFile> Receive(string name,string text,string? directory=null)
        {
            var source=new QuickSource(name,()=>new MemoryStream(System.Text.Encoding.UTF8.GetBytes(text)));
            await phone.Quick.SendAsync([source]); await poll();
            win.Quick.Accept(win.Quick.Incoming!.Id,directory??dest); await poll();
            return win.Quick.Incoming!.Files.Single();
        }
        var first=await Receive("sample.bin","same");
        check(first.LocalPath!=original && !first.Reused && File.Exists(first.LocalPath),
            "never adopt a separate user file, even if identical");
        var again=await Receive("renamed.bin","same");
        check(again.Reused && again.LocalPath==first.LocalPath && Directory.GetFiles(dest).Length==2,
            "matching content reuses a verified receipt even when renamed");
        var changed=await Receive("sample.bin","diff");
        var another=await Receive("sample.bin","same",elsewhere);
        var document=await Receive("sample.txt","same");
        check(!changed.Reused && !another.Reused && !document.Reused && changed.LocalPath!=first.LocalPath,
            "changed contents, destination and extensions keep separate files");
        var list=win.Quick.ReceivedFiles(default);
        var match=list.Files.Single(f=>f.Path==first.LocalPath);
        check(!list.Files.Any(f=>f.Path==original) && match.Size==4 && list.Files.Any(f=>f.Path==document.LocalPath && f.Kind=="文档"),
            "file manager counts a shared physical copy once and excludes unrelated files");
        list.Filter("其他","sample.bin");
        list.Selected.UnionWith(list.Visible);
        list.Filter("文档","sample.txt");
        check(list.Selected.Count==0 && list.Visible.Any(f=>f.Path==document.LocalPath),
            "changing file types cannot leave invisible deletion targets");
        var copies=win.Quick.FindCopies(list.Files.Where(f=>f.Path==first.LocalPath || f.Path==another.LocalPath).ToArray(),default);
        check(copies.Length==1 && copies[0].Keeper?.Path==another.LocalPath,"duplicate scan keeps the newest copy");
        File.Delete(another.LocalPath);
        check(await win.DeleteReceivedAsync(copies)==0 && File.Exists(first.LocalPath),"missing keeper protects remaining copy");
        var target=list.Files.Single(f=>f.Path==changed.LocalPath);
        var modified=File.GetLastWriteTimeUtc(changed.LocalPath);
        File.WriteAllText(changed.LocalPath,"edit");
        File.SetLastWriteTimeUtc(changed.LocalPath,modified);
        check(await win.DeleteReceivedAsync([target])==0 && File.ReadAllText(changed.LocalPath)=="edit",
            "recheck content even with identical length and timestamp");
        var recreated=await Receive("sample.bin","diff");
        check(!recreated.Reused && recreated.LocalPath!=changed.LocalPath,"edited receipt is never reused");
        check(await win.DeleteReceivedAsync([match,target])==1 && !File.Exists(first.LocalPath) && File.Exists(original) &&
            win.Quick.History.Items.All(r=>r.LocalPath!=first.LocalPath) && File.Exists(changed.LocalPath),
            "batch deletion removes only selected unchanged files and their associated receipts");
        var stale=list.Files.Single(f=>f.Path==document.LocalPath);
        await win.AddAsync([document.LocalPath]);
        check(await win.DeleteReceivedAsync([stale])==0 && !win.Quick.ReceivedFiles(default).Files.Any(f=>f.Path==document.LocalPath),
            "file newly bound for sync is protected from a stale selection");
        await win.UnbindAsync(win.Rows.Single(r=>r.LocalPath==document.LocalPath).Id);
        await poll();
    }
}
