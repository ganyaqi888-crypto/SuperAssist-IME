#pragma once
// Message-only endpoint on the TSF apartment thread. It accepts only the
// toolbar command message and only from a synchronous cross-process sender.
// No pointers or application text cross this boundary.
#include <windows.h>
#include <cstdio>
#include <utility>
#include "dictation_endpoint.h"

namespace superassist::recovery::toolbar {
inline constexpr UINT command=WM_APP+0x326;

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
    if(p && p->window_==h && msg==command){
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
  Endpoint(const Endpoint&)=delete;
  ~Endpoint(){Stop();}
  bool Start(void* owner,Handler handler) noexcept {
    if(!owner || !handler || current_ || window_)return false;
    if(swprintf(name_,100,L"SuperAssist.Toolbar.1127.%lu",GetCurrentThreadId())<=0)return false;
    instance_=dictation::Module();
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
} // namespace superassist::recovery::toolbar
