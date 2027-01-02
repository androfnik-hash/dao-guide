using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace DaoGuide;

internal sealed record BaseRuPreview(PackageResult State,string Message,int NewFiles,int IdenticalFiles,long NewBytes,int Operations,BaseRuSelection Selection,string? Fingerprint=null);
internal sealed record BaseRuOutcome(PackageResult State,string? Id,string Message,int Pending=0,int Committed=0,int RolledBack=0);

// Fixed-profile, new-only localization transaction; this does not implement a general mod installer.
internal sealed class BaseRuTransaction
{
    private static readonly object Gate=new();
    private const int MaxJournal=16*1024*1024;
    private readonly Preparation prep;
    private readonly BaseRuProfile profile;
    private readonly Action<int>? afterMove = null;
    private readonly Func<long>? freeSpace = null;
    internal BaseRuTransaction(Preparation prep) { this.prep=prep; profile=BaseRuProfile.ReviewedLocal; }
#if DAO_GUIDE_TESTS
    private BaseRuTransaction(Preparation prep,BaseRuProfile profile,Action<int>? afterMove,Func<long>? freeSpace)
    {this.prep=prep; this.profile=profile; this.afterMove=afterMove;this.freeSpace=freeSpace;}
    internal static BaseRuTransaction ForTests(Preparation prep,BaseRuProfile p,Action<int>? afterMove=null,Func<long>? freeSpace=null)=>new(prep,p,afterMove,freeSpace);
    internal bool LayoutAllowedForTests(string stage){try{ValidateLayout(stage);return true;}catch(Exception ex) when(Expected(ex)){return false;}}
#endif
    private sealed record Item(string Rel,bool Directory,PackageFileSafety.Identity Identity);
    private sealed record Op(int Number,string Rel,bool Directory,BaseRuEntry[] Files,Item[]? Evidence=null);
    private sealed record ParentEvidence(string Path,PackageFileSafety.Identity Identity);
    private sealed record Intent(string Id,string Game,string ArchiveSha,BaseRuSelection Selection,Op[] Ops,ParentEvidence[] Parents,PackageFileSafety.Identity StageIdentity);
    private sealed record Box(string Payload,string Mac);
    private enum Location { Pending,Committed,RolledBack }
    private sealed record Plan(Op[] Ops,int Identical,long Bytes,ParentEvidence[] Matched);
    private string History=>Path.Combine(prep.PackageStore,"base-ru-transactions");
    private string StageRoot(string id)=>Path.Combine(Path.GetDirectoryName(prep.Game)!,".DaoGuide-base-ru-"+id);
    private string Stage(string id,int op)=>Path.Combine(StageRoot(id),"stage-"+op);
    private string Quarantine(string id,int op)=>Path.Combine(StageRoot(id),"rollback-"+op);
    private string Journal(string id)=>Path.Combine(History,id+".json");
    private string Marker(string id)=>Path.Combine(History,id+".rollback");
    private static IOException Bad(string detail)=>new(detail);
    private static bool Expected(Exception ex)=>ex is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or CryptographicException or JsonException or OperationCanceledException or NotSupportedException or FormatException or NullReferenceException or OverflowException;
    private static bool Under(string path,string root)=>path.Equals(root,StringComparison.OrdinalIgnoreCase)||path.StartsWith(Path.TrimEndingDirectorySeparator(root)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
    private static string PathFor(string root,string relative)
    {
        if (relative.Split('/').Any(s=>s.Length==0||s is "." or ".."||s.EndsWith('.')||s.EndsWith(' ')||
            s.Any(c=>!char.IsAsciiLetterOrDigit(c)&&c is not ('_' or '-' or '.' or ' '))))
            throw Bad("Недопустимый относительный путь.");
        string result=Preparation.SafePath(Path.Combine(root,relative.Replace('/',Path.DirectorySeparatorChar)));
        if (!Under(result,root)||result.Equals(root,StringComparison.OrdinalIgnoreCase)) throw Bad("Путь вне области.");
        return result;
    }
    private static string Relative(string root,string full)=>Path.GetRelativePath(root,full).Replace('\\','/');
    private static bool Exists(string path)
    {
        try {_=File.GetAttributes(path);return true;}
        catch(Exception ex) when(ex is FileNotFoundException or DirectoryNotFoundException){return false;}
    }
    private static void DirectoryOrdinary(string path)
    { _=PackageFileSafety.Evidence(Preparation.SafePath(path),true); }
    private static void ExactName(string path)
    {
        string? parent=Path.GetDirectoryName(path);
        if(parent==null)return;
        // Directory listing distinguishes a requested long name from an existing 8.3 alias.
        string name=Path.GetFileName(path);
        if(!Directory.EnumerateFileSystemEntries(parent).Any(p=>Path.GetFileName(p).Equals(name,StringComparison.OrdinalIgnoreCase)))
            throw Bad("Обнаружен псевдоним или неизвестное имя.");
    }
    private static void VerifyAncestors(string path)
    {
        for(string? p=Path.GetDirectoryName(path);p!=null;p=Path.GetDirectoryName(p))
        { DirectoryOrdinary(p); ExactName(p); }
    }
    private static FileStream OpenVerified(string path,bool outer=false)
    {
        path=Preparation.SafePath(path);
        var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,128*1024,FileOptions.SequentialScan);
        try {
            var evidence=PackageFileSafety.Evidence(stream.SafeFileHandle,false,outer);
            if(PackageFileSafety.Evidence(path,false,outer)!=evidence)throw Bad("Файл изменился.");
            ExactName(path);
            return stream;
        }catch{stream.Dispose();throw;}
    }
    private static void HashCopy(FileStream source,long length,string hash,Stream? output,CancellationToken cancel,bool outer=false)
    {
        if(source.Length!=length)throw Bad("Размер файла не совпадает.");
        var identity=PackageFileSafety.Evidence(source.SafeFileHandle,false,outer);
        using var sha=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer=new byte[128*1024]; long total=0; int count;
        while((count=source.Read(buffer,0,buffer.Length))>0)
        {
            cancel.ThrowIfCancellationRequested(); total+=count;
            if(total>length)throw Bad("Размер файла изменён.");
            sha.AppendData(buffer,0,count); output?.Write(buffer,0,count);
        }
        if(total!=length||!Convert.ToHexString(sha.GetHashAndReset()).Equals(hash,StringComparison.OrdinalIgnoreCase)||
            PackageFileSafety.Evidence(source.SafeFileHandle,false,outer)!=identity)throw Bad("SHA-256 или метаданные не совпадают.");
    }
    [DllImport("kernel32.dll",EntryPoint="GetFinalPathNameByHandleW",CharSet=CharSet.Unicode,SetLastError=true)]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle file,StringBuilder path,uint capacity,uint flags);
    private static bool Overlap(string a,string b)=>Under(a,b)||Under(b,a);
    // Compare canonical volume-GUID paths, including missing descendants. This also rejects
    // overlapping locations addressed through different drive letters (e.g. a SUBST drive).
    private static string CanonicalDirectory(string path)
    {
        path=Preparation.SafePath(path);
        var suffix=new Stack<string>();string? nearest=path;
        while(nearest!=null&&!Exists(nearest))
        { suffix.Push(Path.GetFileName(nearest));nearest=Path.GetDirectoryName(nearest); }
        if(nearest==null)throw Bad("Нет доступной родительской папки.");
        VerifyAncestors(nearest);DirectoryOrdinary(nearest);ExactName(nearest);
        using var handle=PackageFileSafety.OpenMetadata(nearest,true,pin:true);
        var identity=PackageFileSafety.Evidence(handle,true);
        var buffer=new StringBuilder(32768);
        uint size=GetFinalPathNameByHandle(handle,buffer,(uint)buffer.Capacity,1); // VOLUME_NAME_GUID | FILE_NAME_NORMALIZED
        if(size==0||size>=buffer.Capacity||PackageFileSafety.Evidence(nearest,true)!=identity)
            throw Bad("Канонический путь не подтверждён.");
        string canonical=buffer.ToString();
        if(!canonical.StartsWith(@"\\?\Volume{",StringComparison.OrdinalIgnoreCase))throw Bad("Требуется локальный том.");
        foreach(var part in suffix)canonical=canonical.TrimEnd('\\')+"\\"+part;
        return canonical.TrimEnd('\\');
    }
    private static void RequireNtfs(string path)
    {
        var drive=new DriveInfo(Path.GetPathRoot(Preparation.SafePath(path))!);
        if(drive.DriveType!=DriveType.Fixed||!drive.IsReady||!drive.DriveFormat.Equals("NTFS",StringComparison.OrdinalIgnoreCase))
            throw Bad("Для транзакции необходим локальный фиксированный том NTFS.");
    }
    private void ValidateLayout(string? stage=null)
    {
        RequireNtfs(prep.Game);RequireNtfs(prep.PackageStore);
        string game=CanonicalDirectory(prep.Game),docs=CanonicalDirectory(prep.Documents),store=CanonicalDirectory(prep.PackageStore);
        if(Overlap(game,docs)||Overlap(game,store)||Overlap(docs,store))
            throw Bad("Папки игры, документов и журнала не должны пересекаться.");
        var gameParent=Path.GetDirectoryName(prep.Game)??throw Bad("Игра не может находиться в корне тома.");
        RequireNtfs(gameParent);_=CanonicalDirectory(gameParent);
        if(PackageFileSafety.Evidence(gameParent,true).Volume!=PackageFileSafety.Evidence(prep.Game,true).Volume)
            throw Bad("Staging должен находиться на томе игры.");
        if(stage!=null)
        {
            RequireNtfs(stage);
            string staging=CanonicalDirectory(stage);
            if(Overlap(staging,game)||Overlap(staging,docs)||Overlap(staging,store))
                throw Bad("Путь staging пересекается с игрой, документами или журналом.");
        }
    }
    private void Ready(){if(!OperatingSystem.IsWindows()||prep.IsGameRunning)throw Bad("Закройте игру, лаунчер, конфигуратор и DAUpdater; требуется Windows.");}
    private static Dictionary<string,bool> Inventory(IEnumerable<BaseRuEntry> files)
    {
        var result=new Dictionary<string,bool>(StringComparer.OrdinalIgnoreCase);
        foreach(var f in files)
        {
            if(!result.TryAdd(f.Path,false))throw Bad("Дубликат профиля.");
            string? parent=Parent(f.Path);
            while(parent!=null){if(result.TryGetValue(parent,out bool dir)&&!dir)throw Bad("Конфликт профиля.");result[parent]=true;parent=Parent(parent);}
        }
        return result;
    }
    private static string? Parent(string rel)=>rel.LastIndexOf('/') is int n && n>=0 ? rel[..n] : null;
    private static Dictionary<string,bool> ListTree(string folder)
    {
        var result=new Dictionary<string,bool>(StringComparer.OrdinalIgnoreCase);
        DirectoryOrdinary(folder);
        var queue=new Queue<string>(); queue.Enqueue(folder);
        while(queue.Count>0)
        {
            foreach(var path in Directory.EnumerateFileSystemEntries(queue.Dequeue()))
            {
                if(result.Count>=4000)throw Bad("Слишком много объектов.");
                string rel=Relative(folder,path); _=PathFor(folder,rel);
                bool dir=(File.GetAttributes(path)&FileAttributes.Directory)!=0;
                _=PackageFileSafety.Evidence(path,dir);
                if(!result.TryAdd(rel,dir))throw Bad("Дублирование пути.");
                if(dir)queue.Enqueue(path);
            }
        }
        return result;
    }
    private FileStream? ValidateSource(string? archive,string extracted,BaseRuSelection selection,CancellationToken cancel)
    {
        extracted=Preparation.SafePath(extracted);
        string source=CanonicalDirectory(extracted);
        var roots=new[]{prep.Game,prep.Documents,prep.PackageStore}.Select(CanonicalDirectory).ToArray();
        if(roots.Any(root=>Overlap(source,root)))
            throw Bad("Выберите независимую папку пакета вне игры, документов и журнала.");
        VerifyAncestors(extracted); ExactName(extracted);
        FileStream? archiveHandle=null;
        try {
            if(archive!=null)
            {
                archive=Preparation.SafePath(archive);
                string canonicalArchive=CanonicalDirectory(Path.GetDirectoryName(archive)!)+"\\"+Path.GetFileName(archive);
                if(Under(canonicalArchive,source)||roots.Any(root=>Under(canonicalArchive,root)))
                    throw Bad("Выберите исходный архив вне игры, документов и папки пакета.");
                VerifyAncestors(archive);
                archiveHandle=OpenVerified(archive,outer:true);
                HashCopy(archiveHandle,profile.ArchiveBytes,profile.ArchiveSha256,null,cancel,outer:true);
            }
            var found=ListTree(extracted);
            // Legacy archive mode still requires every entry. Prepared mode requires every selected
            // file and permits only exact known optional files; empty or unrelated trees are rejected.
            var files=archive!=null?profile.Files:profile.Files.Where(f=>selection.Includes(f.Category)||found.ContainsKey(f.Path)).ToArray();
            var expected=Inventory(files);
            if(expected.Count!=found.Count||expected.Any(e=>!found.TryGetValue(e.Key,out bool d)||d!=e.Value))
                throw Bad("Состав папки пакета не соответствует выбранным компонентам.");
            foreach(var f in files)
            { using var file=OpenVerified(PathFor(extracted,f.Path));HashCopy(file,f.Bytes,f.Sha256,null,cancel); }
            return archiveHandle;
        } catch {archiveHandle?.Dispose();throw;}
    }
    private static string Anchor(string rel)
    {
        foreach(var a in new[]{"addins/dao_prc_ep_1","modules/single player","packages/core","packages/core_ep1"})
            if(rel.StartsWith(a+"/",StringComparison.OrdinalIgnoreCase))return a;
        throw Bad("Путь не входит в разрешённую область игры.");
    }
    private Plan MakePlan(BaseRuSelection selection,CancellationToken cancel,bool checkSpace=true)
    {
        Ready();
        var groups=new Dictionary<string,(bool Dir,List<BaseRuEntry> Files)>(StringComparer.OrdinalIgnoreCase);
        int identical=0;long bytes=0;var matched=new List<ParentEvidence>();
        var selected=profile.Files.Where(f=>selection.Includes(f.Category)).ToArray();
        if(selected.Length==0)throw Bad("Выберите компонент.");
        foreach(var f in selected)
        {
            cancel.ThrowIfCancellationRequested();
            string anchor=Anchor(f.Path), target=PathFor(prep.Game,f.Path);
            string anchorPath=PathFor(prep.Game,anchor);
            DirectoryOrdinary(anchorPath);VerifyAncestors(anchorPath);
            string root=anchor;
            string[] tail=f.Path[(anchor.Length+1)..].Split('/');
            string? missing=null;bool directory=false;
            for(int i=0;i<tail.Length;i++)
            {
                root+="/"+tail[i];string path=PathFor(prep.Game,root);
                if(!Exists(path)){missing=root;directory=i<tail.Length-1;break;}
                ExactName(path);
                if(i<tail.Length-1)DirectoryOrdinary(path);
            }
            if(missing==null)
            {using var file=OpenVerified(target);HashCopy(file,f.Bytes,f.Sha256,null,cancel);matched.Add(new(target,PackageFileSafety.Evidence(file.SafeFileHandle,false)));identical++;continue;}
            if(!groups.TryGetValue(missing,out var group))groups[missing]=group=(directory,new());
            group.Files.Add(f);bytes=checked(bytes+f.Bytes);
        }
        var ops=groups.OrderBy(g=>g.Key,StringComparer.Ordinal).Select((g,i)=>new Op(i,g.Key,g.Value.Dir,g.Value.Files.ToArray())).ToArray();
        if(checkSpace && ops.Length>0 && (freeSpace?.Invoke()??new DriveInfo(Path.GetPathRoot(prep.Game)!).AvailableFreeSpace) < bytes+64*1024*1024)
            throw Bad("Недостаточно свободного места для staging.");
        return new(ops,identical,bytes,matched.OrderBy(x=>x.Path,StringComparer.Ordinal).ToArray());
    }
    // The local preview binds the exact profile, selected categories, target roots, new operations and
    // observed target/parent file identities. No fingerprint authorizes a different or stale plan.
    private string Fingerprint(Plan p,BaseRuSelection selection,string? archive,string extracted)
    {
        var scope=new {
            prep.Game, prep.Documents, profile.ArchiveSha256,Archive=archive,Source=CanonicalDirectory(extracted),Selection=selection,p.Identical,p.Bytes,p.Matched,
            Parents=ParentPaths(p.Ops).Select(path=>new ParentEvidence(path,PackageFileSafety.Evidence(path,true))).ToArray(),
            Ops=p.Ops.Select(o=>new {o.Rel,o.Directory,Files=o.Files.Select(f=>new {f.Path,f.Bytes,f.Sha256}).ToArray()}).ToArray()
        };
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(scope)));
    }
    private void CheckApproval(Plan p,BaseRuSelection selection,BaseRuPreview? approved,string? archive,string extracted)
    {
        if(approved==null||approved.Selection!=selection||
            approved.State!=(p.Ops.Length==0?PackageResult.NoChanges:PackageResult.Prepared)||
            approved.NewFiles!=p.Ops.Sum(o=>o.Files.Length)||approved.IdenticalFiles!=p.Identical||
            approved.NewBytes!=p.Bytes||approved.Operations!=p.Ops.Length||
            approved.Fingerprint!=Fingerprint(p,selection,archive,extracted))
            throw Bad("Предварительный план изменился. Постройте и подтвердите новый план.");
    }
    internal BaseRuPreview Preview(string archive,string extracted,BaseRuSelection selection,CancellationToken cancellationToken=default)
        => PreviewCore(archive ?? "",extracted,selection,cancellationToken);
    internal BaseRuPreview PreviewPrepared(string extracted,BaseRuSelection selection,CancellationToken cancellationToken=default)
        => PreviewCore(null,extracted,selection,cancellationToken);
    private BaseRuPreview PreviewCore(string? archive,string extracted,BaseRuSelection selection,CancellationToken cancellationToken)
    {
        try{Ready();ValidateLayout();using var archiveHandle=ValidateSource(archive,extracted,selection,cancellationToken);var p=MakePlan(selection,cancellationToken);
            return new(p.Ops.Length==0?PackageResult.NoChanges:PackageResult.Prepared,"Проверка точного профиля завершена.",p.Ops.Sum(o=>o.Files.Length),p.Identical,p.Bytes,p.Ops.Length,selection,Fingerprint(p,selection,archive,extracted));}
        catch(Exception ex) when(Expected(ex)){return new(PackageResult.Blocked,ex.Message,0,0,0,0,selection);}
    }
    private static void NewDir(string path)
    {
        path=Preparation.SafePath(path);
        if(!CreateDirectory(path,IntPtr.Zero))throw Bad("Не удалось создать новый каталог staging.");
        DirectoryOrdinary(path);
    }
    [DllImport("kernel32.dll",EntryPoint="CreateDirectoryW",CharSet=CharSet.Unicode,SetLastError=true)]
    [return:MarshalAs(UnmanagedType.Bool)]private static extern bool CreateDirectory(string p,IntPtr security);
    private static void Durable(string path,byte[] bytes)
    {
        using var f=new FileStream(Preparation.SafePath(path),FileMode.CreateNew,FileAccess.Write,FileShare.None);
        PackageFileSafety.CheckOrdinaryFile(f.SafeFileHandle);f.Write(bytes);f.Flush(true);
    }
    private byte[] Key(bool create)
    {
        string path=Path.Combine(History,"key");
        if(create&&!Exists(path))Durable(path,RandomNumberGenerator.GetBytes(32));
        using var f=OpenVerified(path);if(f.Length!=32)throw Bad("Неверный ключ журнала.");var bytes=new byte[32];f.ReadExactly(bytes);return bytes;
    }
    private FileStream Lock(bool create)
    {
        ValidateLayout();
        if(create&&!Exists(History))Directory.CreateDirectory(Preparation.SafePath(History));
        DirectoryOrdinary(History);VerifyAncestors(History);
        var f=new FileStream(Preparation.SafePath(Path.Combine(History,"lock")),create?FileMode.OpenOrCreate:FileMode.Open,FileAccess.ReadWrite,FileShare.None);
        try{_=PackageFileSafety.Evidence(f.SafeFileHandle,false);return f;}catch{f.Dispose();throw;}
    }
    private static byte[] Seal<T>(T value,byte[] key)
    { var data=JsonSerializer.SerializeToUtf8Bytes(value);var box=JsonSerializer.SerializeToUtf8Bytes(new Box(Convert.ToBase64String(data),Convert.ToHexString(HMACSHA256.HashData(key,data))));
      if(box.Length>MaxJournal)throw Bad("Журнал слишком велик.");return box; }
    private static T Unseal<T>(string path,byte[] key)
    {
        using var f=OpenVerified(path);if(f.Length<=0||f.Length>MaxJournal)throw Bad("Размер журнала неверен.");
        byte[] bytes=new byte[f.Length];f.ReadExactly(bytes);var box=JsonSerializer.Deserialize<Box>(bytes)??throw Bad("Неверный журнал.");
        var payload=Convert.FromBase64String(box.Payload);var mac=Convert.FromHexString(box.Mac);
        if(!CryptographicOperations.FixedTimeEquals(mac,HMACSHA256.HashData(key,payload)))throw Bad("Журнал изменён.");
        return JsonSerializer.Deserialize<T>(payload)??throw Bad("Неверный журнал.");
    }
    private static void CheckId(string id){if(!Guid.TryParseExact(id,"N",out _))throw Bad("Неверный номер операции.");}
    internal string[] ListTransactions()
    {
        ValidateLayout();if(!Exists(History))return [];
        DirectoryOrdinary(History);
        return Directory.EnumerateFiles(History,"*.json").Select(Path.GetFileNameWithoutExtension).Where(x=>Guid.TryParseExact(x,"N",out _)).Select(x=>x!).Order().ToArray();
    }
    private Intent Load(string id,byte[] key)
    {
        CheckId(id);var plan=Unseal<Intent>(Journal(id),key);
        if(plan.Id!=id||plan.Game!=prep.Game||plan.ArchiveSha!=profile.ArchiveSha256||plan.Ops.Length is 0 or >3290)throw Bad("Журнал не соответствует игре.");
        var known=profile.Files.ToDictionary(f=>f.Path,StringComparer.OrdinalIgnoreCase);
        var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for(int i=0;i<plan.Ops.Length;i++)
        {
            var o=plan.Ops[i];_=PathFor(prep.Game,o.Rel);
            if(o.Number!=i||o.Evidence==null||o.Files.Length==0||(!o.Directory&&o.Files.Length!=1))throw Bad("Неверная операция.");
            foreach(var f in o.Files)
            {
                _=Anchor(f.Path); if(!known.TryGetValue(f.Path,out var k)||k!=f||!plan.Selection.Includes(f.Category)||!seen.Add(f.Path)
                    ||(o.Directory?!f.Path.StartsWith(o.Rel+"/",StringComparison.OrdinalIgnoreCase):f.Path!=o.Rel))throw Bad("Неверный путь операции.");
                if(o.Directory&&Anchor(f.Path).Length>=o.Rel.Length)throw Bad("Нельзя перемещать опорную папку.");
            }
        }
        if(plan.Ops.Select(o=>o.Rel).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=plan.Ops.Length)throw Bad("Повтор операций.");
        return plan;
    }
    private static Item[] Capture(string root,Op o)
    {
        if(!o.Directory)
        {using var file=OpenVerified(root);HashCopy(file,o.Files[0].Bytes,o.Files[0].Sha256,null,default);return [new("",false,PackageFileSafety.Evidence(file.SafeFileHandle,false))];}
        var entries=o.Files.Select(f=>f with {Path=f.Path[(o.Rel.Length+1)..]}).ToArray();
        var expected=Inventory(entries);var got=ListTree(root);
        if(expected.Count!=got.Count||expected.Any(e=>!got.TryGetValue(e.Key,out bool dir)||dir!=e.Value))throw Bad("Дерево изменено.");
        var evidence=new List<Item>{new("",true,PackageFileSafety.Evidence(root,true))};
        foreach(var item in got.OrderBy(x=>x.Key,StringComparer.Ordinal))
        {
            var path=PathFor(root,item.Key);
            if(item.Value)evidence.Add(new(item.Key,true,PackageFileSafety.Evidence(path,true)));
            else
            {var f=entries.Single(e=>e.Path.Equals(item.Key,StringComparison.OrdinalIgnoreCase));using var file=OpenVerified(path);
                HashCopy(file,f.Bytes,f.Sha256,null,default);evidence.Add(new(item.Key,false,PackageFileSafety.Evidence(file.SafeFileHandle,false)));}
        }
        return evidence.ToArray();
    }
    private static bool Exact(string path,Op o)=>Exists(path)&&Capture(path,o).SequenceEqual(o.Evidence!);
    private string[] ParentPaths(IEnumerable<Op> operations)
    {
        var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var op in operations)
            for(string? p=Path.GetDirectoryName(PathFor(prep.Game,op.Rel));p!=null;p=Path.GetDirectoryName(p))
                paths.Add(p);
        return paths.OrderBy(x=>x,StringComparer.Ordinal).ToArray();
    }
    private void VerifyParents(Intent plan)
    {
        if(!ParentPaths(plan.Ops).SequenceEqual(plan.Parents.Select(p=>p.Path)))throw Bad("Некорректная запись родителей.");
        foreach(var parent in plan.Parents)
            if(PackageFileSafety.Evidence(parent.Path,true)!=parent.Identity)throw Bad("Родительский каталог изменился.");
        if(PackageFileSafety.Evidence(StageRoot(plan.Id),true)!=plan.StageIdentity)throw Bad("Каталог staging изменился.");
    }
    private Location Locate(Intent plan,Op o)
    {
        string s=Stage(plan.Id,o.Number),q=Quarantine(plan.Id,o.Number),t=PathFor(prep.Game,o.Rel);
        bool es=Exists(s),eq=Exists(q),et=Exists(t);
        if((es?1:0)+(eq?1:0)+(et?1:0)!=1)throw Bad("Неоднозначное состояние операции.");
        return es&&Exact(s,o)?Location.Pending:eq&&Exact(q,o)?Location.RolledBack:et&&Exact(t,o)?Location.Committed:throw Bad("Объект изменён.");
    }
    private static void CopyFile(string from,string destination,BaseRuEntry f,CancellationToken cancel)
    {
        using var src=OpenVerified(from);
        using var dst=new FileStream(Preparation.SafePath(destination),FileMode.CreateNew,FileAccess.Write,FileShare.None);
        PackageFileSafety.CheckOrdinaryFile(dst.SafeFileHandle);HashCopy(src,f.Bytes,f.Sha256,dst,cancel);dst.Flush(true);
    }
    internal BaseRuOutcome Apply(string archive,string extracted,BaseRuSelection selection,CancellationToken cancellationToken=default, BaseRuPreview? approved=null)
        => ApplyCore(archive ?? "",extracted,selection,cancellationToken,approved);
    internal BaseRuOutcome ApplyPrepared(string extracted,BaseRuSelection selection,CancellationToken cancellationToken=default, BaseRuPreview? approved=null)
        => ApplyCore(null,extracted,selection,cancellationToken,approved);
    private BaseRuOutcome ApplyCore(string? archive,string extracted,BaseRuSelection selection,CancellationToken cancellationToken,BaseRuPreview? approved)
    {
        lock(Gate)
        {
            string? id=null;bool durable=false;bool stagingAttempted=false;
            try
            {
                Ready();ValidateLayout();using var archiveHandle=ValidateSource(archive,extracted,selection,cancellationToken);var preview=MakePlan(selection,cancellationToken);
                CheckApproval(preview,selection,approved,archive,extracted);
                if(preview.Ops.Length==0)return new(PackageResult.NoChanges,null,"Все выбранные файлы уже совпадают.");
                id=Guid.NewGuid().ToString("N");var stageRoot=StageRoot(id);ValidateLayout(stageRoot);
                using var guard=Lock(true);var p=MakePlan(selection,cancellationToken);CheckApproval(p,selection,approved,archive,extracted);
                if(p.Ops.Length==0)return new(PackageResult.NoChanges,null,"Изменений нет.");
                var parents=ParentPaths(p.Ops).Select(path=>new ParentEvidence(path,PackageFileSafety.Evidence(path,true))).ToArray();
                byte[] key=Key(true);ValidateLayout(stageRoot);
                VerifyAncestors(stageRoot);stagingAttempted=true;NewDir(stageRoot);
                if(PackageFileSafety.Evidence(stageRoot,true).Volume!=PackageFileSafety.Evidence(prep.Game,true).Volume)throw Bad("Staging на другом томе.");
                var sealedOps=new List<Op>();
                foreach(var op in p.Ops)
                {
                    cancellationToken.ThrowIfCancellationRequested();string path=Stage(id,op.Number);
                    if(op.Directory)NewDir(path);
                    foreach(var f in op.Files)
                    {
                        string dst=op.Directory?PathFor(path,f.Path[(op.Rel.Length+1)..]):path;
                        if(op.Directory)Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                        CopyFile(PathFor(extracted,f.Path),dst,f,cancellationToken);
                    }
                    sealedOps.Add(op with {Evidence=Capture(path,op)});
                }
                var intent=new Intent(id,prep.Game,profile.ArchiveSha256,selection,sealedOps.ToArray(),
                    parents,
                    PackageFileSafety.Evidence(stageRoot,true));
                VerifyParents(intent);
                var latest=MakePlan(selection,cancellationToken,checkSpace:false);
                CheckApproval(latest,selection,approved,archive,extracted);
                cancellationToken.ThrowIfCancellationRequested();Durable(Journal(id),Seal(intent,key));durable=true;
                return Move(intent,key,false);
            }
            catch(Exception ex) when(Expected(ex)){return new(durable?PackageResult.NeedsRecovery:PackageResult.Blocked,durable?id:null,ex.Message+(id!=null&&stagingAttempted&&!durable?" Возможен остаток изолированного staging; игра не изменена: "+StageRoot(id)+".":""));}
        }
    }
    private bool RollbackMarked(Intent p,byte[] key)
    {
        string path=Marker(p.Id);return Exists(path)?Unseal<string>(path,key)==p.Id?true:throw Bad("Маркер отката изменён."):false;
    }
    private BaseRuOutcome Summary(Intent p,Location[] states,bool rollback)
    {
        int pending=states.Count(s=>s==Location.Pending),committed=states.Count(s=>s==Location.Committed),rolled=states.Count(s=>s==Location.RolledBack);
        var status=rollback&&committed==0?PackageResult.RolledBack:committed==p.Ops.Length&&!rollback?PackageResult.Committed:PackageResult.NeedsRecovery;
        return new(status,p.Id,"Состояние проверено.",pending,committed,rolled);
    }
    private BaseRuOutcome Move(Intent p,byte[] key,bool rollback)
    {
        Ready();ValidateLayout(StageRoot(p.Id));DirectoryOrdinary(StageRoot(p.Id));VerifyAncestors(StageRoot(p.Id));VerifyParents(p);
        if(!rollback&&RollbackMarked(p,key))throw Bad("Уже начат откат.");
        Location[] states=p.Ops.Select(o=>Locate(p,o)).ToArray();
        if(rollback&&!RollbackMarked(p,key))Durable(Marker(p.Id),Seal(p.Id,key));
        foreach(var o in rollback?p.Ops.Reverse():p.Ops)
        {
            Ready();VerifyParents(p);Location loc=Locate(p,o);
            if(rollback?loc!=Location.Committed:loc!=Location.Pending)continue;
            string target=PathFor(prep.Game,o.Rel),source=rollback?target:Stage(p.Id,o.Number),dest=rollback?Quarantine(p.Id,o.Number):target;
            using var pins=new PackageFileSafety.ParentPins(Path.GetDirectoryName(source)!,Path.GetDirectoryName(dest)!);
            if(Exists(dest)||!Exact(source,o))throw Bad("Предварительное состояние изменилось.");
            // Immutable authenticated intent must still be identical before each move.
            var reread=Load(p.Id,key);if(!JsonSerializer.SerializeToUtf8Bytes(p).AsSpan().SequenceEqual(JsonSerializer.SerializeToUtf8Bytes(reread)))throw Bad("Журнал изменился.");
            pins.Verify();
            if(o.Directory)PackageFileSafety.MoveDirectory(source,dest,o.Evidence![0].Identity);
            else MoveFile(source,dest,o.Evidence![0].Identity,o.Files[0]);
            pins.Verify();VerifyParents(p);if(!Exact(dest,o)||Exists(source))throw Bad("Результат перемещения не подтверждён.");
            afterMove?.Invoke(o.Number);
        }
        return Summary(p,p.Ops.Select(o=>Locate(p,o)).ToArray(),rollback);
    }
    internal BaseRuOutcome Inspect(string id)=>Continue(id,null);
    internal BaseRuOutcome Resume(string id)=>Continue(id,false);
    internal BaseRuOutcome Rollback(string id)=>Continue(id,true);
    private BaseRuOutcome Continue(string id,bool? rollback)
    {
        lock(Gate)
        {try{CheckId(id);ValidateLayout(StageRoot(id));using var guard=Lock(false);var key=Key(false);var p=Load(id,key);VerifyParents(p);
            return rollback.HasValue?Move(p,key,rollback.Value):Summary(p,p.Ops.Select(o=>Locate(p,o)).ToArray(),RollbackMarked(p,key));}
         catch(Exception ex) when(Expected(ex)){return new(PackageResult.NeedsRecovery,id,ex.Message);} }
    }
    [DllImport("kernel32.dll",EntryPoint="CreateFileW",CharSet=CharSet.Unicode,SetLastError=true)]
    private static extern SafeFileHandle CreateFile(string name,uint access,uint share,IntPtr security,uint creation,uint flags,IntPtr template);
    [DllImport("kernel32.dll",SetLastError=true)][return:MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file,int infoClass,IntPtr info,uint size);
    private static void MoveFile(string source,string destination,PackageFileSafety.Identity expected,BaseRuEntry entry)
    {
        using var handle=CreateFile(source,0x80030080,1,IntPtr.Zero,3,0x00200000,IntPtr.Zero);
        if(handle.IsInvalid||PackageFileSafety.Evidence(handle,false)!=expected||PackageFileSafety.Evidence(source,false)!=expected)throw Bad("Файл изменён перед переносом.");
        using var retained=new FileStream(handle,FileAccess.Read,128*1024,false);HashCopy(retained,entry.Bytes,entry.Sha256,null,default);
        var name=Encoding.Unicode.GetBytes(destination);int root=IntPtr.Size==8?8:4;int length=root+IntPtr.Size;int offset=length+4;int size=offset+name.Length+2;
        var buf=Marshal.AllocHGlobal(size);
        try{Marshal.Copy(new byte[size],0,buf,size);Marshal.WriteInt32(buf,length,name.Length);Marshal.Copy(name,0,IntPtr.Add(buf,offset),name.Length);
            if(!SetFileInformationByHandle(handle,3,buf,(uint)size))throw Bad("Отказ безопасного перемещения файла: "+Marshal.GetLastWin32Error());
            if(PackageFileSafety.Evidence(handle,false)!=expected||PackageFileSafety.Evidence(destination,false)!=expected)throw Bad("Файл изменён после переноса.");}
        finally{Marshal.FreeHGlobal(buf);}
    }
}
