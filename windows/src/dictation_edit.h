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

// Ask only about metadata. Never replace an existing selection.
inline bool Eligible(ITfContext* ctx,TfEditCookie cookie,ITfRange** caret=nullptr){
  if(!TypeableFlags(ctx,true))return false;
  TF_SELECTION selection{};
  ULONG fetched=0;
  auto hr=ctx->GetSelection(cookie,TF_DEFAULT_SELECTION,1,&selection,&fetched);
  if(hr!=S_OK || fetched!=1 || !selection.range){
    if(selection.range)selection.range->Release();
    return false;
  }
  BOOL empty=FALSE;
  bool ok=!selection.style.fInterimChar && selection.range->IsEmpty(cookie,&empty)==S_OK && empty;
  if(ok){
    ITfReadOnlyProperty* p=nullptr;
    const auto status=ctx->GetAppProperty(scopeId,&p);
    ok=status==E_NOTIMPL || status==S_FALSE ||
       (status==S_OK && p && ScopeValueAllowed(p,cookie,selection.range,true));
    if(p)p->Release();
  }
  if(ok && caret)*caret=selection.range;
  else selection.range->Release();
  return ok;
}

template<class T> struct LocalRef {
  T* p=nullptr;
  LocalRef()=default;
  LocalRef(const LocalRef&)=delete;
  ~LocalRef(){if(p)p->Release();}
};

// Read strictly inside the owned range. A short read, a longer range, or
// an intervening app edit must not permit a replacement or a rollback.
inline bool Matches(ITfRange* range,TfEditCookie cookie,const std::wstring& expected){
  if(!range || expected.size()>limit/2)return false;
  BOOL empty=FALSE;
  if(expected.empty())return range->IsEmpty(cookie,&empty)==S_OK && empty;
  LocalRef<ITfRange> copy;
  if(range->Clone(&copy.p)!=S_OK || !copy.p)return false;
  Frame buffer;
  ULONG n=0;
  return copy.p->GetText(cookie,TF_TF_MOVESTART,buffer.data.data(),ULONG(expected.size()),&n)==S_OK &&
         n==expected.size() && expected.compare(0,n,buffer.data.data(),n)==0 &&
         copy.p->IsEmpty(cookie,&empty)==S_OK && empty;
}

inline HRESULT EraseLive(ITfComposition* composition,TfEditCookie cookie,const std::wstring& expected){
  LocalRef<ITfRange> owned;
  if(!composition || expected.empty() || cookie==TF_INVALID_COOKIE ||
     composition->GetRange(&owned.p)!=S_OK || !Matches(owned.p,cookie,expected))return S_FALSE;
  return owned.p->SetText(cookie,0,L"",0);
}

using Validator=bool(*)(void*,ITfContext*,DWORD) noexcept;
struct Live {
  DWORD pid;
  HWND window;
  ULONGLONG touched=GetTickCount64();
  ITfContext* context;
  ITfCompositionSink* sink; // owner holds this session, never used by delayed edits
  LocalRef<ITfRange> anchor;
  LocalRef<ITfComposition> composition;
  std::wstring expected;
  bool editing=false,terminated=false,ended=false;
  Live(DWORD source,HWND target,ITfContext* ctx,ITfCompositionSink* owner)
      :pid(source),window(target),context(ctx),sink(owner){ctx->AddRef();}
  ~Live(){context->Release();}

  bool AtEnd(TfEditCookie cookie,ITfRange* caret,ITfRange* range) const {
    BOOL equal=FALSE;
    return range && caret->IsEqualStart(cookie,range,TF_ANCHOR_END,&equal)==S_OK && equal;
  }
  HRESULT Apply(TfEditCookie cookie,const Frame* frame,UINT op,DWORD generation,
                void* owner,Validator valid,int& result){
    auto ready=[&]{return !terminated && !ended && valid(owner,context,generation) && !terminated;};
    LocalRef<ITfRange> caret;
    if(!ready() || !Eligible(context,cookie,&caret.p) || !ready())return E_ACCESSDENIED;
    if(op==beginLive){
      if(anchor.p || caret.p->Clone(&anchor.p)!=S_OK || !AtEnd(cookie,caret.p,anchor.p) || !ready())
        return E_ACCESSDENIED;
      result=1;
      return S_OK;
    }
    if(!anchor.p)return TF_E_DISCONNECTED;
    if(!composition.p){
      if(!AtEnd(cookie,caret.p,anchor.p) || !ready())return E_ACCESSDENIED;
      if(op==heartbeat){result=1;return S_OK;}
      LocalRef<ITfContextComposition> api;
      if(context->QueryInterface(IID_ITfContextComposition,reinterpret_cast<void**>(&api.p))!=S_OK ||
         !api.p || !ready() || api.p->StartComposition(cookie,caret.p,sink,&composition.p)!=S_OK ||
         !composition.p || !ready())return E_ACCESSDENIED;
    }
    LocalRef<ITfRange> range;
    if(composition.p->GetRange(&range.p)!=S_OK || !range.p ||
       !AtEnd(cookie,caret.p,range.p) || !Matches(range.p,cookie,expected) || !ready())
      return E_ACCESSDENIED;
    if(op==heartbeat){result=1;return S_OK;}
    if(!frame || (op!=preview && op!=finishLive))return E_INVALIDARG;
    std::wstring next(frame->data.data(),frame->bytes/2);
    if(next!=expected){
      LocalRef<ITfRange> before;
      if(!Eligible(context,cookie,&before.p) || !AtEnd(cookie,before.p,range.p) || !ready())
        return E_ACCESSDENIED;
      result=2;
      if(range.p->SetText(cookie,0,next.data(),LONG(next.size()))!=S_OK)return E_FAIL;
      expected.swap(next);
      if(!ready())return TF_E_DISCONNECTED;
      LocalRef<ITfRange> written,position;
      BOOL start=FALSE;
      if(composition.p->GetRange(&written.p)!=S_OK || !Matches(written.p,cookie,expected) ||
         !ready() || !Eligible(context,cookie,&position.p))return E_FAIL;
      if(!AtEnd(cookie,position.p,written.p)){
        // Some stores leave the caret at the start. Never steal a selection
        // that the application moved outside our own composition.
        if(position.p->IsEqualStart(cookie,written.p,TF_ANCHOR_START,&start)!=S_OK || !start ||
           !ready() || written.p->Collapse(cookie,TF_ANCHOR_END)!=S_OK || !ready())return E_FAIL;
        TF_SELECTION selection{written.p,{TF_AE_NONE,FALSE}};
        if(context->SetSelection(cookie,1,&selection)!=S_OK || !ready())return E_FAIL;
      }
    }
    LocalRef<ITfRange> after,current;
    if(!Eligible(context,cookie,&after.p) || composition.p->GetRange(&current.p)!=S_OK ||
       !AtEnd(cookie,after.p,current.p) || !Matches(current.p,cookie,expected) || !ready())
      return E_ACCESSDENIED;
    if(op==finishLive){
      // Detach before EndComposition can synchronously notify its sink.
      result=2;
      ended=true;
      if(composition.p->EndComposition(cookie)!=S_OK)return E_FAIL;
    }
    result=1;
    return S_OK;
  }
};

class SyncEdit final:public ITfEditSession {
public:
  // 0 = rejected before attempting insertion, 1 = confirmed, 2 = uncertain.
  // Once the host has seen InsertTextAtSelection, the sender must not retry.
  static int Run(ITfContext* ctx,TfClientId id,DWORD generation,const Frame* frame,
                 void* owner,Validator predicate,Live* live=nullptr,UINT op=commit) noexcept {
    if(!ctx || !predicate || !owner || !generation ||
       (frame && (!frame->valid() || frame->generation!=generation)))return 0;
    auto* edit=new(std::nothrow) SyncEdit(ctx,generation,frame,owner,predicate);
    if(!edit)return 0;
    edit->live_=live;
    edit->op_=op;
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
    edit->live_=nullptr;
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
      if(live_)return live_->Apply(cookie,frame_,op_,generation_,owner_,predicate_,result_);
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
  Live* live_=nullptr;
  UINT op_=commit;
  bool armed_=true;
  int result_=0;
};
}  // namespace superassist::recovery::dictation

