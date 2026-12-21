using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;

namespace SuperAssist;

internal sealed partial class BaiduAccess
{
    internal static string SessionFile=>Path.Combine(DavAccount.Home,"session.dat");
    internal bool Persistent {get;private set;}
    private sealed record Session([property:System.Text.Json.Serialization.JsonPropertyName("Session")]string SessionId,string Proof,string Token,long Expires,string Id,string Name);
    internal static T ReadProtected<T>(string path) where T:class
    {
        if(new FileInfo(path).Length>262144)throw new InvalidDataException();
        var bytes=ProtectedData.Unprotect(File.ReadAllBytes(path),null,DataProtectionScope.CurrentUser);
        try{return JsonSerializer.Deserialize<T>(bytes,LibraryStore.Json)??throw new InvalidDataException();}
        finally{CryptographicOperations.ZeroMemory(bytes);}
    }
    private BaiduAccess(Session s):this((System.Net.Http.HttpClient?)null)
    {
        if(s.SessionId is not {Length:64}||s.Proof is not {Length:64}||s.Id is not {Length:>0 and <=32}
           ||!s.Id.All(char.IsAsciiDigit)||s.Token is not {Length:>0 and <=8192}) throw new InvalidDataException();
        id=s.SessionId;proof=s.Proof;token=s.Token;expires=s.Expires;
        AccountId=s.Id;Name=s.Name;Persistent=true;
    }
    internal static BaiduAccess Restore()=>new(ReadProtected<Session>(SessionFile));
}

public sealed partial class LibraryPanel
{
    private sealed record Preferences(bool LibrarySync,bool ClipboardSync,bool Capture,bool AutoDownload,int RetentionDays,string LibrarySpace);
    private Preferences? imported;
    private static string PreferencesFile=>Path.Combine(DavAccount.Home,"preferences.dat");
    private void RestoreAccount()
    {
        if(!File.Exists(BaiduAccess.SessionFile))return;
        try{
            var account=BaiduAccess.Restore();
            var p=BaiduAccess.ReadProtected<Preferences>(PreferencesFile);
            if(stores.Any(s=>s.Read().Binding!=account.Binding)||stores[0].Cloud!=$"ReplyLibrary-v1/{p.LibrarySpace}/")throw new InvalidDataException();
            provider.SelectedIndex=1;
            automaticCapture.IsChecked=p.Capture;automaticDownload.IsChecked=p.AutoDownload;
            automaticCapture.Visibility=automaticDownload.Visibility=System.Windows.Visibility.Visible;
            imported=p;baidu=account;account.Activate();baiduName.Text=account.Name+" · "+account.AccountId;
            scheduled[0]=p.LibrarySync?account.Binding:null;
            scheduled[1]=p.ClipboardSync?account.Binding:null;
            auto.IsChecked=scheduled[mode]!=null;
            UpdateConnection();
        }catch(Exception){status.Text="旧版同步身份或资料空间不匹配，已暂停联网。";}
    }
    private void SaveSchedules()
    {
        if(imported==null||baidu?.Persistent!=true)return;
        string temp=PreferencesFile+"."+Guid.NewGuid().ToString("N");
        try{
            imported=imported with{Capture=automaticCapture.IsChecked==true,AutoDownload=automaticDownload.IsChecked==true,LibrarySync=scheduled[0]!=null,ClipboardSync=scheduled[1]!=null};
            File.WriteAllBytes(temp,ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(imported),null,DataProtectionScope.CurrentUser));
            File.Move(temp,PreferencesFile,true);
        }catch(Exception){status.Text="自动同步选项未能保存。";}
        finally{if(File.Exists(temp))File.Delete(temp);}
    }
}
