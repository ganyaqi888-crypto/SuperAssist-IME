using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Linq;
using System.Collections.Generic;

namespace SuperAssist;

// Local migration requires a user-selected folder. Never replace existing
// learning, import external databases, or scan other input methods.
internal static class HistoryImport
{
    static readonly string[] Names={"confirmed-phrases.tsv","correction-history.tsv","personal-history.tsv"};
    static readonly Regex[] Format={
        new(@"^[a-z]{2,96}\t[一-鿿]{2,32}$"),
        new(@"^[a-z]{5,32}\t[一-鿿]{2,32}\t[1-9][0-9]{0,7}$"),
        new(@"^[一-鿿]{0,8}\t[一-鿿]{1,8}\t[1-9][0-9]{0,7}$")
    };
    static readonly Regex Sensitive=new("密码|账号|账户|身份证|银行卡|验证码|动态码|支付码|安全码|口令|密钥|手机号|password|passcode|token|secret|identity|creditcard|captcha|apikey|signin|login|mima|zhanghao|zhanghu|shenfenzheng|yinhangka|yanzhengma|dongtaima|zhifuma|anquanma|kouling|shoujihao");
    internal static int Import(string source,string home)
    {
        var encoding=new UTF8Encoding(false,true);
        if((File.GetAttributes(source)&FileAttributes.ReparsePoint)!=0)throw new IOException();
        Directory.CreateDirectory(home);
        if((File.GetAttributes(home)&FileAttributes.ReparsePoint)!=0)throw new IOException();
        using var guard=new FileStream(Path.Combine(home,"history-writer.lock"),FileMode.OpenOrCreate,
            FileAccess.ReadWrite,FileShare.None,128,FileOptions.DeleteOnClose);
        int imported=0;
        for(int i=0;i<Names.Length;i++)
        {
            var file=new FileInfo(Path.Combine(source,Names[i]));
            string target=Path.Combine(home,Names[i]);
            if(!file.Exists || File.Exists(target) || file.Length>256*1024 ||
               (file.Attributes&FileAttributes.ReparsePoint)!=0)continue;
            var rows=File.ReadLines(file.FullName,encoding)
                .Where(s=>s.Length<=140 && Format[i].IsMatch(s) && !Sensitive.IsMatch(s))
                .Distinct().Take(i==0?512:i==1?1000:2000).ToArray();
            if(rows.Length==0)continue;
            string tmp=target+"."+Guid.NewGuid().ToString("N")+".tmp";
            try
            {
                File.WriteAllLines(tmp,rows,encoding);
                File.Move(tmp,target,false);
                imported+=rows.Length;
            }
            finally{if(File.Exists(tmp))File.Delete(tmp);}
        }
        return imported;
    }
    internal static bool SelfTest()
    {
        var root=Directory.CreateTempSubdirectory("SA-check-");
        var a=root.CreateSubdirectory("source").FullName;
        var b=root.CreateSubdirectory("target").FullName;
        try
        {
            File.WriteAllText(Path.Combine(a,Names[0]),"mingtian\t明天\nmima\t密码\n");
            File.WriteAllText(Path.Combine(a,Names[1]),"shuru\t输入\t12\n");
            File.WriteAllText(Path.Combine(a,Names[2]),"输入\t方法\t1\n");
            File.WriteAllText(Path.Combine(b,Names[2]),"明天\t开会\t5\n");
            return Import(a,b)==2 && Import(a,b)==0 && File.ReadAllText(Path.Combine(b,Names[2]))=="明天\t开会\t5\n"
                && File.ReadAllText(Path.Combine(b,Names[0])).Trim()=="mingtian\t明天";
        }
        finally{root.Delete(true);}
    }
}
