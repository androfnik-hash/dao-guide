using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using DaoGuide;

static class BaseRuTests
{
    [System.Runtime.InteropServices.DllImport("kernel32.dll",EntryPoint="CreateHardLinkW",CharSet=System.Runtime.InteropServices.CharSet.Unicode,SetLastError=true)]
    [return:System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool HardLink(string newPath,string existing,IntPtr security);
    internal static void Run(Action<bool,string> check)
    {
        if (!OperatingSystem.IsWindows()) { Console.WriteLine("SKIP Base RU NTFS tests require Windows"); return; }
        var root = Path.Combine(Path.GetTempPath(), "DaoBaseRu-" + Guid.NewGuid().ToString("N"));
        var game = Path.Combine(root, "game"); var docs = Path.Combine(root, "BioWare", "Dragon Age");
        var store = Path.Combine(root, "store"); var folder = Path.Combine(root, "extracted");
        foreach (var path in new[] { "bin_ship", "packages/core", "packages/core_ep1", "modules/single player", "addins/dao_prc_ep_1" })
            Directory.CreateDirectory(Path.Combine(game,path));
        Directory.CreateDirectory(store); Directory.CreateDirectory(docs);
        var builder = new ManagedPEBuilder(new PEHeaderBuilder(machine: Machine.I386,
            imageCharacteristics: Characteristics.ExecutableImage | Characteristics.Bit32Machine),
            new MetadataRootBuilder(new MetadataBuilder()), new BlobBuilder());
        var pe = new BlobBuilder(); builder.Serialize(pe);
        File.WriteAllBytes(Path.Combine(game, "bin_ship", "DAOrigins.exe"), pe.ToArray());
        var files = new List<BaseRuEntry>();
        foreach (var (rel, category, content) in new[] {
            ("packages/core/data/ru-ru/a.tlk","text","textA"),
            ("packages/core/data/ru-ru/b.tlk","text","textB"),
            ("packages/core_ep1/voice/a.fsb","voice","voiceA"),
            ("packages/core/movies/a.bik","locale-video","videoA"),
            ("docs/readme.txt","documentation-not-installed","docs") })
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(content);
            var path = Path.Combine(folder,rel); Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path,bytes);
            files.Add(new(rel,bytes.Length,Convert.ToHexString(SHA256.HashData(bytes)),category));
        }
        var archive = Path.Combine(root,"fixture.rar"); File.WriteAllBytes(archive,[1,2,3]);
        var profile = new BaseRuProfile(3,Convert.ToHexString(SHA256.HashData([1,2,3])),files.ToArray());
        var prep = new Preparation(game,docs,store,()=>false);
        var official=BaseRuProfile.Official;
        check(official.Files.Length==3295 && official.Files.Count(f=>f.Category=="voice")==3277 &&
            official.Files.Count(f=>f.Category=="text")==9 && official.Files.Count(f=>f.Category=="locale-video")==4 &&
            official.Files.Sum(f=>f.Bytes)==2406000605L && official.ArchiveBytes==1652778900L,
            "Base RU official metadata totals");
        var selection = new BaseRuSelection(true,true,false);
        var engine = BaseRuTransaction.ForTests(prep,profile);
        var existing = Path.Combine(game,"packages/core/data/ru-ru/a.tlk");
        var missing = Path.Combine(game,"packages/core/data/ru-ru/b.tlk");
        Directory.CreateDirectory(Path.GetDirectoryName(existing)!);
        File.Copy(Path.Combine(folder,files[0].Path),existing);
        check(new BaseRuTransaction(prep).Preview(archive,folder,selection).State == PackageResult.Blocked, "Base RU official profile rejects synthetic archive");
        var p = engine.Preview(archive,folder,selection);
        check(p.State == PackageResult.Prepared && p.IdenticalFiles == 1 && p.NewFiles == 2 && p.Operations == 2 && !File.Exists(missing) && engine.ListTransactions().Length == 0,
            "Base RU preview groups missing directory and existing-parent file, no changes");
        using var cts=new CancellationTokenSource();cts.Cancel();
        check(engine.Apply(archive,folder,selection,cts.Token).State==PackageResult.Blocked && engine.ListTransactions().Length==0,
            "Base RU cancellation before mutation");
        var doc=Path.Combine(folder,files[^1].Path);File.WriteAllText(doc,"tampered");
        check(engine.Preview(archive,folder,selection).State==PackageResult.Blocked,"Base RU excluded doc still verified");
        File.WriteAllText(doc,"docs");
        var link=Path.Combine(folder,"packages/core/data/ru-ru/alias.tlk");
        try { File.CreateSymbolicLink(link,Path.Combine(folder,files[0].Path)); }
        catch(IOException){Console.WriteLine("SKIP Base RU symlink creation unavailable");}
        if(File.Exists(link)){check(engine.Preview(archive,folder,selection).State==PackageResult.Blocked,"Base RU reparse source blocked");File.Delete(link);}
        var hard=Path.Combine(root,"hardlink.dat");
        if(HardLink(hard,Path.Combine(folder,files[0].Path),IntPtr.Zero))
        {check(engine.Preview(archive,folder,selection).State==PackageResult.Blocked,"Base RU hardlinked input blocked even outside source");File.Delete(hard);}
        else Console.WriteLine("SKIP Base RU hardlink creation unavailable");
        var badProfile=profile with {Files=profile.Files.Select((f,i)=>i==0?f with {Path="../escape.tlk"}:f).ToArray()};
        check(BaseRuTransaction.ForTests(prep,badProfile).Apply(archive,folder,selection).State==PackageResult.Blocked &&
            !File.Exists(Path.Combine(root,"escape.tlk")),"Base RU escaping profile rejected");
        var extra = Path.Combine(folder,"extra.txt"); File.WriteAllText(extra,"x");
        check(engine.Preview(archive,folder,selection).State == PackageResult.Blocked, "Base RU extra source rejected"); File.Delete(extra);
        File.WriteAllText(missing,"different");
        check(engine.Apply(archive,folder,selection).State == PackageResult.Blocked && File.ReadAllText(missing) == "different" && engine.ListTransactions().Length == 0,
            "Base RU conflicts block before mutation"); File.Delete(missing);
        var outcome = engine.Apply(archive,folder,selection);
        check(outcome.State == PackageResult.Committed && File.ReadAllText(missing) == "textB" &&
            File.ReadAllText(Path.Combine(game,"packages/core_ep1/voice/a.fsb")) == "voiceA" && !Directory.Exists(Path.Combine(game,"docs")) &&
            !Directory.Exists(Path.Combine(game,"packages/core/movies")), "Base RU exact selected payload only");
        check(engine.Inspect(outcome.Id!).State == PackageResult.Committed, "Base RU recovered commit classification read-only");
        check(engine.Apply(archive,folder,selection).State == PackageResult.NoChanges && engine.ListTransactions().Length == 1, "Base RU identical no new journal");
        var foreign = Path.Combine(game,"packages/core_ep1/voice/foreign.txt"); File.WriteAllText(foreign,"foreign");
        check(engine.Rollback(outcome.Id!).State == PackageResult.NeedsRecovery && File.Exists(missing) && File.Exists(foreign),
            "Base RU rollback blocks entire plan on unexpected tree content");
        File.Delete(foreign);
        var rollback = engine.Rollback(outcome.Id!);
        check(rollback.State == PackageResult.RolledBack && File.Exists(existing) && !File.Exists(missing) &&
            !Directory.Exists(Path.Combine(game,"packages/core_ep1/voice")), "Base RU rollback preserves identical data");
        // A fault after the first actual rename leaves a durable, classifiable plan.
        var interrupted = BaseRuTransaction.ForTests(prep,profile,_=>throw new IOException("Synthetic interruption"));
        var partial = interrupted.Apply(archive,folder,selection);
        check(partial.State == PackageResult.NeedsRecovery && partial.Id != null, "Base RU partial move returns transaction ID");
        var state=engine.Inspect(partial.Id!);
        check(state.State == PackageResult.NeedsRecovery && state.Pending==1 && state.Committed==1,"Base RU partial commit classified");
        check(engine.Resume(partial.Id!).State == PackageResult.Committed,"Base RU resume completes exact pending object");
        check(engine.Rollback(partial.Id!).State==PackageResult.RolledBack,"Base RU rollback after resume");
        check(engine.Resume(partial.Id!).State==PackageResult.NeedsRecovery,"Base RU resume forbidden after rollback");
        var tampered=engine.Apply(archive,folder,selection);
        var journal=Path.Combine(store,"base-ru-transactions",tampered.Id+".json");
        var journalBytes=File.ReadAllBytes(journal);
        File.WriteAllText(journal,"{}");
        check(engine.Rollback(tampered.Id!).State==PackageResult.NeedsRecovery && File.Exists(missing),"Base RU tampered intent fail closed");
        File.WriteAllBytes(journal,journalBytes);
        check(engine.Rollback(tampered.Id!).State==PackageResult.RolledBack,"Base RU restored authentic journal rollback");
        var ads=Path.Combine(folder,files[0].Path)+":untrusted";
        File.WriteAllText(ads,"foreign");
        check(engine.Preview(archive,folder,selection).State==PackageResult.Blocked,"Base RU NTFS alternate stream blocked");
        File.Delete(ads);
        Directory.Delete(Path.Combine(game,"packages/core_ep1"),false);
        check(engine.Apply(archive,folder,selection).State==PackageResult.Blocked,"Base RU missing DLC anchor blocked");
        Directory.CreateDirectory(Path.Combine(game,"packages/core_ep1"));
        // Test a replaced parent (same textual path and fresh identity) during resume.
        var pending=interrupted.Apply(archive,folder,selection);
        var parent=Path.Combine(game,"packages","core_ep1");
        Directory.Move(parent,parent+"-old");
        Directory.CreateDirectory(parent);

        check(engine.Resume(pending.Id!).State==PackageResult.NeedsRecovery,"Base RU replaced parent blocks recovery");
    }
}
