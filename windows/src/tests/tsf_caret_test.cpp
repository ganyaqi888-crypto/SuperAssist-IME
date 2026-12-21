// Link the desktop DLL objects (except tsf_dll) with this console test.
// --model additionally exercises SelectCandidate using the matching model
// beside the executable. No activation, real document, keystrokes or profile.
#include "../tsf_native_processor.h"
#include "../smart_pinyin.h"
#include "../intel_store.h"
#include <cstdio>
#include <cstdlib>
#include <deque>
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
  bool active=false,resetOnEnd=false,failSelection=false,failWrite=false;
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
struct Store final:ITfContext,ITfContextComposition,ITfComposition,ITfInsertAtSelection {
  Document d;
  ULONG refs=1;
  ITfCompositionSink* sink=nullptr;
  bool defer=false;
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
  void Flush(){
    while(!queue.empty()){
      auto* edit=queue.front();queue.pop_front();
      CHECK(edit->DoEditSession(cookie)==S_OK);edit->Release();
    }
  }
  STDMETHODIMP GetStatus(TF_STATUS* out) override{*out={};return S_OK;}
  STDMETHODIMP GetSelection(TfEditCookie ec,ULONG,ULONG,TF_SELECTION* sel,ULONG* n) override{
    CHECK(ec==cookie);*sel={new Range(d,d.start,d.end),{TF_AE_NONE,FALSE}};*n=1;return S_OK;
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
  STUB(GetAppProperty,(REFGUID,ITfReadOnlyProperty**))
  STUB(TrackProperties,(const GUID**,ULONG,const GUID**,ULONG,ITfReadOnlyProperty**))
  STUB(EnumProperties,(IEnumTfProperties**))
  STUB(GetDocumentMgr,(ITfDocumentMgr**))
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
    CHECK(p->Release()==0 && s.refs==1 && !d.ranges && !d.active && s.queue.empty());
  }
  void Spell(const std::wstring& t){CHECK(p->ApplyPreedit(&s,cookie,1,t)==S_OK);}
  void Commit(const std::wstring& t){CHECK(p->ApplyCommit(&s,cookie,1,t)==S_OK);}
  void Expect(const std::wstring& before,const std::wstring& after=L""){
    CHECK(d.text==before+after && d.start==before.size() && d.end==d.start);
  }
};
} // namespace
int main(int argc,char** argv){
  CHECK(SetEnvironmentVariableW(L"LOCALAPPDATA",L"")!=FALSE);
  intel::Store::Get().memoryOnly=true;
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
