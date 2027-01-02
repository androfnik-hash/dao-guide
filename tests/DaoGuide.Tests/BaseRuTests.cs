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
        var official=BaseRuProfile.ReviewedLocal;
        check(official.Files.Length==3295 && official.Files.Count(f=>f.Category=="voice")==3277 &&
            official.Files.Count(f=>f.Category=="text")==9 && official.Files.Count(f=>f.Category=="locale-video")==4 &&
            official.Files.Sum(f=>f.Bytes)==2406000605L && official.ArchiveBytes==1652778900L,
            "Base RU reviewed local metadata totals");
        var nestedDocs=Path.Combine(game,"BioWare","Dragon Age");
        Directory.CreateDirectory(nestedDocs);
        var overlapping=new Preparation(game,nestedDocs,store,()=>false);
        var overlapEngine=BaseRuTransaction.ForTests(overlapping,profile);
        check(overlapEngine.Preview(archive,folder,new(true,true,false)).State==PackageResult.Blocked &&
            overlapEngine.Apply(archive,folder,new(true,true,false),default,overlapEngine.Preview(archive,folder,new(true,true,false))).State==PackageResult.Blocked &&
            !Directory.Exists(Path.Combine(store,"base-ru-transactions")),"Base RU overlapping game/documents blocked before writes");
        var selection = new BaseRuSelection(true,true,false);
        var engine = BaseRuTransaction.ForTests(prep,profile);
        var existing = Path.Combine(game,"packages/core/data/ru-ru/a.tlk");
        var missing = Path.Combine(game,"packages/core/data/ru-ru/b.tlk");
        Directory.CreateDirectory(Path.GetDirectoryName(existing)!);
        File.Copy(Path.Combine(folder,files[0].Path),existing);
        check(new BaseRuTransaction(prep).Preview(archive,folder,selection).State == PackageResult.Blocked, "Base RU reviewed local profile rejects synthetic archive");
        var prepared = engine.PreviewPrepared(folder,selection);
        check(prepared.State==PackageResult.Prepared && prepared.NewFiles==2 && prepared.IdenticalFiles==1,"Base RU prepared source works without original archive");
        var optionalDoc=Path.Combine(folder,files[^1].Path); var optionalDocDir=Path.GetDirectoryName(optionalDoc)!;
        File.Delete(optionalDoc); Directory.Delete(optionalDocDir);
        check(engine.PreviewPrepared(folder,selection).State==PackageResult.Prepared,"Base RU prepared documentation optional");
        Directory.CreateDirectory(optionalDocDir); File.WriteAllText(optionalDoc,"docs");
        var selectedFile=Path.Combine(folder,files[2].Path); File.Delete(selectedFile);
        check(engine.PreviewPrepared(folder,selection).State==PackageResult.Blocked,"Base RU prepared missing selected component rejected");
        Directory.Delete(Path.GetDirectoryName(selectedFile)!); File.WriteAllText(optionalDoc,"bad!");
        check(engine.PreviewPrepared(folder,new(true,false,false)).State==PackageResult.Blocked,"Base RU prepared invalid optional documentation rejected");
        File.WriteAllText(optionalDoc,"docs"); Directory.Delete(Path.Combine(folder,"packages/core_ep1"));
        check(engine.PreviewPrepared(folder,new(true,false,false)).State==PackageResult.Prepared,"Base RU prepared unselected category may be absent");
        Directory.CreateDirectory(Path.GetDirectoryName(selectedFile)!); File.WriteAllText(selectedFile,"voiceA");
        File.WriteAllText(Path.Combine(folder,"extra.txt"),"x");
        check(engine.PreviewPrepared(folder,selection).State==PackageResult.Blocked,"Base RU prepared extra rejected"); File.Delete(Path.Combine(folder,"extra.txt"));
        check(engine.ApplyPrepared(folder,selection,default,engine.Preview(archive,folder,selection)).State==PackageResult.Blocked,"Base RU legacy approval cannot authorize prepared source");
        check(BaseRuTransaction.ForTests(new Preparation(game,docs,store,()=>true),profile).PreviewPrepared(folder,selection).State==PackageResult.Blocked,"Base RU prepared process guard");
        var p = engine.Preview(archive,folder,selection);
        check(p.State == PackageResult.Prepared && p.IdenticalFiles == 1 && p.NewFiles == 2 && p.Operations == 2 && !File.Exists(missing) && engine.ListTransactions().Length == 0,
            "Base RU preview groups missing directory and existing-parent file, no changes");
        BaseRuOutcome ApplyReviewed(BaseRuTransaction tx,CancellationToken cancel=default)
            => tx.Apply(archive,folder,selection,cancel,tx.Preview(archive,folder,selection,cancel));
        check(engine.Apply(archive,folder,selection).State==PackageResult.Blocked && engine.ListTransactions().Length==0, "Base RU missing explicit preview blocked");
        string parked=existing+".saved";
        File.Move(existing,parked);
        File.Copy(parked,existing);
        check(engine.Apply(archive,folder,selection,default,p).State==PackageResult.Blocked &&
            engine.ListTransactions().Length==0, "Base RU same-byte changed identity invalidates approval");
        File.Delete(existing); File.Move(parked,existing);
        File.WriteAllText(archive+":Zone.Identifier","[ZoneTransfer]\r\nZoneId=3");
        check(engine.Preview(archive,folder,selection).State==PackageResult.Prepared
            && File.ReadAllText(archive+":Zone.Identifier").Contains("ZoneId=3"), "Base RU standard outer MotW preserved");
        File.WriteAllText(archive+":unexpected","x");
        check(engine.Preview(archive,folder,selection).State==PackageResult.Blocked, "Base RU unexpected outer ADS blocked");
        File.Delete(archive+":unexpected");
        File.Delete(archive+":Zone.Identifier");
        File.Copy(Path.Combine(folder,files[1].Path),missing);
        check(engine.Apply(archive,folder,selection,default,p).State==PackageResult.Blocked && engine.ListTransactions().Length==0
            && File.Exists(missing), "Base RU approved preview invalidated by destination change");
        File.Delete(missing);
        using var cts=new CancellationTokenSource();cts.Cancel();
        check(ApplyReviewed(engine,cts.Token).State==PackageResult.Blocked && engine.ListTransactions().Length==0,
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
        check(ApplyReviewed(BaseRuTransaction.ForTests(prep,badProfile)).State==PackageResult.Blocked &&
            !File.Exists(Path.Combine(root,"escape.tlk")),"Base RU escaping profile rejected");
        var extra = Path.Combine(folder,"extra.txt"); File.WriteAllText(extra,"x");
        check(engine.Preview(archive,folder,selection).State == PackageResult.Blocked, "Base RU extra source rejected"); File.Delete(extra);
        File.WriteAllText(missing,"different");
        check(ApplyReviewed(engine).State == PackageResult.Blocked && File.ReadAllText(missing) == "different" && engine.ListTransactions().Length == 0,
            "Base RU conflicts block before mutation"); File.Delete(missing);
        check(!engine.LayoutAllowedForTests(game) && !engine.LayoutAllowedForTests(docs) &&
            !engine.LayoutAllowedForTests(Path.Combine(store,"future-stage")),
            "Base RU staging overlapping roots blocked");
        var lowSpace = BaseRuTransaction.ForTests(prep,profile,freeSpace:()=>0L);
        check(ApplyReviewed(lowSpace).State==PackageResult.Blocked &&
            !File.Exists(missing) && engine.ListTransactions().Length==0,"Base RU insufficient capacity blocks before writes");
        int capacityChecks=0;
        var justEnough = BaseRuTransaction.ForTests(prep,profile,freeSpace:()=>++capacityChecks<=3 ? 64*1024*1024+64 : 0L);
        var outcome = ApplyReviewed(justEnough);
        check(outcome.State==PackageResult.Committed && capacityChecks==3,"Base RU no second payload capacity reservation after staging");
        check(outcome.State == PackageResult.Committed && File.ReadAllText(missing) == "textB" &&
            File.ReadAllText(Path.Combine(game,"packages/core_ep1/voice/a.fsb")) == "voiceA" && !Directory.Exists(Path.Combine(game,"docs")) &&
            !Directory.Exists(Path.Combine(game,"packages/core/movies")), "Base RU exact selected payload only");
        check(engine.Inspect(outcome.Id!).State == PackageResult.Committed, "Base RU recovered commit classification read-only");
        check(ApplyReviewed(engine).State == PackageResult.NoChanges && engine.ListTransactions().Length == 1, "Base RU identical no new journal");
        var foreign = Path.Combine(game,"packages/core_ep1/voice/foreign.txt"); File.WriteAllText(foreign,"foreign");
        check(engine.Rollback(outcome.Id!).State == PackageResult.NeedsRecovery && File.Exists(missing) && File.Exists(foreign),
            "Base RU rollback blocks entire plan on unexpected tree content");
        File.Delete(foreign);
        var rollback = engine.Rollback(outcome.Id!);
        check(rollback.State == PackageResult.RolledBack && File.Exists(existing) && !File.Exists(missing) &&
            !Directory.Exists(Path.Combine(game,"packages/core_ep1/voice")), "Base RU rollback preserves identical data");
        // A fault after the first actual rename leaves a durable, classifiable plan.
        var interrupted = BaseRuTransaction.ForTests(prep,profile,_=>throw new IOException("Synthetic interruption"));
        var partial = ApplyReviewed(interrupted);
        check(partial.State == PackageResult.NeedsRecovery && partial.Id != null, "Base RU partial move returns transaction ID");
        var state=engine.Inspect(partial.Id!);
        check(state.State == PackageResult.NeedsRecovery && state.Pending==1 && state.Committed==1,"Base RU partial commit classified");
        check(engine.Resume(partial.Id!).State == PackageResult.Committed,"Base RU resume completes exact pending object");
        check(engine.Rollback(partial.Id!).State==PackageResult.RolledBack,"Base RU rollback after resume");
        check(engine.Resume(partial.Id!).State==PackageResult.NeedsRecovery,"Base RU resume forbidden after rollback");
        var tampered=ApplyReviewed(engine);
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
        check(ApplyReviewed(engine).State==PackageResult.Blocked,"Base RU missing DLC anchor blocked");
        Directory.CreateDirectory(Path.Combine(game,"packages/core_ep1"));
        File.Delete(archive);
        var stale=engine.PreviewPrepared(folder,selection);
        File.Copy(Path.Combine(folder,files[1].Path),missing);
        check(engine.ApplyPrepared(folder,selection,default,stale).State==PackageResult.Blocked,"Base RU prepared stale target fingerprint rejected"); File.Delete(missing);
        File.WriteAllText(selectedFile,"voiceB");
        check(engine.PreviewPrepared(folder,selection).State==PackageResult.Blocked,"Base RU prepared same-size wrong hash rejected"); File.WriteAllText(selectedFile,"voiceA");
        var preparedApply=engine.ApplyPrepared(folder,selection,default,engine.PreviewPrepared(folder,selection));
        check(preparedApply.State==PackageResult.Committed && File.Exists(missing),"Base RU prepared apply exact payload");
        check(engine.ApplyPrepared(folder,selection,default,engine.PreviewPrepared(folder,selection)).State==PackageResult.NoChanges,"Base RU prepared identical no-op");
        check(engine.Rollback(preparedApply.Id!).State==PackageResult.RolledBack && !File.Exists(missing),"Base RU prepared rollback exact payload");
        File.WriteAllBytes(archive,[1,2,3]);
        // Test a replaced parent (same textual path and fresh identity) during resume.
        var pending=ApplyReviewed(interrupted);
        var parent=Path.Combine(game,"packages","core_ep1");
        Directory.Move(parent,parent+"-old");
        Directory.CreateDirectory(parent);

        check(engine.Resume(pending.Id!).State==PackageResult.NeedsRecovery,"Base RU replaced parent blocks recovery");
    }
}
