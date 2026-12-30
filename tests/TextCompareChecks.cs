using Berry;
using System.Text;

internal static class TextCompareChecks
{
    internal static async Task Run(Transport link, Action<Action<Stream>> route, Func<string,string> folder, Action<bool,string> check)
    {
        string root = folder("compare-pc"), mobile = folder("compare-phone");
        using var pc = new Engine(root,new WindowsStore(root),true);
        using var phone = new Engine(mobile,new WindowsStore(mobile),false);
        route(pc.Serve);
        Task Poll() => phone.PollAsync(link);
        Row A() => pc.Rows.Single();
        Row B() => phone.Rows.Single();
        string a = Path.Combine(folder("compare-files"),"left.TXT"), b = Path.Combine(folder("compare-files"),"right.txt");
        File.WriteAllText(a,"一\r\n旧文🍓\r\n三",new UTF8Encoding(true));
        File.WriteAllText(b,"一\n新文\n三",Encoding.GetEncoding(936));
        await pc.AddAsync([a]); await Poll();
        check(phone.Compare.Check(B()) != "", "compare requires both bindings");
        await phone.BindAsync(B().Id,b); await Poll();
        var beforeA = File.ReadAllBytes(a); var beforeB = File.ReadAllBytes(b);
        var left = pc.Compare.RequestAsync(A()); var right = phone.Compare.RequestAsync(B());
        await Poll();
        foreach (var result in new[]{await left,await right})
        {
            var diff = result.Changes.Single();
            check(result.PcCount==5 && result.PhoneCount==4 && diff.PcLine==2 && diff.PhoneLine==2 &&
                diff.Before=="一" && diff.After=="三" && diff.PcText=="旧文🍓" && diff.PhoneText=="新文" &&
                result.PhoneEncoding=="GBK" && !result.Truncated,"simultaneous read-only compare, context and Unicode counts");
        }
        check(A().Status==Status.Conflict && B().Status==Status.Conflict && File.ReadAllBytes(a).SequenceEqual(beforeA) &&
            File.ReadAllBytes(b).SequenceEqual(beforeB) && !pc.Backups(A().Id).Any() && !phone.Backups(B().Id).Any(),"compare leaves conflict and files untouched");
        using var cancel = new CancellationTokenSource();
        var pending = phone.Compare.RequestAsync(B(),cancel.Token); cancel.Cancel();
        try { await pending; throw new Exception("cancel ignored"); } catch (OperationCanceledException) { }
        check(pending.IsCanceled,"cancel pending compare");
        static async Task<bool> Fails(Task task)
        {
            try { await task; return false; } catch (IOException) { return true; }
        }
        var stale = pc.Compare.RequestAsync(A());
        File.WriteAllText(b,"一\n新增\n旧文🍓\n三",Encoding.BigEndianUnicode);
        await Poll();
        check(await Fails(stale),"compare rejects stale remote version");
        var fresh = phone.Compare.RequestAsync(B()); await Poll();
        var add = (await fresh).Changes.Single();
        check(add.PcText=="" && add.PhoneText=="新增" && add.PhoneLine==2,"UTF-16 BE insertion and CRLF normalization");
        File.WriteAllBytes(a,[0x41,0,0x42]); await pc.RefreshAsync(); await Poll();
        var binary = phone.Compare.RequestAsync(B()); await Poll();
        check(await Fails(binary) && pc.Online && phone.Online,"binary rejection leaves sync usable");
        File.WriteAllText(a,"一\n新增\n旧文🍓\n三",Encoding.Unicode); await Poll();
        var equal = pc.Compare.RequestAsync(A()); await Poll();
        check((await equal).Changes.Length==0,"UTF-16 LE and BE same text");
        var forged = A(); forged.Version = new string('a',194);
        var bad = pc.Compare.RequestAsync(forged); await Poll();
        check(await Fails(bad),"compare rejects wrong binding tokens");
        var large = A(); large.PhoneSize = TextCompare.MaxBytes+1;
        check(await Fails(pc.Compare.RequestAsync(large)),"compare size cap");
        var hard = TextDiff.Build(new TextDiff.Document(new string('x',20000),"UTF-8"),new TextDiff.Document("","UTF-8"),()=>false);
        check(hard.Truncated && hard.PcCount==20000 && hard.Changes.Single().PcText.Length<5000,"bounded change preview with full counts");
        string prefix = new string('a',8000);
        var tail = TextDiff.Build(new TextDiff.Document(prefix+"甲","UTF-8"),new TextDiff.Document(prefix+"乙","UTF-8"),()=>false);
        check(tail.Truncated && tail.Changes.Single().PcText.EndsWith("甲") && tail.Changes.Single().PhoneText.EndsWith("乙"),"long line preview includes first difference");
        var inserted = TextDiff.Build(new TextDiff.Document("start\nend","UTF-8"),
            new TextDiff.Document("start\n"+string.Concat(Enumerable.Repeat("chapter\n",200))+"end","UTF-8"),()=>false);
        check(inserted.Changes.Single().PcText=="" && inserted.Changes.Single().After=="end","long insertion retains common suffix");
    }
}
