using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.IO;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using DaoGuide;

static class DazipCacheTests
{
    [DllImport("kernel32.dll", EntryPoint="CreateHardLinkW", CharSet=CharSet.Unicode, SetLastError=true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CreateHardLink(string link, string existing, IntPtr security);
    [DllImport("kernel32.dll", EntryPoint="GetShortPathNameW", CharSet=CharSet.Unicode, SetLastError=true)]
    private static extern uint GetShortPathName(string path, StringBuilder shortPath, uint size);
    static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    static byte[] Dazip(string uid)
    {
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, true))
        using (var writer = new StreamWriter(zip.CreateEntry("manifest.xml").Open()))
            writer.Write("<Manifest Type=\"AddIn\"><AddInItem UID=\"" + uid + "\" /></Manifest>");
        return buffer.ToArray();
    }
    public static void Run(Action<bool,string> check)
    {
        string root = Path.Combine(Path.GetTempPath(), "DaoDazipTest-" + Guid.NewGuid().ToString("N"));
        string game = Path.Combine(root, "game"), docs = Path.Combine(root, "BioWare", "Dragon Age"),
            store = Path.Combine(root, "store"), source = Path.Combine(root, "source long folder");
        Directory.CreateDirectory(Path.Combine(game, "bin_ship"));
        Directory.CreateDirectory(Path.Combine(game, "packages", "core"));
        Directory.CreateDirectory(docs);
        Directory.CreateDirectory(store);
        Directory.CreateDirectory(source);
        var builder = new ManagedPEBuilder(new PEHeaderBuilder(machine: Machine.I386,
            imageCharacteristics: Characteristics.ExecutableImage | Characteristics.Bit32Machine),
            new MetadataRootBuilder(new MetadataBuilder()), new BlobBuilder());
        var pe = new BlobBuilder(); builder.Serialize(pe);
        File.WriteAllBytes(Path.Combine(game,"bin_ship","DAOrigins.exe"), pe.ToArray());
        var prep = new Preparation(game,docs,store,()=>false);
        var archive = Path.Combine(root,"fixture.rar");
        byte[] outer = [0x52,0x61,0x72,0x21,0x1a,0x07,0x00,0x42];
        File.WriteAllBytes(archive,outer);
        var bytes = Dazip("TEST_PACK");
        var name = "test.dazip";
        string input = Path.Combine(source,name);
        File.WriteAllBytes(input,bytes);
        var profile = new DazipProfile("synthetic-dazip","Synthetic","fixture.rar",outer.Length,Hash(outer),
            [new DazipFile(name,bytes.Length,Hash(bytes),"TEST_PACK")], DazipArchiveFormat.Rar4);
        var svc = DazipCacheService.ForTests(prep,profile);
        const string id="synthetic-dazip";
        string cacheRoot=Path.Combine(store,"local-packages");
        string target=Path.Combine(cacheRoot,id);
        check(DazipProfiles.All.Count==3 && DazipProfiles.All.Sum(x=>x.Files.Count)==30
            && DazipProfiles.All.SelectMany(x=>x.Files).Select(x=>x.Uid).Distinct().Count()==30,
            "DAZIP profiles contain exact 3 local archives and 30 distinct module IDs");
        check(new DazipCacheService(prep).Preview(id,archive,source).State==DazipCacheState.Blocked,
            "DAZIP production refuses test profile");
        check(svc.PreviewPrepared(id,source).State==DazipCacheState.Ready && !Directory.Exists(cacheRoot),"DAZIP prepared source without outer archive read-only");
        check(svc.CachePrepared(id,source,false).State==DazipCacheState.Blocked && !Directory.Exists(cacheRoot),"DAZIP prepared no approval no writes");
        File.WriteAllText(Path.Combine(source,"extra.txt"),"extra");
        check(svc.PreviewPrepared(id,source).State==DazipCacheState.Blocked,"DAZIP prepared extra source rejected"); File.Delete(Path.Combine(source,"extra.txt"));
        File.Delete(input);
        check(svc.PreviewPrepared(id,source).State==DazipCacheState.Blocked,"DAZIP prepared missing source rejected"); File.WriteAllBytes(input,bytes);
        var preview=svc.Preview(id,archive,source);
        check(preview.State==DazipCacheState.Ready && preview.Target==target && preview.Files.Count==1
            && !Directory.Exists(cacheRoot),"DAZIP preview read-only exact files");
        check(svc.Cache(id,archive,source,false).State==DazipCacheState.Blocked && !Directory.Exists(cacheRoot),
            "DAZIP no explicit approval no writes");
        File.WriteAllBytes(archive,[..outer,0x42]);
        check(svc.Preview(id,archive,source).State==DazipCacheState.Blocked,"DAZIP wrong outer size rejected");
        File.WriteAllBytes(archive,[..outer[..^1],0x43]);
        check(svc.Preview(id,archive,source).State==DazipCacheState.Blocked,"DAZIP same-size wrong hash rejected");
        File.WriteAllBytes(archive,outer);
        File.WriteAllText(Path.Combine(source,"extra.txt"),"extra");
        check(svc.Preview(id,archive,source).State==DazipCacheState.Blocked,"DAZIP extra source rejected");
        File.Delete(Path.Combine(source,"extra.txt"));
        Directory.CreateDirectory(Path.Combine(source,"nested"));
        check(svc.Preview(id,archive,source).State==DazipCacheState.Blocked,"DAZIP directory rejected");
        Directory.Delete(Path.Combine(source,"nested"));
        File.Delete(input);
        check(svc.Preview(id,archive,source).State==DazipCacheState.Blocked,"DAZIP missing source rejected");
        File.WriteAllBytes(input,bytes);
        string temporary=Path.Combine(source,"name-temp");
        File.Move(input,temporary); File.Move(temporary,Path.Combine(source,"TEST.DAZIP"));
        check(svc.Preview(id,archive,source).State==DazipCacheState.Blocked,"DAZIP exact case required");
        File.Move(Path.Combine(source,"TEST.DAZIP"),temporary);File.Move(temporary,input);
        byte[] tampered=(byte[])bytes.Clone();tampered[^1]^=1;File.WriteAllBytes(input,tampered);
        check(svc.Preview(id,archive,source).State==DazipCacheState.Blocked,"DAZIP source content hash mismatch rejected");
        File.WriteAllBytes(input,bytes);
        if(OperatingSystem.IsWindows())
        {
            try
            {
                File.WriteAllText(archive+":Zone.Identifier","[ZoneTransfer]\r\nZoneId=3");
                check(svc.Preview(id,archive,source).State==DazipCacheState.Ready,
                    "DAZIP outer standard Mark-of-the-Web allowed but not removed");
                File.WriteAllText(archive+":extra","named stream");
                check(svc.Preview(id,archive,source).State==DazipCacheState.Blocked,
                    "DAZIP unexpected outer ADS rejected");
                File.Delete(archive+":extra");                File.WriteAllText(input+":extra","named stream");
                check(svc.Preview(id,archive,source).State==DazipCacheState.Blocked,
                    "DAZIP source named stream rejected");
                File.Delete(input+":extra");
            } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
            { Console.WriteLine("SKIP DAZIP ADS fixture: " + ex.GetType().Name); }
        }
        if(OperatingSystem.IsWindows())
        {
            string link=Path.Combine(root,"hardlink.dazip");
            if(CreateHardLink(link,input,IntPtr.Zero))
            {
                check(svc.Preview(id,archive,source).State==DazipCacheState.Blocked,
                    "DAZIP source hardlink rejected");
                File.Delete(link);
            }
            else Console.WriteLine("SKIP hardlink fixture: " + Marshal.GetLastWin32Error());
        }
        var duplicate = DazipCacheService.ForTests(prep,profile with { Files=[profile.Files[0],profile.Files[0] with { Name="TEST.DAZIP" }] });
        check(duplicate.Preview(id,archive,source).State==DazipCacheState.Blocked,
            "DAZIP registry case-fold duplicate rejected");        check(svc.Preview(id,archive,docs).State==DazipCacheState.Blocked,
            "DAZIP source under game documents rejected");
        check(svc.Preview("../../outside",archive,source).State==DazipCacheState.Blocked,
            "DAZIP profile path traversal refused");
        // Use valid source content in prohibited locations, not just empty folders.
        foreach (var forbidden in new[]{game,docs,store})
        {
            string sub=Path.Combine(forbidden,"valid-source"); Directory.CreateDirectory(sub);
            File.WriteAllBytes(Path.Combine(sub,name),bytes);
            check(svc.Preview(id,archive,sub).State==DazipCacheState.Blocked,
                "DAZIP valid source in protected root rejected");
        }
        string protectedArchive=Path.Combine(game,"copy.rar"); File.Copy(archive,protectedArchive);
        check(svc.Preview(id,protectedArchive,source).State==DazipCacheState.Blocked,
            "DAZIP exact outer archive within game rejected");
        string overlapStore = Path.Combine(source,"store");
        var badPrep = new Preparation(game,docs,overlapStore,()=>false);
        check(DazipCacheService.ForTests(badPrep,profile).Preview(id,archive,source).State==DazipCacheState.Blocked,
            "DAZIP source ancestor of cache store rejected");
        if (OperatingSystem.IsWindows())
        {
            var shortName=new StringBuilder(32768);
            uint n=GetShortPathName(source,shortName,(uint)shortName.Capacity);
            if(n>0 && n<shortName.Capacity && !shortName.ToString().Equals(source,StringComparison.OrdinalIgnoreCase))
                check(svc.Preview(id,archive,shortName.ToString()).State==DazipCacheState.Blocked,
                    "DAZIP 8.3 alias of exact source rejected");
            else Console.WriteLine("SKIP DAZIP 8.3 alias: NTFS short names unavailable");
            string reparse=Path.Combine(root,"linked-source");
            try
            {
                Directory.CreateSymbolicLink(reparse, source);
                check(svc.Preview(id,archive,reparse).State==DazipCacheState.Blocked,
                    "DAZIP redirected source folder rejected");
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or NotSupportedException)
            { Console.WriteLine("SKIP DAZIP reparse fixture: " + ex.GetType().Name); }
        }        var cached=svc.Cache(id,archive,source,true);
        check(cached.State==DazipCacheState.Cached && Directory.GetFiles(target).Select(Path.GetFileName)
            .SequenceEqual(new[]{name}),"DAZIP cache new profile atomic copy");
        check(File.ReadAllBytes(Path.Combine(target,name)).SequenceEqual(bytes) && File.ReadAllBytes(input).SequenceEqual(bytes)
            && File.ReadAllBytes(archive).SequenceEqual(outer),"DAZIP copied exact unnamed original bytes, source intact");
        if (OperatingSystem.IsWindows() && File.Exists(archive+":Zone.Identifier"))
            check(File.ReadAllText(archive+":Zone.Identifier").Contains("ZoneId=3") &&
                !File.Exists(Path.Combine(target,name)+":Zone.Identifier"),"DAZIP outer Mark-of-the-Web untouched, never copied");
        check(!Directory.Exists(Path.Combine(game,"AddIns")) && !Directory.Exists(Path.Combine(docs,"AddIns")),
            "DAZIP no real installation or AddIns mutation");
        check(svc.Cache(id,archive,source,true).State==DazipCacheState.AlreadyCached,
            "DAZIP existing identical complete cache no-op");
        File.WriteAllBytes(Path.Combine(target,name),tampered);
        check(svc.Cache(id,archive,source,true).State==DazipCacheState.Blocked &&
            File.ReadAllBytes(Path.Combine(target,name)).SequenceEqual(tampered),"DAZIP conflicting cache preserved");
        File.WriteAllBytes(Path.Combine(target,name),bytes);
        File.WriteAllText(Path.Combine(target,"extra"),"extra");
        check(svc.Preview(id,archive,source).State==DazipCacheState.Blocked,"DAZIP extra existing cache blocked");
        File.Delete(Path.Combine(target,"extra"));File.Delete(Path.Combine(target,name));
        check(svc.Cache(id,archive,source,true).State==DazipCacheState.Blocked && Directory.Exists(target),
            "DAZIP partial cache never overwritten");
        string preparedStore=Path.Combine(root,"prepared-store"); Directory.CreateDirectory(preparedStore);
        var preparedSvc=DazipCacheService.ForTests(new Preparation(game,docs,preparedStore,()=>false),profile);
        File.Delete(archive);
        File.WriteAllBytes(input,tampered);
        check(preparedSvc.PreviewPrepared(id,source).State==DazipCacheState.Blocked,"DAZIP prepared same-size wrong hash rejected");
        File.WriteAllBytes(input,bytes);
        var preparedCache=preparedSvc.CachePrepared(id,source,true);
        check(preparedCache.State==DazipCacheState.Cached && File.ReadAllBytes(Path.Combine(preparedCache.Target!,name)).SequenceEqual(bytes) && !File.Exists(archive),"DAZIP prepared exact atomic copy with no archive");
        check(preparedSvc.CachePrepared(id,source,true).State==DazipCacheState.AlreadyCached,"DAZIP prepared exact repeat no-op");
        File.WriteAllBytes(Path.Combine(preparedCache.Target!,name),tampered);
        check(preparedSvc.CachePrepared(id,source,true).State==DazipCacheState.Blocked && File.ReadAllBytes(Path.Combine(preparedCache.Target!,name)).SequenceEqual(tampered),"DAZIP prepared conflicting cache preserved");
    }
}
