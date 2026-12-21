#pragma once
// The only producer is the sibling Settings process. No clipboard, global key
// injection, app text, arbitrary window messages or user vocabulary are used.
#include <windows.h>
#include <array>
#include <atomic>
#include <chrono>
#include <cstdint>
#include <cstdio>
#include <filesystem>
#include <string>
#include <utility>

namespace superassist::recovery::dictation {
inline constexpr UINT probe=WM_APP+0x324;
inline constexpr UINT commit=WM_APP+0x325;
// v1 ignores all these messages. Never send partials through v1 commit.
inline constexpr UINT capability=WM_APP+0x327, beginLive=WM_APP+0x328,
    preview=WM_APP+0x329, finishLive=WM_APP+0x32a, cancelLive=WM_APP+0x32b,
    heartbeat=WM_APP+0x32c;
inline constexpr DWORD liveVersion=0x53410201;
inline constexpr DWORD limit=8192;
inline constexpr std::uint32_t max_nonce=0x7fffffffu;
inline std::uint32_t NextGeneration() noexcept {
  static std::atomic<std::uint32_t> last{GetTickCount() ^ GetCurrentProcessId()};
  auto n=(++last & max_nonce);
  return n ? n : (++last & max_nonce);
}
inline bool Valid(const wchar_t* s,std::size_t n) noexcept {
  static_assert(sizeof(wchar_t)==2);
  if (!s||!n||n>limit/2) return false;
  bool visible=false;
  for (std::size_t i=0;i<n;++i) {
    const auto u=s[i];
    // Single-line plain text only, including for browser-like text stores.
    if (u<32 || (u>=127&&u<=159) || u==0x00ad || u==0xfeff ||
        u==0xfffe || u==0xffff || u==0x061c || u==0x200b ||
        (u>=0x200e&&u<=0x200f) || (u>=0x2028&&u<=0x202e) ||
        (u>=0x2060&&u<=0x206f)) return false;
    if (u>=0xd800&&u<=0xdfff) {
      if (u>=0xdc00 || ++i>=n || s[i]<0xdc00 || s[i]>0xdfff) return false;
    }
    if (u!=' '&&u!=0x3000&&u!=0xa0&&!(u>=0x2000&&u<=0x200d)) visible=true;
  }
  return visible;
}

struct Handle {
  HANDLE h=nullptr;
  explicit Handle(HANDLE value=nullptr) noexcept:h(value){}
  Handle(const Handle&)=delete;
  Handle& operator=(const Handle&)=delete;
  ~Handle(){ if(h&&h!=INVALID_HANDLE_VALUE)CloseHandle(h); }
};
struct Frame {
  DWORD generation=0, bytes=0;
  std::array<wchar_t,limit/2> data{};
  ~Frame(){SecureZeroMemory(data.data(),limit);}
  Frame()=default;
  Frame(const Frame&)=delete;
  bool valid() const noexcept {
    return generation>0 && generation<=max_nonce && bytes<=limit && !(bytes%2) &&
           Valid(data.data(),bytes/2);
  }
};
struct User {
  alignas(TOKEN_USER) std::array<BYTE,sizeof(TOKEN_USER)+SECURITY_MAX_SID_SIZE> storage{};
  PSID load(HANDLE process) noexcept {
    Handle token;
    if(!OpenProcessToken(process,TOKEN_QUERY,&token.h))return nullptr;
    DWORD n=0;
    if(!GetTokenInformation(token.h,TokenUser,storage.data(),DWORD(storage.size()),&n))return nullptr;
    auto sid=reinterpret_cast<TOKEN_USER*>(storage.data())->User.Sid;
    return sid && IsValidSid(sid) ? sid : nullptr;
  }
};

inline HINSTANCE Module() noexcept {
  static const char anchor[]="SuperAssist dictation 1.1.27";
  MEMORY_BASIC_INFORMATION mem{};
  return VirtualQuery(anchor,&mem,sizeof(mem)) ? static_cast<HINSTANCE>(mem.AllocationBase) : nullptr;
}

inline std::filesystem::path SettingsImage(){
  wchar_t buf[1024]{};
  auto instance=Module();
  auto n=instance ? GetModuleFileNameW(instance,buf,1024) : DWORD(0);
  if(!n || n>=1024)return {};
  const std::filesystem::path dll(buf);
  #ifdef _WIN64
  constexpr auto frontend=L"SuperAssist.Input.1127.dll";
#else
  constexpr auto frontend=L"SuperAssist.Input.1127.x86.dll";
#endif
  if(!dll.is_absolute() || _wcsicmp(dll.filename().c_str(),frontend) ||
     _wcsicmp(dll.parent_path().filename().c_str(),L"ime"))return {};
  return dll.parent_path().parent_path()/L"settings"/L"SuperAssist.Settings.exe";
}
inline bool Trusted(HANDLE process,DWORD pid,const std::filesystem::path& expected){
  DWORD other=0,self=0;
  if(!process || !pid || expected.empty() || pid==GetCurrentProcessId() ||
     WaitForSingleObject(process,0)!=WAIT_TIMEOUT ||
     !ProcessIdToSessionId(GetCurrentProcessId(),&self) ||
     !ProcessIdToSessionId(pid,&other) || self!=other)return false;
  User a,b;
  auto local=a.load(GetCurrentProcess()),writer=b.load(process);
  if(!local||!writer||!EqualSid(local,writer))return false;
  DWORD count=1024;
  wchar_t path[1024]{};
  if(!QueryFullProcessImageNameW(process,0,path,&count) || !count || count>=1024 ||
     CompareStringOrdinal(path,static_cast<int>(count),expected.c_str(),-1,TRUE)!=CSTR_EQUAL)
    return false;
  for(auto p:{expected,expected.parent_path(),expected.parent_path().parent_path()}){
    auto attr=GetFileAttributesW(p.c_str());
    if(attr==INVALID_FILE_ATTRIBUTES || (attr&FILE_ATTRIBUTE_REPARSE_POINT))return false;
  }
  return true;
}
inline bool ReadFrame(HANDLE source,DWORD pid,DWORD nonce,DWORD generation,Frame& result,UINT op=commit) noexcept {
  if(!nonce || nonce>max_nonce || !source || !generation || generation>max_nonce)return false;
  wchar_t name[160]{};
  if(swprintf(name,160,L"\\\\.\\pipe\\SuperAssist.Dictation.1127.%lu.%lu.%lu",
              GetCurrentProcessId(),GetCurrentThreadId(),nonce)<=0)return false;
  // Refuse impersonation by the server and never perform a blocking connect
  // retry. A missing or busy pipe rejects this one-shot request.
  Handle pipe(CreateFileW(name,GENERIC_READ,0,nullptr,OPEN_EXISTING,
                          SECURITY_SQOS_PRESENT|SECURITY_IDENTIFICATION,nullptr));
  if(pipe.h==INVALID_HANDLE_VALUE)return false;
  ULONG actual=0;
  if(!GetNamedPipeServerProcessId(pipe.h,&actual) || actual!=pid ||
      WaitForSingleObject(source,0)!=WAIT_TIMEOUT)return false;
  // Only this endpoint owns the read handle. Read at most the bytes already
  // available and share a single bounded deadline across the header and body.
  const auto end=std::chrono::steady_clock::now()+std::chrono::milliseconds(op==preview?35:130);
  auto receive=[&](void* dst,DWORD left){
    auto p=static_cast<BYTE*>(dst);
    while(left){
      if(std::chrono::steady_clock::now()>=end)return false;
      DWORD ready=0;
      if(!PeekNamedPipe(pipe.h,nullptr,0,nullptr,&ready,nullptr))return false;
      if(!ready){ Sleep(1); continue; }
      DWORD got=0;
      if(!ReadFile(pipe.h,p,left<ready?left:ready,&got,nullptr)||!got)return false;
      p+=got;
      left-=got;
    }
    return true;
  };
  // Bind the command to the trusted pipe. A v1 frame cannot mutate a composition.
  DWORD header=0;
  if(!receive(&result.generation,sizeof(DWORD)) || result.generation!=generation ||
     !receive(&header,sizeof(DWORD)) || (header>>16)!=(op==commit?0:op))return false;
  result.bytes=header&0xffff;
  return result.bytes>0 &&
         !(result.bytes%2) && result.bytes<=limit && receive(result.data.data(),result.bytes) &&
         result.valid() && WaitForSingleObject(source,0)==WAIT_TIMEOUT;
}

// No pointers are accepted from sent messages or stored in writable window
// slots. Thread-affinity is the TSF apartment's, not a global keyboard hook.
class Endpoint {
  using Handler=LRESULT(*)(void*,UINT,WPARAM,LPARAM) noexcept;
  HWND window_=nullptr;
  HINSTANCE instance_=nullptr;
  void* owner_=nullptr;
  Handler handler_=nullptr;
  wchar_t name_[100]{};
  inline static thread_local Endpoint* current_=nullptr;
  static LRESULT CALLBACK Proc(HWND h,UINT msg,WPARAM w,LPARAM l) noexcept {
    if(msg==WM_CLOSE)return 0;
    auto* p=current_;
    if(p && p->window_==h && msg==WM_TIMER && w==1)
      return p->handler_(p->owner_,msg,w,l);
    if(p && p->window_==h && (msg==probe||msg==commit||(msg>=capability&&msg<=heartbeat))){
      if(!(InSendMessageEx(nullptr)&ISMEX_SEND))return 0;
      return p->handler_(p->owner_,msg,w,l);
    }
    if(msg==WM_NCDESTROY && p && p->window_==h){
      current_=nullptr; p->window_=nullptr;
    }
    return DefWindowProcW(h,msg,w,l);
  }
public:
  Endpoint()=default;
  bool Watch() noexcept {return window_ && SetTimer(window_,1,1500,nullptr)!=0;}
  void Unwatch() noexcept {if(window_)KillTimer(window_,1);}
  Endpoint(const Endpoint&)=delete;
  ~Endpoint(){ Stop(); }
  bool Start(void* owner,Handler handler) noexcept {
    if(!owner || !handler || current_ || window_)return false;
    if(swprintf(name_,100,L"SuperAssist.Dictation.1127.%lu",GetCurrentThreadId())<=0)return false;
    instance_=Module();
    if(!instance_)return false;
    WNDCLASSW cls{};
    cls.lpfnWndProc=Proc;
    cls.hInstance=instance_;
    cls.lpszClassName=name_;
    if(!RegisterClassW(&cls)){
      WNDCLASSW existing{};
      if(GetLastError()!=ERROR_CLASS_ALREADY_EXISTS || !GetClassInfoW(instance_,name_,&existing) ||
         existing.lpfnWndProc!=Proc)return false;
    }
    window_=CreateWindowExW(0,name_,L"",0,0,0,0,0,HWND_MESSAGE,nullptr,instance_,nullptr);
    if(!window_){UnregisterClassW(name_,instance_);return false;}
    owner_=owner;
    handler_=handler;
    current_=this;
    return true;
  }
  void Stop() noexcept {
    if(current_!=this)return;
    current_=nullptr;
    if(auto h=std::exchange(window_,nullptr))DestroyWindow(h);
    UnregisterClassW(name_,instance_);
  }
};
}  // namespace superassist::recovery::dictation

