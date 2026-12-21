// Offline x64 installer helper. Installation is the only operation that creates a registration.
#ifndef UNICODE
#define UNICODE
#endif
#define _UNICODE
#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <wincrypt.h>
#include <shlobj.h>
#include <msctf.h>
#include <filesystem>
#include <string>
#include <cstdint>
#include <cstdio>
#include <cwchar>
#include <cstring>
#include <vector>
#include "digests.h"
namespace fs=std::filesystem;
using std::wstring;
static_assert(sizeof(void*)==8);
static constexpr wchar_t service[]=L"{5ACAE2C5-A386-4669-9BF1-1617B35566C7}";
static constexpr wchar_t profile[]=L"{66B72D42-27F4-457C-B3E2-EA75CBB624E9}";
static constexpr wchar_t title[]=L"超级助手输入法";
static const wstring format=wstring(L"0x0804:")+service+profile;
static const wstring cls=wstring(L"SOFTWARE\\Classes\\CLSID\\")+service;
static const wstring srv=cls+L"\\InprocServer32";
static const wstring tip=wstring(L"SOFTWARE\\Microsoft\\CTF\\TIP\\")+service;
constexpr LANGID zh=0x804;
static GUID guid(const wchar_t* v){GUID g{};if(FAILED(CLSIDFromString(v,&g)))throw 10;return g;}
const GUID cid=guid(service),pidLang=guid(profile);
const GUID pClass=guid(L"{33C53A50-F456-4884-B049-85FD643ECFED}"),cClass=guid(L"{A4B544A1-438D-4B41-9325-869523E2D6C7}");
const GUID kbd=guid(L"{34745C63-B2F0-4784-8B67-5E12C8701A31}");
const GUID pIID=guid(L"{1F02B6C5-7842-4EE6-8A0B-9A24183A95CA}"),cIID=guid(L"{C3ACEFB5-F69D-4905-938F-FCADCF4BE830}");
static bool same(const wstring& a,const wstring& b){return CompareStringOrdinal(a.c_str(),-1,b.c_str(),-1,TRUE)==CSTR_EQUAL;}
static fs::path root(){
 wchar_t file[MAX_PATH]{};DWORD n=GetModuleFileNameW(nullptr,file,MAX_PATH);
 if(!n||n>=MAX_PATH)throw 11;
 return fs::path(file).parent_path();
}
static bool trustedLocation(const fs::path& home){
 wchar_t pf[MAX_PATH]{};
 if(FAILED(SHGetFolderPathW(nullptr,CSIDL_PROGRAM_FILES,nullptr,SHGFP_TYPE_CURRENT,pf)))return false;
 if(!same(home.native(),(fs::path(pf)/L"SuperAssist"/L"ime").native()))return false;
 for(const auto& p:{home.parent_path(),home}){
  DWORD attrs=GetFileAttributesW(p.c_str());
  if(attrs==INVALID_FILE_ATTRIBUTES || !(attrs&FILE_ATTRIBUTE_DIRECTORY) || (attrs&FILE_ATTRIBUTE_REPARSE_POINT))return false;
 }
 return true;
}
static bool digest(const fs::path& file,const char* expected){
 auto attr=GetFileAttributesW(file.c_str());
 if(attr==INVALID_FILE_ATTRIBUTES || (attr&(FILE_ATTRIBUTE_REPARSE_POINT|FILE_ATTRIBUTE_DIRECTORY)))return false;
 HANDLE f=CreateFileW(file.c_str(),GENERIC_READ,FILE_SHARE_READ,nullptr,OPEN_EXISTING,FILE_FLAG_OPEN_REPARSE_POINT,nullptr);
 if(f==INVALID_HANDLE_VALUE)return false;
 BY_HANDLE_FILE_INFORMATION info{};
 if(!GetFileInformationByHandle(f,&info) ||
    (info.dwFileAttributes&(FILE_ATTRIBUTE_REPARSE_POINT|FILE_ATTRIBUTE_DIRECTORY)) ||
    info.nFileSizeHigh || !info.nFileSizeLow || info.nFileSizeLow>256*1024*1024){
    CloseHandle(f);return false;
 }
 HCRYPTPROV prov=0; HCRYPTHASH h=0;
 bool good=CryptAcquireContextW(&prov,nullptr,nullptr,PROV_RSA_AES,CRYPT_VERIFYCONTEXT) && CryptCreateHash(prov,CALG_SHA_256,0,0,&h);
 BYTE buf[32768],hash[32];DWORD n=0,len=sizeof hash;
 while(good){
   good=ReadFile(f,buf,sizeof buf,&n,nullptr);if(!good || !n)break;
   good=CryptHashData(h,buf,n,0);
 }
 good=good && CryptGetHashParam(h,HP_HASHVAL,hash,&len,0) && len==32;
 if(h)CryptDestroyHash(h);
 if(prov)CryptReleaseContext(prov,0);
 CloseHandle(f);
 if(!good)return false;
 char result[65]={};
 for(int i=0;i<32;i++)std::snprintf(result+i*2,3,"%02x",hash[i]);
 return std::strcmp(result,expected)==0;
}
static int checkFiles(const fs::path& home){
 for(const auto& x:inventory){
    fs::path file=home/x.name;
    for(auto p=file.parent_path();p!=home;p=p.parent_path()){
      if(p==p.parent_path() || (GetFileAttributesW(p.c_str())&FILE_ATTRIBUTE_REPARSE_POINT))return 12;
    }
    if(!digest(file,x.sha))return 13;
 }
 return 0;
}
using TipFunc=BOOL(WINAPI*)(LPCWSTR,DWORD);
static TipFunc inputApi(){
 static HMODULE lib=LoadLibraryExW(L"input.dll",nullptr,LOAD_LIBRARY_SEARCH_SYSTEM32);
 return lib?(TipFunc)(void*)GetProcAddress(lib,"InstallLayoutOrTip"):nullptr;
}
static int inspectBinaries(const fs::path& home){
 auto dll=LoadLibraryExW((home/L"SuperAssist.Input.1127.dll").c_str(),nullptr,LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR|LOAD_LIBRARY_SEARCH_SYSTEM32);
 if(!dll)return 14;
 auto get=(HRESULT(WINAPI*)(REFCLSID,REFIID,void**))(void*)GetProcAddress(dll,"DllGetClassObject");
 IClassFactory* cf=nullptr;
 if(!get||FAILED(get(cid,IID_IClassFactory,(void**)&cf))||!cf)return 15;
 IUnknown* serviceObject=nullptr;
 HRESULT hr=cf->CreateInstance(nullptr,IID_IUnknown,(void**)&serviceObject);
 cf->Release();
 if(FAILED(hr)||!serviceObject)return 16;
 serviceObject->Release();
 auto core=LoadLibraryExW((home/L"core"/L"rime.dll").c_str(),nullptr,LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR|LOAD_LIBRARY_SEARCH_SYSTEM32);
 if(!core||!GetProcAddress(core,"rime_get_api"))return 17;
 return inputApi()?0:18;
}
static bool present(HKEY base,const wstring& k){
 HKEY h=nullptr;
 auto r=RegOpenKeyExW(base,k.c_str(),0,KEY_READ|KEY_WOW64_64KEY,&h);
 if(h)RegCloseKey(h);
 return r!=ERROR_FILE_NOT_FOUND && r!=ERROR_PATH_NOT_FOUND;
}
static wstring value(HKEY base,const wstring& k,const wchar_t* name=nullptr){
 wchar_t v[512]{};DWORD bytes=sizeof(v);
 const auto r=RegGetValueW(base,k.c_str(),name,RRF_RT_REG_SZ,nullptr,v,&bytes);
 return r==ERROR_SUCCESS?v:L"";
}
static bool present32(const wstring& k){
 HKEY h=nullptr;
 auto r=RegOpenKeyExW(HKEY_LOCAL_MACHINE,k.c_str(),0,KEY_READ|KEY_WOW64_32KEY,&h);
 if(h)RegCloseKey(h);
 return r!=ERROR_FILE_NOT_FOUND && r!=ERROR_PATH_NOT_FOUND;
}
static wstring value32(const wstring& k,const wchar_t* name=nullptr){
 wchar_t v[512]{};DWORD bytes=sizeof(v),type=0;
 HKEY h=nullptr;
 if(RegOpenKeyExW(HKEY_LOCAL_MACHINE,k.c_str(),0,KEY_QUERY_VALUE|KEY_WOW64_32KEY,&h)!=ERROR_SUCCESS)return L"";
 const auto r=RegQueryValueExW(h,name,nullptr,&type,(BYTE*)v,&bytes);
 RegCloseKey(h);
 return (r==ERROR_SUCCESS && type==REG_SZ)?v:L"";
}
static bool set(HKEY k,const wchar_t* name,const wstring& data){
 return RegSetValueExW(k,name,0,REG_SZ,(const BYTE*)data.c_str(),(DWORD)((data.size()+1)*sizeof(wchar_t)))==ERROR_SUCCESS;
}
// Machine and legacy user registrations deliberately have different roots.
// Accept only the matching file name AND exact hash. Do not join an arbitrary
// value from the registry to an elevated installer path.
struct PreviousInput {const wchar_t* file;const char* sha;};
static constexpr PreviousInput release1126{
 L"SuperAssist.Input.1126.dll","4b03c87948f3e5a85c8749428c45dc06593890514fa728d43a6aedbea5551baa"};
static constexpr PreviousInput release1125{
 L"SuperAssist.Input.1125.dll","64fa43de8f4686e5a25a037d6f923c76983d34f675912844672e3c45e9f286d6"};
static constexpr PreviousInput release1123{
 L"SuperAssist.Input.1123.dll","772eb765bac4a5eb92697955750abe2bf5c2f88217d27d158e8559e77eea44d7"};
static constexpr PreviousInput legacyPilot{
 L"superassist_pilot_tsf.dll","417fdb1401ec57984b526a871cd1183ddd8a57af754ef5a2493fc22df435c8d5"};
static constexpr wchar_t pilotMarker[]=L"AE4E6DCF039E466E463BB2360BF424D0A5E8D26FB5D8E9409CB863541A7FE78B";
template<class Check>
static bool verifiedPrevious(const fs::path& home,const wstring& registered,Check verify){
 for(const auto& item:{release1126,release1125,release1123,legacyPilot}){
   const auto path=home/item.file;
   if(same(path.native(),registered))return verify(path,item.sha);
 }
 return false;
}
template<class Check>
static bool verifiedOverlay(const fs::path& appdata,const wstring& registered,const wstring& marker,Check verify){
 const auto previous=appdata/L"Programs"/L"SuperAssist-Native-3d2355353b"/legacyPilot.file;
 return marker==pilotMarker && same(registered,previous.native()) && verify(previous,legacyPilot.sha);
}
template<class Check>
static bool rollbackEligible(const fs::path& home,const wstring& registered,bool ownedProfile,
                             bool userOverlay,const char* expectedCurrent,Check verify,const PreviousInput& prev){
 const auto current=home/L"SuperAssist.Input.1127.dll";
 return expectedCurrent && ownedProfile && !userOverlay && same(registered,current.native()) &&
        verify(current,expectedCurrent) && verify(home/prev.file,prev.sha);
}
template<class Read,class Write,class Validate>
static int switchServer(const wstring& previous,const wstring& dll,Read read,Write write,Validate validate){
 // Re-read through the handle being changed. If validation fails, restore
 // the exact original spelling, unless the value was changed independently.
 if(!same(previous,read()))return 85;
 if(!write(dll))return 87;
 try{if(same(read(),dll) && validate())return 0;}catch(...){}
 try{
   if(same(read(),dll) && write(previous) && same(read(),previous))return 87;
 }catch(...){}
 return 88;
}
struct WindowsSetup{
 ITfInputProcessorProfiles* profiles=nullptr;
 ITfCategoryMgr* categories=nullptr;
 const wstring dll,icon,x86;
 explicit WindowsSetup(const fs::path& base):dll((base/L"SuperAssist.Input.1127.dll").native()),icon((base/L"SuperAssist.Setup.exe").native()),x86((base/L"SuperAssist.Input.1127.x86.dll").native()){
  if(FAILED(CoCreateInstance(pClass,nullptr,CLSCTX_INPROC_SERVER,pIID,(void**)&profiles)))throw 20;
  if(FAILED(CoCreateInstance(cClass,nullptr,CLSCTX_INPROC_SERVER,cIID,(void**)&categories))){profiles->Release();throw 21;}
 }
 ~WindowsSetup(){profiles->Release();categories->Release();}

 wstring tipProfile()const{return tip+L"\\LanguageProfile\\0x00000804\\"+profile;}
  int upgrade(){
   if(owned()){
     if(!valid64())return 84;
     if(!ensure32() || !valid32())return 84;
     return 0;
   }
   const bool hadX86=present32(cls);
   const auto previous=value(HKEY_LOCAL_MACHINE,srv);
   if(value(HKEY_LOCAL_MACHINE,cls,L"SuperAssistUnified")!=profile ||
      value(HKEY_LOCAL_MACHINE,srv,L"ThreadingModel")!=L"Apartment" ||
      !present(HKEY_LOCAL_MACHINE,tipProfile()) ||
      !verifiedPrevious(fs::path(dll).parent_path(),previous,digest) ||
      !knownOverlay())return 85;
   HKEY key=nullptr;
   if(RegOpenKeyExW(HKEY_LOCAL_MACHINE,srv.c_str(),0,KEY_QUERY_VALUE|KEY_SET_VALUE|KEY_WOW64_64KEY,&key)!=ERROR_SUCCESS)return 86;
   struct Close{HKEY key;~Close(){RegCloseKey(key);}} close{key};
   const int status=switchServer(previous,dll,[&]{return value(key,L"");},
      [&](const wstring& next){return set(key,nullptr,next);},[&]{return valid64() && ensure32() && valid32();});
   if(status && !hadX86)drop32();
   return status;
 }
 // Explicit emergency action only. No startup path invokes this automatically.
 // Both DLLs stay in place for clients that already loaded them.
 int rollback(const PreviousInput& prev){
   const auto home=fs::path(dll).parent_path();
   const auto target=(home/prev.file).native();
   const char* expected=nullptr;
   for(const auto& item:inventory)if(same(item.name,L"SuperAssist.Input.1127.dll"))expected=item.sha;
   const bool profileOK=owned() && present(HKEY_LOCAL_MACHINE,tipProfile()) &&
             value(HKEY_LOCAL_MACHINE,srv,L"ThreadingModel")==L"Apartment";
   if(!rollbackEligible(home,value(HKEY_LOCAL_MACHINE,srv),profileOK,
                        present(HKEY_CURRENT_USER,cls),expected,digest,prev))return 89;
   HKEY key=nullptr;
   if(RegOpenKeyExW(HKEY_LOCAL_MACHINE,srv.c_str(),0,KEY_QUERY_VALUE|KEY_SET_VALUE|KEY_WOW64_64KEY,&key)!=ERROR_SUCCESS)return 86;
   struct Close{HKEY key;~Close(){RegCloseKey(key);}} close{key};
   const int status=switchServer(dll,target,[&]{return value(key,L"");},
      [&](const wstring& next){return set(key,nullptr,next);},[&]{
        if(!same(value(HKEY_LOCAL_MACHINE,srv),target) ||
           value(HKEY_LOCAL_MACHINE,cls,L"SuperAssistUnified")!=profile ||
           present(HKEY_CURRENT_USER,cls) || !digest(target,prev.sha))return false;
        IUnknown* obj=nullptr;
        if(FAILED(CoCreateInstance(cid,nullptr,CLSCTX_INPROC_SERVER,IID_IUnknown,(void**)&obj))||!obj)return false;
         obj->Release();
         return true;
      });
   if(!status)drop32();
   return status;
 }
 bool knownOverlay(){
   if(!present(HKEY_CURRENT_USER,cls))return true;
   wchar_t appdata[MAX_PATH]{};
   if(FAILED(SHGetFolderPathW(nullptr,CSIDL_LOCAL_APPDATA,nullptr,SHGFP_TYPE_CURRENT,appdata)))return false;
   return verifiedOverlay(appdata,value(HKEY_CURRENT_USER,srv),
        value(HKEY_CURRENT_USER,cls,L"SuperAssist.Desktop.SHA256"),digest);
 }
 // Only accept our exact existing language profile, never take over a foreign component.
  int attach(){
   if(present(HKEY_LOCAL_MACHINE,cls)||present32(cls)||!knownOverlay()||!present(HKEY_LOCAL_MACHINE,tipProfile()))return 71;
   const auto oldIcon=value(HKEY_LOCAL_MACHINE,tipProfile(),L"IconFile");
   const auto oldTitle=value(HKEY_LOCAL_MACHINE,tipProfile(),L"Description");
   if(!oldIcon.empty()&&!same(oldIcon,(fs::path(dll).parent_path().parent_path().parent_path()/L"SuperAssist Personal"/L"SuperAssist.exe").native()))return 72;
   if(oldTitle!=L"超级助手输入法 · 原生"&&oldTitle!=title)return 73;
   if(!create())return 74;
   HKEY key=nullptr;
   if(RegOpenKeyExW(HKEY_LOCAL_MACHINE,tipProfile().c_str(),0,KEY_SET_VALUE|KEY_WOW64_64KEY,&key)!=ERROR_SUCCESS){dropClass();return 75;}
   bool ok=set(key,L"IconFile",icon)&&set(key,L"Description",title)&&valid();
   if(!ok){
      if(oldIcon.empty())RegDeleteValueW(key,L"IconFile");else set(key,L"IconFile",oldIcon);
      set(key,L"Description",oldTitle); dropClass();
   }
   RegCloseKey(key);return ok?0:76;
 }
 int migrateOverlay(){
    if(!owned()||!knownOverlay())return 77;
    if(!present(HKEY_CURRENT_USER,cls))return 0;
    // Hide neither a different server nor other custom settings.
    HKEY root=nullptr,inproc=nullptr;
    if(RegOpenKeyExW(HKEY_CURRENT_USER,cls.c_str(),0,KEY_READ|KEY_WRITE|KEY_WOW64_64KEY,&root)!=ERROR_SUCCESS)return 78;
    DWORD count=0,children=0;
    bool ok=RegQueryInfoKeyW(root,nullptr,nullptr,nullptr,&children,nullptr,nullptr,&count,nullptr,nullptr,nullptr,nullptr)==ERROR_SUCCESS&&children==1&&count<=2;
    if(ok)ok=RegOpenKeyExW(root,L"InprocServer32",0,KEY_READ,&inproc)==ERROR_SUCCESS;
    if(ok)ok=RegQueryInfoKeyW(inproc,nullptr,nullptr,nullptr,&children,nullptr,nullptr,&count,nullptr,nullptr,nullptr,nullptr)==ERROR_SUCCESS&&children==0&&count==2&&value(HKEY_CURRENT_USER,srv,L"ThreadingModel")==L"Apartment";
    if(inproc)RegCloseKey(inproc);
    if(ok)ok=RegDeleteKeyW(root,L"InprocServer32")==ERROR_SUCCESS;
    RegCloseKey(root);
    if(ok)ok=RegDeleteKeyExW(HKEY_CURRENT_USER,cls.c_str(),KEY_WOW64_64KEY,0)==ERROR_SUCCESS;
    return ok?0:79;
 }
 int makeDefault(){
   if(!enabled())return 80;
   if(FAILED(profiles->SetDefaultLanguageProfile(zh,cid,pidLang)))return 81;
   GUID c{},p{};
   if(FAILED(profiles->GetDefaultLanguageProfile(zh,kbd,&c,&p))||c!=cid||p!=pidLang)return 82;
   return 0;
 }
  bool conflict(){return present(HKEY_CURRENT_USER,cls)||present(HKEY_LOCAL_MACHINE,cls)||present32(cls)||present(HKEY_LOCAL_MACHINE,tip);}
 bool owned(){
  return same(value(HKEY_LOCAL_MACHINE,srv),dll) && value(HKEY_LOCAL_MACHINE,cls,L"SuperAssistUnified")==profile;
 }
 bool create(){
   HKEY h=nullptr,inproc=nullptr;DWORD d=0;
   if(RegCreateKeyExW(HKEY_LOCAL_MACHINE,cls.c_str(),0,nullptr,0,KEY_WRITE|KEY_WOW64_64KEY,nullptr,&h,&d)!=ERROR_SUCCESS)return false;
   if(d!=REG_CREATED_NEW_KEY){RegCloseKey(h);return false;}
   bool ok=set(h,L"SuperAssistUnified",profile)&&set(h,nullptr,title)&&RegCreateKeyExW(h,L"InprocServer32",0,nullptr,0,KEY_WRITE,nullptr,&inproc,nullptr)==ERROR_SUCCESS&&set(inproc,nullptr,dll)&&set(inproc,L"ThreadingModel",L"Apartment");
   if(inproc)RegCloseKey(inproc);
   RegCloseKey(h);
   if(!ok){dropClass();return false;}
   if(!ensure32()){dropClass();return false;}
   return true;
 }
 bool dropClass(){
   RegDeleteKeyExW(HKEY_LOCAL_MACHINE,srv.c_str(),KEY_WOW64_64KEY,0);
   const bool ok64=RegDeleteKeyExW(HKEY_LOCAL_MACHINE,cls.c_str(),KEY_WOW64_64KEY,0)==ERROR_SUCCESS;
   RegDeleteKeyExW(HKEY_LOCAL_MACHINE,srv.c_str(),KEY_WOW64_32KEY,0);
   const auto r32=RegDeleteKeyExW(HKEY_LOCAL_MACHINE,cls.c_str(),KEY_WOW64_32KEY,0);
   return ok64 && (r32==ERROR_SUCCESS || r32==ERROR_FILE_NOT_FOUND || r32==ERROR_PATH_NOT_FOUND);
 }
  const char* x86Sha()const{
    for(const auto& item:inventory)if(same(item.name,L"SuperAssist.Input.1127.x86.dll"))return item.sha;
    return nullptr;
  }
  bool valid32(){
    const char* sha=x86Sha();
    return sha && present32(cls) &&
      same(value32(cls,L"SuperAssistUnified"),profile) &&
      value32(cls)==title &&
      same(value32(srv),x86) &&
      value32(srv,L"ThreadingModel")==L"Apartment" &&
      digest(x86,sha);
  }
  bool create32(){
    HKEY h=nullptr,inproc=nullptr;DWORD d=0;
    if(RegCreateKeyExW(HKEY_LOCAL_MACHINE,cls.c_str(),0,nullptr,0,KEY_WRITE|KEY_WOW64_32KEY,nullptr,&h,&d)!=ERROR_SUCCESS)return false;
    if(d!=REG_CREATED_NEW_KEY){RegCloseKey(h);return false;}
    bool ok=set(h,L"SuperAssistUnified",profile)&&set(h,nullptr,title)&&RegCreateKeyExW(h,L"InprocServer32",0,nullptr,0,KEY_WRITE,nullptr,&inproc,nullptr)==ERROR_SUCCESS&&set(inproc,nullptr,x86)&&set(inproc,L"ThreadingModel",L"Apartment");
    if(inproc)RegCloseKey(inproc);
    RegCloseKey(h);
    if(!ok)drop32();
    return ok;
  }
  bool drop32(){
    RegDeleteKeyExW(HKEY_LOCAL_MACHINE,srv.c_str(),KEY_WOW64_32KEY,0);
    const auto r=RegDeleteKeyExW(HKEY_LOCAL_MACHINE,cls.c_str(),KEY_WOW64_32KEY,0);
    return r==ERROR_SUCCESS || r==ERROR_FILE_NOT_FOUND || r==ERROR_PATH_NOT_FOUND;
  }
  bool ensure32(){
    if(valid32())return true;
    if(present32(cls)){
      if(value32(cls,L"SuperAssistUnified")!=profile || value32(cls)!=title)return false;
      HKEY h=nullptr,inproc=nullptr;
      if(RegOpenKeyExW(HKEY_LOCAL_MACHINE,cls.c_str(),0,KEY_WRITE|KEY_WOW64_32KEY,&h)!=ERROR_SUCCESS)return false;
      bool ok=RegCreateKeyExW(h,L"InprocServer32",0,nullptr,0,KEY_WRITE,nullptr,&inproc,nullptr)==ERROR_SUCCESS&&set(inproc,nullptr,x86)&&set(inproc,L"ThreadingModel",L"Apartment");
      if(inproc)RegCloseKey(inproc);
      RegCloseKey(h);
      return ok && valid32();
    }
    return create32() && valid32();
  }
 bool addTsf(){return SUCCEEDED(profiles->Register(cid));}
 bool addLanguage(){return SUCCEEDED(profiles->AddLanguageProfile(cid,zh,pidLang,title,(ULONG)wcslen(title),icon.c_str(),(ULONG)icon.size(),0));}
 bool addCategory(){return SUCCEEDED(categories->RegisterCategory(cid,kbd,cid));}
 bool enable(){return SUCCEEDED(profiles->EnableLanguageProfile(cid,zh,pidLang,TRUE));}
 bool enabled(){BOOL on=FALSE;return SUCCEEDED(profiles->IsEnabledLanguageProfile(cid,zh,pidLang,&on))&&on;}
 bool disable(){return SUCCEEDED(profiles->EnableLanguageProfile(cid,zh,pidLang,FALSE));}
 bool dropCategory(){return SUCCEEDED(categories->UnregisterCategory(cid,kbd,cid));}
 bool dropLanguage(){return SUCCEEDED(profiles->RemoveLanguageProfile(cid,zh,pidLang));}
 bool dropTsf(){return SUCCEEDED(profiles->Unregister(cid));}
 bool userTip(bool add){auto fn=inputApi();return fn && fn(format.c_str(),add?0:1);}
  bool valid64(){
     if(!owned()||!knownOverlay())return false;
     IUnknown* obj=nullptr;
     if(FAILED(CoCreateInstance(cid,nullptr,CLSCTX_INPROC_SERVER,IID_IUnknown,(void**)&obj))||!obj)return false;
     obj->Release();
     return true;
  }
  bool valid(){return valid64() && valid32();}
};

template<class Host> static int registerMachine(Host& s){
 if(s.conflict())return 22;
 if(!s.create())return 23;
 int step=24;
 if(s.addTsf()){
   step=25;
   if(s.addLanguage()){
     step=26;
     if(s.addCategory()){
       step=27;
       if(s.valid())return 0;
       s.dropCategory();
     }
     s.dropLanguage();
   }
   s.dropTsf();
 }
 s.dropClass();
 return step;
}
template<class Host> static int enableForUser(Host& s){
 if(!s.valid())return 30;
 const bool wasOn=s.enabled();
 if(!s.userTip(true))return 31;
 if(s.enable() && s.enabled())return 0;
 if(!wasOn){s.disable();s.userTip(false);}
 return 32;
}
template<class Host> static int uninstall(Host& s){
 if(!s.owned())return 40;
 s.userTip(false);s.disable();s.dropCategory();s.dropLanguage();
 bool unregistered=s.dropTsf();
 if(!unregistered)return 41;
 return s.dropClass()?0:42;
}
// Injected, non-OS backend covers the rollback paths. This mode never registers a service.
struct Model{
 int fail;bool collision=false,com=false,tsf=false,language=false,category=false,listed=false,on=false;
 bool conflict(){return collision;}
 bool create(){return com=(fail!=23);}
 bool addTsf(){return tsf=com&&fail!=24;}
 bool addLanguage(){return language=tsf&&fail!=25;}
 bool addCategory(){return category=language&&fail!=26;}
 bool valid(){return category&&fail!=27;}
 bool owned(){return com&&!collision;}
 bool userTip(bool add){if(add&&fail==31)return false;listed=add;return true;}
 bool enable(){return on=category&&listed&&fail!=32;}
 bool enabled(){return on;}
 bool disable(){on=false;return true;}
 bool dropCategory(){category=false;return true;}
 bool dropLanguage(){language=false;return true;}
 bool dropTsf(){tsf=false;return true;}
 bool dropClass(){com=false;return true;}
 bool empty(){return !(com||tsf||language||category||listed||on);}
};
static int modelTests(){
 // Exercise the same binding and write/verify/restore helpers as upgrade(),
 // entirely in memory. No registry, TSF or application state participates.
 const fs::path home=L"C:\\SuperAssist-test\\ime",appdata=L"C:\\SuperAssist-test\\user";
 const auto overlay=appdata/L"Programs"/L"SuperAssist-Native-3d2355353b"/L"superassist_pilot_tsf.dll";
 const wstring target=(home/L"SuperAssist.Input.1127.dll").native();
 for(const auto& item:{release1126,release1125,release1123,legacyPilot}){
   const wstring original=(home/item.file).native();
   auto check=[&](const fs::path& p,const char* sha){
     return same(p.native(),original) && std::strcmp(sha,item.sha)==0;
   };
   if(!verifiedPrevious(home,original,check) ||
      verifiedPrevious(home,target,check) ||
      verifiedPrevious(home,overlay.native(),check) ||
      verifiedPrevious(home,original,[](auto&,auto){return false;}))return 67;
   for(int fail:{0,1,2,3,4,5}){
     wstring server=fail==1?L"foreign":original;
     auto read=[&]{return server;};
     auto write=[&](const wstring& next){
       if(fail==2 || (fail==5 && next==original))return false;
       server=next;return true;
     };
     auto validate=[&]{if(fail==4)throw 1;return fail==0;};
     const int status=switchServer(original,target,read,write,validate);
     if((fail==0 && (status||server!=target)) ||
        (fail==1 && (status!=85||server!=L"foreign")) ||
        (fail>=2 && fail<=4 && (status!=87||server!=original)) ||
        (fail==5 && (status!=88||server!=target)))return 68;
   }
 }
 auto pilot=[&](const fs::path& path,const char* hash){
   return path==overlay && std::strcmp(hash,legacyPilot.sha)==0;
 };
 if(!verifiedOverlay(appdata,overlay.native(),pilotMarker,pilot) ||
     verifiedOverlay(appdata,target,pilotMarker,pilot) ||
     verifiedOverlay(appdata,overlay.native(),L"",pilot))return 69;
 for(const auto& prev:{release1126,release1125,release1123}){
 auto both=[&](const fs::path& path,const char* hash){
   if(path.native()==target)return std::strcmp(hash,"test-current")==0;
   return path==home/prev.file && std::strcmp(hash,prev.sha)==0;
 };
 if(!rollbackEligible(home,target,true,false,"test-current",both,prev) ||
     rollbackEligible(home,target,true,true,"test-current",both,prev) ||
     rollbackEligible(home,target,false,false,"test-current",both,prev) ||
     rollbackEligible(home,target,true,false,"wrong",both,prev) ||
     rollbackEligible(home,target,true,false,nullptr,both,prev) ||
     rollbackEligible(home,(home/legacyPilot.file).native(),true,false,"test-current",both,prev) ||
     rollbackEligible(home,target,true,false,"test-current",both,legacyPilot))return 70;
 }
 for(int f:{0,22,23,24,25,26,27,31,32}){
   Model s{f};s.collision=(f==22);
   int r=registerMachine(s);
   if(f>=22&&f<=27){if(r!=f||!s.empty())return 61;continue;}
   if(r||enableForUser(s)!=f)return 62;
   if(!f && !(s.on&&s.listed))return 63;
   if(f && (s.on||s.listed))return 64;
   if(uninstall(s)||!s.empty()||uninstall(s)!=40)return 65;
 }
 Model occupied{0};occupied.collision=true;occupied.com=true;
 if(uninstall(occupied)!=40||!occupied.com)return 66;
 return 0;
}
int WINAPI wWinMain(HINSTANCE,HINSTANCE,LPWSTR raw,int){
 try{
  const wstring cmd(raw);
  if(cmd==L"--model-tests")return modelTests();
  SetDefaultDllDirectories(LOAD_LIBRARY_SEARCH_SYSTEM32|LOAD_LIBRARY_SEARCH_APPLICATION_DIR);
  const auto home=root();
  if(cmd!=L"--verify-only" && !trustedLocation(home))return 11;
  if(FAILED(CoInitializeEx(nullptr,COINIT_APARTMENTTHREADED)))return 19;
  struct Exit{~Exit(){CoUninitialize();}} cleanup;
  if(cmd==L"--remove"){
    WindowsSetup s(home);return uninstall(s);
  }
  const int checked=checkFiles(home);if(checked)return checked;
  const int test=inspectBinaries(home);if(test)return test;
  WindowsSetup s(home);
  if(cmd==L"--verify-only")return modelTests();
  if(cmd==L"--upgrade")return s.upgrade();
  if(cmd==L"--rollback-to-1123-confirmed")return s.rollback(release1123);
  if(cmd==L"--rollback-to-1125-confirmed")return s.rollback(release1125);
  if(cmd==L"--rollback-to-1126-confirmed")return s.rollback(release1126);
  if(cmd==L"--register")return s.owned() ? s.upgrade() : (present(HKEY_LOCAL_MACHINE,tip)?s.attach():registerMachine(s));
  if(cmd==L"--migrate-overlay")return s.migrateOverlay();
  if(cmd==L"--default")return s.valid()?s.makeDefault():83;
  if(cmd==L"--check")return s.valid()&&s.enabled()?0:84;
  if(cmd==L"--enable"||cmd==L""){
   int result=enableForUser(s);
   if(cmd.empty())MessageBoxW(nullptr,result?L"启用未完成。请先在 Windows 添加中文（简体，中国）和微软拼音，再重试。":L"已启用。按 Win + 空格，选择“超级助手输入法”。",title,MB_OK|(result?MB_ICONWARNING:MB_ICONINFORMATION));
   return result;
  }
  return 1;
 }catch(int code){return code;}catch(...){return 99;}
}
