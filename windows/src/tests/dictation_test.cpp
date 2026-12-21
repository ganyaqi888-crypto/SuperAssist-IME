// Standalone C++17 test. No HWND, registration, TSF service or microphone.
#include "../dictation_edit.h"
#include <cassert>
#include <iostream>
using namespace superassist::recovery::dictation;

#define UNUSED_METHOD(name,params) STDMETHODIMP name params override {return E_NOTIMPL;}
struct Document {
  std::wstring text=L"abc";
  size_t caret=3;
  bool selected=false,focused=true,deny=false,delayed=false,loseOnWrite=false;
  int starts=0,writes=0,ends=0;
};
struct Range final:ITfRange{
  Document& doc;
  size_t first,last;
  ULONG refs=1;
  Range(Document& d,size_t a,size_t b):doc(d),first(a),last(b){}
  STDMETHODIMP_(ULONG) AddRef() override{return ++refs;}
  STDMETHODIMP_(ULONG) Release() override{auto n=--refs;if(!n)delete this;return n;}
  UNUSED_METHOD(QueryInterface,(REFIID,void**))
  STDMETHODIMP Clone(ITfRange** out) override{*out=new Range(doc,first,last);return S_OK;}
  STDMETHODIMP IsEmpty(TfEditCookie,BOOL* out) override{*out=first==last;return S_OK;}
  STDMETHODIMP IsEqualStart(TfEditCookie,ITfRange* other,TfAnchor anchor,BOOL* out) override{
    auto r=static_cast<Range*>(other);
    *out=first==(anchor==TF_ANCHOR_END?r->last:r->first);return S_OK;
  }
  STDMETHODIMP Collapse(TfEditCookie,TfAnchor which) override{
    assert(which==TF_ANCHOR_END);first=last;return S_OK;
  }
  STDMETHODIMP GetText(TfEditCookie,DWORD flags,WCHAR* out,ULONG size,ULONG* count) override{
    assert(first>=3 && last<=doc.text.size());
    *count=ULONG(doc.text.copy(out,size<last-first?size:last-first,first));
    if(flags&TF_TF_MOVESTART)first+=*count;
    return S_OK;
  }
  STDMETHODIMP SetText(TfEditCookie,DWORD,const WCHAR* str,LONG n) override{
    assert(first==3 && last==doc.text.size());
    doc.text.replace(first,last-first,str,n);last=first+n;
    doc.caret=first;++doc.writes;
    if(doc.loseOnWrite)doc.focused=false;
    return S_OK;
  }
  UNUSED_METHOD(GetFormattedText,(TfEditCookie,IDataObject**))
  UNUSED_METHOD(GetEmbedded,(TfEditCookie,REFGUID,REFIID,IUnknown**))
  UNUSED_METHOD(InsertEmbedded,(TfEditCookie,DWORD,IDataObject*))
  UNUSED_METHOD(ShiftStart,(TfEditCookie,LONG,LONG*,const TF_HALTCOND*))
  UNUSED_METHOD(ShiftEnd,(TfEditCookie,LONG,LONG*,const TF_HALTCOND*))
  UNUSED_METHOD(ShiftStartToRange,(TfEditCookie,ITfRange*,TfAnchor))
  UNUSED_METHOD(ShiftEndToRange,(TfEditCookie,ITfRange*,TfAnchor))
  UNUSED_METHOD(ShiftStartRegion,(TfEditCookie,TfShiftDir,BOOL*))
  UNUSED_METHOD(ShiftEndRegion,(TfEditCookie,TfShiftDir,BOOL*))
  UNUSED_METHOD(IsEqualEnd,(TfEditCookie,ITfRange*,TfAnchor,BOOL*))
  UNUSED_METHOD(CompareStart,(TfEditCookie,ITfRange*,TfAnchor,LONG*))
  UNUSED_METHOD(CompareEnd,(TfEditCookie,ITfRange*,TfAnchor,LONG*))
  UNUSED_METHOD(AdjustForInsert,(TfEditCookie,ULONG,BOOL*))
  UNUSED_METHOD(GetGravity,(TfGravity*,TfGravity*))
  UNUSED_METHOD(SetGravity,(TfEditCookie,TfGravity,TfGravity))
  UNUSED_METHOD(GetContext,(ITfContext**))
};

struct Scope final:ITfReadOnlyProperty,ITfInputScope {
  ULONG refs=1;
  InputScope value=IS_TEXT;
  STDMETHODIMP_(ULONG) AddRef() override{return ++refs;}
  STDMETHODIMP_(ULONG) Release() override{return --refs;}
  STDMETHODIMP QueryInterface(REFIID,void** result) override{
    *result=static_cast<ITfInputScope*>(this);AddRef();return S_OK;
  }
  STDMETHODIMP GetValue(TfEditCookie,ITfRange*,VARIANT* out) override{
    out->vt=VT_UNKNOWN;out->punkVal=static_cast<ITfInputScope*>(this);AddRef();return S_OK;
  }
  STDMETHODIMP GetInputScopes(InputScope** out,UINT* n) override{
    *out=static_cast<InputScope*>(CoTaskMemAlloc(sizeof(InputScope)));
    **out=value;*n=1;return S_OK;
  }
  UNUSED_METHOD(GetType,(GUID*))
  UNUSED_METHOD(EnumRanges,(TfEditCookie,IEnumTfRanges**,ITfRange*))
  UNUSED_METHOD(GetContext,(ITfContext**))
  UNUSED_METHOD(GetPhrase,(BSTR**,UINT*))
  UNUSED_METHOD(GetRegularExpression,(BSTR*))
  UNUSED_METHOD(GetSRGS,(BSTR*))
  UNUSED_METHOD(GetXML,(BSTR*))
};
struct Store final:ITfContext,ITfContextComposition,ITfComposition {
  Document doc;
  Scope scope;
  ULONG refs=1;
  ITfEditSession* delayed=nullptr;
  STDMETHODIMP_(ULONG) AddRef() override{return ++refs;}
  STDMETHODIMP_(ULONG) Release() override{return --refs;}
  STDMETHODIMP QueryInterface(REFIID iid,void** out) override {
    if(iid!=IID_ITfContextComposition)return E_NOINTERFACE;
    *out=static_cast<ITfContextComposition*>(this);AddRef();return S_OK;
  }
  STDMETHODIMP RequestEditSession(TfClientId,ITfEditSession* edit,DWORD mode,HRESULT* out) override{
    assert(mode&TF_ES_SYNC);
    if(doc.delayed){delayed=edit;edit->AddRef();*out=E_FAIL;return E_FAIL;}
    *out=edit->DoEditSession(42);return S_OK;
  }
  STDMETHODIMP GetStatus(TF_STATUS* out) override{
    *out={};if(doc.deny)out->dwDynamicFlags=TS_SD_READONLY;return S_OK;
  }
  STDMETHODIMP GetSelection(TfEditCookie,ULONG,ULONG,TF_SELECTION* sel,ULONG* n) override{
    sel->range=new Range(doc,doc.caret,doc.caret+doc.selected);*n=1;return S_OK;
  }
  STDMETHODIMP SetSelection(TfEditCookie,ULONG,const TF_SELECTION* sel) override{
    doc.caret=static_cast<Range*>(sel->range)->first;return S_OK;
  }
  STDMETHODIMP StartComposition(TfEditCookie,ITfRange*,ITfCompositionSink*,ITfComposition** out) override{
    assert(!doc.selected);++doc.starts;*out=this;AddRef();return S_OK;
  }
  STDMETHODIMP GetRange(ITfRange** out) override{*out=new Range(doc,3,doc.text.size());return S_OK;}
  STDMETHODIMP EndComposition(TfEditCookie) override{++doc.ends;return S_OK;}
  UNUSED_METHOD(ShiftStart,(TfEditCookie,ITfRange*))
  UNUSED_METHOD(ShiftEnd,(TfEditCookie,ITfRange*))
  UNUSED_METHOD(InWriteSession,(TfClientId,BOOL*))
  UNUSED_METHOD(EnumCompositions,(IEnumITfCompositionView**))
  UNUSED_METHOD(FindComposition,(TfEditCookie,ITfRange*,IEnumITfCompositionView**))
  UNUSED_METHOD(TakeOwnership,(TfEditCookie,ITfCompositionView*,ITfCompositionSink*,ITfComposition**))
  UNUSED_METHOD(GetStart,(TfEditCookie,ITfRange**))
  UNUSED_METHOD(GetEnd,(TfEditCookie,ITfRange**))
  UNUSED_METHOD(GetActiveView,(ITfContextView**))
  UNUSED_METHOD(EnumViews,(IEnumTfContextViews**))
  UNUSED_METHOD(GetProperty,(REFGUID,ITfProperty**))
  STDMETHODIMP GetAppProperty(REFGUID,ITfReadOnlyProperty** out) override{
    *out=&scope;scope.AddRef();return S_OK;
  }
  UNUSED_METHOD(TrackProperties,(const GUID**,ULONG,const GUID**,ULONG,ITfReadOnlyProperty**))
  UNUSED_METHOD(EnumProperties,(IEnumTfProperties**))
  UNUSED_METHOD(GetDocumentMgr,(ITfDocumentMgr**))
  UNUSED_METHOD(CreateRangeBackup,(TfEditCookie,ITfRange*,ITfRangeBackup**))
};
struct Recording {
  Store store;
  Document& doc=store.doc;
  Live live{1,nullptr,&store,nullptr};
  static bool ValidTarget(void* data,ITfContext*,DWORD gen) noexcept{
    return gen==7 && static_cast<Document*>(data)->focused;
  }
  int Send(UINT op,const std::wstring& text=L"",DWORD token=7){
    Frame frame;
    frame.generation=token;frame.bytes=DWORD(text.size()*2);
    assert(frame.bytes<=limit);
    text.copy(frame.data.data(),text.size());
    return SyncEdit::Run(&store,1,token,text.empty()?nullptr:&frame,&doc,ValidTarget,&live,op);
  }
  HRESULT Erase(){return EraseLive(live.composition.p,42,live.expected);}
};
int main(){
  assert(!Valid(L"\n",1) && !Valid(L"\xD800",1) && !Valid(L" ",1));
  {
    Recording r;
    assert(r.Send(beginLive)==1 && r.Send(heartbeat)==1);
    assert(r.Send(preview,L"one")==1 && r.Send(preview,L"one")==1 && r.doc.writes==1);
    assert(r.Send(preview,L"two")==1 && r.Send(heartbeat)==1);
    assert(r.Send(finishLive,L"final")==1 && r.Send(finishLive,L"again")==0);
    assert(r.doc.text==L"abcfinal" && r.doc.starts==1 && r.doc.ends==1 && r.doc.writes==3);
  }
  {
    Recording r;
    assert(r.Send(beginLive)==1 && r.Send(preview,std::wstring(4096,L'x'))==1);
    assert(r.Erase()==S_OK && r.doc.text==L"abc");
  }
  {
    Recording r;
    assert(r.Send(beginLive)==1 && r.Send(preview,L"own")==1);
    r.doc.text+=L"user";r.doc.caret=r.doc.text.size();
    assert(r.Send(finishLive,L"bad")==0 && r.Erase()==S_FALSE && r.doc.text==L"abcownuser");
  }
  for(int i=0;i<5;++i){
    Recording r;
    assert(r.Send(beginLive)==1 && r.Send(preview,L"draft")==1);
    if(i==0)r.doc.selected=true;
    if(i==1)r.doc.caret=0;
    if(i==2)r.doc.focused=false;
    if(i==3)r.doc.deny=true;
    assert(r.Send(finishLive,L"bad",i==4?8:7)==0 && r.doc.writes==1);
  }
  {
    Recording r;
    assert(r.Send(beginLive)==1);r.doc.caret=2;
    assert(r.Send(preview,L"bad")==0 && !r.doc.starts);
  }
  {
    Recording r;r.doc.selected=true;assert(r.Send(beginLive)==0);
  }
  for(auto scope:{IS_PASSWORD,IS_PRIVATE,IS_EMAIL_SMTPEMAILADDRESS}){
    Recording r;
    r.store.scope.value=scope;
    assert(r.Send(beginLive)==0 && r.doc.writes==0);
    r.store.scope.value=IS_TEXT;
    assert(r.Send(beginLive)==1 && r.Send(preview,L"ok")==1);
    r.store.scope.value=scope;
    assert(r.Send(finishLive,L"no")==0 && r.doc.writes==1 && r.store.scope.refs==1);
  }
  {
    Recording r;assert(r.Send(beginLive)==1);r.doc.delayed=true;
    assert(r.Send(preview,L"late")==0 && r.store.delayed);
    assert(r.store.delayed->DoEditSession(42)==TF_E_DISCONNECTED && r.doc.writes==0);
    r.store.delayed->Release();
  }
  {
    Recording r;assert(r.Send(beginLive)==1);r.doc.loseOnWrite=true;
    assert(r.Send(finishLive,L"late")==2 && !r.doc.ends && r.Erase()==S_OK && r.doc.text==L"abc");
  }
  std::cout<<"dictation TSF mock passed ("<<sizeof(void*)*8<<" bit)\n";
}
