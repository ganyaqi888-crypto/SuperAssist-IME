// Link the desktop DLL objects (except tsf_dll) with this console test.
// --model additionally exercises SelectCandidate using the matching model
// beside the executable. No activation, real document, keystrokes or profile.
#include "../tsf_native_processor.h"
#include "../smart_pinyin.h"
#include "../intel_store.h"
#include "../quick_core.h"
#include "../toolbar_modes.h"
#include <algorithm>
#include <cstdio>
#include <cstdlib>
#include <deque>
#include <filesystem>
#include <functional>

using superassist::recovery::NativeProcessor;
namespace smart=superassist::recovery::smart;
namespace intel=superassist::recovery::intel;
#define CHECK(expr) do { if(!(expr)){std::fprintf(stderr,"FAIL line %d: %s\n",__LINE__,#expr);std::exit(1);} } while(0)
#define STUB(name,args) STDMETHODIMP name args override {return E_NOTIMPL;}
namespace {
constexpr TfEditCookie cookie=42;
struct Document {
  std::wstring text;
  size_t start=0,end=0,first=0,last=0;
  int writes=0,selections=0,ends=0,ranges=0;
  bool active=false,resetOnEnd=false,failSelection=false,failWrite=false,interim=false;
  enum Policy { LeaveStart, FollowEnd, SelectWritten, StayInside, MoveOutside, Partial } policy=LeaveStart;
  std::function<void()> onWrite,onEnd,onSelection;
  void Write(size_t a,size_t b,const WCHAR* data,LONG count){
    text.replace(a,b-a,data,count);
    first=a;last=a+count;
    ++writes;
    start=end=first;
    if(policy==FollowEnd)start=end=last;
    if(policy==SelectWritten)end=last;
    if(policy==StayInside)start=end=first+1;
    if(policy==MoveOutside)start=end=0;
    if(policy==Partial)end=first+1;
    if(onWrite)onWrite();
  }
};
struct Range final:ITfRange {
  Document& d;
  size_t a,b;
  ULONG refs=1;
  Range(Document& doc,size_t i,size_t j):d(doc),a(i),b(j){++d.ranges;}
  ~Range(){--d.ranges;}
  STDMETHODIMP_(ULONG) AddRef() override{return ++refs;}
  STDMETHODIMP_(ULONG) Release() override{auto n=--refs;if(!n)delete this;return n;}
  STDMETHODIMP Clone(ITfRange** out) override{*out=new Range(d,a,b);return S_OK;}
  STDMETHODIMP IsEmpty(TfEditCookie,BOOL* out) override{*out=a==b;return S_OK;}
  static size_t anchor(ITfRange* other,TfAnchor e){
    auto r=static_cast<Range*>(other);return e==TF_ANCHOR_END?r->b:r->a;
  }
  STDMETHODIMP IsEqualStart(TfEditCookie,ITfRange* r,TfAnchor e,BOOL* out) override{
    *out=a==anchor(r,e);return S_OK;
  }
  STDMETHODIMP IsEqualEnd(TfEditCookie,ITfRange* r,TfAnchor e,BOOL* out) override{
    *out=b==anchor(r,e);return S_OK;
  }
  STDMETHODIMP CompareStart(TfEditCookie,ITfRange* r,TfAnchor e,LONG* out) override{
    *out=LONG(a)-LONG(anchor(r,e));return S_OK;
  }
  STDMETHODIMP CompareEnd(TfEditCookie,ITfRange* r,TfAnchor e,LONG* out) override{
    *out=LONG(b)-LONG(anchor(r,e));return S_OK;
  }
  STDMETHODIMP Collapse(TfEditCookie ec,TfAnchor e) override{
    CHECK(ec==cookie && e==TF_ANCHOR_END);a=b;return S_OK;
  }
  STDMETHODIMP SetText(TfEditCookie ec,DWORD,const WCHAR* data,LONG count) override{
    CHECK(ec==cookie && d.active && a==d.first && b==d.last);
    if(d.failWrite)return E_FAIL;
    d.Write(a,b,data,count);b=a+count;return S_OK;
  }
  STDMETHODIMP GetText(TfEditCookie ec,DWORD flags,WCHAR* out,ULONG cap,ULONG* n) override{
    CHECK(ec==cookie && d.active && a==d.first && b==d.last);
    *n=ULONG(d.text.copy(out,std::min<size_t>(cap,b-a),a));
    if(flags&TF_TF_MOVESTART)a+=*n;
    return S_OK;
  }
  STUB(QueryInterface,(REFIID,void**))
  STUB(GetFormattedText,(TfEditCookie,IDataObject**))
  STUB(GetEmbedded,(TfEditCookie,REFGUID,REFIID,IUnknown**))
  STUB(InsertEmbedded,(TfEditCookie,DWORD,IDataObject*))
  STUB(ShiftStart,(TfEditCookie,LONG,LONG*,const TF_HALTCOND*))
  STUB(ShiftEnd,(TfEditCookie,LONG,LONG*,const TF_HALTCOND*))
  STUB(ShiftStartToRange,(TfEditCookie,ITfRange*,TfAnchor))
  STUB(ShiftEndToRange,(TfEditCookie,ITfRange*,TfAnchor))
  STUB(ShiftStartRegion,(TfEditCookie,TfShiftDir,BOOL*))
  STUB(ShiftEndRegion,(TfEditCookie,TfShiftDir,BOOL*))
  STUB(AdjustForInsert,(TfEditCookie,ULONG,BOOL*))
  STUB(GetGravity,(TfGravity*,TfGravity*))
  STUB(SetGravity,(TfEditCookie,TfGravity,TfGravity))
  STUB(GetContext,(ITfContext**))
};
struct Scope final:ITfReadOnlyProperty,ITfInputScope {
  ULONG refs=1;
  InputScope value=IS_TEXT;
  STDMETHODIMP_(ULONG) AddRef() override{return ++refs;}
  STDMETHODIMP_(ULONG) Release() override{return --refs;}
  STDMETHODIMP QueryInterface(REFIID,void** out) override{
    *out=static_cast<ITfInputScope*>(this);AddRef();return S_OK;
  }
  STDMETHODIMP GetValue(TfEditCookie,ITfRange*,VARIANT* out) override{
    out->vt=VT_UNKNOWN;out->punkVal=static_cast<ITfInputScope*>(this);AddRef();return S_OK;
  }
  STDMETHODIMP GetInputScopes(InputScope** out,UINT* n) override{
    *out=static_cast<InputScope*>(CoTaskMemAlloc(sizeof(InputScope)));
    CHECK(*out);**out=value;*n=1;return S_OK;
  }
  STUB(GetType,(GUID*))
  STUB(EnumRanges,(TfEditCookie,IEnumTfRanges**,ITfRange*))
  STUB(GetContext,(ITfContext**))
  STUB(GetPhrase,(BSTR**,UINT*))
  STUB(GetRegularExpression,(BSTR*))
  STUB(GetSRGS,(BSTR*))
  STUB(GetXML,(BSTR*))
};
struct SelectionChange final:ITfEditRecord {
  STDMETHODIMP_(ULONG) AddRef() override{return 1;}
  STDMETHODIMP_(ULONG) Release() override{return 1;}
  STDMETHODIMP GetSelectionStatus(BOOL* changed) override{*changed=TRUE;return S_OK;}
  STUB(QueryInterface,(REFIID,void**))
  STUB(GetTextAndPropertyUpdates,(DWORD,const GUID**,ULONG,IEnumTfRanges**))
};
struct UiManager final:ITfUIElementMgr {
  ULONG refs=1;
  STDMETHODIMP_(ULONG) AddRef() override{return ++refs;}
  STDMETHODIMP_(ULONG) Release() override{return --refs;}
  STDMETHODIMP BeginUIElement(ITfUIElement*,BOOL* show,DWORD* id) override{*show=TRUE;*id=1;return S_OK;}
  STDMETHODIMP UpdateUIElement(DWORD) override{return S_OK;}
  STDMETHODIMP EndUIElement(DWORD) override{return S_OK;}
  STUB(QueryInterface,(REFIID,void**))
  STUB(GetUIElement,(DWORD,ITfUIElement**))
  STUB(EnumUIElements,(IEnumTfUIElements**))
};
struct Store final:ITfContext,ITfContextComposition,ITfComposition,ITfInsertAtSelection {
  Document d;
  ULONG refs=1;
  ITfCompositionSink* sink=nullptr;
  bool defer=false,reportScope=false;
  DWORD flags=0;
  Scope scope;
  std::function<void()> onDocument;
  std::deque<ITfEditSession*> queue;
  STDMETHODIMP_(ULONG) AddRef() override{return ++refs;}
  STDMETHODIMP_(ULONG) Release() override{return --refs;}
  STDMETHODIMP QueryInterface(REFIID iid,void** out) override{
    *out=nullptr;
    if(iid==IID_IUnknown || iid==IID_ITfContext)*out=static_cast<ITfContext*>(this);
    else if(iid==IID_ITfContextComposition)*out=static_cast<ITfContextComposition*>(this);
    else if(iid==IID_ITfInsertAtSelection)*out=static_cast<ITfInsertAtSelection*>(this);
    else return E_NOINTERFACE;
    AddRef();return S_OK;
  }
  STDMETHODIMP RequestEditSession(TfClientId,ITfEditSession* edit,DWORD mode,HRESULT* result) override{
    if(defer && (mode&TF_ES_READWRITE)==TF_ES_READWRITE){
      if(!queue.empty())CHECK(mode&TF_ES_ASYNC);
      queue.push_back(edit);edit->AddRef();*result=TS_S_ASYNC;
    }else *result=edit->DoEditSession(cookie);
    return S_OK;
  }
  HRESULT Run(){
    CHECK(!queue.empty());
    auto* edit=queue.front();queue.pop_front();
    auto hr=edit->DoEditSession(cookie);edit->Release();
    return hr;
  }
  void Flush(){while(!queue.empty())CHECK(Run()==S_OK);}
  STDMETHODIMP GetStatus(TF_STATUS* out) override{*out={};out->dwDynamicFlags=flags;return S_OK;}
  STDMETHODIMP GetSelection(TfEditCookie ec,ULONG,ULONG,TF_SELECTION* sel,ULONG* n) override{
    CHECK(ec==cookie);*sel={new Range(d,d.start,d.end),{TF_AE_NONE,d.interim}};*n=1;return S_OK;
  }
  STDMETHODIMP SetSelection(TfEditCookie ec,ULONG n,const TF_SELECTION* sel) override{
    auto r=static_cast<Range*>(sel->range);
    CHECK(ec==cookie && n==1 && !sel->style.fInterimChar && sel->style.ase==TF_AE_NONE);
    CHECK(&r->d==&d && r->a==r->b && r->a==d.last);
    ++d.selections;
    if(d.failSelection)return E_FAIL;
    d.start=d.end=r->a;
    if(d.onSelection)d.onSelection();
    return S_OK;
  }
  STDMETHODIMP StartComposition(TfEditCookie ec,ITfRange* pos,ITfCompositionSink* s,ITfComposition** out) override{
    CHECK(ec==cookie && !d.active && d.start==d.end && d.start==static_cast<Range*>(pos)->a);
    d.first=d.last=d.start;d.active=true;sink=s;*out=this;AddRef();return S_OK;
  }
  STDMETHODIMP GetRange(ITfRange** out) override{
    CHECK(d.active);*out=new Range(d,d.first,d.last);return S_OK;
  }
  STDMETHODIMP EndComposition(TfEditCookie ec) override{
    CHECK(ec==cookie && d.active);d.active=false;++d.ends;
    if(d.resetOnEnd)d.start=d.end=d.first;
    sink->OnCompositionTerminated(ec,this);
    if(d.onEnd)d.onEnd();
    return S_OK;
  }
  STDMETHODIMP InsertTextAtSelection(TfEditCookie ec,DWORD flags,const WCHAR* data,LONG n,ITfRange** out) override{
    CHECK(ec==cookie && !d.active && flags==0);
    if(d.failWrite)return E_FAIL;
    d.Write(d.start,d.end,data,n);*out=new Range(d,d.first,d.last);return S_OK;
  }
  STUB(InsertEmbeddedAtSelection,(TfEditCookie,DWORD,IDataObject*,ITfRange**))
  STUB(ShiftStart,(TfEditCookie,ITfRange*))
  STUB(ShiftEnd,(TfEditCookie,ITfRange*))
  STUB(InWriteSession,(TfClientId,BOOL*))
  STUB(EnumCompositions,(IEnumITfCompositionView**))
  STUB(FindComposition,(TfEditCookie,ITfRange*,IEnumITfCompositionView**))
  STUB(TakeOwnership,(TfEditCookie,ITfCompositionView*,ITfCompositionSink*,ITfComposition**))
  STUB(GetStart,(TfEditCookie,ITfRange**))
  STUB(GetEnd,(TfEditCookie,ITfRange**))
  STUB(GetActiveView,(ITfContextView**))
  STUB(EnumViews,(IEnumTfContextViews**))
  STUB(GetProperty,(REFGUID,ITfProperty**))
  STDMETHODIMP GetAppProperty(REFGUID,ITfReadOnlyProperty** out) override{
    if(!reportScope)return E_NOTIMPL;
    *out=&scope;scope.AddRef();return S_OK;
  }
  STUB(TrackProperties,(const GUID**,ULONG,const GUID**,ULONG,ITfReadOnlyProperty**))
  STUB(EnumProperties,(IEnumTfProperties**))
  STDMETHODIMP GetDocumentMgr(ITfDocumentMgr** out) override{
    *out=nullptr;if(onDocument)onDocument();return E_NOTIMPL;
  }
  STUB(CreateRangeBackup,(TfEditCookie,ITfRange*,ITfRangeBackup**))
};
struct Input {
  Store s;
  Document& d=s.d;
  NativeProcessor* p=new NativeProcessor;
  Input(std::wstring text=L"",size_t caret=0){
    d.text=std::move(text);d.start=d.end=caret;p->SetFocusForIsolatedTest(&s,1);
  }
  ~Input(){
    p->SetFocusForIsolatedTest(nullptr,0);
    CHECK(p->Release()==0 && s.refs==1 && s.scope.refs==1 && !d.ranges && !d.active && s.queue.empty());
  }
  void Spell(const std::wstring& t){CHECK(p->ApplyPreedit(&s,cookie,1,t)==S_OK);}
  void Commit(const std::wstring& t){CHECK(p->ApplyCommit(&s,cookie,1,t)==S_OK);}
  void Expect(const std::wstring& before,const std::wstring& after=L""){
    CHECK(d.text==before+after && d.start==before.size() && d.end==d.start);
  }
};
// Only this console thread's keyboard table changes. No keyboard events are
// sent to Windows, the desktop, or another application.
void SetTestModifiers(bool caps,int modifier=0){
  BYTE keys[256]{};
  keys[VK_CAPITAL]=caps?1:0;
  if(modifier)keys[modifier]=0x80;
  CHECK(SetKeyboardState(keys));
  CHECK((GetKeyState(VK_CAPITAL)&1)==caps);
}
void CheckKey(Input& i,WPARAM key,BOOL expected=TRUE){
  BOOL test=!expected,down=!expected;
  CHECK(i.p->OnTestKeyDown(&i.s,key,0,&test)==S_OK && test==expected);
  CHECK(i.p->OnKeyDown(&i.s,key,0,&down)==S_OK && down==expected);
}
void CheckKeyboardModes(){
  using namespace superassist::recovery;
  BYTE original[256]{};
  CHECK(GetKeyboardState(original));
  for(bool caps:{false,true}){
    SetTestModifiers(caps);
    auto core=QuickCore::Create();
    Input i;i.p->BindCore(core.get(),1);
    CheckKey(i,VK_CAPITAL,FALSE);
    CheckKey(i,VK_OEM_3);i.Expect(L"\u00b7");
    CHECK(PunctuationMark(VK_OEM_3,true,true)==L'\u00b7');
    for(int mod:{VK_CONTROL,VK_MENU,VK_LWIN,VK_RWIN,VK_SHIFT}){
      SetTestModifiers(caps,mod);
      CheckKey(i,L'N',FALSE);CheckKey(i,VK_OEM_3,FALSE);
    }
    i.Expect(L"\u00b7");CHECK(i.p->Preedit().empty());
    SetTestModifiers(caps);
    CheckKey(i,L'N');CheckKey(i,L'I');
    CHECK(i.p->Preedit()==L"ni" && !i.p->Candidates().empty());
    const auto word=i.p->Candidates().front();
    for(int mod:{VK_CONTROL,VK_MENU,VK_LWIN,VK_RWIN,VK_SHIFT}){
      SetTestModifiers(caps,mod);
      CheckKey(i,VK_OEM_PLUS,FALSE);CheckKey(i,VK_OEM_MINUS,FALSE);
    }
    SetTestModifiers(caps);
    CheckKey(i,VK_OEM_PLUS);CheckKey(i,VK_OEM_MINUS); // one-page boundaries
    CHECK(i.p->Preedit()==L"ni" && i.p->Candidates().front()==word);
    CheckKey(i,VK_OEM_3);
    i.Expect(L"\u00b7"+word+L"\u00b7");
    CheckKey(i,L'N');
    SetTestModifiers(!caps);CheckKey(i,VK_CAPITAL,FALSE);
    CheckKey(i,L'I');CheckKey(i,VK_BACK);
    CHECK(i.p->Preedit()==L"n");
    CheckKey(i,VK_ESCAPE);i.Expect(L"\u00b7"+word+L"\u00b7");
    // A Shift tap switches to English. Windows receives unmodified keys
    // and applies its normal layout and Caps Lock behavior.
    SetTestModifiers(caps,VK_SHIFT);CheckKey(i,VK_SHIFT);
    SetTestModifiers(caps);
    BOOL up=FALSE;
    CHECK(i.p->OnKeyUp(&i.s,VK_SHIFT,0,&up)==S_OK && up);
    CheckKey(i,L'N',FALSE);CheckKey(i,VK_OEM_3,FALSE);
    CheckKey(i,VK_OEM_PLUS,FALSE);CheckKey(i,VK_OEM_MINUS,FALSE);
    i.Expect(L"\u00b7"+word+L"\u00b7");
    auto emptyPage=QuickCore::Create();
    Input j;j.p->BindCore(emptyPage.get(),1);
    CheckKey(j,L'I');
    CHECK(j.p->Preedit()==L"i" && j.p->Candidates().empty());
    CheckKey(j,VK_OEM_3);j.Expect(L"i\u00b7");
    CHECK(j.p->Preedit().empty());
  }
  CHECK(SetKeyboardState(original));
  std::puts("TSF key routing passed (Caps Lock, middle dot, modifiers, English)");
}
void CheckReplacements(unsigned rounds){
  BYTE original[256]{};
  CHECK(GetKeyboardState(original));
  const std::wstring old=L"\U0001f600\r\n\u65e7\u6587",source=L"A"+old+L"B";
  const size_t end=1+old.size();
  SetTestModifiers(false);
  {
    Input i(source,1);i.d.end=end;
    i.Spell(L"n");i.Spell(L"ni");i.Spell(L"");
    CHECK(i.d.text==source && i.d.start==1 && i.d.end==end && !i.d.writes && !i.d.ranges);
    i.Spell(L"ni");i.Commit(L"\u4f60");i.Expect(L"A\u4f60",L"B");
    CHECK(i.d.writes==1);
  }
  for(InputScope scope:{IS_PASSWORD,IS_PRIVATE}){
    auto core=superassist::recovery::QuickCore::Create();
    Input i(source,1);i.d.end=end;i.p->BindCore(core.get(),1);
    i.s.reportScope=true;i.s.scope.value=scope;
    CheckKey(i,L'N',FALSE);CheckKey(i,VK_OEM_3,FALSE);
    CHECK(i.d.text==source && !i.d.ranges && !i.d.writes && i.p->Preedit().empty());
  }
  for(WPARAM pick:{WPARAM(VK_SPACE),WPARAM(L'1'),WPARAM(VK_RETURN),WPARAM(VK_OEM_3)}){
    auto core=superassist::recovery::QuickCore::Create();
    Input i(source,1);i.d.end=end;i.p->BindCore(core.get(),1);
    CheckKey(i,L'N');CheckKey(i,L'I');
    i.d.failWrite=true;CheckKey(i,pick);
    CHECK(!i.d.writes && i.d.text==source && i.d.start==1 && i.d.end==end);
  }
  {
    auto core=superassist::recovery::QuickCore::Create();
    Input i(source,1);i.d.end=end;i.p->BindCore(core.get(),1);
    CheckKey(i,VK_OEM_PLUS);CheckKey(i,VK_OEM_3);
    i.Expect(L"A=\u00b7",L"B");CHECK(i.d.writes==1);
  }
  for(bool reenter:{false,true}){
    auto core=superassist::recovery::QuickCore::Create();
    UiManager ui;
    superassist::recovery::CandidateWindow popup; // no HWND
    Input i(source,1);i.d.end=end;i.p->BindCore(core.get(),1);
    i.p->BindCandidateWindow(&popup);i.p->BindUiManager(&ui);
    i.p->SetCandidateAnchor({60,60,61,78},{0,0,1024,768},96);
    if(reenter)i.s.onDocument=[&]{i.p->SetFocusForIsolatedTest(nullptr,0);};
    CheckKey(i,L'N');
    if(reenter){
      CHECK(!popup.shown() && !i.d.writes && i.d.text==source && i.p->Preedit().empty());
    }else{
      CheckKey(i,L'I');
      CHECK(popup.shown() && !i.p->Candidates().empty());
      const auto& g=popup.geometry();
      CHECK(g.spelling.bottom>g.spelling.top && !g.cells.empty());
      const auto word=i.p->Candidates().front();
      CHECK(popup.ActivateAt({g.bounds.left+g.cells[0].hit.left+1,g.bounds.top+g.cells[0].hit.top+1}));
      i.Expect(L"A"+word,L"B");CHECK(i.d.writes==1);
    }
    i.p->BindUiManager(nullptr);i.p->BindCandidateWindow(nullptr);CHECK(ui.refs==1);
  }
  {
    auto core=superassist::recovery::QuickCore::Create();
    Input i(source,1);i.d.end=end;i.p->BindCore(core.get(),1);
    CheckKey(i,L'N');CheckKey(i,L'I');
    i.d.start=2;CheckKey(i,VK_SPACE);
    CHECK(i.d.text==source && i.d.start==2 && i.d.end==end && !i.d.writes);
  }
  {
    auto core=superassist::recovery::QuickCore::Create();
    Input i(source,1);i.s.defer=true;i.p->BindCore(core.get(),1);
    CheckKey(i,L'N'); // even a queued caret edit cannot take a new selection
    i.d.end=end;
    CHECK(i.s.Run()==S_FALSE && i.d.text==source && !i.d.writes && i.p->Preedit().empty());
  }
  for(unsigned n=0;n<rounds;++n){
    const unsigned action=n%16;
    SetTestModifiers((n/16)%2);
    auto core=superassist::recovery::QuickCore::Create();
    Input i(source,1);i.d.end=end;i.p->BindCore(core.get(),1);
    i.s.reportScope=(n/32)%2 || action==10;
    i.s.defer=action>=6 || (n/64)%2;
    CheckKey(i,L'N');CheckKey(i,L'I');
    CHECK(i.p->Preedit()==L"ni" && !i.p->Candidates().empty());
    CHECK(i.d.text==source && i.d.start==1 && i.d.end==end && !i.d.writes && !i.d.active && i.s.queue.empty());
    const auto word=i.p->Candidates().front();
    if(action<2){
      if(!action)CheckKey(i,VK_ESCAPE);
      else {CheckKey(i,VK_BACK);CheckKey(i,VK_BACK);}
      i.s.Flush();
      CHECK(i.d.text==source && i.d.start==1 && i.d.end==end && !i.d.writes && !i.d.selections);
    }else if(action<6){
      if(action==2)CheckKey(i,VK_RETURN);
      if(action==3)CheckKey(i,L'1');
      if(action==4)CheckKey(i,VK_OEM_3);
      if(action==5)CHECK(SUCCEEDED(i.p->SelectCandidate(&i.s,0)));
      i.s.Flush();
      i.Expect(L"A"+(action==2?std::wstring(L"ni"):word)+(action==4?L"\u00b7":L""),L"B");
      CHECK(i.d.writes==1);
    }else{
      CheckKey(i,VK_SPACE);
      CHECK(i.s.queue.size()==1 && !i.d.writes);
      if(action==6)i.d.start=0;
      if(action==7)i.d.end-=1;
      if(action==8)i.d.end=i.d.start;
      if(action==9)i.p->SetFocusForIsolatedTest(&i.s,1);
      if(action==10)i.s.scope.value=IS_PASSWORD;
      if(action==11)i.s.flags=TS_SD_READONLY;
      if(action==12)i.d.interim=true;
      if(action==13){
        SelectionChange change;
        CHECK(i.p->OnEndEdit(&i.s,cookie,&change)==S_OK);
      }
      if(action==14)i.d.failWrite=true;
      if(action==15){
        CheckKey(i,VK_OEM_3);
        i.s.Flush();
        i.Expect(L"A"+word+L"\u00b7",L"B");
        CHECK(i.d.writes==2);
      }else{
        CHECK(i.s.Run()!=S_OK && !i.d.writes && !i.d.selections && i.d.text==source);
      }
    }
    CHECK(!i.d.active && !i.d.ranges && i.p->Preedit().empty());
  }
  CHECK(SetKeyboardState(original));
  std::printf("PASS %u selection transactions (16 scenarios, Caps Lock on/off, sync + delayed, cancellation, moved selection, focus, password, write failure)\n",rounds);
}

// Optional end-to-end test against an isolated, built core_private_server
// and its adjacent resources. Only synthetic documents enter this fixture.
void CheckEngine(){
  using namespace superassist::corewire;
  namespace fs=std::filesystem;
  const auto exe=fs::absolute(L"engine/core_private_server.exe");
  CHECK(fs::is_regular_file(exe));
  auto scratch=fs::temp_directory_path()/(L"tsf-"+std::to_wstring(GetCurrentProcessId())+L"-"+std::to_wstring(GetTickCount64()));
  const auto profile=fs::temp_directory_path().wstring();
  CHECK(SetEnvironmentVariableW(L"LOCALAPPDATA",profile.c_str()));
  CHECK(SetEnvironmentVariableW(L"APPDATA",profile.c_str()));
  PrivatePipeTransport pipe(exe,scratch);
  CHECK(SetEnvironmentVariableW(L"LOCALAPPDATA",L""));
  Client core([&](const auto& q,auto& r){return pipe.Exchange(q,r,5000);});
  const auto created=core.Call(Op::Create,0);size_t pos=8;
  const auto id=Get32(created,pos);
  CHECK(id && core.Negotiate(id));
  auto features=std::make_shared<intel::Features>();features->learning=false;
  auto& slot=intel::Store::Get().slots["features"];
  slot.value=features;slot.nextCheck=GetTickCount64()+60000;
  BYTE original[256]{};CHECK(GetKeyboardState(original));
  for(int n=0;n<200;++n){
    SetTestModifiers((n/4)%2);
    Input i(L"AoldB",1);i.d.end=4;i.s.defer=(n/8)%2;i.p->BindCore(&core,id);
    for(auto k:std::wstring(L"NIHAO"))CheckKey(i,k);
    CHECK(!i.d.writes && i.d.text==L"AoldB" && !i.p->Candidates().empty());
    CHECK(i.p->Candidates().front()==L"\u4f60\u597d");
    const WPARAM key[]={VK_ESCAPE,VK_SPACE,L'1',VK_OEM_3};
    CheckKey(i,key[n%4]);i.s.Flush();
    if(n%4==0)CHECK(i.d.text==L"AoldB" && i.d.start==1 && i.d.end==4 && !i.d.writes);
    else {
      i.Expect(n%4==3?L"A\u4f60\u597d\u00b7":L"A\u4f60\u597d",L"B");
      CHECK(i.d.writes==1);
    }
  }
  int secondPagePicks=0;
  for(int n=0;n<32;++n){
    SetTestModifiers((n/8)%2);
    UiManager ui;
    superassist::recovery::CandidateWindow popup;
    const bool replacing=n%8!=7;
    Input i(replacing?L"AoldB":L"AB",1);
    if(replacing)i.d.end=4;
    i.s.defer=replacing && (n%8>=4 || n>=16);
    i.p->BindCore(&core,id);
    i.p->BindCandidateWindow(&popup);i.p->BindUiManager(&ui);
    i.p->SetCandidateAnchor({60,60,61,78},{0,0,1024,768},96);
    CheckKey(i,L'L');CheckKey(i,L'U');
    const auto& g=popup.geometry();
    const auto center=[&](const RECT& r){
      CHECK(r.right>r.left && r.bottom>r.top);
      return POINT{g.bounds.left+(r.left+r.right)/2,g.bounds.top+(r.top+r.bottom)/2};
    };
    const auto first=i.p->Candidates();
    CHECK(popup.shown() && !first.empty() && g.nextPage.right>g.nextPage.left);
    CheckKey(i,VK_OEM_MINUS);CHECK(first==i.p->Candidates());
    CheckKey(i,VK_OEM_PLUS);
    const auto second=i.p->Candidates();
    CHECK(!second.empty() && first!=second);
    CheckKey(i,VK_OEM_MINUS);CHECK(first==i.p->Candidates());
    CHECK(popup.WheelAt(center(g.currentPage),-WHEEL_DELTA));CHECK(second==i.p->Candidates());
    CHECK(popup.WheelAt(center(g.currentPage),WHEEL_DELTA));CHECK(first==i.p->Candidates());
    CHECK(popup.ActivateAt(center(g.nextPage)));CHECK(second==i.p->Candidates());
    CHECK(popup.ActivateAt(center(g.previousPage)));CHECK(first==i.p->Candidates());
    // Page size and ranking may change between builds. Exercise both
    // directions even if the requested surname has moved to page one.
    if(std::find(first.begin(),first.end(),L"\u5362")==first.end()){
      CheckKey(i,VK_OEM_PLUS);++secondPagePicks;
    }
    const auto words=i.p->Candidates();
    const auto found=std::find(words.begin(),words.end(),L"\u5362");
    CHECK(found!=words.end());
    const auto index=static_cast<unsigned>(found-words.begin());
    CHECK(index<g.cells.size() && i.p->Preedit()==L"lu");
    if(replacing)CHECK(i.d.text==L"AoldB" && i.d.start==1 && i.d.end==4 && !i.d.writes && i.s.queue.empty());
    if(n%8==0){
      CheckKey(i,VK_ESCAPE);
      CHECK(i.d.text==L"AoldB" && i.d.start==1 && i.d.end==4 && !i.d.writes);
    }else{
      if(n%8==1 && index<9)CheckKey(i,WPARAM(L'1'+index));
      else if(n%8==2){
        for(unsigned k=0;k<index;++k)CheckKey(i,VK_DOWN);
        CheckKey(i,VK_SPACE);
      }else CHECK(popup.ActivateAt(center(g.cells[index].hit)));
      if(n%8>=4 && n%8<=6){
        CHECK(i.s.queue.size()==1);
        if(n%8==4)i.d.start=2;
        if(n%8==5)i.p->SetFocusForIsolatedTest(&i.s,1);
        if(n%8==6){i.s.reportScope=true;i.s.scope.value=IS_PASSWORD;}
        CHECK(i.s.Run()!=S_OK && !i.d.writes && i.d.text==L"AoldB");
      }else{
        i.s.Flush();i.Expect(L"A\u5362",L"B");
        if(replacing)CHECK(i.d.writes==1);
      }
    }
    i.p->BindUiManager(nullptr);i.p->BindCandidateWindow(nullptr);CHECK(ui.refs==1);
  }
  std::printf("PASS 32 real engine lu paging cases (%d located U+5362 on page two, -/=, wheel, footer, number, space, click, cancel, stale edits, inline)\n",secondPagePicks);
  CHECK(SetKeyboardState(original));
  CHECK(core.Call(Op::Destroy,id)[5]==0);
  std::printf("PASS 200 real engine selections (build %s, 1200 keys, nihao, cancel, space, number, middle dot)\n",core.build_.c_str());
}

// Two negotiated clients, two actual servers, independent Rime slots.
// A synthetic edit session has to reach PostLearn without direct injection.
void CheckShared(const std::filesystem::path& exe){
  using namespace superassist::corewire;
  namespace fs=std::filesystem;
  auto root=fs::temp_directory_path()/(L"shared-"+std::to_wstring(GetCurrentProcessId())+L"-"+std::to_wstring(GetTickCount64()));
  CHECK(fs::create_directory(root));
  CHECK(SetEnvironmentVariableW(L"LOCALAPPDATA",root.c_str()));
  CHECK(SetEnvironmentVariableW(L"APPDATA",root.c_str()));
  PrivatePipeTransport a(exe,root/L"a"),b(exe,root/L"b");
  CHECK(SetEnvironmentVariableW(L"LOCALAPPDATA",L""));
  Client writer([&](const auto& q,auto& r){return a.Exchange(q,r,5000);});
  Client reader([&](const auto& q,auto& r){return b.Exchange(q,r,5000);});
  auto open=[](Client& client){
    auto r=client.Call(Op::Create,0);size_t pos=8;
    auto id=Get32(r,pos);CHECK(id && client.Negotiate(id));return id;
  };
  auto x=open(writer),y=open(reader);
  auto spell=[](Input& i){
    for(auto key:std::wstring(L"CHUANGKUANG"))CheckKey(i,key);
    CHECK(!i.p->Candidates().empty());
  };
  SetTestModifiers(false);
  auto expected=L"\u5e8a\u6846";
  {
    Input i;i.p->BindCore(&reader,y);spell(i);
    CHECK(i.p->Candidates().front()!=expected);
    CheckKey(i,VK_ESCAPE);i.s.Flush();
  }
  {
    Input i;i.p->BindCore(&writer,x);spell(i);
    for(auto word:{L"\u5e8a",L"\u6846"}){
      const auto& c=i.p->Candidates();
      auto it=std::find(c.begin(),c.end(),word);
      CHECK(it!=c.end() && it-c.begin()<9);
      CheckKey(i,L'1'+(it-c.begin()));
      i.s.Flush();
    }
    i.Expect(expected);
  }
  const auto until=GetTickCount64()+10000;
  while(!writer.Call(Op::Drain,x)[7]){CHECK(GetTickCount64()<until);Sleep(1);}
  CHECK(fs::exists(root/L"SuperAssist-Windows"/L"confirmed-phrases.tsv"));
  {
    Input i;i.p->BindCore(&reader,y);spell(i);
    CHECK(i.p->Candidates().front()==expected);
    CheckKey(i,VK_SPACE);i.s.Flush();i.Expect(expected);
  }
  std::puts("PASS TSF split pick, accepted edit, PostLearn and second engine space commit");
}
} // namespace
int main(int argc,char** argv){
  CHECK(SetEnvironmentVariableW(L"LOCALAPPDATA",L"")!=FALSE);
  // An invalid directory also disables cloud config lookup in the cwd.
  CHECK(SetEnvironmentVariableW(L"SUPERASSIST_CLOUD_ROOT",L"<disabled>")!=FALSE);
  CHECK(SetEnvironmentVariableW(L"SUPERASSIST_HABIT_TEST_ROOT",L"")!=FALSE);
  intel::Store::Get().memoryOnly=true;
  CheckKeyboardModes();
  const std::string mode=argc>1?argv[1]:"";
  if(mode=="--shared" && argc==3){CheckShared(std::filesystem::absolute(argv[2]));return 0;}
  CheckReplacements(mode=="--pressure"?10000:128);
  if(mode=="--engine")CheckEngine();
  const std::wstring hello=L"\u4f60\u597d",people=L"\u4eba\u7c7b",emoji=L"\U0001f600",han=L"\U00020000";
  for(bool reset:{false,true}){
    Input i;i.d.resetOnEnd=reset;
    i.Spell(L"ni hao ni hao");i.Expect(L"ni hao ni hao");
    i.Commit(hello+hello);i.Expect(hello+hello);
    for(auto t:{L"r",L"ren",L"ren l",L"ren lei",L"ren le",L"ren lei"}){
      i.Spell(t);i.Expect(hello+hello+t);
    }
    i.Commit(people);i.Expect(hello+hello+people);
    i.Spell(L"d");i.Expect(hello+hello+people+L"d");
    i.Spell(L"");i.Expect(hello+hello+people);CHECK(i.d.ends==3);
  }
  for(auto policy:{Document::LeaveStart,Document::FollowEnd,Document::StayInside,Document::SelectWritten}){
    Input i(emoji+hello,emoji.size());i.d.policy=policy;
    i.Spell(L"ren lei");i.Expect(emoji+L"ren lei",hello);
    i.Commit(han+emoji);i.Expect(emoji+han+emoji,hello);
    i.Commit(people);i.Expect(emoji+han+emoji+people,hello);
    if(policy==Document::FollowEnd)CHECK(i.d.selections==0);
  }
  {
    Input i(L"AB",1);i.s.defer=true;
    i.Spell(L"ni hao");
    for(const auto& t:{hello,people,emoji,han})CHECK(SUCCEEDED(i.p->QueueCommit(&i.s,t)));
    CHECK(i.s.queue.size()==4);i.s.Flush();
    i.Expect(L"A"+hello+people+emoji+han,L"B");
    CHECK(i.d.ends==1 && i.d.writes==5);
  }
  for(auto policy:{Document::MoveOutside,Document::Partial}){
    Input i(L"AB",1);i.d.policy=policy;
    i.Spell(L"ni hao");i.Commit(hello);CHECK(i.d.selections==0);
    Input j(L"AB",1);j.d.policy=policy;
    j.Commit(people);CHECK(j.d.selections==0);
  }
  {
    Input i;i.d.failSelection=true;
    i.Spell(L"ni hao");i.Commit(hello);
    CHECK(i.d.text==hello && i.d.writes==2 && i.d.ends==1 && i.d.selections>0);
  }
  {
    Input i;i.d.failWrite=true;
    CHECK(FAILED(i.p->ApplyPreedit(&i.s,cookie,1,L"ni")));
    CHECK(i.d.writes==0 && i.d.selections==0);
  }
  {
    Input i(L"AB",1);i.d.onSelection=[&]{i.p->SetFocusForIsolatedTest(nullptr,0);};
    i.Spell(L"ni");i.Expect(L"A",L"B");CHECK(i.d.ends==1);
  }
  {
    Input i;i.Spell(L"ni");i.d.resetOnEnd=true;
    i.d.onEnd=[&]{i.p->SetFocusForIsolatedTest(nullptr,0);};
    i.Commit(hello);CHECK(i.d.start==0 && i.d.text==hello);
  }
  {
    Input i;i.d.onWrite=[&]{i.p->SetFocusForIsolatedTest(nullptr,0);};
    i.Commit(emoji);CHECK(i.d.text==emoji && !i.d.selections);
  }
  if(argc>1 && std::string(argv[1])=="--model"){
    smart::Prepare();
    for(int n=0;n<5000 && !smart::Builtin().Ready();++n)Sleep(1);
    CHECK(smart::Builtin().Ready());
    for(bool continuous:{false,true})for(bool async:{false,true}){
      auto features=std::make_shared<intel::Features>();
      features->continuous=continuous;features->learning=false;
      auto& slot=intel::Store::Get().slots["features"];
      slot.value=features;slot.nextCheck=GetTickCount64()+60000;
      Input i(L"AB",1);i.s.defer=async;
      i.Spell(L"ni hao");
      CHECK(SUCCEEDED(i.p->QueueCommit(&i.s,hello)));i.s.Flush();
      i.Expect(L"A"+hello,L"B");CHECK(!i.p->Candidates().empty());
      const auto word=i.p->Candidates().front();
      CHECK(SUCCEEDED(i.p->SelectCandidate(&i.s,0)));i.s.Flush();
      i.Expect(L"A"+hello+word,L"B");
      if(continuous){
        CHECK(!i.p->Candidates().empty());
        const auto next=i.p->Candidates().front();
        CHECK(SUCCEEDED(i.p->SelectCandidate(&i.s,0)));i.s.Flush();
        i.Expect(L"A"+hello+word+next,L"B");
        continue;
      }
      CHECK(i.p->Candidates().empty());
      CHECK(SUCCEEDED(i.p->QueueCommit(&i.s,hello)));i.s.Flush();
      i.Expect(L"A"+hello+word+hello,L"B");CHECK(!i.p->Candidates().empty());
    }
    std::puts("model prediction + synchronous and queued selection passed");
  }
  std::printf("TSF caret tests passed (%zu bit)\n",sizeof(void*)*8);
}
