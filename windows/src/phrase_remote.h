#pragma once
#include "phrase_habits.h"
#include <array>
#include <atomic>
#include <cstring>
#include <memory>

namespace superassist::recovery::phrase_remote {
namespace fs=std::filesystem;
inline std::uint64_t Time(FILETIME ft) noexcept {
  return (std::uint64_t(ft.dwHighDateTime)<<32)|ft.dwLowDateTime;
}
inline std::uint64_t Now() noexcept {
  FILETIME ft{};
  GetSystemTimePreciseAsFileTime(&ft);
  return Time(ft);
}
inline bool Fresh(std::uint64_t stamp,std::uint64_t now) noexcept {
  constexpr auto week=std::uint64_t{7}*24*60*60*10000000;
  return stamp && now>=stamp && now-stamp<week;
}
inline bool Absent(const fs::path& file){
  if(GetFileAttributesW(file.c_str())!=INVALID_FILE_ATTRIBUTES)return false;
  return GetLastError()==ERROR_FILE_NOT_FOUND;
}
inline bool Marker(const fs::path& file,std::uint64_t& stamp){
  constexpr char expected[]="SUPERASSIST-PHRASE-1\n";
  struct Handle{
    HANDLE h;
    ~Handle(){if(h!=INVALID_HANDLE_VALUE)CloseHandle(h);}
  } input{CreateFileW(file.c_str(),GENERIC_READ,FILE_SHARE_READ|FILE_SHARE_DELETE,
                     nullptr,OPEN_EXISTING,FILE_FLAG_OPEN_REPARSE_POINT,nullptr)};
  if(input.h==INVALID_HANDLE_VALUE)return false;
  FILETIME when{};
  DWORD count=0,read=0;
  char bytes[sizeof(expected)]{};
  if(!confirmed_detail::PrivateHandle(input.h,count) || count!=sizeof(expected)-1 ||
     !GetFileTime(input.h,nullptr,nullptr,&when) ||
     !ReadFile(input.h,bytes,sizeof(bytes),&read,nullptr) || read!=count ||
     std::memcmp(bytes,expected,count)!=0)return false;
  stamp=Time(when);
  return Fresh(stamp,Now());
}

// The sync worker owns credentials, identity validation and decryption.
// A TSF host only needs to know that consent and account files still
// exist, are unambiguous local files, and predate this publication.
inline bool AuthorizedMetadata(const fs::path& path,DWORD minimum,DWORD maximum,
                              std::uint64_t publication){
  struct Metadata {
    HANDLE h;
    ~Metadata(){if(h!=INVALID_HANDLE_VALUE)CloseHandle(h);}
  } file{CreateFileW(path.c_str(),FILE_READ_ATTRIBUTES,FILE_SHARE_READ|FILE_SHARE_DELETE,
                     nullptr,OPEN_EXISTING,FILE_FLAG_OPEN_REPARSE_POINT,nullptr)};
  BY_HANDLE_FILE_INFORMATION info{};
  if(file.h==INVALID_HANDLE_VALUE || GetFileType(file.h)!=FILE_TYPE_DISK ||
     !GetFileInformationByHandle(file.h,&info) || info.nNumberOfLinks!=1 ||
     (info.dwFileAttributes&(FILE_ATTRIBUTE_REPARSE_POINT|FILE_ATTRIBUTE_DIRECTORY|
                             FILE_ATTRIBUTE_DEVICE|FILE_ATTRIBUTE_OFFLINE)) ||
     info.nFileSizeHigh || info.nFileSizeLow<minimum || info.nFileSizeLow>maximum)return false;
  const auto modified=Time(info.ftLastWriteTime);
  return modified && modified<=publication;
}

// A publication is invalid immediately on a folder change. The TSF thread
// only polls already-open notification handles with zero timeout. Every path
// lookup, read, parse, freshness stamp and handle close runs on a worker.
struct Watch {
  HANDLE h=INVALID_HANDLE_VALUE;
  Watch()=default;
  Watch(const Watch&)=delete;
  Watch& operator=(const Watch&)=delete;
  ~Watch(){if(h!=INVALID_HANDLE_VALUE)FindCloseChangeNotification(h);}
  bool Open(const fs::path& directory,DWORD mask){
    h=FindFirstChangeNotificationW(directory.c_str(),FALSE,mask);
    return h!=INVALID_HANDLE_VALUE;
  }
  bool Unchanged() const noexcept {
    return h!=INVALID_HANDLE_VALUE && WaitForSingleObject(h,0)==WAIT_TIMEOUT;
  }
};
struct Snapshot {
  Watch root,local,control,windows,account;
  std::array<bool,std::size(phrase_detail::extra)> projected{};
  std::array<std::uint64_t,26> stamps{};
  std::uint64_t marker=0;
  bool Valid() const noexcept {
    return local.Unchanged() && control.Unchanged() && root.Unchanged() &&
           windows.Unchanged() && account.Unchanged() && Fresh(marker,Now());
  }
  bool Load(){
    const auto directory=confirmed_detail::StoreDirectory(false);
    if(directory.empty())return false;
    const auto parent=directory.parent_path(),shared=parent/L"shared-habits-v1";
    const auto base=parent.parent_path(),app=base/L"SuperAssist-Windows",library=app/L"SuperAssistLibrary";
#ifdef SUPERASSIST_HABIT_TEST_ONLY
    auto temp=fs::temp_directory_path().lexically_normal();
    if(!temp.has_filename())temp=temp.parent_path();
    if(base!=confirmed_detail::EnvironmentPath(L"LOCALAPPDATA") || base!=temp)return false;
#endif
    constexpr DWORD changes=FILE_NOTIFY_CHANGE_FILE_NAME|FILE_NOTIFY_CHANGE_DIR_NAME|
        FILE_NOTIFY_CHANGE_ATTRIBUTES|FILE_NOTIFY_CHANGE_LAST_WRITE|FILE_NOTIFY_CHANGE_SIZE;
    if(!confirmed_detail::PlainDirectory(shared) ||
       !root.Open(parent,FILE_NOTIFY_CHANGE_DIR_NAME|FILE_NOTIFY_CHANGE_ATTRIBUTES) ||
       !local.Open(directory,changes) || !control.Open(shared,changes))return false;
    if(!Absent(shared/L"pause") || !Absent(shared/L"stop") ||
       !Marker(directory/L"phrase-remote-v1.enabled",marker))return false;
    if(!confirmed_detail::PlainDirectory(app) || !confirmed_detail::PlainDirectory(library) ||
       !windows.Open(app,FILE_NOTIFY_CHANGE_DIR_NAME|FILE_NOTIFY_CHANGE_ATTRIBUTES) ||
       !account.Open(library,changes) ||
       !AuthorizedMetadata(shared/L"phrase-share-v1",32,32,marker) ||
       !AuthorizedMetadata(shared/L"device.json",1,2048,marker) ||
       !AuthorizedMetadata(library/L"baidu-account.dpapi",1,1024*1024,marker))return false;
    for(char shard='a';shard<='z';++shard){
      const auto path=directory/(std::wstring(L"phrase-remote-v1-")+wchar_t(shard)+L".tsv");
      if(Absent(path))continue;
      habit::HabitEngine projection;
      FILETIME timestamp{};
      if(!phrase_detail::Load(path,projection,false,shard,&timestamp) || Time(timestamp)>marker ||
         !Fresh(Time(timestamp),Now()))return false;
      stamps[shard-'a']=Time(timestamp);
      for(const auto& row:projection.Entries()){
        const auto* first=std::begin(phrase_detail::extra);
        const auto* end=std::end(phrase_detail::extra);
        const auto* exact=std::lower_bound(first,end,phrase_detail::AllowedPair{row.code,row.candidate},
            [](const auto& a,const auto& b){return a.code!=b.code?a.code<b.code:a.word<b.word;});
        if(exact==end || exact->code!=row.code || exact->word!=row.candidate)return false;
        projected[exact-first]=true;
      }
    }
    return Valid();
  }
  std::string_view Find(std::string_view code) const noexcept {
    using namespace phrase_detail;
    if(!Valid() || code.size()<2 || code.size()>24 || code[0]<'a' || code[0]>'z' ||
       !Fresh(stamps[code[0]-'a'],Now()))return {};
    const auto* start=std::begin(extra);
    auto* row=std::lower_bound(start,std::end(extra),code,[](const auto& p,auto key){return p.code<key;});
    for(;row!=std::end(extra) && row->code==code;++row)
      if(projected[row-start])return row->word;
    return {};
  }
};

namespace cache {
inline SRWLOCK guard=SRWLOCK_INIT;
inline std::unique_ptr<Snapshot> published;
inline std::atomic<ULONGLONG> next{0};
inline std::atomic<bool> busy{false};
inline std::atomic<ULONGLONG> lastUse{0};
#ifdef SUPERASSIST_HABIT_TEST_ONLY
inline std::atomic<unsigned> requested{0},completed{0};
inline HANDLE refreshTest=nullptr;
#endif
inline DWORD WINAPI Refresh(void* module) noexcept {
  // Change notifications are tied to the issuing thread. Keep that worker
  // alive while its verified snapshot is in use. No permanent polling when
  // disabled. An idle process drops the publication and all watches.
#ifdef SUPERASSIST_HABIT_TEST_ONLY
  HANDLE wake=CreateEventW(nullptr,FALSE,FALSE,nullptr);
  AcquireSRWLockExclusive(&guard);refreshTest=wake;ReleaseSRWLockExclusive(&guard);
#endif
  for(;;){
#ifdef SUPERASSIST_HABIT_TEST_ONLY
    const auto wanted=requested.load();
#endif
    std::unique_ptr<Snapshot> value;
    try{
      value=std::make_unique<Snapshot>();
      if(!value->Load())value.reset();
    }catch(...){value.reset();}
    auto* current=value.get();
    AcquireSRWLockExclusive(&guard);
    published.swap(value);
    ReleaseSRWLockExclusive(&guard);
    value.reset();
#ifdef SUPERASSIST_HABIT_TEST_ONLY
    completed.store(wanted);
#endif
    if(!current){next.store(GetTickCount64()+2500);break;}
    HANDLE events[]={current->root.h,current->local.h,current->control.h,
                     current->windows.h,current->account.h,
#ifdef SUPERASSIST_HABIT_TEST_ONLY
                     wake,
#endif
    };
    DWORD result=WAIT_TIMEOUT;
    do{
      result=WaitForMultipleObjects(static_cast<DWORD>(std::size(events)),events,FALSE,4000);
    }while(result==WAIT_TIMEOUT && current->Valid() && GetTickCount64()-lastUse.load()<15000);
    if(result==WAIT_FAILED || GetTickCount64()-lastUse.load()>=15000){
      next.store(0);break;
    }
    // A publisher may replace multiple files in sequence. Old handles are
    // already signaled, so no reader can use the outgoing projection.
    if(result<WAIT_OBJECT_0+5)Sleep(40);
  }
  {
    std::unique_ptr<Snapshot> retired;
    AcquireSRWLockExclusive(&guard);
    published.swap(retired);
#ifdef SUPERASSIST_HABIT_TEST_ONLY
    refreshTest=nullptr;
#endif
    ReleaseSRWLockExclusive(&guard);
  }
#ifdef SUPERASSIST_HABIT_TEST_ONLY
  if(wake)CloseHandle(wake);
#endif
  busy.store(false);
  if(module && module!=GetModuleHandleW(nullptr))FreeLibraryAndExitThread(static_cast<HMODULE>(module),0);
  return 0;
}
}
inline void Prepare() noexcept {
  cache::lastUse.store(GetTickCount64());
  if(GetTickCount64()<cache::next.load() || cache::busy.exchange(true))return;
  HMODULE module=nullptr;
  if(GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS,reinterpret_cast<LPCWSTR>(&cache::guard),&module)){
    HANDLE thread=CreateThread(nullptr,0,&cache::Refresh,module,0,nullptr);
    if(thread){CloseHandle(thread);return;}
    if(module!=GetModuleHandleW(nullptr))FreeLibrary(module);
  }
  cache::next.store(GetTickCount64()+2500);
  cache::busy.store(false);
}
inline std::string_view Find(std::string_view code) noexcept {
  std::string_view word;
  if(TryAcquireSRWLockShared(&cache::guard)){
    if(cache::published){
      if(cache::published->Valid())word=cache::published->Find(code);
      else cache::next.store(0);
    }
    ReleaseSRWLockShared(&cache::guard);
  }
  // No queued request contains any part of the current keystrokes. The
  // worker publishes only bits indexing the immutable v1 allowlist.
  Prepare();
  return word;
}
#ifdef SUPERASSIST_HABIT_TEST_ONLY
inline bool WaitForIsolatedTest() noexcept {
  const auto goal=++cache::requested;
  AcquireSRWLockShared(&cache::guard);
  if(cache::refreshTest)SetEvent(cache::refreshTest);
  ReleaseSRWLockShared(&cache::guard);
  const auto start=GetTickCount64();
  while(GetTickCount64()-start<30000){
    if(cache::completed.load()>=goal)return true;
    if(!cache::busy.load()){cache::next.store(0);Prepare();}
    Sleep(1);
  }
  return false;
}
#endif
}
