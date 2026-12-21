using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace SuperAssist;

// One-way compatibility for explicitly requested upgrades. Nothing here is
// enumerated by the build or uploaded. Existing destination files always win.
internal static class LocalUpgrade
{
    static readonly UTF8Encoding Utf8=new(false,true);
    const string IndexHash="C766B7B36D34E1746AE29670ECD2A07CC676C06180D9357634BECE8E4BA0D7F4";
    const string ContextHash="1C382F761127C729BD7182D8ADD66BA8DF5CD15C738A1F9C4E6315066D8A58E6";
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]static extern nint LoadLibraryEx(string file,nint reserved,uint flags);
    [DllImport("kernel32.dll")]static extern void FreeLibrary(nint h);
    [DllImport("kernel32.dll",EntryPoint="FindResourceW")]static extern nint FindResource(nint module,nint name,nint type);
    [DllImport("kernel32.dll")]static extern uint SizeofResource(nint module,nint res);
    [DllImport("kernel32.dll")]static extern nint LoadResource(nint module,nint res);
    [DllImport("kernel32.dll")]static extern nint LockResource(nint data);
    static void Plain(string path)
    {
        for(string? name=Path.GetFullPath(path);name!=null;name=Path.GetDirectoryName(name)){
            if(File.GetAttributes(name).HasFlag(FileAttributes.ReparsePoint))throw new IOException();
        }
    }
    static void Write(string path,byte[] data)
    {
        string tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            using(var f=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                f.Write(data);f.Flush(true);
            }
            File.Move(tmp,path,false);
        }finally{File.Delete(tmp);}
    }
    static string Hash(byte[] bytes)=>Convert.ToHexString(SHA256.HashData(bytes));
    internal static void MigrateIndex(string dest)
    {
        Plain(dest);
        var old=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"CyIME","ime");
        var legacy=Path.Combine(old,"engines","v20261221-11");
        var source=Path.Combine(legacy,"CyIME.Smart.1127.bin");
        if(!File.Exists(source))source=Path.Combine(old,"CyIME.Smart.1127.bin");
        var server=Path.Combine(legacy,"core_private_server.exe");
        Plain(source);Plain(server);
        if(new FileInfo(source).Length!=26167990)throw new InvalidDataException();
        var index=File.ReadAllBytes(source);
        if(Hash(index)!=IndexHash)throw new InvalidDataException();
        var context=new byte[6483800];
        // Data-only and image resource mapping. Never execute code from the previous install.
        var module=LoadLibraryEx(server,0,0x22);
        if(module==0)throw new InvalidDataException();
        try{
            var res=FindResource(module,903,10);
            if(res==0||SizeofResource(module,res)!=context.Length)throw new InvalidDataException();
            var ptr=LockResource(LoadResource(module,res));
            if(ptr==0)throw new InvalidDataException();
            Marshal.Copy(ptr,context,0,context.Length);
        }finally{FreeLibrary(module);}
        if(Hash(context)!=ContextHash)throw new InvalidDataException();
        foreach(var (file,size,hash) in new[]{
            ("english.txt",75153,"D6B3E04F1AC30BE6525D41474166C0BFF28486ECD8C48DCB0AB9C7C9CC05ED86"),
            (@"dicts\cangjie.tsv",1720035,"2125D6F1AE8B0A065258A1AD18CD818411725DAD8F23C333BBB680B212C8B23D"),
            (@"dicts\quick.tsv",290166,"1C4B5915FED27C6AC179FF723115A0A6C26FB560440D81BFFF26E89F8EDE5987"),
            (@"dicts\wubi86.tsv",1262023,"D933C52FB5445D8FDF4C375C9062E47BF034382B7F920B868673DC742EFE80A1"),
            (@"dicts\wubi98.tsv",2218723,"FEA8CF8297EB39AD6D51A2AF1F55C7869B5C1BEFFD9CFC7704053C7B14E80888")}){
            var path=Path.Combine(old,file);var target=Path.Combine(dest,file);
            if(!File.Exists(path)||File.Exists(target))continue;
            Plain(path);
            if(new FileInfo(path).Length!=size)continue;
            var bytes=File.ReadAllBytes(path);
            if(Hash(bytes)!=hash)continue;
            Plain(Directory.CreateDirectory(Path.GetDirectoryName(target)!).FullName);
            Write(target,bytes);
        }
        foreach(var (name,data) in new[]{("SuperAssist.Local.Context.1127.bin",context),("SuperAssist.Local.1127.bin",index)}){
            var path=Path.Combine(dest,name);
            if(!File.Exists(path))Write(path,data);
            Plain(path);
            if(new FileInfo(path).Length!=data.Length || Hash(File.ReadAllBytes(path))!=Hash(data))throw new IOException();
        }
    }
    public static int LocalIndex()
    {
        try{
            var home=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"SuperAssist");
            if(!string.Equals(Environment.ProcessPath,Path.Combine(home,"settings","SuperAssist.Settings.exe"),StringComparison.OrdinalIgnoreCase))return 12;
            MigrateIndex(Path.Combine(home,"ime"));return 0;
        }catch{return 13;}
    }
    static byte[] ConvertFile(string name,byte[] data,bool habits)
    {
        var content=Utf8.GetString(data);
        if(content.Contains('\0'))throw new InvalidDataException();
        if(habits){
            if(!content.StartsWith("CYIME-HABIT-1\n",StringComparison.Ordinal))throw new InvalidDataException();
            var converted=Utf8.GetBytes(("SUPERASSIST-HABIT-1\n"+content["CYIME-HABIT-1\n".Length..])
                .Replace("\ncyime_pinyin_5\t","\nsuperassist_pinyin_5\t",StringComparison.Ordinal));
            if(converted.Length>65536)throw new InvalidDataException();
            return converted;
        }
        if(name is "settings.ini" or "input-features.ini"){
            var filter=new Regex(@"^(?:schema|input_scheme|theme|accent|candidate_layout|candidate_comments|candidate_comment_content|comment_position|font_size|max_width|candidate_follow|punctuation_paging|minus_paging|bracket_paging|shift_toggle|default_chinese|smart_pinyin|datetime_candidates|prediction|continuous|learning|numeric|english|personal_weight)=[\w-]{1,40}$");
            return Utf8.GetBytes(string.Join("\n",content.TrimStart('\uFEFF').Split('\n').Select(s=>s.Trim()).Where(s=>filter.IsMatch(s)))+"\n");
        }
        return data;
    }
    static int Migrate(string root,bool verify=false)
    {
        int made=0;
        foreach(bool habits in new[]{false,true}){
            string tail=habits?@"-Native\confirmed-habits":"-Windows";
            string src=Path.Combine(root,"CyIME"+tail);
            if(!Directory.Exists(src))continue;
            Plain(src);
            string home=Path.Combine(root,"SuperAssist"+tail);
            Directory.CreateDirectory(home);Plain(home);
            var allowed=habits ? new[]{"habits.tsv","phrase-local-v1.tsv"}.Concat(Enumerable.Range(0,26).Select(n=>$"phrase-extra-v1-{(char)('a'+n)}.tsv"))
                : new[]{"confirmed-phrases.tsv","correction-history.tsv","personal-history.tsv","input-features.ini","settings.ini",
                    "spelling.pending.txt","phrases.tsv","user-dict.tsv","pins.tsv"};
            foreach(var name in allowed){
                var file=Path.Combine(src,name);var to=Path.Combine(home,name);
                if(!File.Exists(file) || (!verify && File.Exists(to))) continue;
                Plain(file);
                if(new FileInfo(file).Length>(habits?65536:16*1024*1024))throw new InvalidDataException();
                var data=ConvertFile(name,File.ReadAllBytes(file),habits);
                if(!verify)Write(to,data);
                Plain(to);
                if(!File.ReadAllBytes(to).AsSpan().SequenceEqual(data))throw new IOException();
                made++;
            }
        }
        return made;
    }
    public static int UserData(bool verify=false)
    {
        try{Migrate(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),verify);return 0;}
        catch{return 14;}
    }
    public static bool Test()
    {
        var root=Directory.CreateTempSubdirectory("SA-Migration-");
        try{
            var native=root.CreateSubdirectory(@"CyIME-Native\confirmed-habits").FullName;
            var user=root.CreateSubdirectory("CyIME-Windows").FullName;
            File.WriteAllText(Path.Combine(native,"habits.tsv"),"CYIME-HABIT-1\ncyime_pinyin_5\tt\t他\t1\t0\t0\n");
            File.WriteAllText(Path.Combine(native,"cloud.tsv"),"unused");
            File.WriteAllText(Path.Combine(user,"input-features.ini"),"learning=0\nother=secret\n");
            File.WriteAllText(Path.Combine(user,"personal-history.tsv"),"输入\t方法\t1\n");
            return Migrate(root.FullName)==3 && Migrate(root.FullName)==0 && Migrate(root.FullName,true)==3 &&
                !File.Exists(Path.Combine(root.FullName,@"SuperAssist-Native\confirmed-habits\cloud.tsv")) &&
                File.ReadAllText(Path.Combine(root.FullName,@"SuperAssist-Native\confirmed-habits\habits.tsv"))=="SUPERASSIST-HABIT-1\nsuperassist_pinyin_5\tt\t他\t1\t0\t0\n" &&
                File.ReadAllText(Path.Combine(root.FullName,@"SuperAssist-Windows\input-features.ini"))=="learning=0\n";
        }finally{root.Delete(true);}
    }
}
