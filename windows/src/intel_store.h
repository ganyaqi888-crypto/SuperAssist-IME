#pragma once
// SuperAssist input-intelligence data store (P1 engine upgrade, 2026-12).
// Self-contained, header-only. All settings live under
// %LOCALAPPDATA%\SuperAssist-Windows; dictionary assets live next to the DLL.
#ifdef _WIN32
#include <windows.h>
#include <algorithm>
#include <array>
#include <cmath>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <cwctype>
#include <map>
#include <memory>
#include <mutex>
#include <set>
#include <string>
#include <utility>
#include <vector>
#include "local_assets.h"

namespace superassist::recovery::intel {

// ---------------------------------------------------------------- strings
inline std::string AsciiLower(std::string s){ for(char& c:s) if(c>='A'&&c<='Z')c=static_cast<char>(c-'A'+'a'); return s; }
inline bool IsLowerCode(const std::string& s){ if(s.empty())return false; for(char c:s) if(c<'a'||c>'z')return false; return true; }
inline std::string TrimAscii(const std::string& s){
  size_t a=0,b=s.size();
  while(a<b && (s[a]==' '||s[a]=='\t'||s[a]=='\r'||s[a]=='\n'))++a;
  while(b>a && (s[b-1]==' '||s[b-1]=='\t'||s[b-1]=='\r'||s[b-1]=='\n'))--b;
  return s.substr(a,b-a);
}
inline std::wstring Widen(const std::string& s) noexcept {
  if(s.empty())return {};
  const int n=MultiByteToWideChar(CP_UTF8,MB_ERR_INVALID_CHARS,s.data(),static_cast<int>(s.size()),nullptr,0);
  if(n<=0)return {};
  std::wstring w(static_cast<size_t>(n),L'\0');
  if(MultiByteToWideChar(CP_UTF8,MB_ERR_INVALID_CHARS,s.data(),static_cast<int>(s.size()),w.data(),n)!=n)return {};
  return w;
}
inline std::string Narrow(const std::wstring& w) noexcept {
  if(w.empty())return {};
  const int n=WideCharToMultiByte(CP_UTF8,0,w.data(),static_cast<int>(w.size()),nullptr,0,nullptr,nullptr);
  if(n<=0)return {};
  std::string s(static_cast<size_t>(n),'\0');
  if(WideCharToMultiByte(CP_UTF8,0,w.data(),static_cast<int>(w.size()),s.data(),n,nullptr,nullptr)!=n)return {};
  return s;
}
inline bool ParseDoubleAscii(const std::string& s,double& out){
  if(s.empty()||s.size()>40)return false;
  size_t i=0;bool neg=false;
  if(s[i]=='+'||s[i]=='-'){neg=s[i]=='-';++i;}
  double v=0;bool any=false,dot=false;int frac=0;
  for(;i<s.size();++i){
    const char c=s[i];
    if(c>='0'&&c<='9'){any=true;v=v*10+(c-'0');if(dot)++frac;}
    else if(c=='.'&&!dot){dot=true;}
    else break;
  }
  if(i!=s.size()||!any)return false;
  if(neg)v=-v;
  for(int k=0;k<frac;++k)v/=10.0;
  if(!std::isfinite(v))return false;
  out=v;return true;
}
inline bool ParseUIntAscii(const std::string& s,uint64_t& out){
  if(s.empty()||s.size()>18)return false;
  uint64_t v=0;
  for(char c:s){ if(c<'0'||c>'9')return false; v=v*10+static_cast<uint64_t>(c-'0'); }
  out=v;return true;
}
inline std::wstring StripWs(std::wstring s){
  size_t a=0,b=s.size();
  while(a<b && (s[a]==L' '||s[a]==L'\t'||s[a]==L'\r'||s[a]==L'\n'))++a;
  while(b>a && (s[b-1]==L' '||s[b-1]==L'\t'||s[b-1]==L'\r'||s[b-1]==L'\n'))--b;
  return s.substr(a,b-a);
}
inline bool HasControl(const std::string& s){ for(unsigned char c:s) if(c<32||c==127)return true; return false; }

// ---------------------------------------------------------------- files
inline std::wstring& RootOverride(){ static std::wstring v; return v; }
inline void SetDataRootForProcess(const std::wstring& root){ RootOverride()=root; }
inline std::wstring DataRoot(){
  if(!RootOverride().empty())return RootOverride();
  wchar_t base[1024]={};
  const DWORD n=GetEnvironmentVariableW(L"LOCALAPPDATA",base,1024);
  if(n<3||n>=1024)return {};
  return std::wstring(base)+L"\\SuperAssist-Windows";
}
inline std::wstring ModuleDirectory(){
  static std::wstring cached;
  static std::once_flag once;
  std::call_once(once,[](){
    static char anchor=0;
    HMODULE mod=nullptr;
    if(!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS|GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
                           reinterpret_cast<LPCWSTR>(&anchor),&mod)||!mod)return;
    wchar_t buf[1024]={};
    const DWORD n=GetModuleFileNameW(mod,buf,1024);
    if(n<2||n>=1024)return;
    cached=LocalAssetsDirectory(std::filesystem::path(buf).parent_path()).native();
  });
  return cached;
}
inline std::wstring RootFile(const wchar_t* name){ const auto r=DataRoot(); if(r.empty())return {}; return r+L"\\"+name; }
inline std::wstring ModuleFile(const wchar_t* name){ const auto d=ModuleDirectory(); if(d.empty())return {}; return d+L"\\"+name; }

inline bool FileStamp(const std::wstring& path,uint64_t& stamp,uint64_t& size,uint64_t maxBytes){
  if(path.empty())return false;
  WIN32_FILE_ATTRIBUTE_DATA a{};
  if(!GetFileAttributesExW(path.c_str(),GetFileExInfoStandard,&a))return false;
  if(a.dwFileAttributes&(FILE_ATTRIBUTE_DIRECTORY|FILE_ATTRIBUTE_REPARSE_POINT))return false;
  size=(static_cast<uint64_t>(a.nFileSizeHigh)<<32)|a.nFileSizeLow;
  if(size>maxBytes)return false;
  stamp=(static_cast<uint64_t>(a.ftLastWriteTime.dwHighDateTime)<<32)|a.ftLastWriteTime.dwLowDateTime;
  return true;
}
inline bool ReadFileLimited(const std::wstring& path,uint64_t maxBytes,std::string& out){
  out.clear();
  HANDLE f=CreateFileW(path.c_str(),GENERIC_READ,FILE_SHARE_READ|FILE_SHARE_WRITE|FILE_SHARE_DELETE,nullptr,
                       OPEN_EXISTING,FILE_FLAG_OPEN_REPARSE_POINT|FILE_FLAG_SEQUENTIAL_SCAN,nullptr);
  if(f==INVALID_HANDLE_VALUE)return false;
  struct Close{HANDLE h;~Close(){if(h!=INVALID_HANDLE_VALUE)CloseHandle(h);}} guard{f};
  LARGE_INTEGER sz{};
  if(!GetFileSizeEx(f,&sz))return false;
  if(sz.QuadPart<0||static_cast<uint64_t>(sz.QuadPart)>maxBytes)return false;
  out.resize(static_cast<size_t>(sz.QuadPart));
  size_t done=0;
  while(done<out.size()){
    DWORD got=0;
    const DWORD want=static_cast<DWORD>(std::min<size_t>(out.size()-done,1u<<20));
    if(!ReadFile(f,out.data()+done,want,&got,nullptr)||got==0)return false;
    done+=got;
  }
  return true;
}
inline bool WriteFileAtomic(const std::wstring& path,const std::string& data){
  if(path.empty())return false;
  const auto tmp=path+L".tmp."+std::to_wstring(GetCurrentProcessId());
  HANDLE f=CreateFileW(tmp.c_str(),GENERIC_WRITE,0,nullptr,CREATE_ALWAYS,FILE_ATTRIBUTE_NORMAL,nullptr);
  if(f==INVALID_HANDLE_VALUE)return false;
  size_t done=0;bool ok=true;
  while(done<data.size()){
    DWORD wrote=0;
    const DWORD want=static_cast<DWORD>(std::min<size_t>(data.size()-done,1u<<20));
    if(!WriteFile(f,data.data()+done,want,&wrote,nullptr)||wrote==0){ok=false;break;}
    done+=wrote;
  }
  if(ok&&!FlushFileBuffers(f))ok=false;
  CloseHandle(f);
  if(ok)ok=MoveFileExW(tmp.c_str(),path.c_str(),MOVEFILE_REPLACE_EXISTING|MOVEFILE_WRITE_THROUGH)!=0;
  if(!ok)DeleteFileW(tmp.c_str());
  return ok;
}

// ---------------------------------------------------------------- settings
struct Features { bool prediction=true, continuous=false, learning=true, numeric=true, english=true; int personal_weight=70; };
struct AppSettings { std::string scheme="pinyin", scheme_id; bool datetime_candidates=true; };

inline Features ParseFeatures(const std::string* text){
  Features f;
  if(!text||text->size()>65536)return f;
  const auto& t=*text;
  for(size_t a=0,b;a<t.size();a=b+1){
    b=t.find('\n',a); if(b==std::string::npos)b=t.size();
    auto row=TrimAscii(t.substr(a,b-a));
    if(a==0&&row.size()>=3&&row.compare(0,3,"\xef\xbb\xbf")==0)row=TrimAscii(row.substr(3));
    if(row.empty()||row[0]=='#'||row[0]==';'||row[0]=='[')continue;
    const auto cut=row.find('='); if(cut==std::string::npos)continue;
    const auto k=AsciiLower(TrimAscii(row.substr(0,cut)));
    const auto v=AsciiLower(TrimAscii(row.substr(cut+1)));
    auto flag=[&](bool& target){ if(v=="1"||v=="true"||v=="on")target=true; else if(v=="0"||v=="false"||v=="off")target=false; };
    if(k=="prediction")flag(f.prediction);
    else if(k=="continuous")flag(f.continuous);
    else if(k=="learning")flag(f.learning);
    else if(k=="numeric")flag(f.numeric);
    else if(k=="english")flag(f.english);
    else if(k=="personal_weight"){
      uint64_t n=0;
      if(ParseUIntAscii(v,n)&&n<=100)f.personal_weight=static_cast<int>(n);
    }
  }
  return f;
}
inline AppSettings ParseSettings(const std::string* text){
  AppSettings s;
  if(!text||text->size()>131072)return s;
  const auto& t=*text;
  static const std::set<std::string> schemes={"pinyin","double","ziranma","znabc","jiajia","shoudao","microsoft","wubi","cangjie","quick","custom"};
  for(size_t a=0,b;a<t.size();a=b+1){
    b=t.find('\n',a); if(b==std::string::npos)b=t.size();
    auto row=TrimAscii(t.substr(a,b-a));
    if(a==0&&row.size()>=3&&row.compare(0,3,"\xef\xbb\xbf")==0)row=TrimAscii(row.substr(3));
    if(row.empty()||row[0]=='#'||row[0]==';'||row[0]=='[')continue;
    const auto cut=row.find('='); if(cut==std::string::npos)continue;
    const auto k=AsciiLower(TrimAscii(row.substr(0,cut)));
    const auto v=TrimAscii(row.substr(cut+1));
    if(k=="input_scheme"){ const auto lv=AsciiLower(v); if(schemes.count(lv))s.scheme=lv; else s.scheme="pinyin"; }
    else if(k=="input_scheme_id"){ if(v.size()<=80)s.scheme_id=v; }
    else if(k=="datetime_candidates"){ if(v=="1"||v=="true")s.datetime_candidates=true; else if(v=="0"||v=="false")s.datetime_candidates=false; }
  }
  return s;
}
inline bool IsDoubleScheme(const std::string& s){ return s=="double"||s=="ziranma"||s=="znabc"||s=="jiajia"||s=="shoudao"||s=="microsoft"||s=="custom"; }
inline bool IsDictScheme(const std::string& s){ return s=="wubi"||s=="cangjie"||s=="quick"; }
inline bool IsBuiltinDouble(const std::string& s){ return s=="double"||s=="ziranma"||s=="znabc"||s=="jiajia"||s=="shoudao"||s=="microsoft"; }
inline bool SchemeUsesSemicolon(const std::string& s){ return s=="microsoft"; }

struct SpellingConfig { std::vector<std::string> groups; };
inline SpellingConfig ParseSpelling(const std::string* text){
  SpellingConfig c;
  static const std::set<std::string> known={"z_zh","c_ch","s_sh","n_l","f_h","r_l","an_ang","en_eng","in_ing","ian_iang","uan_uang"};
  if(!text||text->size()>65536)return c;
  const auto& t=*text;
  for(size_t a=0,b;a<t.size();a=b+1){
    b=t.find('\n',a); if(b==std::string::npos)b=t.size();
    auto row=TrimAscii(t.substr(a,b-a));
    if(a==0&&row.size()>=3&&row.compare(0,3,"\xef\xbb\xbf")==0)row=TrimAscii(row.substr(3));
    const auto hash=row.find('#'); if(hash!=std::string::npos)row=TrimAscii(row.substr(0,hash));
    if(row.empty())continue;
    const auto id=AsciiLower(row);
    if(known.count(id)&&std::find(c.groups.begin(),c.groups.end(),id)==c.groups.end())c.groups.push_back(id);
  }
  return c;
}
// Try a single pronunciation change per candidate. A global in/ing
// replacement would turn pingyin into pinying instead of pinyin.
inline std::vector<std::string> SpellingVariants(const std::string& code,const std::vector<std::string>& groups){
  std::vector<std::string> out{code};
  for(const auto& group:groups){
    const auto sep=group.find('_');
    if(sep==std::string::npos || !sep || sep+1==group.size())continue;
    const auto a=group.substr(0,sep),b=group.substr(sep+1);
    for(size_t i=0;i<code.size();++i){
      const bool longer=code.compare(i,b.size(),b)==0;
      const auto& from=longer?b:a;
      if(code.compare(i,from.size(),from)!=0)continue;
      if(a.size()==1 && i && std::string_view("aeiouvng").find(code[i-1])==std::string_view::npos)continue;
      auto alt=code;
      alt.replace(i,from.size(),longer?a:b);
      if(alt.size()<=48 && std::find(out.begin(),out.end(),alt)==out.end())out.push_back(std::move(alt));
      if(out.size()>=9)return out;
    }
  }
  return out;
}

// ---------------------------------------------------------------- rows
struct PhraseRow { std::string code,text; };
struct UserRow { std::string code,text; double weight=1.0; };
struct PinRow { std::string code,text; int place=0; };

inline std::vector<PhraseRow> ParsePhraseRows(const std::string* text,size_t limit){
  std::vector<PhraseRow> out;
  if(!text||text->size()>4u<<20)return out;
  const auto& t=*text;
  for(size_t a=0,b;a<t.size()&&out.size()<1000;a=b+1){
    b=t.find('\n',a); if(b==std::string::npos)b=t.size();
    auto row=t.substr(a,b-a);
    if(!row.empty()&&row.back()=='\r')row.pop_back();
    if(a==0&&row.size()>=3&&row.compare(0,3,"\xef\xbb\xbf")==0)row.erase(0,3);
    if(row.empty()||row[0]=='#')continue;
    const auto tab=row.find('\t'); if(tab==std::string::npos)continue;
    auto code=AsciiLower(TrimAscii(row.substr(0,tab)));
    auto txt=TrimAscii(row.substr(tab+1));
    if(code.empty()||code.size()>limit||!IsLowerCode(code)||txt.empty()||txt.size()>400||HasControl(txt))continue;
    if(Widen(txt).empty())continue;
    out.push_back({code,txt});
  }
  return out;
}
inline std::vector<UserRow> ParseUserDict(const std::string* text){
  std::vector<UserRow> out;
  if(!text||text->size()>16u<<20)return out;
  const auto& t=*text;
  for(size_t a=0,b;a<t.size()&&out.size()<20000;a=b+1){
    b=t.find('\n',a); if(b==std::string::npos)b=t.size();
    auto row=t.substr(a,b-a);
    if(!row.empty()&&row.back()=='\r')row.pop_back();
    if(a==0&&row.size()>=3&&row.compare(0,3,"\xef\xbb\xbf")==0)row.erase(0,3);
    if(row.empty()||row[0]=='#')continue;
    const auto t1=row.find('\t'); if(t1==std::string::npos)continue;
    const auto t2=row.find('\t',t1+1);
    auto code=AsciiLower(TrimAscii(row.substr(0,t1)));
    auto txt=TrimAscii(row.substr(t1+1,t2==std::string::npos?std::string::npos:t2-t1-1));
    double w=1.0;
    if(t2!=std::string::npos){ const auto ws=TrimAscii(row.substr(t2+1)); if(!ws.empty()&&!ParseDoubleAscii(ws,w))w=1.0; }
    if(w<0)w=0;
    if(w>1e9)w=1e9;
    if(code.empty()||code.size()>48||!IsLowerCode(code)||txt.empty()||txt.size()>400||HasControl(txt))continue;
    if(Widen(txt).empty())continue;
    out.push_back({code,txt,w});
  }
  std::stable_sort(out.begin(),out.end(),[](const UserRow& a,const UserRow& b){return a.code!=b.code?a.code<b.code:a.weight>b.weight;});
  return out;
}
inline std::vector<PinRow> ParsePins(const std::string* text){
  std::vector<PinRow> out;
  if(!text||text->size()>8u<<20)return out;
  const auto& t=*text;
  for(size_t a=0,b;a<t.size()&&out.size()<2000;a=b+1){
    b=t.find('\n',a); if(b==std::string::npos)b=t.size();
    auto row=t.substr(a,b-a);
    if(!row.empty()&&row.back()=='\r')row.pop_back();
    if(a==0&&row.size()>=3&&row.compare(0,3,"\xef\xbb\xbf")==0)row.erase(0,3);
    if(row.empty()||row[0]=='#')continue;
    const auto t1=row.find('\t'); if(t1==std::string::npos)continue;
    const auto t2=row.find('\t',t1+1);
    auto code=AsciiLower(TrimAscii(row.substr(0,t1)));
    auto txt=TrimAscii(row.substr(t1+1,t2==std::string::npos?std::string::npos:t2-t1-1));
    int place=0;
    if(t2!=std::string::npos){
      const auto ps=TrimAscii(row.substr(t2+1));
      if(!ps.empty()){ uint64_t v=0; if(!ParseUIntAscii(ps,v))continue; place=static_cast<int>(std::min<uint64_t>(v,27)); }
    }
    if(code.empty()||code.size()>48||!IsLowerCode(code)||txt.empty()||txt.size()>400||HasControl(txt))continue;
    if(Widen(txt).empty())continue;
    out.push_back({code,txt,place});
  }
  return out;
}

// ---------------------------------------------------------------- history
struct HistPair { std::string prev,next; uint64_t count=1; };
struct CorrPair { std::string wrong,right; uint64_t count=1; };

// ---------------------------------------------------------------- english
inline std::vector<std::string> ParseEnglish(const std::string* text){
  std::vector<std::string> out;
  if(!text||text->size()>8u<<20)return out;
  const auto& t=*text;
  size_t a=0;
  while(a<t.size()&&out.size()<200000){
    size_t b=t.find('\n',a); if(b==std::string::npos)b=t.size();
    auto w=TrimAscii(t.substr(a,b-a)); a=b+1;
    if(a==0&&w.size()>=3&&w.compare(0,3,"\xef\xbb\xbf")==0)w.erase(0,3);
    if(w.size()<2||w.size()>32)continue;
    bool ok=true; for(char c:w) if(c<'a'||c>'z'){ok=false;break;}
    if(!ok)continue;
    out.push_back(w);
  }
  std::sort(out.begin(),out.end());
  out.erase(std::unique(out.begin(),out.end()),out.end());
  return out;
}
inline std::vector<std::string> EnglishPrefix(const std::vector<std::string>& words,const std::string& prefix,size_t maxCount){
  std::vector<std::string> out;
  if(prefix.size()<2||maxCount==0)return out;
  auto it=std::lower_bound(words.begin(),words.end(),prefix);
  for(;it!=words.end()&&out.size()<maxCount;++it){
    if(it->size()<prefix.size()||it->compare(0,prefix.size(),prefix)!=0)break;
    out.push_back(*it);
  }
  return out;
}

// ---------------------------------------------------------------- double pinyin
struct DoubleScheme {
  std::string id;
  std::array<char,3> special{{'v','i','u'}};
  std::string finals;       // 33 single-char keys aligned with FinalNames
  std::string zero;         // 12 two-char codes aligned with ZeroNames
  bool valid=false;
};
inline const char* const kFinalNames[33]={
  "a","o","e","i","u","v","ai","ei","ui","ao","ou","iu","ie","ue","ve","an","en","in","un","ang",
  "eng","ing","ong","ia","ua","uo","iao","ian","uan","iang","uang","iong","uai"};
inline const char* const kZeroNames[12]={"a","o","e","ai","ei","ao","ou","an","en","ang","eng","er"};
inline std::string NoSpace(const char* s){ std::string r; for(;*s;++s) if(*s!=' ')r+=*s; return r; }
inline DoubleScheme BuiltinDoubleScheme(const std::string& name){
  DoubleScheme s; s.id=name;
  if(name=="double"){ s.special={{'v','i','u'}}; s.finals=NoSpace("a o e i u v d w v c z q p t t j f b y h g k s x x o n m r l l s k"); s.zero=NoSpace("aa oo ee ai ei ao ou an en ah eg er"); s.valid=true; }
  else if(name=="ziranma"){ s.special={{'v','i','u'}}; s.finals=NoSpace("a o e i u v l z v k b q x t t j f n p h g y s w w o c m r d d s y"); s.zero=NoSpace("aa oo ee ai ei ao ou an en ah eg er"); s.valid=true; }
  else if(name=="znabc"){ s.special={{'a','e','v'}}; s.finals=NoSpace("a o e i u v l q m k b r x m m j f c n h g y s d d o z w p t t s c"); s.zero=NoSpace("oa oo oe ol oq ok ob oj of oh og or"); s.valid=true; }
  else if(name=="jiajia"){ s.special={{'v','u','i'}}; s.finals=NoSpace("a o e i u v s w v d p n m x x f r l z g t q y b b o k j c h h y x"); s.zero=NoSpace("aa oo ee as ew ad op af er ag et eq"); s.valid=true; }
  else if(name=="shoudao"){ s.special={{'v','i','e'}}; s.finals=NoSpace("a o e i u v l m v d s q r l b j k c z y f g h k w o p n t x x h g"); s.zero=NoSpace("aa oo ue ai ui ao ou an en ay uf er"); s.valid=true; }
  else if(name=="microsoft"){ s.special={{'v','i','u'}}; s.finals=NoSpace("a o e i u y l z v k b q x t t j f n p h g ; s w w o c m r d d s y"); s.zero=NoSpace("oa oo oe ol oz ok ob oj of oh og or"); s.valid=true; }
  return s;
}
inline bool DoubleCodeSyllable(const std::string& syl,const DoubleScheme& sch,std::string& code){
  if(!sch.valid||sch.finals.size()!=33||sch.zero.size()!=24)return false;
  for(int i=0;i<12;++i) if(syl==kZeroNames[i]){ code=sch.zero.substr(static_cast<size_t>(i*2),2); return true; }
  char ini=0;std::string fin;
  if(syl.rfind("zh",0)==0){ ini=sch.special[0]; fin=syl.substr(2); }
  else if(syl.rfind("ch",0)==0){ ini=sch.special[1]; fin=syl.substr(2); }
  else if(syl.rfind("sh",0)==0){ ini=sch.special[2]; fin=syl.substr(2); }
  else { if(syl.size()<2)return false; ini=syl[0]; fin=syl.substr(1); }
  for(int i=0;i<33;++i) if(fin==kFinalNames[i]){ code.assign(1,ini); code.push_back(sch.finals[static_cast<size_t>(i)]); return true; }
  return false;
}
inline const std::vector<std::string>& PinyinSyllables(){
  static const std::vector<std::string> list=[](){
    static const char* raw=
      "a ai an ang ao ba bai ban bang bao bei ben beng bi bian biao bie bin bing bo bu "
      "ca cai can cang cao ce cen ceng cha chai chan chang chao che chen cheng chi chong chou chu chua chuai chuan chuang chui chun chuo ci cong cou cu cuan cui cun cuo "
      "da dai dan dang dao de dei den deng di dia dian diao die ding diu dong dou du duan dui dun duo "
      "e ei en eng er fa fan fang fei fen feng fo fou fu "
      "ga gai gan gang gao ge gei gen geng gong gou gu gua guai guan guang gui gun guo "
      "ha hai han hang hao he hei hen heng hong hou hu hua huai huan huang hui hun huo "
      "ji jia jian jiang jiao jie jin jing jiong jiu ju juan jue jun "
      "ka kai kan kang kao ke ken keng kong kou ku kua kuai kuan kuang kui kun kuo "
      "la lai lan lang lao le lei leng li lia lian liang liao lie lin ling liu lo long lou lu luan lun luo lv lve "
      "ma mai man mang mao me mei men meng mi mian miao mie min ming miu mo mou mu "
      "na nai nan nang nao ne nei nen neng ni nian niang niao nie nin ning niu nong nou nu nuan nuo nv nve "
      "o ou pa pai pan pang pao pei pen peng pi pian piao pie pin ping po pou pu "
      "qi qia qian qiang qiao qie qin qing qiong qiu qu quan que qun "
      "ran rang rao re ren reng ri rong rou ru rua ruan rui run ruo "
      "sa sai san sang sao se sen seng sha shai shan shang shao she shen sheng shi shou shu shua shuai shuan shuang shui shun shuo si song sou su suan sui sun suo "
      "ta tai tan tang tao te teng ti tian tiao tie ting tong tou tu tuan tui tun tuo "
      "wa wai wan wang wei wen weng wo wu "
      "xi xia xian xiang xiao xie xin xing xiong xiu xu xuan xue xun "
      "ya yan yang yao ye yi yin ying yo yong you yu yuan yue yun "
      "za zai zan zang zao ze zei zen zeng zha zhai zhan zhang zhao zhe zhen zheng zhi zhong zhou zhu zhua zhuai zhuan zhuang zhui zhun zhuo zi zong zou zu zuan zui zun zuo";
    std::vector<std::string> out; std::string cur;
    for(const char* p=raw;;++p){ if(*p==' '||*p==0){ if(!cur.empty()){ out.push_back(cur); cur.clear(); } if(*p==0)break; } else cur+=*p; }
    return out;
  }();
  return list;
}
struct DoubleTables {
  DoubleScheme scheme;
  std::map<std::string,std::vector<std::string>> inv;
};
inline std::shared_ptr<DoubleTables> BuildDoubleTables(const DoubleScheme& sch){
  auto t=std::make_shared<DoubleTables>(); t->scheme=sch;
  if(!sch.valid)return t;
  for(const auto& syl:PinyinSyllables()){
    std::string code;
    if(DoubleCodeSyllable(syl,sch,code)){
      auto& v=t->inv[code];
      if(std::find(v.begin(),v.end(),syl)==v.end())v.push_back(syl);
    }
  }
  return t;
}
// Returns all plausible full-pinyin translations of raw double-pinyin keys.
inline std::vector<std::string> TranslateDoubleAll(const std::string& raw,const DoubleTables& t,size_t limit=16){
  std::vector<std::string> out{std::string()};
  if(!t.scheme.valid)return {raw};
  for(size_t i=0;i<raw.size()&&out.size()<limit;){
    if(i+1>=raw.size()){ out.back().push_back(raw[i]); break; }   // trailing lone key stays literal
    const auto chunk=raw.substr(i,2);
    auto it=t.inv.find(chunk);
    if(it==t.inv.end()||it->second.empty()){
      // Unknown pair: keep remaining keys verbatim so the core still sees a
      // composition (and so backspacing recovers).
      for(auto& s:out)s+=raw.substr(i);
      i=raw.size();
      break;
    }
    const auto& opts=it->second;
    if(opts.size()==1){ for(auto& s:out)s+=opts[0]; }
    else{
      std::vector<std::string> next;
      for(const auto& prefix:out){
        for(const auto& o:opts){
          if(next.size()>=limit)break;
          next.push_back(prefix+o);
        }
      }
      out.swap(next);
    }
    i+=2;
  }
  if(out.empty())out.push_back(raw);
  std::sort(out.begin(),out.end());
  out.erase(std::unique(out.begin(),out.end()),out.end());
  return out;
}

// ---------------------------------------------------------------- dates
struct DateParts { int year=2026,month=1,day=1,hour=0,minute=0,second=0,weekday=0; };
inline DateParts NowParts(){
  SYSTEMTIME st{}; GetLocalTime(&st);
  DateParts p; p.year=st.wYear;p.month=st.wMonth;p.day=st.wDay;p.hour=st.wHour;p.minute=st.wMinute;p.second=st.wSecond;p.weekday=st.wDayOfWeek%7;
  return p;
}
inline bool ShiftDay(const DateParts& p,int delta,DateParts& out){
  SYSTEMTIME st{}; st.wYear=static_cast<WORD>(p.year);st.wMonth=static_cast<WORD>(p.month);st.wDay=static_cast<WORD>(p.day);
  FILETIME ft{};
  if(!SystemTimeToFileTime(&st,&ft))return false;
  ULARGE_INTEGER u; u.LowPart=ft.dwLowDateTime; u.HighPart=ft.dwHighDateTime;
  const int64_t ticks=static_cast<int64_t>(u.QuadPart)+static_cast<int64_t>(delta)*864000000000LL;
  if(ticks<0)return false;
  u.QuadPart=static_cast<ULONGLONG>(ticks);
  ft.dwLowDateTime=u.LowPart; ft.dwHighDateTime=u.HighPart;
  SYSTEMTIME o{};
  if(!FileTimeToSystemTime(&ft,&o))return false;
  out=p; out.year=o.wYear;out.month=o.wMonth;out.day=o.wDay;out.weekday=o.wDayOfWeek%7;
  return true;
}
inline std::vector<std::wstring> DateCandidates(){
  const DateParts p=NowParts();
  static const wchar_t* wd[7]={L"日",L"一",L"二",L"三",L"四",L"五",L"六"};
  wchar_t buf[96];
  std::vector<std::wstring> out;
  auto add=[&](const wchar_t* fmt,auto... args){ if(swprintf(buf,96,fmt,args...)>0)out.emplace_back(buf); };
  add(L"%04d年%d月%d日",p.year,p.month,p.day);
  add(L"%04d-%02d-%02d",p.year,p.month,p.day);
  add(L"%04d/%02d/%02d",p.year,p.month,p.day);
  add(L"今天 %04d年%d月%d日",p.year,p.month,p.day);
  DateParts tomorrow,yesterday;
  if(ShiftDay(p,1,tomorrow))add(L"明天 %04d年%d月%d日",tomorrow.year,tomorrow.month,tomorrow.day);
  if(ShiftDay(p,-1,yesterday))add(L"昨天 %04d年%d月%d日",yesterday.year,yesterday.month,yesterday.day);
  add(L"%04d年%d月%d日 星期%s",p.year,p.month,p.day,wd[p.weekday]);
  add(L"星期%s",wd[p.weekday]);
  add(L"%04d年%02d月%02d日",p.year,p.month,p.day);
  return out;
}
inline std::vector<std::wstring> TimeCandidates(){
  const DateParts p=NowParts();
  wchar_t buf[96];
  std::vector<std::wstring> out;
  auto add=[&](const wchar_t* fmt,auto... args){ if(swprintf(buf,96,fmt,args...)>0)out.emplace_back(buf); };
  add(L"%02d:%02d:%02d",p.hour,p.minute,p.second);
  add(L"%02d:%02d",p.hour,p.minute);
  add(L"%04d-%02d-%02d %02d:%02d:%02d",p.year,p.month,p.day,p.hour,p.minute,p.second);
  add(L"%04d-%02d-%02d %02d:%02d",p.year,p.month,p.day,p.hour,p.minute);
  add(L"%04d年%d月%d日 %02d:%02d",p.year,p.month,p.day,p.hour,p.minute);
  add(L"%04d年%d月%d日 %02d时%02d分",p.year,p.month,p.day,p.hour,p.minute);
  const int h12=p.hour%12==0?12:p.hour%12;
  add(L"%s%d:%02d",p.hour<12?L"上午":L"下午",h12,p.minute);
  return out;
}

// ---------------------------------------------------------------- calculator
namespace calc {
inline std::string FormatNum(double v,int sig=9){
  if(!std::isfinite(v))return {};
  if(std::fabs(v)<1e-12)v=0;
  char buf[64];
  if(v!=0&&(std::fabs(v)>=1e15||std::fabs(v)<1e-6))std::snprintf(buf,sizeof buf,"%.*g",6,v);
  else if(std::fabs(v)>=1e6){
    int dec=static_cast<int>(std::ceil(sig-1-std::log10(std::fabs(v))));
    if(dec<0)dec=0; if(dec>9)dec=9;
    std::snprintf(buf,sizeof buf,"%.*f",dec,v);
    std::string t(buf);
    const size_t dot=t.find('.');
    if(dot!=std::string::npos){
      size_t end=t.size(); while(end>dot+1&&t[end-1]=='0')--end;
      if(end==dot+1)--end;
      t.erase(end);
    }
    if(t=="-0")t="0";
    return t;
  }
  else std::snprintf(buf,sizeof buf,"%.*g",sig,v);
  std::string s(buf);
  if(s=="-0")s="0";
  return s;
}
struct UnitDef { const char* token; int cat; double factor; const wchar_t* label; };
inline const std::vector<UnitDef>& Units(){
  static const std::vector<UnitDef> u={
    {"km",0,1000.0,L"公里"},{"m",0,1.0,L"米"},{"cm",0,0.01,L"厘米"},{"mm",0,0.001,L"毫米"},
    {"mi",0,1609.344,L"英里"},{"mile",0,1609.344,L"英里"},{"li",0,500.0,L"里"},{"ft",0,0.3048,L"英尺"},
    {"foot",0,0.3048,L"英尺"},{"in",0,0.0254,L"英寸"},{"inch",0,0.0254,L"英寸"},{"yd",0,0.9144,L"码"},{"yard",0,0.9144,L"码"},
    {"kg",1,1.0,L"千克"},{"g",1,0.001,L"克"},{"jin",1,0.5,L"斤"},{"liang",1,0.05,L"两"},{"lb",1,0.45359237,L"磅"},
    {"lbs",1,0.45359237,L"磅"},{"pound",1,0.45359237,L"磅"},{"oz",1,0.028349523125,L"盎司"},{"t",1,1000.0,L"吨"},{"ton",1,1000.0,L"吨"},
    {"c",2,1.0,L"摄氏度"},{"f",2,1.0,L"华氏度"},{"k",2,1.0,L"开尔文"},
    {"b",3,1.0,L"B"},{"kb",3,1024.0,L"KB"},{"mb",3,1048576.0,L"MB"},{"gb",3,1073741824.0,L"GB"},{"tb",3,1099511627776.0,L"TB"},
    {"ms",4,0.001,L"毫秒"},{"s",4,1.0,L"秒"},{"sec",4,1.0,L"秒"},{"min",4,60.0,L"分钟"},{"h",4,3600.0,L"小时"},{"hr",4,3600.0,L"小时"},{"hour",4,3600.0,L"小时"},{"day",4,86400.0,L"天"}
  };
  return u;
}
inline const UnitDef* FindUnit(const std::string& tok){
  for(const auto& u:Units()) if(tok==u.token)return &u;
  return nullptr;
}
inline std::string Lower(const std::string& s){ return AsciiLower(s); }
inline std::vector<std::wstring> Convert(const std::string& expr){
  // expr: number + optional unit suffix (letters), optional surrounding spaces.
  std::vector<std::wstring> out;
  const auto s=TrimAscii(expr);
  if(s.empty())return out;
  size_t i=0;
  while(i<s.size()&&s[i]==' ')++i;
  const size_t numStart=i;
  bool dot=false,any=false;
  while(i<s.size()){
    const char c=s[i];
    if(c>='0'&&c<='9'){any=true;++i;}
    else if(c=='.'&&!dot){dot=true;++i;}
    else break;
  }
  if(!any)return out;
  double v=0;
  if(!ParseDoubleAscii(s.substr(numStart,i-numStart),v))return out;
  size_t uStart=i;
  while(i<s.size()&&s[i]!=' ')++i;
  const std::string unitTok=Lower(s.substr(uStart,i-uStart));
  while(i<s.size()&&s[i]==' ')++i;
  if(i!=s.size())return out;
  if(unitTok.empty()){ out.push_back(Widen(FormatNum(v))); return out; }
  const UnitDef* from=FindUnit(unitTok);
  if(!from)return out;
  if(from->cat==2){
    const double c=(unitTok=="f")?(v-32.0)*5.0/9.0:((unitTok=="k")?v-273.15:v);
    struct T{const char* tok;double val;const wchar_t* label;};
    const T all[3]={{"c",c,L"摄氏度"},{"f",c*9.0/5.0+32.0,L"华氏度"},{"k",c+273.15,L"开尔文"}};
    for(const auto& t:all){
      if(unitTok==t.tok)continue;
      auto ns=FormatNum(t.val); if(ns.empty()||!std::isfinite(t.val))continue;
      wchar_t buf[96]; swprintf(buf,96,L"%hs %ls",ns.c_str(),t.label);
      out.push_back(buf);
    }
    return out;
  }
  const double base=v*from->factor;
  for(const auto& t:Units()){
    if(t.cat!=from->cat)continue;
    if(std::string(t.token)==from->token)continue;
    // Skip alias spellings of the source unit and duplicate labels already produced.
    if(t.factor==from->factor&&std::wstring(t.label)==std::wstring(from->label))continue;
    const double val=base/t.factor;
    auto ns=FormatNum(val); if(ns.empty()||!std::isfinite(val))continue;
    wchar_t buf[96]; swprintf(buf,96,L"%hs %ls",ns.c_str(),t.label);
    if(std::find(out.begin(),out.end(),buf)==out.end())out.push_back(buf);
  }
  return out;
}
// Recursive-descent arithmetic. Rejects unit suffixes in compound expressions.
struct Parser {
  const std::string& s; size_t i=0; bool ok=true; int depth=0;
  explicit Parser(const std::string& src):s(src){}
  void ws(){ while(i<s.size()&&s[i]==' ')++i; }
  double expr(){ double v=term(); while(ok){ ws(); if(i<s.size()&&(s[i]=='+'||s[i]=='-')){ const char op=s[i++]; const double r=term(); if(!ok)return 0; v=op=='+'?v+r:v-r; } else break; } return v; }
  double term(){ double v=unary(); while(ok){ ws(); if(i<s.size()&&(s[i]=='*'||s[i]=='/')){ const char op=s[i++]; const double r=unary(); if(!ok)return 0; if(op=='/'&&r==0){ok=false;return 0;} v=op=='*'?v*r:v/r; } else break; } return v; }
  double unary(){ ws(); if(i<s.size()&&(s[i]=='+'||s[i]=='-')){ const char c=s[i++]; const double v=unary(); return c=='-'?-v:v; } return postfix(); }
  double postfix(){ double v=primary(); while(ok){ ws(); if(i<s.size()&&s[i]=='%'){ ++i; v/=100.0; } else break; } return v; }
  double primary(){
    if(++depth>32){ ok=false; --depth; return 0; }
    ws();
    double v=0;
    if(i<s.size()&&s[i]=='('){ ++i; v=expr(); ws(); if(i>=s.size()||s[i]!=')'){ok=false;} else ++i; }
    else {
      const size_t start=i; bool dot=false,any=false;
      while(i<s.size()){
        const char c=s[i];
        if(c>='0'&&c<='9'){any=true;++i;}
        else if(c=='.'&&!dot){dot=true;++i;}
        else break;
      }
      if(!any||!ParseDoubleAscii(s.substr(start,i-start),v)){ ok=false; }
    }
    --depth;
    return v;
  }
};
inline bool IsQuantity(const std::string& s){ // number + letters only
  size_t i=0;
  while(i<s.size()&&s[i]==' ')++i;
  bool any=false,dot=false;
  while(i<s.size()){
    const char c=s[i];
    if(c>='0'&&c<='9'){any=true;++i;}
    else if(c=='.'&&!dot){dot=true;++i;}
    else break;
  }
  if(!any)return false;
  while(i<s.size()&&((s[i]>='a'&&s[i]<='z')||(s[i]>='A'&&s[i]<='Z')))++i;
  while(i<s.size()&&s[i]==' ')++i;
  return i==s.size();
}
inline std::vector<std::wstring> Candidates(const std::string& expr){
  const auto s=TrimAscii(AsciiLower(expr));
  if(s.empty()||s.size()>120)return {};
  if(IsQuantity(s))return Convert(s);
  for(char c:s) if(!((c>='0'&&c<='9')||c=='+'||c=='-'||c=='*'||c=='/'||c=='('||c==')'||c=='.'||c=='%'||c==' '))return {};
  Parser p(s);
  const double v=p.expr();
  p.ws();
  if(!p.ok||p.i!=s.size()||!std::isfinite(v))return {};
  auto ns=FormatNum(v,12);
  if(ns.empty())return {};
  return {Widen(ns)};
}
} // namespace calc

// ---------------------------------------------------------------- minimal JSON
struct JVal {
  enum T { Nul, Str, Num, Bool, Arr, Obj } t=Nul;
  std::string s; std::vector<JVal> a; std::vector<std::pair<std::string,JVal>> o;
  const JVal* get(const char* k) const {
    if(t!=Obj)return nullptr;
    for(const auto& kv:o) if(kv.first==k)return &kv.second;
    return nullptr;
  }
};
inline void JSkip(const std::string& s,size_t& i){ while(i<s.size()&&(s[i]==' '||s[i]=='\t'||s[i]=='\r'||s[i]=='\n'))++i; }
inline void JPutUtf8(std::string& out,unsigned cp){
  if(cp<0x80){ out.push_back(static_cast<char>(cp)); }
  else if(cp<0x800){ out.push_back(static_cast<char>(0xC0|(cp>>6))); out.push_back(static_cast<char>(0x80|(cp&0x3F))); }
  else { out.push_back(static_cast<char>(0xE0|(cp>>12))); out.push_back(static_cast<char>(0x80|((cp>>6)&0x3F))); out.push_back(static_cast<char>(0x80|(cp&0x3F))); }
}
inline bool JString(const std::string& s,size_t& i,std::string& out){
  out.clear();
  if(i>=s.size()||s[i]!='"')return false;
  ++i;
  while(i<s.size()){
    const unsigned char c=static_cast<unsigned char>(s[i++]);
    if(c=='"')return true;
    if(c=='\\'){
      if(i>=s.size())return false;
      const char e=s[i++];
      switch(e){
        case '"':out.push_back('"');break; case '\\':out.push_back('\\');break; case '/':out.push_back('/');break;
        case 'b':out.push_back('\b');break; case 'f':out.push_back('\f');break; case 'n':out.push_back('\n');break;
        case 'r':out.push_back('\r');break; case 't':out.push_back('\t');break;
        case 'u':{
          if(i+4>s.size())return false;
          unsigned cp=0;
          for(int k=0;k<4;++k){ const char h=s[i++]; cp<<=4; if(h>='0'&&h<='9')cp|=(h-'0'); else if(h>='a'&&h<='f')cp|=(h-'a'+10); else if(h>='A'&&h<='F')cp|=(h-'A'+10); else return false; }
          if(cp>=0xD800&&cp<=0xDBFF&&i+6<=s.size()&&s[i]=='\\'&&s[i+1]=='u'){
            unsigned lo=0; bool ok=true;
            for(int k=0;k<4;++k){ const char h=s[i+2+k]; lo<<=4; if(h>='0'&&h<='9')lo|=(h-'0'); else if(h>='a'&&h<='f')lo|=(h-'a'+10); else if(h>='A'&&h<='F')lo|=(h-'A'+10); else {ok=false;break;} }
            if(ok&&lo>=0xDC00&&lo<=0xDFFF){ cp=0x10000+((cp-0xD800)<<10)+(lo-0xDC00); i+=6; }
          }
          JPutUtf8(out,cp);break;
        }
        default:return false;
      }
    } else out.push_back(static_cast<char>(c));
  }
  return false;
}
inline bool JValue(const std::string& s,size_t& i,JVal& out,int depth){
  if(depth>24)return false;
  JSkip(s,i);
  if(i>=s.size())return false;
  const char c=s[i];
  if(c=='"'){ out.t=JVal::Str; return JString(s,i,out.s); }
  if(c=='{'){
    out.t=JVal::Obj; ++i; JSkip(s,i);
    if(i<s.size()&&s[i]=='}'){++i;return true;}
    while(i<s.size()){
      JSkip(s,i); std::string k; if(!JString(s,i,k))return false;
      JSkip(s,i); if(i>=s.size()||s[i]!=':')return false; ++i;
      JVal v; if(!JValue(s,i,v,depth+1))return false;
      out.o.emplace_back(std::move(k),std::move(v));
      JSkip(s,i); if(i<s.size()&&s[i]==','){++i;continue;} if(i<s.size()&&s[i]=='}'){++i;return true;} return false;
    }
    return false;
  }
  if(c=='['){
    out.t=JVal::Arr; ++i; JSkip(s,i);
    if(i<s.size()&&s[i]==']'){++i;return true;}
    while(i<s.size()){
      JVal v; if(!JValue(s,i,v,depth+1))return false; out.a.push_back(std::move(v));
      JSkip(s,i); if(i<s.size()&&s[i]==','){++i;continue;} if(i<s.size()&&s[i]==']'){++i;return true;} return false;
    }
    return false;
  }
  if(s.compare(i,4,"true")==0){ out.t=JVal::Bool; out.s="true"; i+=4; return true; }
  if(s.compare(i,5,"false")==0){ out.t=JVal::Bool; out.s="false"; i+=5; return true; }
  if(s.compare(i,4,"null")==0){ out.t=JVal::Nul; i+=4; return true; }
  {
    size_t j=i; if(j<s.size()&&(s[j]=='-'||s[j]=='+'))++j;
    bool any=false;
    while(j<s.size()&&((s[j]>='0'&&s[j]<='9')||s[j]=='.'||s[j]=='e'||s[j]=='E'||s[j]=='-'||s[j]=='+')){ if(s[j]>='0'&&s[j]<='9')any=true; ++j; }
    if(!any)return false;
    out.t=JVal::Num; out.s=s.substr(i,j-i); i=j; return true;
  }
}

// ---------------------------------------------------------------- store
inline auto ParsePhrases(const std::string* text){return ParsePhraseRows(text,48);}
struct ConfirmedIndex {
  std::array<std::vector<PhraseRow>,97> buckets;
  explicit ConfirmedIndex(const std::string* data){
    for(auto& row:ParsePhraseRows(data,96))buckets[row.code.size()].push_back(std::move(row));
  }
  // Longest exact span first. Respect the engine's syllable boundaries
  // and require one Han character per syllable before splicing a phrase.
  std::wstring within(const std::string& code,const std::wstring& parts,const std::wstring& lead)const{
    if(code.size()<8 || code.size()>96 || lead.size()<4 || lead.size()>32)return {};
    std::array<size_t,33> cut{};
    size_t n=0,j=0;
    for(auto c:parts){
      if(c==' '){
        if(n>=31 || j==cut[n])return {};
        cut[++n]=j;
      }else if(j>=code.size() || c!=code[j++])return {};
    }
    if(j!=code.size() || ++n!=lead.size())return {};
    cut[n]=j;
#ifdef SUPERASSIST_ENGINE_RANK_V3
    auto composed=lead;
    uint64_t claimed=0;
#endif
    for(size_t len=n-1;len>=3;--len){
      for(size_t i=0;i+len<=n;++i){
        size_t size=cut[i+len]-cut[i];
        if(size<7)continue;
        for(const auto& row:buckets[size]){
          if(row.text.size()!=3*len || code.compare(cut[i],size,row.code))continue;
          auto word=Widen(row.text);
          if(word.size()!=len)continue;
#ifdef SUPERASSIST_ENGINE_RANK_V3
          // A longer or more recent confirmed span owns its whole range.
          const auto mask=((uint64_t(1)<<len)-1)<<i;
          if(!(claimed&mask)){composed.replace(i,len,word);claimed|=mask;}
          break;
#else
          if(!lead.compare(i,len,word))return {};
          auto out=lead;out.replace(i,len,word);return out;
#endif
        }
      }
    }
#ifdef SUPERASSIST_ENGINE_RANK_V3
    if(composed!=lead)return composed;
#endif
    return {};
  }
  // Compare only stored spellings one key longer. Do not enumerate or
  // decode hypothetical insertions in the foreground.
  std::vector<std::string> lookup(const std::string& code,bool& missing,const std::string** matched=nullptr,bool* ambiguous=nullptr)const{
    if(ambiguous)*ambiguous=false;
    if(matched)*matched=nullptr;
    std::vector<std::string> words;
    missing=false;
    if(code.size()<2 || code.size()>96)return words;
    for(const auto& row:buckets[code.size()])if(row.code==code){
      words.push_back(row.text);if(words.size()==3)break;
    }
    if(!words.empty() || code.size()<4 || code.size()==96)return words;
#ifdef SUPERASSIST_ENGINE_RANK_V3
    // Only a unique internal transposition in an already confirmed phrase.
    if(code.size()>=8){
      for(const auto& row:buckets[code.size()]){
        size_t i=0;
        while(i<code.size() && code[i]==row.code[i])++i;
        if(!i || i+1>=code.size() || row.code[i]!=code[i+1] || row.code[i+1]!=code[i] ||
           code.compare(i+2,std::string::npos,row.code,i+2,std::string::npos))continue;
        if(!words.empty() && (!matched || !*matched || **matched!=row.code))return {};
        if(!words.empty() && row.text!=words.front() && ambiguous)*ambiguous=true;
      if(words.empty()){words.push_back(row.text);if(matched)*matched=&row.code;}
        missing=true;
      }
    }
#endif
    for(const auto& row:buckets[code.size()+1]){
      size_t i=0;
      while(i<code.size() && code[i]==row.code[i])++i;
      if(code.compare(i,std::string::npos,row.code,i+1,std::string::npos))continue;
#ifdef SUPERASSIST_ENGINE_RANK_V3
      if(!words.empty() && (!matched || !*matched || **matched!=row.code))return {};
      if(!words.empty() && row.text!=words.front() && ambiguous)*ambiguous=true;
      if(words.empty()){words.push_back(row.text);if(matched)*matched=&row.code;}
      missing=true;
#else
      missing=true;
      words.push_back(row.text);break;
#endif
    }
    return words;
  }
};
struct Store {
  struct DictRow { std::string code; std::string text; double weight=1.0; };
  std::mutex mu;
  // Used only by the negotiated private engine. A separate writer merges
  // durable changes with other processes while this view serves hot reads.
  bool memoryOnly=false;
  std::vector<PhraseRow> inFlight; // rank thread only, volatile exact matches
  std::shared_ptr<const ConfirmedIndex> overlay;
  void refreshHistory(unsigned mask=7){
    std::lock_guard<std::mutex> lock(mu);
    if(mask&1){overlay.reset();slots.erase("confirmed");}
    if(mask&2)personalLoaded=dirtyPersonal=false;
    if(mask&4)corrLoaded=dirtyCorr=false;
  }
  struct Slot{ ULONGLONG nextCheck=0; uint64_t stamp=0,size=0; bool ok=false; std::shared_ptr<const void> value; };
  std::map<std::string,Slot> slots;

  // history state (guarded by mu)
  std::shared_ptr<const std::vector<HistPair>> personal_;
  bool personalLoaded=false,dirtyPersonal=false;
  uint64_t personalStamp=0,personalSize=0;
  std::shared_ptr<const std::vector<CorrPair>> corrections_;
  bool corrLoaded=false,dirtyCorr=false;
  uint64_t corrStamp=0,corrSize=0;
  ULONGLONG lastFlush=0;
  static constexpr ULONGLONG kFlushInterval=250;

  template <class T,class F> std::shared_ptr<const T> Cached(const char* key,const std::wstring& path,uint64_t maxBytes,F parse){
    uint64_t stamp=0,size=0;
    auto& slot=slots[std::string(key)];
    const auto now=GetTickCount64();
    if(slot.value && now<slot.nextCheck)return std::static_pointer_cast<const T>(slot.value);
    slot.nextCheck=now+200;
    const bool exists=FileStamp(path,stamp,size,maxBytes);
    if(!exists && !slot.ok && slot.value)return std::static_pointer_cast<const T>(slot.value);
    if(exists&&slot.ok&&slot.stamp==stamp&&slot.size==size&&slot.value)
      return std::static_pointer_cast<const T>(slot.value);
    std::string text; bool have=false;
    if(exists) have=ReadFileLimited(path,maxBytes,text);
    std::shared_ptr<const T> value=std::make_shared<const T>(parse(have?&text:nullptr));
    slot.ok=have; slot.stamp=stamp; slot.size=size; slot.value=value;
    return value;
  }

  std::shared_ptr<const ConfirmedIndex> confirmed(){
    std::lock_guard<std::mutex> lock(mu);
    if(overlay)return overlay;
    return Cached<ConfirmedIndex>("confirmed",RootFile(L"confirmed-phrases.tsv"),256u<<10,
      [](const std::string* data){return ConfirmedIndex(data);});
  }
  bool confirmPhrase(const std::string& code,const std::string& word){
    if(code.size()<2 || code.size()>96 || !IsLowerCode(code))return false;
    if(memoryOnly){
      auto index=std::make_shared<ConfirmedIndex>(*confirmed());
      auto& rows=index->buckets[code.size()];
      unsigned count=0;
      rows.erase(std::remove_if(rows.begin(),rows.end(),[&](const PhraseRow& r){
        return r.code==code && (r.text==word || ++count>2);
      }),rows.end());
      rows.insert(rows.begin(),{code,word});
      overlay=index;
      return true;
    }
    std::lock_guard<std::mutex> lock(mu);
    const auto path=RootFile(L"confirmed-phrases.tsv");
    if(path.empty())return false;
    struct Guard{HANDLE h;~Guard(){if(h!=INVALID_HANDLE_VALUE)CloseHandle(h);}};
    Guard guard{CreateFileW((path+L".lock").c_str(),GENERIC_WRITE|DELETE,0,nullptr,OPEN_ALWAYS,
                            FILE_ATTRIBUTE_TEMPORARY|FILE_FLAG_DELETE_ON_CLOSE,nullptr)};
    if(guard.h==INVALID_HANDLE_VALUE)return false;
    std::string old;
    if(!ReadFileLimited(path,256u<<10,old) && GetFileAttributesW(path.c_str())!=INVALID_FILE_ATTRIBUTES)return false;
    std::string data=code+"\t"+word+"\n";
    size_t count=1,same=1;
    for(const auto& row:ParsePhraseRows(&old,96)){
      if(row.code==code){
        if(row.text==word || same>=3)continue;
        ++same;
      }
      data+=row.code+"\t"+row.text+"\n";
      if(++count==512)break;
    }
    if(data!=old && !WriteFileAtomic(path,data))return false;
    slots.erase("confirmed");return true;
  }
  Features features(){
    std::lock_guard<std::mutex> lock(mu);
    return *Cached<Features>("features",RootFile(L"input-features.ini"),65536,ParseFeatures);
  }
  AppSettings settings(){
    std::lock_guard<std::mutex> lock(mu);
    return *Cached<AppSettings>("settings",RootFile(L"settings.ini"),131072,ParseSettings);
  }
  std::vector<std::string> spellingGroups(){
    std::lock_guard<std::mutex> lock(mu);
    return Cached<SpellingConfig>("spelling",RootFile(L"spelling.pending.txt"),65536,ParseSpelling)->groups;
  }

  std::shared_ptr<const std::vector<PhraseRow>> phrases(){
    std::lock_guard<std::mutex> lock(mu);
    return Cached<std::vector<PhraseRow>>("phrases",RootFile(L"phrases.tsv"),4u<<20,ParsePhrases);
  }
  std::shared_ptr<const std::vector<UserRow>> userDict(){
    std::lock_guard<std::mutex> lock(mu);
    return Cached<std::vector<UserRow>>("userdict",RootFile(L"user-dict.tsv"),16u<<20,ParseUserDict);
  }
  std::shared_ptr<const std::vector<PinRow>> pins(){
    std::lock_guard<std::mutex> lock(mu);
    return Cached<std::vector<PinRow>>("pins",RootFile(L"pins.tsv"),8u<<20,ParsePins);
  }
  std::shared_ptr<const std::vector<std::string>> english(){
    std::lock_guard<std::mutex> lock(mu);
    return Cached<std::vector<std::string>>("english",ModuleFile(L"english.txt"),8u<<20,ParseEnglish);
  }
  std::shared_ptr<const std::vector<DictRow>> dict(const std::string& scheme){
    std::lock_guard<std::mutex> lock(mu);
    const wchar_t* file=scheme=="wubi"?L"wubi86.tsv":(scheme=="cangjie"?L"cangjie.tsv":(scheme=="quick"?L"quick.tsv":nullptr));
    const std::string key="dict:"+scheme;
    if(!file)return std::make_shared<const std::vector<DictRow>>();
    return Cached<std::vector<DictRow>>(key.c_str(),ModuleFile((std::wstring(L"dicts\\")+file).c_str()),32u<<20,ParseDict);
  }
  static std::vector<DictRow> ParseDict(const std::string* text){
    std::vector<DictRow> out;
    if(!text||text->size()>32u<<20)return out;
    const auto& t=*text;
    for(size_t a=0,b;a<t.size()&&out.size()<400000;a=b+1){
      b=t.find('\n',a); if(b==std::string::npos)b=t.size();
      auto row=t.substr(a,b-a);
      if(!row.empty()&&row.back()=='\r')row.pop_back();
      if(a==0&&row.size()>=3&&row.compare(0,3,"\xef\xbb\xbf")==0)row.erase(0,3);
      if(row.empty()||row[0]=='#')continue;
      const auto t1=row.find('\t'); if(t1==std::string::npos)continue;
      const auto t2=row.find('\t',t1+1);
      auto code=TrimAscii(row.substr(0,t1));
      auto txt=TrimAscii(row.substr(t1+1,t2==std::string::npos?std::string::npos:t2-t1-1));
      double w=1.0;
      if(t2!=std::string::npos){ const auto ws=TrimAscii(row.substr(t2+1)); if(!ws.empty()&&!ParseDoubleAscii(ws,w))w=1.0; }
      if(code.empty()||code.size()>64||txt.empty()||txt.size()>400||HasControl(code)||HasControl(txt))continue;
      if(Widen(txt).empty())continue;
      out.push_back({code,txt,w});
    }
    std::stable_sort(out.begin(),out.end(),[](const DictRow& x,const DictRow& y){
      if(x.code!=y.code)return x.code<y.code;
      return x.weight>y.weight;
    });
    return out;
  }
  static std::shared_ptr<DoubleTables> ParseCustomDouble(const std::string* text,const std::string& wantId);

  // Uniform accessor: builtin tables are process-cached by scheme name; the
  // custom scheme is cached on the JSON file stamp and re-read when it changes.
  std::shared_ptr<const DoubleTables> doubleTable(const std::string& scheme,const std::string& schemeId);

  // ---- histories
  static std::vector<HistPair> ParsePersonalAll(const std::string& text){
    std::vector<HistPair> out;
    for(size_t a=0,b;a<text.size()&&out.size()<5000;a=b+1){
      b=text.find('\n',a); if(b==std::string::npos)b=text.size();
      auto row=text.substr(a,b-a);
      if(!row.empty()&&row.back()=='\r')row.pop_back();
      if(row.empty()||row[0]=='#')continue;
      const auto t1=row.find('\t'); if(t1==std::string::npos)continue;
      const auto t2=row.find('\t',t1+1); if(t2==std::string::npos)continue;
      auto prev=row.substr(0,t1), next=row.substr(t1+1,t2-t1-1);
      uint64_t cnt=0; if(!ParseUIntAscii(TrimAscii(row.substr(t2+1)),cnt)||cnt==0)continue;
      if(next.empty()||prev.size()>200||next.size()>200)continue;
      out.push_back({prev,next,cnt});
    }
    std::sort(out.begin(),out.end(),[](const HistPair& x,const HistPair& y){ return x.count>y.count; });
    if(out.size()>4000)out.resize(4000);
    return out;
  }
  static std::vector<CorrPair> ParseCorrAll(const std::string& text){
    std::vector<CorrPair> out;
    for(size_t a=0,b;a<text.size()&&out.size()<5000;a=b+1){
      b=text.find('\n',a); if(b==std::string::npos)b=text.size();
      auto row=text.substr(a,b-a);
      if(!row.empty()&&row.back()=='\r')row.pop_back();
      if(row.empty()||row[0]=='#')continue;
      const auto t1=row.find('\t'); if(t1==std::string::npos)continue;
      const auto t2=row.find('\t',t1+1); if(t2==std::string::npos)continue;
      auto wrong=AsciiLower(TrimAscii(row.substr(0,t1))), right=TrimAscii(row.substr(t1+1,t2-t1-1));
      uint64_t cnt=0; if(!ParseUIntAscii(TrimAscii(row.substr(t2+1)),cnt)||cnt==0)continue;
      if(!IsLowerCode(wrong)||wrong.size()>44||right.empty()||right.size()>200||HasControl(right))continue;
      out.push_back({wrong,right,cnt});
    }
    std::sort(out.begin(),out.end(),[](const CorrPair& x,const CorrPair& y){ return x.count>y.count; });
    return out;
  }
  bool loadHistoryForMerge(bool personalTable){
    // Only called on a private Store under the cross-process writer lock.
    const auto path=RootFile(personalTable?L"personal-history.tsv":L"correction-history.tsv");
    std::string text;
    if(!ReadFileLimited(path,personalTable?4u<<20:2u<<20,text)){
      if(GetLastError()!=ERROR_FILE_NOT_FOUND || GetFileAttributesW(path.c_str())!=INVALID_FILE_ATTRIBUTES ||
         GetLastError()!=ERROR_FILE_NOT_FOUND)return false;
      text.clear();
    }
    if(personalTable){
      personal_=std::make_shared<const std::vector<HistPair>>(ParsePersonalAll(text));
      personalLoaded=true;
    }else{
      corrections_=std::make_shared<const std::vector<CorrPair>>(ParseCorrAll(text));
      corrLoaded=true;
    }
    return true;
  }
  void ensurePersonalLocked(){
    if(personalLoaded)return;
    personalLoaded=true;
    std::string text;
    uint64_t stamp=0,size=0;
    if(FileStamp(RootFile(L"personal-history.tsv"),stamp,size,4u<<20)&&ReadFileLimited(RootFile(L"personal-history.tsv"),4u<<20,text)){
      personalStamp=stamp;personalSize=size;
      personal_=std::make_shared<const std::vector<HistPair>>(ParsePersonalAll(text));
    } else personal_=std::make_shared<const std::vector<HistPair>>();
  }
  void ensureCorrLocked(){
    if(corrLoaded)return;
    corrLoaded=true;
    std::string text;
    uint64_t stamp=0,size=0;
    if(FileStamp(RootFile(L"correction-history.tsv"),stamp,size,2u<<20)&&ReadFileLimited(RootFile(L"correction-history.tsv"),2u<<20,text)){
      corrStamp=stamp;corrSize=size;
      corrections_=std::make_shared<const std::vector<CorrPair>>(ParseCorrAll(text));
    } else corrections_=std::make_shared<const std::vector<CorrPair>>();
  }
  static std::vector<HistPair> SerializeSet(const std::vector<HistPair>& rows){
    auto out=rows;
    std::stable_sort(out.begin(),out.end(),[](const HistPair& x,const HistPair& y){ return x.count>y.count; });
    if(out.size()>4000)out.resize(4000);
    return out;
  }
  void flushDueLocked(bool force){
    if(memoryOnly || (!dirtyPersonal&&!dirtyCorr))return;
    const ULONGLONG now=GetTickCount64();
    if(!force&&now<lastFlush+kFlushInterval)return;
    lastFlush=now;
    if(dirtyPersonal){
      ensurePersonalLocked();
      std::string data;
      auto rows=*personal_;
      std::stable_sort(rows.begin(),rows.end(),[](const HistPair& x,const HistPair& y){ return x.count>y.count; });
      if(rows.size()>4000)rows.resize(4000);
      for(const auto& r:rows){
        auto line=r.prev+"\t"+r.next+"\t"+std::to_string(r.count)+"\n";
        if(data.size()+line.size()>256u<<10)break;
        data+=line;
      }
      if(WriteFileAtomic(RootFile(L"personal-history.tsv"),data)){
        dirtyPersonal=false;
        uint64_t st=0,sz=0; if(FileStamp(RootFile(L"personal-history.tsv"),st,sz,4u<<20)){personalStamp=st;personalSize=sz;}
      }
    }
    if(dirtyCorr){
      ensureCorrLocked();
      std::string data;
      auto rows=*corrections_;
      std::stable_sort(rows.begin(),rows.end(),[](const CorrPair& x,const CorrPair& y){ return x.count>y.count; });
      if(rows.size()>1000)rows.resize(1000);
      for(const auto& r:rows){
        auto line=r.wrong+"\t"+r.right+"\t"+std::to_string(r.count)+"\n";
        if(data.size()+line.size()>128u<<10)break;
        data+=line;
      }
      if(WriteFileAtomic(RootFile(L"correction-history.tsv"),data)){
        dirtyCorr=false;
        uint64_t st=0,sz=0; if(FileStamp(RootFile(L"correction-history.tsv"),st,sz,2u<<20)){corrStamp=st;corrSize=sz;}
      }
    }
  }
  void tick(){ std::lock_guard<std::mutex> lock(mu); flushDueLocked(false); }
  void flush(){ std::lock_guard<std::mutex> lock(mu); flushDueLocked(true); }
  std::shared_ptr<const std::vector<HistPair>> personal(){
    std::lock_guard<std::mutex> lock(mu);
    flushDueLocked(false);
    ensurePersonalLocked();
    return personal_;
  }
  std::shared_ptr<const std::vector<CorrPair>> corrections(){
    std::lock_guard<std::mutex> lock(mu);
    flushDueLocked(false);
    ensureCorrLocked();
    return corrections_;
  }
  void learnPersonal(const std::string& prev,const std::string& next){
    if(next.empty()||next.size()>200||prev.size()>200||HasControl(next)||HasControl(prev))return;
    std::lock_guard<std::mutex> lock(mu);
    flushDueLocked(false);
    ensurePersonalLocked();
    auto rows=*personal_;
    auto bump=[&](const std::string& p){
      for(auto& r:rows) if(r.prev==p&&r.next==next){ if(r.count<1000000000)++r.count; return true; }
      return false;
    };
    if(!bump(prev))rows.push_back({prev,next,1});
    if(!prev.empty()&&!bump(""))rows.push_back({"",next,1});
    if(rows.size()>4000){
      std::stable_sort(rows.begin(),rows.end(),[](const HistPair& x,const HistPair& y){ return x.count>y.count; });
      rows.resize(4000);
    }
    personal_=std::make_shared<const std::vector<HistPair>>(rows);
    dirtyPersonal=true;
    flushDueLocked(false);
  }
  void learnCorrection(const std::string& wrong,const std::string& right){
    if(!IsLowerCode(wrong)||wrong.size()>44||right.empty()||right.size()>200||HasControl(right))return;
    std::lock_guard<std::mutex> lock(mu);
    flushDueLocked(false);
    ensureCorrLocked();
    auto rows=*corrections_;
    bool found=false;
    for(auto& r:rows) if(r.wrong==wrong&&r.right==right){ if(r.count<1000000000)++r.count; found=true; break; }
    if(!found)rows.push_back({wrong,right,1});
    corrections_=std::make_shared<const std::vector<CorrPair>>(rows);
    dirtyCorr=true;
    flushDueLocked(false);
  }
  std::string topCorrection(const std::string& wrong,uint64_t* count=nullptr){
    std::lock_guard<std::mutex> lock(mu);
    flushDueLocked(false);
    ensureCorrLocked();
    uint64_t best=0; std::string text;
    for(const auto& r:*corrections_) if(r.wrong==wrong&&r.count>best){best=r.count;text=r.right;}
    if(count)*count=best;
    return text;
  }
  static Store& Get(){ static Store* s=new Store(); return *s; }
};

inline std::shared_ptr<DoubleTables> Store::ParseCustomDouble(const std::string* text,const std::string& wantId){
  if(!text||text->size()>1u<<20)return nullptr;
  JVal root; { size_t i=0; if(!JValue(*text,i,root,0))return nullptr; }
  const JVal* arr=nullptr;
  if(root.t==JVal::Arr)arr=&root;
  else if(root.t==JVal::Obj){
    const JVal* s=root.get("schemes"); if(s&&s->t==JVal::Arr)arr=s;
  }
  auto build=[&](const JVal& o)->std::shared_ptr<DoubleTables>{
    if(o.t!=JVal::Obj)return nullptr;
    DoubleScheme sch; sch.valid=false;
    const JVal* id=o.get("id"); sch.id=(id&&id->t==JVal::Str)?id->s:wantId;
    const JVal* in=o.get("initials"); const JVal* fin=o.get("finals"); const JVal* zero=o.get("zero");
    if(!in||!fin||!zero||in->t!=JVal::Obj||fin->t!=JVal::Obj||zero->t!=JVal::Obj)return nullptr;
    auto one=[&](const JVal* obj,const char* key,char& out)->bool{
      const JVal* v=obj->get(key); if(!v||v->t!=JVal::Str||v->s.size()!=1)return false; out=v->s[0]; return true;
    };
    if(!one(in,"zh",sch.special[0])||!one(in,"ch",sch.special[1])||!one(in,"sh",sch.special[2]))return nullptr;
    for(char c:sch.special) if(c<'a'||c>'z')return nullptr;
    sch.finals.clear(); sch.zero.clear();
    for(int i=0;i<33;++i){ char c=0; if(!one(fin,kFinalNames[i],c))return nullptr; if(!((c>='a'&&c<='z')||c==';'))return nullptr; sch.finals.push_back(c); }
    for(int i=0;i<12;++i){ const JVal* v=zero->get(kZeroNames[i]); if(!v||v->t!=JVal::Str||v->s.size()!=2)return nullptr; for(char c:v->s) if(c<'a'||c>'z')return nullptr; sch.zero+=v->s; }
    sch.valid=true;
    return BuildDoubleTables(sch);
  };
  auto matches=[&](const JVal& o)->bool{
    if(o.t!=JVal::Obj)return false;
    const JVal* id=o.get("id");
    return id&&id->t==JVal::Str&&!wantId.empty()&&id->s==wantId;
  };
  if(arr){
    if(wantId.empty()){
      for(const auto& o:arr->a){ auto r=build(o); if(r)return r; }
    } else {
      for(const auto& o:arr->a) if(matches(o)){ auto r=build(o); if(r)return r; }
      // A renamed/edited entry: fall through to the first valid scheme.
      for(const auto& o:arr->a){ auto r=build(o); if(r)return r; }
    }
    return nullptr;
  }
  if(root.t==JVal::Obj)return build(root);
  return nullptr;
}
inline std::shared_ptr<const DoubleTables> Store::doubleTable(const std::string& scheme,const std::string& schemeId){
  if(scheme=="custom"){
    std::lock_guard<std::mutex> lock(mu);
    return Cached<DoubleTables>("double:custom",RootFile(L"custom-double-pinyin.json"),1u<<20,
      [&](const std::string* t){ auto p=ParseCustomDouble(t,schemeId); return p?*p:DoubleTables{}; });
  }
  static std::mutex tm;
  static std::map<std::string,std::shared_ptr<DoubleTables>> tables;
  if(!IsBuiltinDouble(scheme))return std::make_shared<DoubleTables>();
  std::lock_guard<std::mutex> lock(tm);
  auto& slot=tables[scheme];
  if(!slot)slot=BuildDoubleTables(BuiltinDoubleScheme(scheme));
  return slot;
}

// Forward declaration helper definitions that need dictionary parsing order.
inline std::vector<Store::DictRow> DictLookup(const std::vector<Store::DictRow>& rows,const std::string& code,size_t maxCount){
  std::vector<Store::DictRow> exact,prefix;
  if(code.empty()||rows.empty()||maxCount==0)return exact;
  auto it=std::lower_bound(rows.begin(),rows.end(),code,[](const Store::DictRow& r,const std::string& c){ return r.code<c; });
  for(;it!=rows.end();){
    if(it->code.size()<code.size()||it->code.compare(0,code.size(),code)!=0)break;
    if(it->code.size()==code.size())exact.push_back(*it); else prefix.push_back(*it);
    ++it;
    if(exact.size()+prefix.size()>600)break;
  }
  std::stable_sort(prefix.begin(),prefix.end(),[](const Store::DictRow& a,const Store::DictRow& b){ return a.weight>b.weight; });
  for(auto& r:prefix) if(exact.size()<maxCount)exact.push_back(r);
  if(exact.size()>maxCount)exact.resize(maxCount);
  return exact;
}

} // namespace superassist::recovery::intel
#endif
