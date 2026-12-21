#pragma once
#include "dictation_endpoint.h"
#include "desktop_input.h"
#include <new>

namespace superassist::recovery::dictation {
inline bool Foreground(ITfContext* context) noexcept {
  if(!context)return false;
  const auto tid=GetCurrentThreadId();
  const auto top=GetForegroundWindow();
  GUITHREADINFO gui{};
  gui.cbSize=sizeof(gui);
  if(!top || GetWindowThreadProcessId(top,nullptr)!=tid || !GetGUIThreadInfo(tid,&gui) ||
     !gui.hwndFocus || GetWindowThreadProcessId(gui.hwndFocus,nullptr)!=tid ||
     !IsWindowVisible(gui.hwndFocus) || !IsWindowEnabled(gui.hwndFocus) ||
     GetAncestor(gui.hwndFocus,GA_ROOT)!=top ||
     (gui.flags&(GUI_INMENUMODE|GUI_INMOVESIZE|GUI_POPUPMENUMODE|GUI_SYSTEMMENUMODE)))return false;
  ITfContextView* view=nullptr;
  if(FAILED(context->GetActiveView(&view))||!view)return false;
  HWND target=nullptr;
  const auto result=view->GetWnd(&target);
  view->Release();
  if(result!=S_OK || !target || GetWindowThreadProcessId(target,nullptr)!=tid)return false;
  return target==gui.hwndFocus || IsChild(target,gui.hwndFocus);
}

// Ask only about metadata. Never read surrounding text or replace an
// existing selection, even when an edit is already in progress.
inline bool Eligible(ITfContext* ctx,TfEditCookie cookie){
  if(!TypeableFlags(ctx,true))return false;
  TF_SELECTION selection{};
  ULONG fetched=0;
  auto hr=ctx->GetSelection(cookie,TF_DEFAULT_SELECTION,1,&selection,&fetched);
  if(hr!=S_OK || fetched!=1 || !selection.range)return false;
  BOOL empty=FALSE;
  bool ok=selection.range->IsEmpty(cookie,&empty)==S_OK && empty;
  if(ok){
    ITfReadOnlyProperty* p=nullptr;
    const auto status=ctx->GetAppProperty(scopeId,&p);
    ok=status==E_NOTIMPL || status==S_FALSE ||
       (status==S_OK && p && ScopeValueAllowed(p,cookie,selection.range,true));
    if(p)p->Release();
  }
  selection.range->Release();
  return ok;
}

class SyncEdit final:public ITfEditSession {
public:
  using Validator=bool(*)(void*,ITfContext*,DWORD) noexcept;
  // 0 = rejected before attempting insertion, 1 = confirmed, 2 = uncertain.
  // Once the host has seen InsertTextAtSelection, the sender must not retry.
  static int Run(ITfContext* ctx,TfClientId id,DWORD generation,const Frame* frame,
                 void* owner,Validator predicate) noexcept {
    if(!ctx || !predicate || !owner || !generation ||
       (frame && (!frame->valid() || frame->generation!=generation)))return 0;
    auto* edit=new(std::nothrow) SyncEdit(ctx,generation,frame,owner,predicate);
    if(!edit)return 0;
    HRESULT session=E_FAIL;
    HRESULT hr=E_FAIL;
    try {
      hr=ctx->RequestEditSession(id,edit,TF_ES_SYNC|(frame?TF_ES_READWRITE:TF_ES_READ),&session);
    }catch(...){}
    // Even a nonconforming store that queued a synchronous request cannot
    // access the caller's frame or trigger a later write.
    edit->armed_=false;
    edit->frame_=nullptr;
    edit->owner_=nullptr;
    const int result=edit->result_;
    edit->Release();
    if(result==1 && (hr!=S_OK || session!=S_OK))return frame?2:0;
    return result;
  }
  STDMETHODIMP QueryInterface(REFIID iid,void** out) override {
    if(!out)return E_POINTER;
    *out=nullptr;
    if(iid!=IID_IUnknown&&iid!=IID_ITfEditSession)return E_NOINTERFACE;
    *out=static_cast<ITfEditSession*>(this);
    AddRef();
    return S_OK;
  }
  STDMETHODIMP_(ULONG) AddRef() override{return ++refs_;}
  STDMETHODIMP_(ULONG) Release() override{
    const ULONG n=--refs_;
    if(!n)delete this;
    return n;
  }
  STDMETHODIMP DoEditSession(TfEditCookie cookie) override {
    if(thread_!=GetCurrentThreadId()||!armed_)return TF_E_DISCONNECTED;
    armed_=false;
    try {
      if(!predicate_(owner_,ctx_,generation_)||!Eligible(ctx_,cookie))return E_ACCESSDENIED;
      ITfInsertAtSelection* insert=nullptr;
      if(ctx_->QueryInterface(IID_ITfInsertAtSelection,reinterpret_cast<void**>(&insert))!=S_OK||!insert)
        return E_NOINTERFACE;
      struct Release { ITfInsertAtSelection* value; ~Release(){value->Release();} } release{insert};
      if(!predicate_(owner_,ctx_,generation_))return TF_E_DISCONNECTED;
      if(!frame_){ result_=1;return S_OK; }
      ITfRange* out=nullptr;
      result_=2;
      const auto hr=insert->InsertTextAtSelection(cookie,0,frame_->data.data(),LONG(frame_->bytes/2),&out);
      if(out)out->Release();
      if(hr==S_OK)result_=1;
      return hr;
    }catch(...){return E_FAIL;}
  }
private:
  SyncEdit(ITfContext* ctx,DWORD gen,const Frame* frame,void* owner,Validator predicate)
    :ctx_(ctx),generation_(gen),frame_(frame),owner_(owner),predicate_(predicate){ctx_->AddRef();}
  ~SyncEdit(){ctx_->Release();}
  std::atomic<ULONG> refs_{1};
  ITfContext* ctx_;
  DWORD generation_,thread_=GetCurrentThreadId();
  const Frame* frame_;
  void* owner_;
  Validator predicate_;
  bool armed_=true;
  int result_=0;
};
}  // namespace superassist::recovery::dictation

