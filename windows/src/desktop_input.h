#pragma once
#include <windows.h>
#include <msctf.h>
#include <inputscope.h>
#include <atomic>
#include "tsf_selection.h"

namespace superassist::recovery {
inline bool ScopeValueAllowed(ITfReadOnlyProperty* prop,TfEditCookie cookie,ITfRange* range,bool voice=false,
                              bool definite=false){
  VARIANT value{};
  const HRESULT hr=prop->GetValue(cookie,range,&value);
  // TSF can report E_FAIL / VT_EMPTY when a host supplies no app
  // attributes. Explicit private and unrecognized attributes fail closed.
  bool ok=(SUCCEEDED(hr)||(hr==E_FAIL&&value.vt==VT_EMPTY)) &&
          (value.vt==VT_EMPTY || (value.vt==VT_UNKNOWN&&value.punkVal));
  if(definite && (hr!=S_OK || value.vt!=VT_UNKNOWN))ok=false;
  if(ok && value.vt==VT_UNKNOWN){
    ITfInputScope* info=nullptr;
    const GUID iid={0xfde1eaee,0x6924,0x4cdf,{0x91,0xe7,0xda,0x38,0xcf,0xf5,0x55,0x9d}};
    ok=SUCCEEDED(value.punkVal->QueryInterface(iid,reinterpret_cast<void**>(&info))) && info;
    if(ok){
      InputScope* scopes=nullptr;UINT n=0;
      ok=SUCCEEDED(info->GetInputScopes(&scopes,&n)) && n<=256 && (!n||scopes);
      if(definite && !n)ok=false;
      for(UINT i=0;ok && i<n;++i){
        const int s=scopes[i];
        if(s==IS_PASSWORD||s==IS_PRIVATE||(s>=63&&s<=66))ok=false;
        if(voice && !(s==IS_DEFAULT||s==IS_TEXT||s==IS_CHAT||s==IS_CHAT_WITHOUT_EMOJI||
                       s==IS_SEARCH||s==IS_SEARCH_INCREMENTAL||s==IS_CHINESE_HALFWIDTH||
                       s==IS_CHINESE_FULLWIDTH||s==IS_NATIVE_SCRIPT))ok=false;
      }
      CoTaskMemFree(scopes);info->Release();
    }
  }
  VariantClear(&value);
  return ok;
}
// Query only flags, scope and optional selection endpoints. No document text.
class ReadScope final : public ITfEditSession {
  std::atomic<ULONG> refs_{1};
  ITfContext* ctx_;
  ITfReadOnlyProperty* prop_;
  bool capture_;
public:
  SelectionTarget target;
  ReadScope(ITfContext* ctx, ITfReadOnlyProperty* prop,bool capture):ctx_(ctx),prop_(prop),capture_(capture){ctx_->AddRef();}
  ~ReadScope(){ctx_->Release();if(prop_)prop_->Release();}
  STDMETHODIMP QueryInterface(REFIID iid,void** out) override {
    if(!out)return E_POINTER;
    *out=nullptr;
    if(iid!=IID_IUnknown&&iid!=IID_ITfEditSession)return E_NOINTERFACE;
    *out=static_cast<ITfEditSession*>(this);AddRef();return S_OK;
  }
  STDMETHODIMP_(ULONG) AddRef() override{return ++refs_;}
  STDMETHODIMP_(ULONG) Release() override{ULONG n=--refs_;if(!n)delete this;return n;}
  STDMETHODIMP DoEditSession(TfEditCookie cookie) override {
    TF_SELECTION selection{};ULONG count=0;
    HRESULT hr=ctx_->GetSelection(cookie,TF_DEFAULT_SELECTION,1,&selection,&count);
    if(FAILED(hr)||count!=1||!selection.range){
      if(selection.range)selection.range->Release();
      return E_ACCESSDENIED;
    }
    const bool ok=(!prop_ || ScopeValueAllowed(prop_,cookie,selection.range)) &&
                  (!capture_ || (hr==S_OK && target.Capture(cookie,selection)));
    selection.range->Release();
    return ok?S_OK:E_ACCESSDENIED;
  }
};
inline bool TypeableFlags(ITfContext* ctx,bool voice=false){
  GUITHREADINFO info{};info.cbSize=sizeof(info);
  if(GetGUIThreadInfo(GetCurrentThreadId(),&info) && info.hwndFocus){
    wchar_t cls[128]{};
    if(GetClassNameW(info.hwndFocus,cls,128) &&
       (!_wcsicmp(cls,L"Edit")||!_wcsnicmp(cls,L"RichEdit",8)) &&
       (GetWindowLongPtrW(info.hwndFocus,GWL_STYLE)&ES_PASSWORD))return false;
  }
  TF_STATUS status{};
  const auto statusHr=ctx->GetStatus(&status);
  if(voice && statusHr!=S_OK)return false;
  if(SUCCEEDED(statusHr) && (status.dwDynamicFlags&(TS_SD_READONLY|TS_SD_LOADING)))return false;
  ITfCompartmentMgr* manager=nullptr;
  if(SUCCEEDED(ctx->QueryInterface(IID_ITfCompartmentMgr,reinterpret_cast<void**>(&manager)))&&manager){
    bool disabled=false;
    for(auto flag:{&GUID_COMPARTMENT_KEYBOARD_DISABLED,&GUID_COMPARTMENT_EMPTYCONTEXT}){
      ITfCompartment* c=nullptr;
      if(SUCCEEDED(manager->GetCompartment(*flag,&c))&&c){
        VARIANT v{};
        if(c->GetValue(&v)==S_OK && v.vt==VT_I4 && v.lVal)disabled=true;
        VariantClear(&v);c->Release();
      }
    }
    manager->Release();
    if(disabled)return false;
  }
  return true;
}
inline constexpr GUID scopeId={0x1713dd5a,0x68e7,0x4a5b,{0x9a,0xf6,0x59,0x2a,0x59,0x5c,0x77,0x8d}};
// An asynchronous edit may execute after a control became private. Recheck
// in its existing lock rather than recursively requesting a second edit.
inline bool AllowedInEdit(ITfContext* ctx,TfEditCookie cookie){
  if(!TypeableFlags(ctx))return false;
  ITfReadOnlyProperty* prop=nullptr;
  const auto status=ctx->GetAppProperty(scopeId,&prop);
  if(status==E_NOTIMPL || status==S_FALSE){if(prop)prop->Release();return true;}
  if(FAILED(status) || !prop){if(prop)prop->Release();return false;}
  TF_SELECTION s{};ULONG count=0;
  const auto hr=ctx->GetSelection(cookie,TF_DEFAULT_SELECTION,1,&s,&count);
  const bool ok=SUCCEEDED(hr) && count==1 && s.range && ScopeValueAllowed(prop,cookie,s.range);
  if(s.range)s.range->Release();
  prop->Release();
  return ok;
}
inline bool CanType(ITfContext* ctx,TfClientId id,SelectionTarget* capture=nullptr){
  if(!TypeableFlags(ctx))return false;
  ITfReadOnlyProperty* p=nullptr;
  const auto result=ctx->GetAppProperty(scopeId,&p);
  if(result==E_NOTIMPL||result==S_FALSE){
    if(p)p->Release();
    if(!capture)return true;
    p=nullptr;
  }else if(FAILED(result)||!p){if(p)p->Release();return false;}
  auto* read=new(std::nothrow) ReadScope(ctx,p,capture!=nullptr);
  if(!read){if(p)p->Release();return false;}
  HRESULT allowed=E_FAIL;
  auto hr=ctx->RequestEditSession(id,read,TF_ES_SYNC|TF_ES_READ,&allowed);
#ifdef SUPERASSIST_ISOLATED_TEST
  std::fprintf(stderr,"READ HRESULT=%08lx allowed=%08lx\n",static_cast<unsigned long>(hr),static_cast<unsigned long>(allowed));
#endif
  const bool ok=SUCCEEDED(hr) && allowed==S_OK && (!capture || read->target.range);
  if(ok && capture)*capture=std::move(read->target);
  read->Release();
  return ok;
}
inline bool ShiftKey(WPARAM key){return key==VK_SHIFT||key==VK_LSHIFT||key==VK_RSHIFT;}
inline wchar_t ChinesePunctuation(WPARAM key){
  if(GetKeyState(VK_SHIFT)&0x8000){
    if(key==L'1')return L'！';
    if(key==VK_OEM_2)return L'？';
    if(key==VK_OEM_1)return L'：';
    return 0;
  }
  if(key==VK_OEM_COMMA)return L'，';
  if(key==VK_OEM_PERIOD)return L'。';
  if(key==VK_OEM_1)return L'；';
  if(key==VK_OEM_5)return L'、';
  // Chinese mode uses the name separator even with ASCII punctuation.
  if(key==VK_OEM_3)return L'\u00b7';
  return 0;
}
}
