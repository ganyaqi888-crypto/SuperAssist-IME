#pragma once
#include <array>
#include <cstdint>
#include <string>
#include <string_view>
#include <vector>
#include <windows.h>
#include <wincrypt.h>
#if defined(SUPERASSIST_DESKTOP) && (defined(SUPERASSIST_HABIT_TEST_ONLY) || defined(SUPERASSIST_ENABLE_CONFIRMED_HABITS))
#define SUPERASSIST_CORRECTION_WINDOW 1
#include "phrase_habits.h"
#endif

namespace superassist::recovery::correction {
using Digest=std::array<BYTE,32>;
struct Proof {
  std::uint64_t epoch=0;
  unsigned letters=0;
  Digest first{},alternative{};
  // Index into the immutable, original local table. A nonzero index
  // identifies one existing row, never an arbitrary selected word.
  unsigned local=0;
  bool repeat=false;
  std::array<DWORD,7> revision{};
};

#ifdef SUPERASSIST_CORRECTION_WINDOW
class Provider final {
  HCRYPTPROV h_=0;
 public:
  Provider(){CryptAcquireContextW(&h_,nullptr,nullptr,PROV_RSA_AES,CRYPT_VERIFYCONTEXT);}
  ~Provider(){if(h_)CryptReleaseContext(h_,0);}
  Provider(const Provider&)=delete;
  Provider& operator=(const Provider&)=delete;
  bool Seed(Digest& salt) const {return h_ && CryptGenRandom(h_,DWORD(salt.size()),salt.data());}
  bool Make(const Digest& salt,std::string_view code,std::wstring_view word,Digest& out) const {
    if(!h_ || code.empty() || code.size()>96 || word.empty() || word.size()>96)return false;
    HCRYPTHASH hash=0;DWORD n=DWORD(out.size());
    const BYTE count=BYTE(code.size());
    const bool ok=CryptCreateHash(h_,CALG_SHA_256,0,0,&hash) &&
      CryptHashData(hash,salt.data(),DWORD(salt.size()),0) &&
      CryptHashData(hash,&count,1,0) &&
      CryptHashData(hash,reinterpret_cast<const BYTE*>(code.data()),DWORD(code.size()),0) &&
      CryptHashData(hash,reinterpret_cast<const BYTE*>(word.data()),DWORD(word.size()*sizeof(wchar_t)),0) &&
      CryptGetHashParam(hash,HP_HASHVAL,out.data(),&n,0) && n==out.size();
    if(hash)CryptDestroyHash(hash);
    return ok;
  }
};

inline bool SafeText(std::wstring_view word){
  if(word.size()<2 || word.size()>96)return false;
  // No single-character inputs, identifiers, digits, controls or Latin text.
  for(wchar_t c:word)if(c<0x4e00 || c>0x9fff)return false;
  constexpr std::wstring_view blocked=L"隐私密证账码银卡毒淫嫖赌裸虐杀枪诈病药";
  if(word.find_first_of(blocked)!=std::wstring_view::npos)return false;
  constexpr std::wstring_view leads=L"辟谣怪癖性色情暴力害打伤刀死血黄奸操强骚成骗号身份址";
  if(leads.find(word.back())!=std::wstring_view::npos)return false;
  for(auto text:{L"地址",L"住址",L"邮箱",L"电话",L"手机号码",L"联系人",L"银行卡",L"支付",
                 L"转账",L"收款",L"个人信息",L"家庭住址",L"身份证",L"登录",L"账号",L"验证码",
                 L"口令",L"凭据",L"色情",L"暴力",L"诈骗",L"伤害",L"性别",L"性骚扰"})
    if(word.find(text)!=std::wstring_view::npos)return false;
  return true;
}

inline bool Revision(const std::filesystem::path& path,std::array<DWORD,7>& value){
  struct Scoped {
    HANDLE h;
    ~Scoped(){if(h!=INVALID_HANDLE_VALUE)CloseHandle(h);}
  } file{CreateFileW(path.c_str(),FILE_READ_ATTRIBUTES,FILE_SHARE_READ|FILE_SHARE_DELETE,
                     nullptr,OPEN_EXISTING,FILE_FLAG_OPEN_REPARSE_POINT,nullptr)};
  BY_HANDLE_FILE_INFORMATION info{};
  if(file.h==INVALID_HANDLE_VALUE || !GetFileInformationByHandle(file.h,&info) ||
     info.nNumberOfLinks!=1 || info.nFileSizeHigh || !info.nFileSizeLow || info.nFileSizeLow>65536 ||
     (info.dwFileAttributes&(FILE_ATTRIBUTE_REPARSE_POINT|FILE_ATTRIBUTE_DIRECTORY)))return false;
  value={info.dwVolumeSerialNumber,info.nFileIndexHigh,info.nFileIndexLow,info.ftLastWriteTime.dwHighDateTime,
         info.ftLastWriteTime.dwLowDateTime,info.nFileSizeLow,0};
  return true;
}

// Only the old, local-only approved inventory can be unlearned. A single
// candidate must own this spelling in the same file revision at both picks
// and inside the final lock. There is no waiting, retry or remote mutation.
inline bool SoleLocal(const std::filesystem::path& path,const phrase_detail::AllowedPair& incumbent,
                      habit::HabitEngine& engine,std::array<DWORD,7>& version){
  if(!Revision(path,version) || !phrase_detail::Load(path,engine,false))return false;
  std::array<DWORD,7> checked{};
  if(!Revision(path,checked) || checked!=version)return false;
  unsigned found=0;
  for(const auto& row:engine.Entries())if(row.code==incumbent.code){
    if(row.candidate!=incumbent.word || ++found!=1)return false;
    version.back()=DWORD(row.commitCount);
  }
  return found==1;
}
inline bool Original(std::string_view code,std::wstring_view first,Proof& proof){
  using namespace phrase_detail;
  if(!Contains(approved,code,{}))return true;
  auto* row=std::lower_bound(std::begin(approved),std::end(approved),code,
                             [](const auto& a,auto key){return a.code<key;});
  for(;row!=std::end(approved) && row->code==code;++row){
    wchar_t word[16]{};
    const int n=MultiByteToWideChar(CP_UTF8,MB_ERR_INVALID_CHARS,row->word.data(),int(row->word.size()),word,16);
    if(n>0 && std::wstring_view(word,n)==first){
      const auto folder=confirmed_detail::StoreDirectory(false);
      habit::HabitEngine engine;
      if(folder.empty() || !SoleLocal(folder/filename,*row,engine,proof.revision))return false;
      proof.local=unsigned(row-std::begin(approved))+1;
      return true;
    }
  }
  return false;
}
inline bool Unlearn(const Proof& proof){
  using namespace phrase_detail;
  if(!proof.local || proof.local>std::size(approved))return false;
  const auto& incumbent=approved[proof.local-1];
  if(Shard(incumbent.code))return false;
  const auto folder=confirmed_detail::StoreDirectory(false);
  if(folder.empty())return false;
  confirmed_detail::FileLock lock(folder,true,0);
  if(!lock)return false;
  const auto target=folder/filename;
  habit::HabitEngine current;
  std::array<DWORD,7> version{};
  if(!SoleLocal(target,incumbent,current,version) || version!=proof.revision)return false;
  habit::HabitEngine retained([]{return std::int64_t{0};});
  for(const auto& row:current.Entries()){
    if(row.code==incumbent.code)continue;
    for(std::uint64_t i=0;i<row.commitCount;++i)
      retained.Observe(schema,row.code,row.candidate,habit::EventType::Commit);
    if(retained.Count(schema,row.code,row.candidate)!=row.commitCount)return false;
  }
  const auto temp=folder/staging;
  if(GetFileAttributesW(temp.c_str())!=INVALID_FILE_ATTRIBUTES || GetLastError()!=ERROR_FILE_NOT_FOUND)return false;
  version.back()=0;
  std::array<DWORD,7> currentVersion{};
  if(!Revision(target,currentVersion) || currentVersion!=version)return false;
  return retained.SaveSnapshot(confirmed_detail::Utf8Path(target));
}
#endif

// At most one immediate correction. Two consecutive, explicit, fully
// acknowledged selections are required. Raw choices and sentence spelling
// never survive the TSF write. Focus changes and cancellation discard the
// salt and both opaque digests. An expired window is never consulted.
class Window final {
  Digest salt_{};
  Proof last_{};
  std::uint64_t epoch_=1,deadline_=0;
  bool active_=false,seeded_=false;
 public:
  Window()=default;
  Window(const Window&)=delete;
  Window& operator=(const Window&)=delete;
  ~Window(){Clear();}
  void Clear() noexcept {
    ++epoch_;
    SecureZeroMemory(salt_.data(),salt_.size());
    last_={};deadline_=0;active_=false;seeded_=false;
  }
#ifdef SUPERASSIST_CORRECTION_WINDOW
  void Expire() noexcept {if(deadline_ && GetTickCount64()>=deadline_)Clear();}
#ifdef SUPERASSIST_HABIT_TEST_ONLY
  void AdvanceForIsolatedTest() noexcept {deadline_=1;Expire();}
#endif
  Proof Reaffirm(std::string_view code,std::wstring_view word) noexcept {
    Expire();
    if(active_ && code.size()==last_.letters){
      Provider p;
      Digest check{};
      if(p.Make(salt_,code,word,check) && check==last_.alternative){
        Proof result=last_;
        result.epoch=++epoch_;
        result.repeat=true;
        return result;
      }
    }
    Clear();
    return {};
  }
  Proof Stage(std::string_view code,std::wstring_view first,std::wstring_view other) noexcept {
    try{
      Expire();
      if(code.size()>=2 && code.size()<=96 &&
         code.find_first_not_of("abcdefghijklmnopqrstuvwxyz")==std::string_view::npos &&
         !phrase_detail::Shard(code) &&
         first!=other && first.size()==other.size() && SafeText(first) && SafeText(other)){
        Provider p;
        Proof result{};
        if((seeded_ || p.Seed(salt_)) && Original(code,first,result) &&
           p.Make(salt_,code,first,result.first) && p.Make(salt_,code,other,result.alternative)){
          seeded_=true;
          result.letters=unsigned(code.size());result.epoch=++epoch_;
          if(!deadline_)deadline_=GetTickCount64()+30000;
          return result;
        }
      }
    }catch(...){}
    Clear();
    return {};
  }
  void Finish(const Proof& next,bool confirmed) noexcept {
    if(!next.epoch || next.epoch!=epoch_)return;
    if(!confirmed || !deadline_ || GetTickCount64()>=deadline_){Clear();return;}
    if(next.repeat)return; // Neither extend the window nor write again.
    const bool match=last_.letters==next.letters && last_.first==next.first &&
       last_.alternative==next.alternative && last_.local==next.local && last_.revision==next.revision;
    if(match && next.local){
      try{if(!Unlearn(next)){Clear();return;}}catch(...){Clear();return;}
    }
    active_=match;
    last_=next;
    deadline_=GetTickCount64()+30000;
  }
  void Apply(std::string_view code,std::vector<std::wstring>& page,std::vector<size_t>& order) noexcept {
    Expire();
    if(!active_ || code.size()!=last_.letters || page.size()<2 || order.size()!=page.size())return;
    Provider p;
    Digest check{};
    if(!p.Make(salt_,code,page[0],check) || check!=last_.first)return;
    for(size_t i=1;i<page.size();++i){
      if(!p.Make(salt_,code,page[i],check))return;
      if(check!=last_.alternative)continue;
      std::rotate(page.begin(),page.begin()+i,page.begin()+i+1);
      std::rotate(order.begin(),order.begin()+i,order.begin()+i+1);
      return;
    }
  }
#endif
};
}
