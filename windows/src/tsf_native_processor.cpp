#include "tsf_native_processor.h"
#include "core_ipc_client.h"
#include "pilot_tsf_clsid.h"
#include "utf8_strict.h"
#ifdef SUPERASSIST_DESKTOP
#include "desktop_input.h"
#include "toolbar_modes.h"
#include "dictation_edit.h"
#include "safe_learning.h"
#include "core_startup.h"
#include "quick_core.h"
#endif
#ifdef _WIN32
#include <new>
#include <utility>
#include <filesystem>
#include <cstring>
#if defined(SUPERASSIST_DESKTOP) && (defined(SUPERASSIST_ENABLE_CONFIRMED_HABITS) || defined(SUPERASSIST_HABIT_TEST_ONLY))
#include "confirmed_habits.h"
#include "phrase_habits.h"
#include "phrase_remote.h"
#include "smart_pinyin.h"
#include "typo_decoder.h"
#include "intel_input.h"
#include "rank_pipeline.h"
#endif
namespace superassist::recovery {
namespace {
#ifndef SUPERASSIST_DESKTOP
void CorePathAnchor(){}
std::atomic<unsigned> next_scratch{1};
#else
HWND InputWindow() noexcept {
  GUITHREADINFO info{};
  info.cbSize=sizeof(info);
  return GetGUIThreadInfo(GetCurrentThreadId(),&info)?info.hwndFocus:nullptr;
}
#endif
bool ShortcutModifierDown(){return (GetKeyState(VK_CONTROL)&0x8000)||(GetKeyState(VK_MENU)&0x8000)||(GetKeyState(VK_LWIN)&0x8000)||(GetKeyState(VK_RWIN)&0x8000);}
#if defined(SUPERASSIST_DESKTOP) && (defined(SUPERASSIST_ENABLE_CONFIRMED_HABITS) || defined(SUPERASSIST_HABIT_TEST_ONLY))
bool AllowedChoice(const std::string& code,const std::string& word) noexcept {
  return code.size()==1?learning::SafePair(code,word):AllowPhrase(code,word);
}
unsigned ContextToken(const std::string& code,const std::string& word,bool blocked) noexcept {
  if(blocked || learning::PrivateLead(word) || !AllowedChoice(code,word) || !ReadDesktopOptions().smart)
    return smart::None;
  return smart::Builtin().Lookup(word);
}
#endif
bool SameComObject(IUnknown* left,IUnknown* right){
  if(!left||!right)return left==right;
  if(left==right)return true;
  IUnknown* left_identity=nullptr;IUnknown* right_identity=nullptr;
  const HRESULT left_hr=left->QueryInterface(IID_IUnknown,reinterpret_cast<void**>(&left_identity));
  const HRESULT right_hr=right->QueryInterface(IID_IUnknown,reinterpret_cast<void**>(&right_identity));
  const bool same=SUCCEEDED(left_hr)&&SUCCEEDED(right_hr)&&left_identity==right_identity;
  if(left_identity)left_identity->Release();
  if(right_identity)right_identity->Release();
  return same;
}
class CommitEdit final : public ITfEditSession {
 public:
  CommitEdit(NativeProcessor* owner, ITfContext* context, std::shared_ptr<const unsigned long long> generation,
             std::wstring text, const std::string& code, const std::string& chosen,unsigned token,
             const correction::Proof& proof,unsigned long long ticket,const std::string& repairCode,
             const std::string& phraseCode,bool fromPrediction,SelectionTarget target)
      : owner_(owner), context_(context), generation_(generation), text_(std::move(text)),
         code_(code), chosen_(chosen),repair_code_(repairCode),phrase_code_(phraseCode),token_(token),proof_(proof),
         ticket_(ticket),from_prediction_(fromPrediction),target_(std::move(target)) {owner_->AddRef();context_->AddRef();}
  STDMETHODIMP QueryInterface(REFIID iid,void** out) override {if(!out)return E_POINTER;*out=nullptr;if(iid==IID_IUnknown||iid==IID_ITfEditSession){*out=static_cast<ITfEditSession*>(this);AddRef();return S_OK;}return E_NOINTERFACE;}
  STDMETHODIMP_(ULONG) AddRef() override {return ++refs_;}
  STDMETHODIMP_(ULONG) Release() override {ULONG n=--refs_;if(!n)delete this;return n;}
  STDMETHODIMP DoEditSession(TfEditCookie cookie) override {
    const auto generation=std::move(generation_);
    if(!generation)return TF_E_DISCONNECTED;
    const HRESULT hr=owner_->ApplyCommit(context_,cookie,*generation,text_,ticket_,std::move(target_));
#if defined(SUPERASSIST_DESKTOP) && (defined(SUPERASSIST_ENABLE_CONFIRMED_HABITS) || defined(SUPERASSIST_HABIT_TEST_ONLY))
    // RequestEditSession can merely queue the write. Only this callback knows
    // its result. Keep the captured selection independent of later Core views.
    // A host can change input scopes during the write itself. Revalidate
    // before every form of learning, including the in-memory context token.
    // The already accepted text belongs to the host and must not be replayed.
    TF_STATUS status{};
    const bool known=hr==S_OK && context_->GetStatus(&status)==S_OK;
    const bool scope_ok=hr==S_OK && !(status.dwDynamicFlags&(TS_SD_READONLY|TS_SD_LOADING)) &&
                        AllowedInEdit(context_,cookie);
    const bool accepted=hr==S_OK && owner_->CommitSucceeded(context_,*generation,known?token_:UINT32_MAX,
                                                           scope_ok,cookie) && known;
    owner_->FinishCorrection(proof_,accepted);
    if(accepted && !code_.empty() && !recorded_ && intel::Store::Get().features().learning){
      recorded_=true;
      if(code_.size()==1)(void)ConfirmedHabits{}.AfterCommit(code_,chosen_);
      else if(AllowPhrase(code_,chosen_))(void)PhraseHabits{}.AfterCommit(code_,chosen_);
    }
    const bool delegated=accepted && owner_->ConfirmInEngine(text_,phrase_code_,repair_code_);
    if(accepted && !delegated && !repair_code_.empty()){
      try{
        auto& store=intel::Store::Get();
        const auto word=intel::Narrow(text_);
        if(store.features().learning && intel::IsCjkWord(text_) &&
           !smart::CorrectionSearch::Sensitive(repair_code_,word))
          store.learnCorrection(repair_code_,word);
      }catch(...){}
    }
    if(accepted && !delegated && !phrase_code_.empty()){
      try{
        auto& st=intel::Store::Get();
        const auto word=intel::Narrow(text_);
        if(st.features().learning && intel::IsCjkWord(text_) &&
           !smart::CorrectionSearch::Sensitive(phrase_code_,word))
          st.confirmPhrase(phrase_code_,word);
      }catch(...){}
    }
    if(accepted)owner_->AfterCommitIntel(text_,delegated);
    if(accepted)owner_->RequestPrediction(context_,*generation,text_,from_prediction_);
#endif
    return hr;
  }
 private:
  ~CommitEdit(){context_->Release();owner_->Release();}
  std::atomic<ULONG> refs_{1};NativeProcessor* owner_;ITfContext* context_;
  std::shared_ptr<const unsigned long long> generation_;std::wstring text_;
  const std::string code_,chosen_,repair_code_,phrase_code_;
  const unsigned token_;
  const correction::Proof proof_;
  const unsigned long long ticket_;
  const bool from_prediction_;
  SelectionTarget target_;
  bool recorded_=false;
};
class PredictionEdit final : public ITfEditSession {
 public:
  PredictionEdit(NativeProcessor* owner,ITfContext* context,unsigned long long generation,std::wstring text)
    :owner_(owner),context_(context),generation_(generation),text_(std::move(text)){owner_->AddRef();context_->AddRef();}
  STDMETHODIMP QueryInterface(REFIID iid,void** out) override{if(!out)return E_POINTER;*out=nullptr;if(iid==IID_IUnknown||iid==IID_ITfEditSession){*out=static_cast<ITfEditSession*>(this);AddRef();return S_OK;}return E_NOINTERFACE;}
  STDMETHODIMP_(ULONG) AddRef() override{return ++refs_;}
  STDMETHODIMP_(ULONG) Release() override{ULONG n=--refs_;if(!n)delete this;return n;}
  STDMETHODIMP DoEditSession(TfEditCookie) override{owner_->PresentPrediction(context_,generation_,text_);return S_OK;}
 private:
  ~PredictionEdit(){context_->Release();owner_->Release();}
  std::atomic<ULONG> refs_{1};NativeProcessor* owner_;ITfContext* context_;unsigned long long generation_;std::wstring text_;
};
class PreeditEdit final : public ITfEditSession {
 public:
  PreeditEdit(NativeProcessor* owner,ITfContext* context,unsigned long long generation,std::wstring text,unsigned long long ticket,bool startup=false,SelectionTarget target={})
    :owner_(owner),context_(context),generation_(generation),text_(std::move(text)),ticket_(ticket),startup_(startup),target_(std::move(target)){owner_->AddRef();context_->AddRef();}
  STDMETHODIMP QueryInterface(REFIID iid,void** out) override{if(!out)return E_POINTER;*out=nullptr;if(iid==IID_IUnknown||iid==IID_ITfEditSession){*out=static_cast<ITfEditSession*>(this);AddRef();return S_OK;}return E_NOINTERFACE;}
  STDMETHODIMP_(ULONG) AddRef() override{return ++refs_;}
  STDMETHODIMP_(ULONG) Release() override{ULONG n=--refs_;if(!n)delete this;return n;}
  bool Attempted() const noexcept{return attempted_;}
  STDMETHODIMP DoEditSession(TfEditCookie cookie) override{
    if(attempted_)return S_FALSE;
    attempted_=true;
    return owner_->ApplyPreedit(context_,cookie,generation_,text_,ticket_,startup_,std::move(target_));
  }
 private:
  ~PreeditEdit(){context_->Release();owner_->Release();}
  std::atomic<ULONG> refs_{1};NativeProcessor* owner_;ITfContext* context_;unsigned long long generation_;std::wstring text_;
  const unsigned long long ticket_;
  const bool startup_;
  SelectionTarget target_;
  bool attempted_=false;
};
// Never clear an arbitrary application selection. Read only the range of
// our outstanding composition, capped to its last acknowledged preedit.
HRESULT EraseOwnPreedit(ITfComposition* composition,TfEditCookie cookie,const std::wstring& expected){
  if(!composition || expected.empty() || expected.size()>512 || cookie==TF_INVALID_COOKIE)return S_FALSE;
  ITfRange* range=nullptr;
  HRESULT hr=composition->GetRange(&range);
  if(FAILED(hr)||!range)return FAILED(hr)?hr:E_FAIL;
  WCHAR buffer[513]{};
  ULONG n=0;
  hr=range->GetText(cookie,0,buffer,static_cast<ULONG>(expected.size()+1),&n);
  if(SUCCEEDED(hr)){
    if(n==expected.size() && expected.compare(0,n,buffer,n)==0)hr=range->SetText(cookie,0,L"",0);
    else hr=S_FALSE;
  }
  SecureZeroMemory(buffer,sizeof(buffer));
  range->Release();
  return hr;
}
class CleanupEdit final : public ITfEditSession {
 public:
  CleanupEdit(NativeProcessor* owner,ITfComposition* composition,std::wstring text,
              std::shared_ptr<const std::uintptr_t> pending):
      owner_(owner),composition_(composition),expected_(std::move(text)),pending_(std::move(pending)){owner_->AddRef();composition_->AddRef();}
  STDMETHODIMP QueryInterface(REFIID iid,void** out) override{if(!out)return E_POINTER;*out=nullptr;if(iid==IID_IUnknown||iid==IID_ITfEditSession){*out=static_cast<ITfEditSession*>(this);AddRef();return S_OK;}return E_NOINTERFACE;}
  STDMETHODIMP_(ULONG) AddRef() override{return ++refs_;}
  STDMETHODIMP_(ULONG) Release() override{ULONG n=--refs_;if(!n)delete this;return n;}
  STDMETHODIMP DoEditSession(TfEditCookie cookie) override{
    if(executed_.exchange(true))return S_FALSE;
    const auto status=
#ifdef SUPERASSIST_DESKTOP
      voice_?dictation::EraseLive(composition_,cookie,expected_):
#endif
      EraseOwnPreedit(composition_,cookie,expected_);
    const auto ended=composition_->EndComposition(cookie);
    pending_.reset();
    return FAILED(status)?status:ended;
  }
  static void Request(NativeProcessor* owner,ITfComposition* composition,
                      ITfContext* context,TfClientId id,std::wstring text,
                      std::shared_ptr<const std::uintptr_t> pending,bool voice){
    auto* edit=new(std::nothrow) CleanupEdit(owner,composition,std::move(text),std::move(pending));
    if(!edit)return;
    edit->voice_=voice;
    HRESULT result=E_FAIL;
    auto hr=context->RequestEditSession(id,edit,TF_ES_SYNC|TF_ES_READWRITE,&result);
    if(!edit->executed_.load() && (FAILED(hr) || FAILED(result))){
      (void)context->RequestEditSession(id,edit,TF_ES_ASYNC|TF_ES_READWRITE,&result);
    }
    edit->Release();
  }
 private:
  ~CleanupEdit(){composition_->Release();owner_->Release();}
  std::atomic<ULONG> refs_{1};
  std::atomic<bool> executed_{false};
  bool voice_=false;
  NativeProcessor* owner_;
  ITfComposition* composition_;
  std::wstring expected_;
  std::shared_ptr<const std::uintptr_t> pending_;
};
class ReadAnchorEdit final : public ITfEditSession {
 public:
  ReadAnchorEdit(NativeProcessor* owner,ITfContext* context,unsigned long long generation):owner_(owner),context_(context),generation_(generation){owner_->AddRef();context_->AddRef();}
  STDMETHODIMP QueryInterface(REFIID iid,void** out) override{if(!out)return E_POINTER;*out=nullptr;if(iid==IID_IUnknown||iid==IID_ITfEditSession){*out=static_cast<ITfEditSession*>(this);AddRef();return S_OK;}return E_NOINTERFACE;}
  STDMETHODIMP_(ULONG) AddRef() override{return ++refs_;}
  STDMETHODIMP_(ULONG) Release() override{ULONG n=--refs_;if(!n)delete this;return n;}
  STDMETHODIMP DoEditSession(TfEditCookie cookie) override{return owner_->ResolveCandidateAnchor(context_,cookie,generation_);}
 private:
  ~ReadAnchorEdit(){context_->Release();owner_->Release();}
  std::atomic<ULONG> refs_{1};NativeProcessor* owner_;ITfContext* context_;unsigned long long generation_;
};
}
STDMETHODIMP NativeProcessor::QueryInterface(REFIID iid,void** out){if(!out)return E_POINTER;*out=nullptr;if(iid==IID_IUnknown||iid==IID_ITfTextInputProcessor)*out=static_cast<ITfTextInputProcessor*>(this);else if(iid==IID_ITfKeyEventSink)*out=static_cast<ITfKeyEventSink*>(this);else if(iid==IID_ITfCompositionSink)*out=static_cast<ITfCompositionSink*>(this);else if(iid==IID_ITfThreadMgrEventSink)*out=static_cast<ITfThreadMgrEventSink*>(this);
  else if(iid==IID_ITfTextEditSink)*out=static_cast<ITfTextEditSink*>(this);
#ifdef _MSC_VER
  else if(iid==IID_ITfTextLayoutSink)*out=static_cast<ITfTextLayoutSink*>(this);
#else
  else if(iid==kTextLayoutSinkIid)*out=static_cast<ITfTextLayoutSink*>(this);
#endif
  else return E_NOINTERFACE;
  AddRef();return S_OK;}
STDMETHODIMP_(ULONG) NativeProcessor::AddRef(){return ++refs_;}
STDMETHODIMP_(ULONG) NativeProcessor::Release(){ULONG n=--refs_;if(!n)delete this;return n;}
STDMETHODIMP NativeProcessor::Activate(ITfThreadMgr* mgr,TfClientId id){return ActivateInternal(mgr,id,true);}
#ifdef SUPERASSIST_ISOLATED_TEST
HRESULT NativeProcessor::ActivateForIsolatedRealDocumentTest(ITfThreadMgr* mgr,TfClientId id){const HRESULT hr=ActivateInternal(mgr,id,false);if(SUCCEEDED(hr))suppress_inline_for_real_document_test_=true;return hr;}
#endif
HRESULT NativeProcessor::ActivateInternal(ITfThreadMgr* mgr,TfClientId id,bool advise_key_sink){if(!mgr)return E_INVALIDARG;if(manager_)return E_UNEXPECTED;manager_=mgr;manager_->AddRef();client_id_=id;ITfKeystrokeMgr* keys=nullptr;HRESULT hr=S_OK;
  if(advise_key_sink)hr=manager_->QueryInterface(IID_ITfKeystrokeMgr,reinterpret_cast<void**>(&keys));
  if(advise_key_sink && SUCCEEDED(hr) && !keys)hr=E_NOINTERFACE;
  if(advise_key_sink&&SUCCEEDED(hr)){
    hr=keys->AdviseKeyEventSink(id,this,TRUE);
    if(hr==E_INVALIDARG){ITfClientId* ids=nullptr;
      if(SUCCEEDED(manager_->QueryInterface(IID_ITfClientId,reinterpret_cast<void**>(&ids)))&&ids){
        TfClientId service_id=0;
        if(SUCCEEDED(ids->GetClientId(kPilotTextServiceClsid,&service_id))&&service_id&&service_id!=id){
          const HRESULT retry=keys->AdviseKeyEventSink(service_id,this,TRUE);
          hr=retry;
          if(SUCCEEDED(retry))client_id_=service_id;
        }
        ids->Release();
      }
    }
    keys->Release();
  }
  if(FAILED(hr)){client_id_=0;manager_->Release();manager_=nullptr;return hr;}
  key_sink_advised_=advise_key_sink;
#ifdef SUPERASSIST_DESKTOP
  english_=!ReadDesktopOptions().chinese;
  first_inline_=true;
  if(key_sink_advised_){
    toolbar_signal_.Start(english_,!ascii_punctuation_,fullwidth_);
    toolbar_.Start(this,&ToolbarCommand);
    voice_.Start(this,&Voice);
  }
#endif
  ITfSource* source=nullptr;if(SUCCEEDED(manager_->QueryInterface(IID_ITfSource,reinterpret_cast<void**>(&source)))&&source){DWORD cookie=0;const HRESULT advise=source->AdviseSink(IID_ITfThreadMgrEventSink,static_cast<ITfThreadMgrEventSink*>(this),&cookie);if(SUCCEEDED(advise)){thread_source_=source;thread_cookie_=cookie;}else source->Release();}
  // TSF activates in shell processes and non-editable windows too. Register
  // sinks immediately, but defer both child creation and IPC to a real key.
  ITfUIElementMgr* ui=nullptr;
  if(SUCCEEDED(manager_->QueryInterface(IID_ITfUIElementMgr,reinterpret_cast<void**>(&ui)))&&ui){
    BindUiManager(ui);ui->Release();
  }
  RefreshFocus();
  return S_OK;
}
STDMETHODIMP NativeProcessor::Deactivate(){
#ifdef SUPERASSIST_DESKTOP
#if defined(SUPERASSIST_ENABLE_CONFIRMED_HABITS) || defined(SUPERASSIST_HABIT_TEST_ONLY)
  CloudShutdown();
#endif
  try{ intel::FlushHistory(); }catch(...){}
  toolbar_signal_.Stop();
  toolbar_.Stop();
  voice_.Stop();
  if(startup_)startup_->abandoned.store(true);
  startup_.reset();release_watch_.reset();engine_version_.clear();failed_version_.clear();
  if(core_ && core_==quick_client_.get())core_=nullptr;
  quick_client_.reset();
  last_restart_ms_=0;
#endif
  // EOF is sufficient for an owned, single-client server. A dying host
  // must not issue synchronous Cancel/Destroy requests to that process.
  if(owned_client_ && core_==owned_client_.get())core_=nullptr;
  LoseFocus();if(core_&&retired_session_){try{(void)core_->Call(corewire::Op::Destroy,retired_session_);}catch(...){}}retired_session_=0;auto* source=thread_source_;const DWORD cookie=thread_cookie_;thread_source_=nullptr;thread_cookie_=0;if(source){source->UnadviseSink(cookie);source->Release();}if(manager_){if(key_sink_advised_){ITfKeystrokeMgr* keys=nullptr;if(SUCCEEDED(manager_->QueryInterface(IID_ITfKeystrokeMgr,reinterpret_cast<void**>(&keys)))){keys->UnadviseKeyEventSink(client_id_);keys->Release();}}manager_->Release();manager_=nullptr;}key_sink_advised_=false;core_=nullptr;owned_client_.reset();owned_transport_.reset();BindUiManager(nullptr);BindCandidateWindow(nullptr);owned_candidate_window_.reset();client_id_=0;return S_OK;}
#ifdef SUPERASSIST_DESKTOP
LRESULT NativeProcessor::Voice(void* self,UINT msg,WPARAM w,LPARAM l) noexcept {
  auto* p=static_cast<NativeProcessor*>(self);
  if(!p || p->voice_busy_)return 0;
  p->AddRef();
  p->voice_busy_=true;
  LRESULT result=0;
  try{ result=p->OnVoice(msg,w,l); }
  catch(...){
    try{if(p->live_voice_)p->CancelVoice();}catch(...){}
    result=(msg==dictation::commit || msg==dictation::finishLive)?2:0;
  }
  p->voice_busy_=false;
  p->Release();
  return result;
}
LRESULT NativeProcessor::ToolbarCommand(void* self,UINT msg,WPARAM w,LPARAM l) noexcept {
  auto* p=static_cast<NativeProcessor*>(self);
  if(!p)return 0;
  p->AddRef();
  LRESULT result=0;
  try{ result=p->OnToolbarCommand(msg,w,l); }
  catch(...){ result=0; }
  p->Release();
  return result;
}
LRESULT NativeProcessor::OnToolbarCommand(UINT msg,WPARAM w,LPARAM l){
  using namespace dictation;
  if(msg!=toolbar::command || w<1 || w>3 || l<=0 || static_cast<ULONG_PTR>(l)>MAXDWORD)return 0;
  if(!key_sink_advised_ || !manager_)return 0;
  const auto pid=static_cast<DWORD>(l);
  if(pid!=GetCurrentProcessId()){
    Handle source(OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION|SYNCHRONIZE,FALSE,pid));
    if(!Trusted(source.h,pid,SettingsImage()))return 0;
  }
  if(w==1)english_=!english_;
  else if(w==2)ascii_punctuation_=!ascii_punctuation_;
  else fullwidth_=!fullwidth_;
  ForgetToken();
  correction_.Clear();
  shift_tap_=false;shift_claimed_=false;
  toolbar_signal_.Update(english_,!ascii_punctuation_,fullwidth_);
  return 0x180 | (english_?0:1) | (!ascii_punctuation_?2:0) | (fullwidth_?4:0);
}
#if defined(SUPERASSIST_ENABLE_CONFIRMED_HABITS) || defined(SUPERASSIST_HABIT_TEST_ONLY)
namespace {
bool CloudCodeValid(const std::string& code){
  if(code.empty() || code.size()>64)return false;
  for(char c:code)if(c<'a'||c>'z')return false;
  return true;
}
// Automatic lookups wait for a slightly longer spelling. Manual hotkey
// requests may still use a one-letter code.
inline constexpr size_t kCloudAutoMinCodeLength = 5;
std::string CloudContextText(const std::wstring& text){
  std::wstring clean;clean.reserve(text.size());
  for(wchar_t c:text){
    if(c<0x20 || c==0x7f || (c>=0x80&&c<=0x9f))continue;
    clean.push_back(c);
  }
  if(clean.size()>64){
    size_t cut=clean.size()-64;
    if(clean[cut]>=0xdc00&&clean[cut]<=0xdfff)++cut;
    clean.erase(0,cut);
  }
  return cloud::EncodeUtf8(clean);
}
} // namespace

bool NativeProcessor::EnsureCloudEndpoint(){
  if(!cloud_state_){
    cloud_state_=std::make_shared<cloud::State>();
    cloud_state_->pipe=cloud::PipeName();
    cloud_state_->generation.store(cloud_generation_.load(std::memory_order_acquire));
  }
  if(!cloud_endpoint_.window()){
    if(!cloud_endpoint_.Start(this,&NativeProcessor::CloudCommand,cloud_state_))return false;
  }
  return cloud_endpoint_.window()!=nullptr;
}

void NativeProcessor::CloudInvalidate(){
  if(cloud_due_ && cloud_endpoint_.window())KillTimer(cloud_endpoint_.window(),cloud::kDelayTimer);
  cloud_due_=0;
  cloud_generation_.fetch_add(1,std::memory_order_acq_rel);
  if(cloud_state_)cloud_state_->generation.store(cloud_generation_.load(std::memory_order_acquire),std::memory_order_release);
  cloud_candidates_.clear();
  cloud_code_.clear();
  cloud_max_=0;
  cloud_request_code_.clear();
  cloud_request_context_.clear();
  cloud_request_active_=false;
  cloud_accepted_seq_=0;
}

void NativeProcessor::CloudShutdown(){
  cloud_due_=0;
  cloud_generation_.fetch_add(1,std::memory_order_acq_rel);
  if(cloud_state_){
    cloud_state_->generation.store(cloud_generation_.load(std::memory_order_acquire),std::memory_order_release);
    cloud_state_->stopped.store(true,std::memory_order_release);
  }
  cloud_endpoint_.Stop();
  cloud_state_.reset();
  cloud_candidates_.clear();
  cloud_code_.clear();
  cloud_max_=0;
  cloud_request_code_.clear();
  cloud_request_context_.clear();
  cloud_request_active_=false;
  cloud_accepted_seq_=0;
  cloud_context_.clear();
}

// Removes only entries whose display slot is kSynCloud. Local candidates keep
// their order, labels and slots; the highlighted local candidate stays
// selected. Returns true when something was removed.
bool NativeProcessor::CloudStripDisplayed(){
  if(display_order_.size()!=candidates_.size() || display_order_.empty())return false;
  bool any=false;
  for(size_t slot:display_order_)if(slot==intel::kSynCloud){any=true;break;}
  if(!any)return false;
  std::vector<std::wstring> kept;
  std::vector<size_t> slots;
  kept.reserve(candidates_.size());
  slots.reserve(candidates_.size());
  int new_highlight=-1;
  bool selected_removed=false;
  for(size_t i=0;i<candidates_.size();++i){
    if(display_order_[i]==intel::kSynCloud){
      if(highlighted_==static_cast<int>(i))selected_removed=true;
      continue;
    }
    if(highlighted_==static_cast<int>(i))new_highlight=static_cast<int>(kept.size());
    kept.push_back(candidates_[i]);
    slots.push_back(display_order_[i]);
  }
  candidates_.swap(kept);
  display_order_.swap(slots);
  if(selected_removed)highlighted_=candidates_.empty()?-1:0;
  else if(highlighted_>=0 && new_highlight>=0)highlighted_=new_highlight;
  bool identity=!display_order_.empty();
  for(size_t i=0;i<display_order_.size();++i)if(display_order_[i]!=i){identity=false;break;}
  if(identity)display_order_.clear();
  return true;
}

void NativeProcessor::CloudAppendCandidates(){
  if(cloud_candidates_.empty() || cloud_code_.empty() || cloud_max_==0)return;
  if(cloud_code_!=selection_code_ || preedit_.empty() || nonce_==0 || core_page_!=0)return;
  if(candidates_.empty())return;
  if(display_order_.size()!=candidates_.size()){
    display_order_.clear();
    display_order_.reserve(candidates_.size()+cloud_candidates_.size());
    for(size_t i=0;i<candidates_.size();++i)display_order_.push_back(i);
  }
  std::vector<std::wstring> added;
  added.reserve(cloud_max_);
  for(const auto& word:cloud_candidates_){
    if(added.size()>=cloud_max_ || candidates_.size()+added.size()>=intel::kMaxCandidates)break;
    if(word.empty() || word.size()>cloud::kMaxCandidateChars)continue;
    if(std::find(candidates_.begin(),candidates_.end(),word)!=candidates_.end())continue;
    if(std::find(added.begin(),added.end(),word)!=added.end())continue;
    added.push_back(word);
  }
  if(added.empty())return;
  // Late results must preserve every visible digit. Manual lookup explicitly requests priority.
  const size_t insertAt=cloud_automatic_?candidates_.size():1;
  candidates_.insert(candidates_.begin()+static_cast<long long>(insertAt),added.begin(),added.end());
  display_order_.insert(display_order_.begin()+static_cast<long long>(insertAt),added.size(),intel::kSynCloud);
  if(highlighted_>=0 && static_cast<size_t>(highlighted_)>=insertAt)
    highlighted_+=static_cast<int>(added.size());
}

void NativeProcessor::CloudRequest(const cloud::Config& config,const std::string& code,const std::string& context,bool debounce){
  if(private_lead_ || smart::CorrectionSearch::Sensitive({},context) || !CloudCodeValid(code) || !focus_ || !CanType(focus_,client_id_) ||
     input_window_!=InputWindow() || core_page_!=0 || predicting_ || candidates_.empty() ||
     smart::CorrectionSearch::Sensitive(code,intel::Narrow(candidates_.front())))return;
  // A manual refresh may still show candidates from an earlier reply. Remove
  // them before the new generation starts; ApplyCoreReply's rebuild has
  // already dropped them on the automatic path.
  (void)CloudStripDisplayed();
  if(!EnsureCloudEndpoint())return;
  const uint64_t generation=cloud_generation_.fetch_add(1,std::memory_order_acq_rel)+1;
  cloud_state_->generation.store(generation,std::memory_order_release);
  cloud_state_->stopped.store(false,std::memory_order_release);
  cloud_candidates_.clear();
  cloud_code_.clear();
  cloud_max_=0;
  cloud_accepted_seq_=0;
  cloud_request_code_=code;
  cloud_request_context_=context;
  cloud_automatic_=debounce;
  cloud_request_active_=true;
  if(cloud_due_){KillTimer(cloud_endpoint_.window(),cloud::kDelayTimer);cloud_due_=0;}
  if(debounce){
    cloud_due_=GetTickCount64()+cloud::kDebounceMs;
    if(!SetTimer(cloud_endpoint_.window(),cloud::kDelayTimer,cloud::kDebounceMs,nullptr))CloudInvalidate();
    return;
  }
  if(!cloud::StartQuery(cloud_state_,generation,code,context,config.max_candidates,config.timeout_ms,false,config.mode))
    cloud_request_active_=false;
}

void NativeProcessor::CloudSyncReply(bool selection,bool has_view,bool commit_empty,bool status_ok){
  const bool valid=has_view && status_ok && commit_empty && !selection &&
                   !selection_code_.empty() && !preedit_.empty() && nonce_!=0 &&
                   local_kind_==kLocalNone;
  if(!valid){
    if(cloud_request_active_ || !cloud_code_.empty() || !cloud_candidates_.empty())CloudInvalidate();
    return;
  }
  if(selection_code_.size()<kCloudAutoMinCodeLength && !cloud_request_active_ && cloud_code_.empty())return;
  const cloud::Config config=cloud::LoadConfig();
  if(!config.usable() || !CloudCodeValid(selection_code_)){
    if(cloud_request_active_ || !cloud_code_.empty() || !cloud_candidates_.empty())CloudInvalidate();
    return;
  }
  // A different spelling ends the previous spelling's request and result.
  if((cloud_request_active_ && cloud_request_code_!=selection_code_) ||
     (!cloud_code_.empty() && cloud_code_!=selection_code_))CloudInvalidate();
  const std::string context=config.include_context?CloudContextText(cloud_context_):std::string();
  if(cloud_code_==selection_code_)CloudAppendCandidates();
  if(!config.auto_trigger)return;
  if(config.on_demand){
    if(selection_code_.size()<10 || candidates_.empty() || core_page_!=0 || predicting_)return;
    if(!display_order_.empty() && (display_order_.front()==intel::kSynPin ||
       display_order_.front()==intel::kSynPhrase || display_order_.front()==intel::kSynConfirmed))return;
    const auto& lead=candidates_.front();
    if(!intel::IsCjkWord(lead) || smart::LatinCode(selection_code_) ||
       smart::Builtin().Lookup(intel::Narrow(lead))!=smart::None)return;
    const auto parts=smart::CorrectionSearch::ParseFull(selection_code_);
    if(parts && parts.single==0 && parts.count==lead.size())return;
  }
  if(selection_code_.size()<kCloudAutoMinCodeLength)return;
  if(cloud_request_active_ && cloud_request_code_==selection_code_ && cloud_request_context_==context)return;
  CloudRequest(config,selection_code_,context,true);
}

LRESULT NativeProcessor::CloudCommand(void* self,UINT msg,WPARAM w,LPARAM l) noexcept {
  auto* p=static_cast<NativeProcessor*>(self);
  if(!p)return 0;
  p->AddRef();
  LRESULT result=0;
  try{ result=p->OnCloudCommand(msg,w,l); }catch(...){ result=0; }
  p->Release();
  return result;
}

LRESULT NativeProcessor::OnCloudCommand(UINT msg,WPARAM w,LPARAM l){
  (void)w;(void)l;
  if(msg==WM_TIMER && w==cloud::kDelayTimer && cloud_due_ && cloud_state_){
    if(GetTickCount64()<cloud_due_)return 0;
    KillTimer(cloud_endpoint_.window(),cloud::kDelayTimer);cloud_due_=0;
    const auto gen=cloud_generation_.load(std::memory_order_acquire);
    const auto live=cloud::LoadConfig();
    if(!live.usable() || !live.auto_trigger || !cloud_automatic_ || !cloud_request_active_ ||
       (!cloud_request_context_.empty() && !live.include_context) || !focus_ ||
       input_window_!=InputWindow() || !CanType(focus_,client_id_) || private_lead_ ||
       cloud_request_code_!=selection_code_ || preedit_.empty() || !nonce_ ||
       core_page_!=0 || predicting_ || local_kind_!=kLocalNone || candidates_.empty() ||
       gen!=cloud_generation_.load(std::memory_order_acquire)){CloudInvalidate();return 0;}
    if(!cloud::StartQuery(cloud_state_,gen,selection_code_,cloud_request_context_,
                          live.max_candidates,live.timeout_ms,true,live.mode))CloudInvalidate();
    return 0;
  }
  if(msg!=cloud::kCommand || !cloud_state_)return 0;
  cloud::Reply reply;
  const uint64_t generation=cloud_generation_.load(std::memory_order_acquire);
  if(!cloud_state_->TakeReply(generation,reply))return 0;
  if(reply.generation!=generation || reply.seq<=cloud_accepted_seq_)return 0;
  if(reply.code!=selection_code_ || reply.code.empty())return 0;
  const auto cfg=cloud::LoadConfig();
  if(!focus_ || input_window_!=InputWindow() || !CanType(focus_,client_id_) ||
     !cfg.usable() || (cloud_automatic_ && !cfg.auto_trigger) ||
     (!cloud_request_context_.empty() && !cfg.include_context)){CloudInvalidate();return 0;}
  if(preedit_.empty() || nonce_==0 || core_page_!=0 || predicting_ || local_kind_!=kLocalNone)return 0;
  if(candidates_.empty() || reply.max_candidates==0)return 0;
  const bool removed=CloudStripDisplayed();
  const auto before=candidates_.size();
  cloud_code_=reply.code;
  cloud_max_=reply.max_candidates>cloud::kMaxMax?cloud::kMaxMax:reply.max_candidates;
  cloud_candidates_=std::move(reply.candidates);
  cloud_accepted_seq_=reply.seq;
  CloudAppendCandidates();
  if(removed || candidates_.size()!=before)RefreshCandidateUi();
  return 0;
}

bool NativeProcessor::CloudHotkey(WPARAM key,bool trigger){
  if(key!=L'J' && key!=VK_OEM_2)return false;
  // Built-in manual hotkey (hotkey=1): Ctrl+Alt+J. The originally documented
  // Ctrl+Alt+OEM_2 ('/') is accepted as a legacy alias. No other modifiers.
  const bool ctrl=(GetKeyState(VK_CONTROL)&0x8000)!=0;
  const bool alt=(GetKeyState(VK_MENU)&0x8000)!=0;
  const bool shift=(GetKeyState(VK_SHIFT)&0x8000)!=0;
  const bool win=((GetKeyState(VK_LWIN)&0x8000)!=0)||((GetKeyState(VK_RWIN)&0x8000)!=0);
  if(!ctrl || !alt || shift || win)return false;
  const cloud::Config config=cloud::LoadConfig();
  if(!config.usable() || !config.hotkey.enabled)return false;
  if(trigger && !selection_code_.empty() && CloudCodeValid(selection_code_) &&
     !preedit_.empty() && nonce_!=0 && local_kind_==kLocalNone && !predicting_){
    const std::string context=config.include_context?CloudContextText(cloud_context_):std::string();
    CloudRequest(config,selection_code_,context,false);
    RefreshCandidateUi();
  }
  return true;
}
#endif
bool NativeProcessor::VoiceReady(void* owner,ITfContext* ctx,DWORD generation) noexcept {
  const auto* p=static_cast<NativeProcessor*>(owner);
  auto allowed=[&]{
    return p && p->key_sink_advised_ && p->manager_ && ctx && p->focus_==ctx &&
           generation && p->voice_generation_==generation && p->preedit_.empty() &&
           p->candidates_.empty() && !p->composition_ && !p->QueueAfterPending(ctx) &&
           (!p->live_voice_ || (p->live_voice_->context==ctx && p->live_voice_->window==InputWindow()));
  };
  return allowed() && dictation::Foreground(ctx) && allowed();
}
void NativeProcessor::CancelVoice(){
  auto live=std::move(live_voice_);
  voice_generation_=dictation::NextGeneration();
  if(!live)return;
  voice_.Unwatch();
  // Reentrant focus loss inside SetText is handled after the write returns.
  if(!live->editing && !live->terminated && !live->ended && live->composition.p)
    RequestCleanup(live->composition.p,live->context,client_id_,std::move(live->expected),true);
}
LRESULT NativeProcessor::OnVoice(UINT msg,WPARAM w,LPARAM l){
  using namespace dictation;
  if(msg==WM_TIMER){
    auto live=live_voice_;
    if(live && (GetTickCount64()-live->touched>12000 || !VoiceReady(this,live->context,voice_generation_))
       && live==live_voice_)CancelVoice();
    return 0;
  }
  if(msg==capability && !w)return liveVersion;
  if(l<=0 || static_cast<ULONG_PTR>(l)>MAXDWORD ||
     (msg==probe ? w!=0 : (!w || w>max_nonce)) || !focus_)return 0;
  const auto pid=static_cast<DWORD>(l);
  Handle source(OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION|SYNCHRONIZE,FALSE,pid));
  if(!Trusted(source.h,pid,SettingsImage()) || !focus_)return 0;
  const auto token=voice_generation_;
  if(msg==cancelLive){
    if(token!=w || !live_voice_ || live_voice_->pid!=pid)return 0;
    CancelVoice();
    return 1;
  }
  if(live_voice_ && (pid!=live_voice_->pid || msg==probe || msg==commit || msg==beginLive))return 0;
  if((msg==heartbeat || msg==beginLive) && w!=token)return 0;
  auto* ctx=focus_;
  ctx->AddRef();
  struct Scoped { ITfContext* ctx; ~Scoped(){ctx->Release();} } release{ctx};
  if(!VoiceReady(this,ctx,token))return 0;
  if(msg==probe){
    return SyncEdit::Run(ctx,client_id_,token,nullptr,this,&VoiceReady)==1 &&
           VoiceReady(this,ctx,token) ? token : 0;
  }
  if(msg!=commit){
    if(msg==beginLive){
      auto window=InputWindow();
      if(!window)return 0;
      auto fresh=std::make_shared<Live>(pid,window,ctx,this);
      if(!VoiceReady(this,ctx,token) || !voice_.Watch())return 0;
      live_voice_=std::move(fresh);
    }
    auto live=live_voice_;
    if(!live)return 0;
    Frame frame;
    const bool writing=msg==preview || msg==finishLive;
    if(writing && !ReadFrame(source.h,pid,static_cast<DWORD>(w),token,frame,msg))return 0;
    if(!writing && msg!=heartbeat && msg!=beginLive)return 0;
    const auto client=client_id_;
    live->editing=true;
    const int result=SyncEdit::Run(ctx,client,token,writing?&frame:nullptr,this,&VoiceReady,live.get(),msg);
    live->editing=false;
    if(live!=live_voice_){
      if(!live->terminated && !live->ended && live->composition.p)
        RequestCleanup(live->composition.p,ctx,client,std::move(live->expected),true);
      return live->ended?2:0;
    }
    if(result!=1 || msg==finishLive){
      if(writing){ForgetToken();correction_.Clear();private_lead_=true;}
      CancelVoice();
    }else live->touched=GetTickCount64();
    return result;
  }
  Frame request;
  if(!ReadFrame(source.h,pid,static_cast<DWORD>(w),token,request))return 0;
  const auto result=SyncEdit::Run(ctx,client_id_,token,&request,this,&VoiceReady);
  if(result){
    ForgetToken();
    correction_.Clear();
    voice_generation_=NextGeneration();
    private_lead_=true;
  }
  return result;
}
#endif
void NativeProcessor::StartPrivateCore(){
#ifdef SUPERASSIST_DESKTOP
  // The first useful key has a tiny local page immediately. Neither process
  // launch nor the first Rime database open may block the host's UI thread.
  try{
    if(!core_){
      quick_client_=QuickCore::Create();
      core_=quick_client_.get();
      session_=1;
      retired_session_=0;
    }
    const auto now=GetTickCount64();
    if(!startup_ && (!last_restart_ms_ || now-last_restart_ms_>=30000)){
      last_restart_ms_=now;
      startup_=CoreStartup::Begin(false,{},failed_version_);
    }
  }catch(...){}
#else
  try {
  MEMORY_BASIC_INFORMATION memory{};if(!VirtualQuery(reinterpret_cast<const void*>(&CorePathAnchor),&memory,sizeof(memory)))return;
  wchar_t module[MAX_PATH];const DWORD length=GetModuleFileNameW(static_cast<HMODULE>(memory.AllocationBase),module,MAX_PATH);
  if(!length||length>=MAX_PATH)return;
  wchar_t temp[MAX_PATH];const DWORD temp_length=GetTempPathW(MAX_PATH,temp);if(!temp_length||temp_length>=MAX_PATH)return;
  const auto server=std::filesystem::path(module).parent_path()/L"core_private_server.exe";
  if(!std::filesystem::is_regular_file(server))return;
  const auto scratch=
      std::filesystem::path(temp)/(L"superassist-pilot-"+std::to_wstring(GetCurrentProcessId())+L"-"+std::to_wstring(GetTickCount64())+L"-"+std::to_wstring(next_scratch++));
    owned_transport_=std::make_unique<corewire::PrivatePipeTransport>(server,scratch);
    owned_client_=std::make_unique<corewire::Client>([this](const auto& request,auto& reply){
      const auto op=static_cast<corewire::Op>(request.at(5));
      DWORD timeout=op==corewire::Op::Create?1600u:(op==corewire::Op::Cancel?150u:450u);
      return owned_transport_&&owned_transport_->Exchange(request,reply,timeout);
    });
    core_=owned_client_.get();}
  catch(...){core_=nullptr;owned_client_.reset();owned_transport_.reset();}
#endif
}
// COM can expose several ITfContext pointers for one underlying document.
// Only IUnknown is canonical. The marker never dereferences this value.
static std::uintptr_t CleanupIdentity(ITfContext* context) noexcept {
  IUnknown* id=nullptr;
  if(!context)return 0;
  const auto hr=context->QueryInterface(IID_IUnknown,reinterpret_cast<void**>(&id));
  const auto key=SUCCEEDED(hr)?reinterpret_cast<std::uintptr_t>(id):0;
  if(id)id->Release();
  return key;
}
// SetText and InsertTextAtSelection can leave the selection at the start
// (Notepad) or inside the replacement. Use the actual TSF extent, never
// the document end or a character count. Failure must not replay a write.
void NativeProcessor::PlaceCaretAfterWrite(ITfContext* context,TfEditCookie cookie,ITfRange* written,
                                           ITfComposition* expected,unsigned long long generation,
                                           unsigned long long edit){
  const auto current=[&]{
#ifdef SUPERASSIST_DESKTOP
    if(input_window_!=InputWindow())return false;
#endif
    return SameComObject(context,focus_) && generation==generation_ &&
           edit==last_edit_ && expected==composition_;
  };
  if(!written || !current())return;
  TF_SELECTION selection{};
  ULONG count=0;
  const auto hr=context->GetSelection(cookie,TF_DEFAULT_SELECTION,1,&selection,&count);
  struct RangeRef { ITfRange* p; ~RangeRef(){if(p)p->Release();} } pos{selection.range},caret{};
  if(hr!=S_OK || count!=1 || !pos.p || selection.style.fInterimChar || !current())return;

  // Only repair a caret in our write or a selection of the entire write.
  // Never reclaim a different selection made by the host during a callback.
  BOOL empty=FALSE;
  LONG start=0,end=0;
  if(pos.p->IsEmpty(cookie,&empty)!=S_OK ||
     pos.p->CompareStart(cookie,written,TF_ANCHOR_START,&start)!=S_OK ||
     pos.p->CompareEnd(cookie,written,TF_ANCHOR_END,&end)!=S_OK)return;
  if(empty ? (start<0 || end>=0) : (start!=0 || end!=0))return;
#ifdef SUPERASSIST_DESKTOP
  if(!current() || !AllowedInEdit(context,cookie))return;
#endif
  // Spelling recovery still needs the complete range after this call.
  if(!current() || written->Clone(&caret.p)!=S_OK || !caret.p ||
     caret.p->Collapse(cookie,TF_ANCHOR_END)!=S_OK || !current())return;
  TF_SELECTION next{caret.p,{TF_AE_NONE,FALSE}};
  (void)context->SetSelection(cookie,1,&next);
}
HRESULT NativeProcessor::WritePreedit(ITfContext* context,ITfComposition* current,ITfRange* range,TfEditCookie cookie,
                                       const std::wstring& text){
  // Both callers hold a strong reference to current. The host may change
  // focus inside SetText. Do not assume success before it has returned.
  if(writing_preedit_)return TF_E_DISCONNECTED;
  PreeditWrite update{current,false,{}};
  writing_preedit_=&update;
  struct Restore { PreeditWrite*& field; ~Restore(){field=nullptr;} } restore{writing_preedit_};
  const auto generation=generation_,edit=last_edit_;
  HRESULT hr=E_FAIL;
  try{hr=range->SetText(cookie,0,text.c_str(),static_cast<LONG>(text.size()));}catch(...){}
  if(hr==S_OK && !text.empty() && !update.detached)
    PlaceCaretAfterWrite(context,cookie,range,current,generation,edit);
  if(update.detached){
    // Still in the originating write session, never open a second lock.
    // Leave user edits alone and never use this path for committed text.
    (void)EraseOwnPreedit(current,cookie,hr==S_OK?text:update.prior);
    (void)current->EndComposition(cookie);
  }
  return hr;
}
bool NativeProcessor::QueueAfterPending(ITfContext* context) const noexcept {
  if(writing_preedit_)return true;
  if(pending_commits_.use_count()>1 && *pending_commits_==generation_)return true;
  CleanupToken identity=0;
  for(const auto& item:cleanup_pending_){
    if(auto pending=item.lock()){
      if(!identity)identity=CleanupIdentity(context);
      if(!identity || !*pending || *pending==identity)return true;
    }
  }
  return false;
}
void NativeProcessor::RequestCleanup(ITfComposition* composition,ITfContext* context,
                                     TfClientId client,std::wstring text,bool voice){
  if(writing_preedit_ && writing_preedit_->composition==composition){
    writing_preedit_->detached=true;
    writing_preedit_->prior=std::move(text);
    return;
  }
  std::shared_ptr<const CleanupToken> marker;
  for(auto& item:cleanup_pending_){
    if(!item.expired())continue;
    try{ marker=std::make_shared<const CleanupToken>(CleanupIdentity(context));item=marker; }
    catch(...){ /* The ordinary bounded cleanup is still required. */ }
    break;
  }
  CleanupEdit::Request(this,composition,context,client,std::move(text),std::move(marker),voice);
}
#ifdef SUPERASSIST_DESKTOP
#include "spelling_recovery.h"
#endif
void NativeProcessor::QuarantineEngine(){
#ifdef SUPERASSIST_DESKTOP
  if(!engine_version_.empty()){
    failed_version_=std::move(engine_version_);engine_version_.clear();
    last_restart_ms_=0;
    if(startup_)startup_->abandoned.store(true);
    startup_.reset();
  }
#endif
}
void NativeProcessor::HandleCoreFailure(){
  QuarantineEngine();
  ForgetToken();
  correction_.Clear();
#if defined(SUPERASSIST_ENABLE_CONFIRMED_HABITS) || defined(SUPERASSIST_HABIT_TEST_ONLY)
  CloudInvalidate();
#endif
#ifdef SUPERASSIST_DESKTOP
  raw_input_.clear();
#endif
  selection_code_.clear();display_order_.clear();highlight_moved_=false;
  EndCandidateUi();
  // A later IPC fault must not invalidate an earlier commit already queued
  // for this context. Clear any trailing preedit in document order instead.
  bool queued=false;
  if(focus_ && pending_commits_.use_count()>1 && *pending_commits_==generation_){
    auto* clear=new(std::nothrow) PreeditEdit(this,focus_,generation_,{},++preedit_revision_);
    if(clear){
      HRESULT result=E_FAIL;
      const HRESULT hr=focus_->RequestEditSession(client_id_,clear,TF_ES_ASYNC|TF_ES_READWRITE,&result);
      clear->Release();
      queued=SUCCEEDED(hr) && SUCCEEDED(result);
    }
  }
  auto* old_composition=queued?nullptr:composition_;
  auto* old_context=queued?nullptr:composition_context_;
  target_={};
  if(!queued){composition_=nullptr;composition_context_=nullptr;++generation_;pending_commits_.reset();watched_selection_.reset();}
  preedit_.clear();candidates_.clear();has_more_=false;nonce_=0;session_=0;retired_session_=0;has_anchor_=false;
  core_=nullptr;owned_client_.reset();owned_transport_.reset();last_restart_ms_=failed_version_.empty()?GetTickCount64():0;
  if(old_composition&&old_context)RequestCleanup(old_composition,old_context,client_id_,std::move(inline_preedit_));
  if(old_composition)old_composition->Release();
  if(old_context)old_context->Release();
}
#if defined(SUPERASSIST_HABIT_TEST_ONLY) && defined(SUPERASSIST_DESKTOP)
bool NativeProcessor::PreparedTest()const{
  return startup_ && startup_->done.load(std::memory_order_acquire) && startup_->session;
}
#endif
void NativeProcessor::RecoverPrivateCoreIfDue(){
#ifdef SUPERASSIST_DESKTOP
#ifdef SUPERASSIST_HABIT_TEST_ONLY
  if(!hot_test_ && !manager_)return;
#else
  if(!manager_)return;
#endif
  if(!focus_)return;
  const bool live=core_ && core_!=quick_client_.get();
  if(live && core_!=owned_client_.get())return;
  if(live && !startup_){
    auto now=GetTickCount64();
    if(now<next_probe_)return;
    next_probe_=now+250;
    bool changed=release_watch_ && release_watch_->changed(seen_version_);
    if(!changed && release_watch_ && release_watch_->event!=INVALID_HANDLE_VALUE)return;
    if(!changed)next_probe_=now+30000;
    try{startup_=CoreStartup::Begin(true,engine_version_,failed_version_);}catch(...){}
  }else if(!live && (!core_ || !startup_))StartPrivateCore();
  if(!startup_ || !startup_->done.load(std::memory_order_acquire))return;
  if(startup_->watch && startup_->watch->changed(startup_->seen)){
    startup_.reset();
    try{startup_=CoreStartup::Begin(live,engine_version_,failed_version_);}catch(...){}
    return;
  }
  release_watch_=startup_->watch;seen_version_=startup_->seen;
#ifdef SUPERASSIST_HABIT_TEST_ONLY
  last_failure_test_=startup_->failure;
#endif
  if(!startup_->session){startup_.reset();return;}
  if(!preedit_.empty() || !candidates_.empty() || nonce_ || composition_ ||
     pending_commits_.use_count()>1 || !raw_input_.empty())return;
  if(live && core_->engine() && core_->learnSeq){
    if(GetTickCount64()<drain_retry_)return;
    drain_retry_=GetTickCount64()+100;
    try{
      if(!core_->Call(corewire::Op::Drain,session_)[7])return;
    }catch(...){/* old connection has already failed, adopt healthy standby */}
  }
  ForgetToken();correction_.Clear();
  engine_version_=std::move(startup_->version);
  if(!engine_version_.empty())failed_version_.clear();
  owned_transport_=std::move(startup_->transport);
  owned_client_=std::move(startup_->client);
  core_=owned_client_.get();
  session_=startup_->session;
  retired_session_=0;
  startup_.reset();
  quick_client_.reset();
#else
  if(core_||!manager_||!focus_)return;
  const auto now=GetTickCount64();if(last_restart_ms_&&now-last_restart_ms_<500)return;
  last_restart_ms_=now;StartPrivateCore();if(!core_)return;
  try{const auto reply=core_->Call(corewire::Op::Create,0);size_t p=5;
    if(static_cast<corewire::Status>(corewire::Get8(reply,p))!=corewire::Status::Ok){HandleCoreFailure();return;}
    (void)corewire::Get8(reply,p);(void)corewire::Get8(reply,p);session_=corewire::Get32(reply,p);
    if(!session_)HandleCoreFailure();
  }catch(...){HandleCoreFailure();}
#endif
}
void NativeProcessor::LoseFocus(){
  correction_.Clear();
  selection_code_.clear();display_order_.clear();private_lead_=false;highlight_moved_=false;
  ForgetToken();
#if defined(SUPERASSIST_ENABLE_CONFIRMED_HABITS) || defined(SUPERASSIST_HABIT_TEST_ONLY)
  CloudInvalidate();
  cloud_context_.clear();
  intel_prev_.clear();intel_prev_until_=0;learned_next_=0;
#endif
#ifdef SUPERASSIST_DESKTOP
  raw_input_.clear();punctuation_=0;
  local_kind_=kLocalNone;local_code_.clear();local_all_.clear();local_page_=0;local_highlight_=0;
  shift_tap_=false;shift_claimed_=false;
  CancelVoice();
#endif
  // Detach prior state before calling the host. Synchronous TSF callbacks
  // must never act on pending edits of the document being left.
  ++generation_;
  pending_commits_.reset();
  watched_selection_.reset();
  target_={};
  auto* old_focus=focus_;focus_=nullptr;
#ifdef SUPERASSIST_DESKTOP
  auto* old_document=focus_document_;focus_document_=nullptr;input_window_=nullptr;
#endif
  auto* old_composition=composition_;composition_=nullptr;
  auto* old_context=composition_context_;composition_context_=nullptr;
  auto expected=std::move(inline_preedit_);inline_preedit_.clear();
  auto* source=layout_source_;const DWORD cookie=layout_cookie_;
  const DWORD edit_cookie=std::exchange(edit_cookie_,TF_INVALID_COOKIE);
  layout_source_=nullptr;layout_cookie_=0;
  const auto session=session_;session_=0;
  const bool composing=nonce_!=0 || !preedit_.empty();
  HidePrediction();preedit_.clear();candidates_.clear();has_more_=false;nonce_=0;has_anchor_=false;
  if(core_ && session){
    try{
      if(composing)(void)core_->Call(corewire::Op::Cancel,session);
      retired_session_=session;
    }catch(...){core_=nullptr;retired_session_=0;}
  }
  if(old_composition && old_context)RequestCleanup(old_composition,old_context,client_id_,std::move(expected));
  EndCandidateUi();
  if(source){
    if(edit_cookie!=TF_INVALID_COOKIE)source->UnadviseSink(edit_cookie);
    if(cookie!=TF_INVALID_COOKIE)source->UnadviseSink(cookie);
    source->Release();
  }
  if(old_composition)old_composition->Release();
  if(old_context)old_context->Release();
  if(old_focus)old_focus->Release();
#ifdef SUPERASSIST_DESKTOP
  if(old_document)old_document->Release();
#endif
}
void NativeProcessor::BindUiManager(ITfUIElementMgr* manager){HidePrediction();EndCandidateUi();if(ui_manager_)ui_manager_->Release();ui_manager_=manager;if(ui_manager_)ui_manager_->AddRef();}
void NativeProcessor::BindCandidateWindow(CandidateWindow* window){
  HidePrediction();
  if(candidate_window_){
    candidate_window_->Hide();candidate_window_->SetSelectionCallback({});candidate_window_->SetPageCallback({});
  }
  candidate_window_=window;self_draw_allowed_=false;
}
void NativeProcessor::SetCandidateAnchor(RECT caret,RECT work_area,UINT dpi){
  candidate_caret_=caret;candidate_work_area_=work_area;candidate_dpi_=dpi?dpi:96;has_anchor_=true;
  if(candidate_window_ && self_draw_allowed_ && ui_active_)UpdateCandidateWindow();
}
void NativeProcessor::UpdateCandidateWindow(){
  InstallCandidateClick();
  candidate_window_->Update(candidates_,highlighted_>=0?static_cast<unsigned>(highlighted_):0,
                            candidate_caret_,candidate_work_area_,candidate_dpi_,
                            target_.selected?preedit_:std::wstring{},core_page_,has_more_);
}
void NativeProcessor::InstallCandidateClick(){
  if(!candidate_window_)return;
  const auto current=[this,gen=generation_,revision=preedit_revision_,snapshot=nonce_,page=core_page_]{
    return generation_==gen && preedit_revision_==revision && nonce_==snapshot && core_page_==page && ui_active_ && focus_;
  };
  candidate_window_->SetSelectionCallback([this,current](unsigned index){
    if(current())SelectCandidate(focus_,index);
  });
  candidate_window_->SetPageCallback([this,current](bool next){
    if(!current() || preedit_.empty() || predicting_ || !(next?has_more_:core_page_>0))return;
    // Reuse the processor's checked page operation. No keyboard events
    // leave this object and the candidate window never takes input focus.
    auto* context=focus_;context->AddRef();
    BOOL handled=FALSE;
    if(current())(void)OnKeyDown(context,next?VK_NEXT:VK_PRIOR,0,&handled);
    context->Release();
  });
}
void NativeProcessor::EndCandidateUi(){
  const bool active=ui_active_;const DWORD id=ui_id_;
  auto* manager=ui_manager_;auto* element=candidate_ui_;
  ui_active_=false;ui_id_=0;candidate_ui_=nullptr;self_draw_allowed_=false;
  if(candidate_window_){
    candidate_window_->Hide();candidate_window_->SetSelectionCallback({});candidate_window_->SetPageCallback({});
  }
  if(element)element->Invalidate();
  if(active&&manager){manager->AddRef();manager->EndUIElement(id);manager->Release();}
  if(element)element->Release();
}
void NativeProcessor::RefreshCandidateUi(){
  const bool show_spelling=target_.selected && !preedit_.empty();
  if(!ui_manager_ || (candidates_.empty() && !show_spelling)){EndCandidateUi();return;}
  if(!candidate_ui_)candidate_ui_=new(std::nothrow) CandidateUi;
  if(!candidate_ui_)return;
  const auto generation=generation_,revision=preedit_revision_;
  auto* element=candidate_ui_;element->AddRef();
  struct Hold {CandidateUi* p;~Hold(){p->Release();}} hold{element};
  const auto current=[&]{return generation==generation_ && revision==preedit_revision_ &&
                                candidate_ui_==element && ui_manager_;};
  if(focus_){
    ITfDocumentMgr* doc=nullptr;
    const auto hr=focus_->GetDocumentMgr(&doc);
    if(SUCCEEDED(hr) && doc && current())element->SetDocumentMgr(doc);
    if(doc)doc->Release();
    if(!current())return;
  }
  element->Update(candidates_,core_page_,highlighted_>=0?static_cast<UINT>(highlighted_):0);
  auto* manager=ui_manager_;manager->AddRef();
  if(!ui_active_){
    BOOL show=FALSE;DWORD id=0;
    const HRESULT hr=manager->BeginUIElement(element,&show,&id);
    if(SUCCEEDED(hr) && current() && ui_manager_==manager){
      ui_active_=true;ui_id_=id;self_draw_allowed_=show!=FALSE;
    }else if(SUCCEEDED(hr))manager->EndUIElement(id);
  }else manager->UpdateUIElement(ui_id_);
  manager->Release();
  if(!current())return;
  if(self_draw_allowed_ && ui_active_ && !candidate_window_){
    owned_candidate_window_=std::make_unique<CandidateWindow>();
    if(owned_candidate_window_->Create(GetModuleHandleW(nullptr),{}))candidate_window_=owned_candidate_window_.get();
    else owned_candidate_window_.reset();
  }
  RequestCandidateAnchor();
  if(!current() || !candidate_window_)return;
  if(self_draw_allowed_ && ui_active_ && has_anchor_ && candidate_work_area_.right>candidate_work_area_.left)
    UpdateCandidateWindow();
  else candidate_window_->Hide();
}
void NativeProcessor::RefreshFocus(){if(!manager_){LoseFocus();return;}ITfDocumentMgr* doc=nullptr;if(FAILED(manager_->GetFocus(&doc)))doc=nullptr;RefreshFocusForDocument(doc);if(doc)doc->Release();}
void NativeProcessor::RefreshFocusForDocument(ITfDocumentMgr* doc,bool confirm_same){
#ifdef SUPERASSIST_DESKTOP
  // A redundant thread-focus notification or a context push in a different
  // document can arrive between an accepted key and its asynchronous edit.
  // Do not cancel that key when the original target remains demonstrably
  // unchanged. Actual loss, replacement or private scopes still fail closed.
  if(confirm_same && !checking_focus_ && doc && focus_document_ && focus_ &&
     (!preedit_.empty() || composition_ || pending_commits_.use_count()>1) &&
     input_window_==InputWindow() && SameComObject(doc,focus_document_)){
    const auto gen=generation_;
    checking_focus_=true;
    ITfContext* top=nullptr;
    bool same=SUCCEEDED(doc->GetTop(&top)) && top && SameComObject(top,focus_) &&
              CanType(top,client_id_) && input_window_==InputWindow();
    if(top)top->Release();
    checking_focus_=false;
    if(gen!=generation_)return;
    if(same){
      // A fresh voice request and fresh evidence for learning are required
      // even when the active composition itself can safely survive.
      CancelVoice();
      ForgetToken();correction_.Clear();shift_tap_=false;shift_claimed_=false;
      return;
    }
  }
#else
  (void)confirm_same;
#endif
  LoseFocus();
  if(doc)doc->GetTop(&focus_);
  if(focus_){
#ifdef SUPERASSIST_DESKTOP
    focus_document_=doc;focus_document_->AddRef();
    input_window_=InputWindow();
#endif
    ITfSource* source=nullptr;if(SUCCEEDED(focus_->QueryInterface(IID_ITfSource,reinterpret_cast<void**>(&source)))&&source){DWORD cookie=0;
#ifdef _MSC_VER
    const GUID& sink_iid=IID_ITfTextLayoutSink;
#else
    const GUID& sink_iid=kTextLayoutSinkIid;
#endif
    if(FAILED(source->AdviseSink(sink_iid,static_cast<ITfTextLayoutSink*>(this),&cookie)))cookie=TF_INVALID_COOKIE;
    DWORD edit_cookie=TF_INVALID_COOKIE;
    if(FAILED(source->AdviseSink(IID_ITfTextEditSink,static_cast<ITfTextEditSink*>(this),&edit_cookie)))edit_cookie=TF_INVALID_COOKIE;
    if(cookie!=TF_INVALID_COOKIE || edit_cookie!=TF_INVALID_COOKIE){
      layout_source_=source;layout_cookie_=cookie;edit_cookie_=edit_cookie;
    }else source->Release();}}
  if(!focus_ || !core_)return;
  if(retired_session_){session_=retired_session_;retired_session_=0;return;}
  try{
    const auto reply=core_->Call(corewire::Op::Create,0);
    size_t p=5;
    // A failed Create can still carry an allocated ID. Drop the transport
    // so RecoverPrivateCoreIfDue cannot mistake it for a usable session.
    if(static_cast<corewire::Status>(corewire::Get8(reply,p))!=corewire::Status::Ok){
      HandleCoreFailure();
      return;
    }
    (void)corewire::Get8(reply,p);(void)corewire::Get8(reply,p);
    session_=corewire::Get32(reply,p);
  }catch(...){core_=nullptr;session_=0;}
}
STDMETHODIMP NativeProcessor::OnLayoutChange(ITfContext* context,TfLayoutCode code,ITfContextView*){if(!SameComObject(context,focus_))return S_OK;if(code==TF_LC_DESTROY){has_anchor_=false;if(candidate_window_)candidate_window_->Hide();return S_OK;}RequestCandidateAnchor();return S_OK;}
STDMETHODIMP NativeProcessor::OnEndEdit(ITfContext* context,TfEditCookie,ITfEditRecord* record){
  // A range moves with its store. Even a replacement of the same length or
  // a selection moved away and back must invalidate an outstanding pick.
  if(watched_selection_.expired() || !SameComObject(context,focus_))return S_OK;
  const auto generation=generation_;
  BOOL changed=FALSE;
  bool cancel=!record || record->GetSelectionStatus(&changed)!=S_OK || changed;
  if(!cancel){
    IEnumTfRanges* updates=nullptr;
    cancel=record->GetTextAndPropertyUpdates(TF_GTP_INCL_TEXT,nullptr,0,&updates)!=S_OK ||
           !updates || updates->Skip(1)!=S_FALSE;
    if(updates)updates->Release();
  }
  if(cancel && generation==generation_ && !watched_selection_.expired())InvalidatePreedit();
  return S_OK;
}
STDMETHODIMP NativeProcessor::OnInitDocumentMgr(ITfDocumentMgr*){return S_OK;}
STDMETHODIMP NativeProcessor::OnUninitDocumentMgr(ITfDocumentMgr* doc){
#ifdef SUPERASSIST_DESKTOP
  if(focus_document_ && doc && SameComObject(focus_document_,doc)){LoseFocus();return S_OK;}
#endif
  if(focus_ && doc){
    ITfDocumentMgr* current=nullptr;
    if(SUCCEEDED(focus_->GetDocumentMgr(&current)) && current){
      const bool same=SameComObject(current,doc);current->Release();if(same)LoseFocus();
    }
  }
  return S_OK;
}
STDMETHODIMP NativeProcessor::OnSetFocus(ITfDocumentMgr* doc,ITfDocumentMgr* previous){
  RefreshFocusForDocument(doc,!previous || (doc && SameComObject(doc,previous)));return S_OK;
}
STDMETHODIMP NativeProcessor::OnPushContext(ITfContext*){RefreshFocus();return S_OK;}
STDMETHODIMP NativeProcessor::OnPopContext(ITfContext*){RefreshFocus();return S_OK;}
void NativeProcessor::RequestCandidateAnchor(){if(!self_draw_allowed_||!ui_active_||!focus_||!candidate_window_)return;auto* edit=new(std::nothrow) ReadAnchorEdit(this,focus_,generation_);if(edit){HRESULT session=E_FAIL;(void)focus_->RequestEditSession(client_id_,edit,TF_ES_ASYNCDONTCARE|TF_ES_READ,&session);edit->Release();}}
STDMETHODIMP NativeProcessor::OnSetFocus(BOOL focused){
#ifdef SUPERASSIST_DESKTOP
  toolbar_signal_.Focus(focused!=FALSE,english_,!ascii_punctuation_,fullwidth_);
#endif
  if(focused)RefreshFocus();else LoseFocus();return S_OK;}
void NativeProcessor::SetFocusForIsolatedTest(ITfContext* context,TfClientId id){LoseFocus();focus_=context;if(focus_)focus_->AddRef();client_id_=id;}
bool NativeProcessor::AcceptsKey(WPARAM key,bool composing,bool shortcut){if(shortcut)return false;return (key>=L'A'&&key<=L'Z')||(composing&&(key==VK_BACK||key==VK_DELETE||key==VK_ESCAPE||key==VK_RETURN||key==VK_SPACE||key==VK_UP||key==VK_DOWN||key==VK_NEXT||key==VK_PRIOR||(key>=L'1'&&key<=L'9')));}
STDMETHODIMP NativeProcessor::OnTestKeyDown(ITfContext* context,WPARAM key,LPARAM,BOOL* eaten){
  if(!eaten)return E_POINTER;
  *eaten=FALSE;
  if(!context||!SameComObject(context,focus_))return S_OK;
#ifdef SUPERASSIST_DESKTOP
  if(live_voice_){
    CancelVoice();
    if(!SameComObject(context,focus_))return S_OK;
  }
  try{ intel::Store::Get().tick(); }catch(...){}
#if defined(SUPERASSIST_ENABLE_CONFIRMED_HABITS) || defined(SUPERASSIST_HABIT_TEST_ONLY)
  if(CloudHotkey(key,false)){*eaten=TRUE;return S_OK;}
#endif
  if(ShiftKey(key)){
    HidePrediction();ForgetToken();correction_.Clear();
    ArmShiftTap();
    if(shift_claimed_)*eaten=TRUE;
    return S_OK;
  }
  shift_tap_=false;
  // Pass the Caps Lock key itself to Windows. Its toggle state only affects
  // direct text, never the lowercase spelling sent to the pinyin core.
  if(ShortcutModifierDown()||key==VK_CAPITAL){HidePrediction();ForgetToken();correction_.Clear();return S_OK;}
  if(predicting_ && preedit_.empty() && !composition_){
    const bool unshifted=(GetKeyState(VK_SHIFT)&0x8000)==0;
    if(!english_ && unshifted && (key==VK_ESCAPE || (key>=L'1'&&key<=L'9') ||
                                  key==VK_SPACE || key==VK_UP || key==VK_DOWN)){
      const auto generation=generation_;
      if(input_window_!=InputWindow() || !CanType(context,client_id_) || input_window_!=InputWindow()){
        HidePrediction();RejectSensitiveEdit(context,generation);return S_OK;
      }
      if(generation!=generation_ || !SameComObject(context,focus_)){HidePrediction();return S_OK;}
      *eaten=TRUE;return S_OK;
    }
    HidePrediction();
  }
  bool directMode=false;
  wchar_t punctuationMark=0;
  bool localKey=false;
  if(english_){HidePrediction();
    if(fullwidth_&&preedit_.empty()&&FullwidthDirectKey(key)){*eaten=TRUE;directMode=true;}
    else{ForgetToken();correction_.Clear();return S_OK;}
  }else if(local_kind_!=kLocalNone){
    localKey=true;
    const bool shifted=(GetKeyState(VK_SHIFT)&0x8000)!=0;
    if(local_kind_==kLocalDict)key=SymbolPageKey(key,shifted);
    *eaten=LocalAcceptsKey(key,shifted);
  }else{
    if(!preedit_.empty())key=PagingKey(key,true,ReadDesktopOptions());
    *eaten=AcceptsKey(key,!preedit_.empty(),ShortcutModifierDown());
    punctuationMark=PunctuationMark(key,ascii_punctuation_,fullwidth_);
    const bool shifted=(GetKeyState(VK_SHIFT)&0x8000)!=0;
    const bool pinyinLetter=(key>=L'A'&&key<=L'Z')&&!shifted;
    const bool fullwidthDirect=preedit_.empty()&&fullwidth_&&!pinyinLetter&&!punctuationMark&&FullwidthDirectKey(key)!=0;
    if(punctuationMark)*eaten=TRUE;
    else if(fullwidthDirect)*eaten=TRUE;
    else if(shifted&&preedit_.empty())*eaten=FALSE;
    directMode=fullwidthDirect;
  }
  if(*eaten){
    const auto generation=generation_;
    if(((!preedit_.empty() || composition_ || pending_commits_.use_count()>1) && input_window_!=InputWindow()) ||
       !CanType(context,client_id_)){
      RejectSensitiveEdit(context,generation);
      *eaten=FALSE;
    }
    if(generation!=generation_)*eaten=FALSE;
  }
  if(!*eaten){ForgetToken();correction_.Clear();}
  if(*eaten && localKey)return S_OK;
  if(*eaten && preedit_.empty() && (english_ || directMode || punctuationMark))return S_OK;
  if(!*eaten && local_kind_==kLocalNone && !english_ && preedit_.empty() && !composition_ &&
     pending_commits_.use_count()<=1 && !ShortcutModifierDown() && !(GetKeyState(VK_SHIFT)&0x8000)){
    int startKind=kLocalNone;
    try{
      if(key==VK_OEM_PLUS && intel::Store::Get().features().numeric)startKind=kLocalCalc;
      else if(key>=L'A'&&key<=L'Z' && intel::IsDictScheme(intel::Store::Get().settings().scheme))startKind=kLocalDict;
    }catch(...){}
    if(startKind!=kLocalNone){
      const auto generation=generation_;
      if(!CanType(context,client_id_)){ RejectSensitiveEdit(context,generation); }
      else if(generation==generation_ && SameComObject(context,focus_)){ *eaten=TRUE; }
    }
  }
#endif
  if(*eaten){
#if defined(SUPERASSIST_DESKTOP) && (defined(SUPERASSIST_ENABLE_CONFIRMED_HABITS) || defined(SUPERASSIST_HABIT_TEST_ONLY))
    if(key>=L'A' && key<=L'Z' && ReadDesktopOptions().smart){
      smart::Prepare();
      if(preedit_.empty() && !private_lead_)phrase_remote::Prepare();
    }
#endif
    RecoverPrivateCoreIfDue();
    if(!core_||!session_||!SameComObject(context,focus_))*eaten=FALSE;
  }
  return S_OK;
}
STDMETHODIMP NativeProcessor::OnTestKeyUp(ITfContext* context,WPARAM key,LPARAM,BOOL* eaten){
  if(!eaten)return E_POINTER;
  *eaten=FALSE;
#ifdef SUPERASSIST_DESKTOP
  *eaten=ShiftKey(key)&&shift_claimed_&&context&&SameComObject(context,focus_);
#else
  (void)context;(void)key;
#endif
  return S_OK;
}
STDMETHODIMP NativeProcessor::OnKeyDown(ITfContext* context,WPARAM key,LPARAM,BOOL* eaten){
  if(!eaten)return E_POINTER;
  *eaten=FALSE;
  const bool current=context&&SameComObject(context,focus_);
  if(!current)return S_OK;
#ifdef SUPERASSIST_DESKTOP
  if(live_voice_){
    CancelVoice();
    if(!SameComObject(context,focus_))return S_OK;
  }
#if defined(SUPERASSIST_ENABLE_CONFIRMED_HABITS) || defined(SUPERASSIST_HABIT_TEST_ONLY)
  if(CloudHotkey(key,true)){*eaten=TRUE;return S_OK;}
#endif
  if(ShiftKey(key)){
    if(!shift_claimed_ && ReadDesktopOptions().shift && !ShortcutModifierDown()){
      HidePrediction();ForgetToken();correction_.Clear();
      ArmShiftTap();
    }
    if(shift_claimed_)*eaten=TRUE;
    return S_OK;
  }
  shift_tap_=false;
  if(ShortcutModifierDown()||key==VK_CAPITAL){HidePrediction();ForgetToken();correction_.Clear();return S_OK;}
  const bool shifted=(GetKeyState(VK_SHIFT)&0x8000)!=0;
  const auto focus_generation=generation_,key_revision=preedit_revision_;
  const auto checkTarget=[&]{
    const auto window=InputWindow();
    const bool starting=preedit_.empty() && !composition_ && pending_commits_.use_count()<=1;
    SelectionTarget initial;
    if((!starting && input_window_!=window) ||
       !CanType(context,client_id_,starting?&initial:nullptr) || window!=InputWindow()){
      RejectSensitiveEdit(context,focus_generation);return false;
    }
    if(!SameComObject(context,focus_) || focus_generation!=generation_ || key_revision!=preedit_revision_)return false;
    if(starting){
      // Bind before candidate UI callbacks or a deferred one-letter preedit
      // can observe a different application selection.
      input_window_=window;
      target_=std::move(initial);
      if(target_.selected)watched_selection_=target_.range;
    }
    return true;
  };
  if(english_){HidePrediction();
    const auto fw=(fullwidth_&&preedit_.empty())?FullwidthDirectKey(key):0;
    if(!fw){ForgetToken();correction_.Clear();return S_OK;}
    if(!checkTarget())return S_OK;
    ForgetToken();correction_.Clear();
    *eaten=SUCCEEDED(QueueCommit(context,std::wstring(1,fw)));
    return S_OK;
  }
  if(predicting_ && preedit_.empty() && !composition_){
    if(!shifted && (key==VK_ESCAPE || (key>=L'1'&&key<=L'9') || key==VK_SPACE || key==VK_UP || key==VK_DOWN)){
      if(key==VK_ESCAPE){HidePrediction();*eaten=TRUE;return S_OK;}
      if(key==VK_UP || key==VK_DOWN){
        *eaten=TRUE;
        if(!candidates_.empty()){
          const int count=static_cast<int>(candidates_.size());
          if(count>1)highlight_moved_=true;
          highlighted_=(highlighted_+(key==VK_DOWN?1:count-1))%count;
          RefreshCandidateUi();
        }
        return S_OK;
      }
      const auto generation=generation_;
      if(input_window_!=InputWindow() || !CanType(context,client_id_) || input_window_!=InputWindow()){
        HidePrediction();RejectSensitiveEdit(context,generation);return S_OK;
      }
      if(generation!=generation_ || !SameComObject(context,focus_)){HidePrediction();return S_OK;}
      const unsigned int index=key==VK_SPACE ? (highlighted_>=0?static_cast<unsigned int>(highlighted_):0u)
                                             : static_cast<unsigned int>(key-L'1');
      *eaten=SUCCEEDED(CommitPrediction(context,index));
      return S_OK;
    }
    HidePrediction();
  }
  const bool pinyinLetter=(key>=L'A'&&key<=L'Z')&&!shifted;
  if(shifted&&preedit_.empty()){
    const auto shiftMark=PunctuationMark(key,ascii_punctuation_,fullwidth_);
    if(!shiftMark && !(fullwidth_&&!pinyinLetter&&FullwidthDirectKey(key)!=0)){ForgetToken();correction_.Clear();return S_OK;}
  }
  if(!checkTarget())return S_OK;
  if(key==VK_ESCAPE || key==VK_RETURN || (preedit_.empty() && (key<L'A'||key>L'Z')))ForgetToken();
  voice_generation_=dictation::NextGeneration();
  if(local_kind_!=kLocalNone){
    if(local_kind_==kLocalDict)key=SymbolPageKey(key,shifted);
    *eaten=FALSE; LocalKeyDown(context,key,eaten); return S_OK;
  }
  if(!preedit_.empty()) key=PagingKey(key,true,ReadDesktopOptions());
  if(key==VK_ESCAPE || key==VK_RETURN || key==VK_BACK || key==VK_DELETE ||
     key==VK_NEXT || key==VK_PRIOR || (preedit_.empty() && (key<L'A' || key>L'Z')) ||
     !ReadDesktopOptions().smart)correction_.Clear();
  if(local_kind_==kLocalNone && preedit_.empty() && !composition_ &&
     pending_commits_.use_count()<=1 && !ShortcutModifierDown() && !shifted){
    int startKind=kLocalNone;
    try{
      if(key==VK_OEM_PLUS && intel::Store::Get().features().numeric)startKind=kLocalCalc;
      else if(key>=L'A'&&key<=L'Z' && intel::IsDictScheme(intel::Store::Get().settings().scheme))startKind=kLocalDict;
    }catch(...){}
    if(startKind!=kLocalNone){
      local_kind_=startKind;local_code_.clear();local_all_.clear();local_page_=0;local_highlight_=0;
      if(local_kind_==kLocalCalc){local_code_.push_back('=');}
      else{local_code_.push_back(static_cast<char>('a'+key-L'A'));}
      ++preedit_revision_;
      LocalRecompute();
      LocalPresent(context);
      *eaten=TRUE;
      return S_OK;
    }
  }
  const auto mark=PunctuationMark(key,ascii_punctuation_,fullwidth_);
  // With no candidate, keep the spelling and the separator in one edit.
  const bool rawSeparator=key==VK_OEM_3 && mark;
  if(!preedit_.empty() && (key==VK_RETURN || (candidates_.empty() && (key==VK_SPACE || rawSeparator)))){
    auto raw=raw_input_.empty()?preedit_:raw_input_;
    if(rawSeparator)raw+=mark;
    // Keep earlier accepted edits in this focus generation.
    CancelActiveInput();
    if(focus_generation!=generation_ || key_revision+1!=preedit_revision_){*eaten=TRUE;return S_OK;}
    *eaten=SUCCEEDED(QueueCommit(context,raw));return S_OK;
  }
  if(mark){
    if(preedit_.empty())*eaten=SUCCEEDED(QueueCommit(context,std::wstring(1,mark)));
    else if(!candidates_.empty()){
      punctuation_=mark;
      *eaten=SUCCEEDED(SelectFromPage(context,highlighted_<0?0:static_cast<unsigned>(highlighted_),false));
      punctuation_=0;
    }
    return S_OK;
  }
  if(preedit_.empty() && fullwidth_ && !pinyinLetter){
    if(const auto fw=FullwidthDirectKey(key)){
      *eaten=SUCCEEDED(QueueCommit(context,std::wstring(1,fw)));
      return S_OK;
    }
  }
#endif
  if(!AcceptsKey(key,!preedit_.empty(),ShortcutModifierDown()))return S_OK;
#if defined(SUPERASSIST_DESKTOP) && (defined(SUPERASSIST_ENABLE_CONFIRMED_HABITS) || defined(SUPERASSIST_HABIT_TEST_ONLY))
  if(key>=L'A' && key<=L'Z' && ReadDesktopOptions().smart){
    smart::Prepare();
    if(preedit_.empty() && !private_lead_)phrase_remote::Prepare();
  }
#endif
  RecoverPrivateCoreIfDue();
  if(!core_||!session_||!SameComObject(context,focus_))return S_OK;
#ifdef SUPERASSIST_DESKTOP
  if(focus_generation!=generation_ || key_revision!=preedit_revision_)return S_OK;
#endif
  if(!preedit_.empty()){
    // Keep the active preedit intact when a key has no target on this page.
    if((key==VK_PRIOR && !core_page_) || (key==VK_NEXT && !has_more_)){
      *eaten=TRUE;return S_OK;
    }
    if(key==VK_UP || key==VK_DOWN){
      *eaten=TRUE;
      if(!candidates_.empty()){
        const int count=static_cast<int>(candidates_.size());
        if(count>1)highlight_moved_=true;
        highlighted_=(highlighted_+(key==VK_DOWN?1:count-1))%count;
        RefreshCandidateUi();
      }
      return S_OK;
    }
    if(key==VK_SPACE || (key>=L'1' && key<=L'9')){
      const unsigned index=key==VK_SPACE ? (highlighted_>=0?static_cast<unsigned>(highlighted_):0u)
                                         : static_cast<unsigned>(key-L'1');
      *eaten=index>=candidates_.size() || SUCCEEDED(SelectFromPage(context,index,key!=VK_SPACE || highlight_moved_,true));
      return S_OK;
    }
  }
  corewire::Op op=corewire::Op::Key;std::vector<uint8_t> payload;
  if(key==VK_NEXT&&!preedit_.empty())op=corewire::Op::NextPage;
  else if(key==VK_PRIOR&&!preedit_.empty())op=corewire::Op::PrevPage;
  else if(key==VK_BACK&&!preedit_.empty())op=corewire::Op::Backspace;
  else if(key==VK_DELETE&&!preedit_.empty())op=corewire::Op::Delete;
  else if(key==VK_ESCAPE&&!preedit_.empty())op=corewire::Op::Cancel;
  else if(key==VK_RETURN&&!preedit_.empty())op=corewire::Op::Commit;
  else if(key>=L'A'&&key<=L'Z'){corewire::Put32(payload,static_cast<uint32_t>(key-L'A'+L'a'));corewire::Put32(payload,0);}
  else return S_OK;
  auto* const sender=core_;
#ifdef SUPERASSIST_DESKTOP
  const auto before=generation_,revision=preedit_revision_;
  const auto requestSession=session_,requestNonce=nonce_;
  const bool idle_letter=op==corewire::Op::Key && key>=L'A' && key<=L'Z' && manager_ &&
                         sender==owned_client_.get() && !composition_ && preedit_.empty() &&
                         candidates_.empty() && !nonce_ && pending_commits_.use_count()<=1;
#endif
  std::vector<uint8_t> reply;
  try {
#ifdef SUPERASSIST_DESKTOP
    if(sender->engine() && !private_lead_ && !punctuation_ &&
       (op==corewire::Op::Key || op==corewire::Op::Backspace || op==corewire::Op::Delete ||
        op==corewire::Op::PrevPage) && !intel::IsDoubleScheme(intel::Store::Get().settings().scheme)){
      const auto now=GetTickCount64();
      corewire::Put8(payload,0xc3);
      corewire::Put8(payload,(preedit_.empty()||repair_keys_) && pending_commits_.use_count()<=1);
      corewire::Put32(payload,now<previous_until_?previous_token_:UINT32_MAX);
      corewire::Put32(payload,intel_prev_.size()==1 && now<=intel_prev_until_?sender->learnSeq:0);
    }
#endif
    reply=sender->Call(op,session_,payload);
  }catch(...){
    if(core_!=sender)return S_OK;
#ifdef SUPERASSIST_DESKTOP
    const bool spellingOp=op==corewire::Op::Key || op==corewire::Op::Backspace ||
                          op==corewire::Op::Delete || op==corewire::Op::Cancel || op==corewire::Op::NextPage;
    if(spellingOp && !idle_letter && session_==requestSession && nonce_==requestNonce &&
       sender==owned_client_.get() && sender->disconnected() &&
       SpellingRecovery::Run(*this,context,before,revision,key)){
      *eaten=TRUE;
      if(core_==sender)HandleCoreFailure();
      return S_OK;
    }
    if(core_!=sender)return S_OK;
#endif
#ifdef SUPERASSIST_DESKTOP
    auto firstTarget=std::exchange(target_,{});
#endif
    HandleCoreFailure();
#ifdef SUPERASSIST_DESKTOP
    // A failed exchange poisons the transport. It is already discarded.
    // Only an idle first Latin letter with no TSF side effects may begin
    // a fresh local composition. Never resubmit a pick, commit or cancel.
    if(!idle_letter || core_ || !manager_ || before+1!=generation_ || revision!=preedit_revision_ ||
       english_ || input_window_!=InputWindow() || !SameComObject(context,focus_) ||
       !CanType(context,client_id_) || !SameComObject(context,focus_) ||
       input_window_!=InputWindow() || before+1!=generation_ || revision!=preedit_revision_ ||
       ShortcutModifierDown() || (GetKeyState(VK_SHIFT)&0x8000))return S_OK;
    StartPrivateCore();
    if(!core_ || core_!=quick_client_.get() || !session_)return S_OK;
    target_=std::move(firstTarget);
    if(target_.selected)watched_selection_=target_.range;
    try{reply=core_->Call(op,session_,payload);}
    catch(...){HandleCoreFailure();return S_OK;}
#else
    return S_OK;
#endif
  }
  try {
    const auto hr=ApplyCoreReply(context,reply,false,eaten);
    return !core_ ? S_OK : hr;
  } catch(...) {HandleCoreFailure();return S_OK;}
}
HRESULT NativeProcessor::ApplyCoreReply(ITfContext* context,const std::vector<uint8_t>& reply,
                                        bool selection,BOOL* eaten,unsigned int explicit_index){
    const auto revision=++preedit_revision_;
    size_t p=5;
    const auto status=static_cast<corewire::Status>(corewire::Get8(reply,p));
    (void)corewire::Get8(reply,p);const bool handled=corewire::Get8(reply,p)!=0;
    (void)corewire::Get32(reply,p);nonce_=corewire::Get32(reply,p);
    const auto commit=corewire::GetString(reply,p);
    const bool has_view=corewire::Get8(reply,p)!=0;
    const auto write_generation=generation_;
    auto wide=StrictUtf8ToWide(commit);
#ifdef SUPERASSIST_DESKTOP
    const bool prior_literal=!preedit_.empty() && (plain_keys_ || partial_spelling_);
    partial_spelling_=false;
    plain_keys_=(!selection && reply[6]==static_cast<unsigned>(corewire::Op::Key) &&
                 (preedit_.empty() || plain_keys_) && commit.empty());
    const bool prior_spelling=repair_keys_ && !preedit_.empty();
    repair_keys_=false;
    if(!commit.empty() && selection && punctuation_)wide+=punctuation_;
#endif
    std::string chosen_code,phraseCode;
#ifdef SUPERASSIST_DESKTOP
    // Rime keeps the complete spelling in the current view even after a
    // partial pick. Capture it before installing the post-commit view.
    if(selection && handled && status==corewire::Status::Ok && !private_lead_ &&
       !punctuation_ && !remote_promoted_ && intel::IsCjkWord(wide) && ReadDesktopOptions().smart){
      size_t prefix=0;
      while(prefix<preedit_.size() && preedit_[prefix]>=0x3400 && preedit_[prefix]<=0x9fff)++prefix;
      const bool assembled=prefix && prefix<wide.size() && wide.compare(0,prefix,preedit_,0,prefix)==0;
      const bool alternative=explicit_index!=UINT32_MAX && explicit_index>0 &&
          explicit_index<candidates_.size() && candidates_[explicit_index]==wide;
      if((assembled || alternative) && !intel::IsDoubleScheme(intel::Store::Get().settings().scheme) &&
         intel::Store::Get().features().learning){
        auto spelling=intel::Narrow(raw_input_);
        if(spelling.size()>=wide.size() && spelling.size()<=smart::MaxCode && intel::IsLowerCode(spelling))
          phraseCode=std::move(spelling);
      }
    }
#endif
    correction::Proof proof;
    unsigned token=UINT32_MAX;
    if(selection && handled && status==corewire::Status::Ok && !commit.empty() &&
       !(remote_promoted_ && explicit_index==0) &&
       explicit_index<candidates_.size() && candidates_[explicit_index]==wide)
      chosen_code=selection_code_;
#ifdef SUPERASSIST_CORRECTION_WINDOW
    if(selection){
      proof=StageCorrection(explicit_index,!chosen_code.empty() && !AllowedChoice(chosen_code,commit));
    }
#endif
    remote_promoted_=false;
#ifdef SUPERASSIST_DESKTOP
    if (!commit.empty()) {
#if defined(SUPERASSIST_ENABLE_CONFIRMED_HABITS) || defined(SUPERASSIST_HABIT_TEST_ONLY)
      token=ContextToken(selection_code_,commit,!selection || punctuation_ || private_lead_);
      if (private_lead_ || !AllowedChoice(chosen_code,commit)) chosen_code.clear();
#else
      chosen_code.clear();
#endif
      private_lead_=learning::PrivateLead(commit);
    }
#endif
    selection_code_.clear();display_order_.clear();highlight_moved_=false;
    candidates_.clear();has_more_=false;
    if(has_view){
      const auto input=corewire::GetString(reply,p);
#ifdef SUPERASSIST_DESKTOP
      auto next=StrictUtf8ToWide(input);
      // Only literal edits to the active spelling, and pages of exactly
      // that spelling, can retain the extra candidate. The stricter
      // plain_keys_ guard for network-independent recovery stays separate.
      if(!selection && handled && status==corewire::Status::Ok && commit.empty() && !next.empty()){
        const auto action=static_cast<corewire::Op>(reply[6]);
        if(action==corewire::Op::Key){
          repair_keys_=preedit_.empty()?next.size()==1:
              prior_spelling && next.size()==raw_input_.size()+1 &&
              next.compare(0,raw_input_.size(),raw_input_)==0;
        }else if(prior_spelling && action==corewire::Op::Backspace){
          repair_keys_=next.size()+1==raw_input_.size() && raw_input_.compare(0,next.size(),next)==0;
        }else if(prior_spelling && (action==corewire::Op::PrevPage || action==corewire::Op::NextPage)){
          repair_keys_=next==raw_input_;
        }
      }
      // Preserve only an uncommitted spelling from an observed literal sequence.
      // A partial pick must leave every byte intact. Further typing may append one letter.
      if(prior_literal && handled && commit.empty() &&
         status==(selection?corewire::Status::SelectedWithoutCommit:corewire::Status::Ok) &&
         !next.empty() && next.size()<=smart::MaxCode &&
         next.find_first_not_of(L"abcdefghijklmnopqrstuvwxyz")==std::wstring::npos){
        partial_spelling_=(selection && next==raw_input_) ||
          (!selection && reply[6]==static_cast<unsigned>(corewire::Op::Key) &&
            next.size()==raw_input_.size()+1 && next.compare(0,raw_input_.size(),raw_input_)==0);
      }
      raw_input_=std::move(next);
#endif
      preedit_=StrictUtf8ToWide(corewire::GetString(reply,p));
      [[maybe_unused]] const auto cursor=corewire::Get32(reply,p);
#ifdef SUPERASSIST_DESKTOP
      partial_spelling_=partial_spelling_ && cursor==input.size() && !preedit_.empty() &&
          preedit_.front()>=0x4e00 && preedit_.front()<=0x9fff;
#endif
      core_page_=corewire::Get32(reply,p);(void)corewire::Get32(reply,p);
      highlighted_=static_cast<int32_t>(corewire::Get32(reply,p));
      has_more_=corewire::Get8(reply,p)!=0;
      const auto count=corewire::Get8(reply,p);
      std::vector<std::string> raw;
#if defined(SUPERASSIST_DESKTOP) && (defined(SUPERASSIST_ENABLE_CONFIRMED_HABITS) || defined(SUPERASSIST_HABIT_TEST_ONLY))
      {
        bool intelDoubleInput=false;
        try{
          auto& st=intel::Store::Get();
          const auto scheme=st.settings().scheme;
          intelDoubleInput=intel::IsDoubleScheme(scheme) && st.doubleTable(scheme,st.settings().scheme_id)->scheme.valid;
        }catch(...){}
        const bool intelInputOk=intelDoubleInput
            ? (input.size()>1 && std::all_of(input.begin(),input.end(),[](char c){return (c>='a'&&c<='z')||c==';';}))
            : (input.find_first_not_of("abcdefghijklmnopqrstuvwxyz")==std::string::npos &&
               (input.size()>1 || std::strchr("bpmfdtnlgkhjqxzcsryw",input[0])));
        if(status==corewire::Status::Ok && commit.empty() && !preedit_.empty() &&
           !input.empty() && input.size()<=smart::MaxCode && cursor==input.size() &&
           std::none_of(preedit_.begin(),preedit_.end(),[](wchar_t c){return c>127;}) && intelInputOk)
          selection_code_=input;
      }
#endif
      std::vector<size_t> engineSlots;
      unsigned rankFlags=0;
      for(uint8_t i=0;i<count;++i){
        auto word=corewire::GetString(reply,p);
        candidates_.push_back(StrictUtf8ToWide(word));
        if(!selection_code_.empty())raw.push_back(std::move(word));
        const auto meta=corewire::GetString(reply,p);
#ifdef SUPERASSIST_DESKTOP
        if(core_ && core_->engine() && meta.size()==4 && meta[0]=='C' && meta[1]=='3'){
          const auto tag=static_cast<uint8_t>(meta[2]);
          if(tag<64)engineSlots.push_back(tag);
          else if(tag>=128 && tag<=144 && tag!=140)engineSlots.push_back(smart::Synthetic-(tag-128));
          else throw std::runtime_error("invalid slot");
          rankFlags=uint8_t(meta[3]);
        }
#endif
      }
      if(!engineSlots.empty()){
        if(engineSlots.size()!=candidates_.size() || rankFlags>3)throw std::runtime_error("invalid ranked page");
        display_order_.swap(engineSlots);
        remote_promoted_=(rankFlags&1)!=0;
        if(rankFlags&2)correction_.Apply(selection_code_,candidates_,display_order_);
        raw.clear(); // the engine already owns the ordering and supplemental page
      }
#if defined(SUPERASSIST_DESKTOP) && (defined(SUPERASSIST_ENABLE_CONFIRMED_HABITS) || defined(SUPERASSIST_HABIT_TEST_ONLY))
      bool intelDoubleActive=false;
      try{
        auto& st=intel::Store::Get();
        const auto scheme=st.settings().scheme;
        if(intel::IsDoubleScheme(scheme) && !selection_code_.empty() && commit.empty() &&
           status==corewire::Status::Ok && core_page_==0 && !private_lead_){
          const auto tables=st.doubleTable(scheme,st.settings().scheme_id);
          if(tables && tables->scheme.valid){
            intelDoubleActive=true;
            std::vector<std::wstring> d;
            std::vector<size_t> slots;
            std::string primary;
            const auto variants=intel::TranslateDoubleAll(selection_code_,*tables,8);
            if(smart::Builtin().Ready()){
              for(const auto& v:variants){
                const auto ch=smart::Builtin().Decode(v,smart::None,{});
                if(ch.text.empty()){
                  // A single-syllable full spelling (for example "pian" or
                  // "shi"): Decode only returns whole words, so fall back to
                  // the model's syllable words for this reading.
                  if(v.size()>=2&&v.size()<=7){
                    for(const auto& sw:smart::Builtin().SyllableWords(v,4)){
                      auto swWord=StrictUtf8ToWide(sw);
                      if(swWord.empty())continue;
                      if(std::find(d.begin(),d.end(),swWord)!=d.end())continue;
                      d.push_back(std::move(swWord)); slots.push_back(intel::kSynDouble);
                      if(primary.empty())primary=v;
                      if(d.size()>=12)break;
                    }
                  }
                  if(d.size()>=12)break;
                  continue;
                }
                auto w=StrictUtf8ToWide(ch.text);
                if(w.empty())continue;
                if(std::find(d.begin(),d.end(),w)!=d.end())continue;
                d.push_back(std::move(w)); slots.push_back(intel::kSynDouble);
                if(primary.empty())primary=v;
                if(d.size()>=12)break;
              }
            }
            if(primary.empty()&&!variants.empty())primary=variants.front();
            if(!d.empty()&&!primary.empty()){
              intel::Decorate(primary,selection_code_,previous_token_,ReadDesktopOptions().smart,true,d,slots);
            }else if(!candidates_.empty()){
              d=candidates_;
              slots.resize(d.size(),size_t{0});
            }
            if(!d.empty() && d.size()==slots.size()){
              candidates_.swap(d);display_order_.swap(slots);highlighted_=0;
            }
          }
        }
      }catch(...){}
      if(!raw.empty() && !intelDoubleActive){
        try{
          if(private_lead_ || GetTickCount64()>=previous_until_)ForgetToken();
          std::vector<size_t> slots;
          bool promoted=false,recall=false;
          NativeTail tail(raw,!core_page_ && !private_lead_);
          RankPage(selection_code_,raw,!core_page_,previous_token_,core_!=quick_client_.get(),private_lead_,slots,promoted,recall,preedit_);
          std::vector<std::wstring> display;
          for(const auto& word:raw)display.push_back(StrictUtf8ToWide(word));
          if(!core_page_ && !private_lead_)SupplementPage(selection_code_,preedit_,display,slots,raw,previous_token_,
              promoted,recall,intel_prev_.size()==1 && GetTickCount64()<=intel_prev_until_?learned_next_:0,
              repair_keys_ && !selection && pending_commits_.use_count()<=1 && !punctuation_,&correction_);
          tail.Append(display,slots);
          if(slots.size()==display.size()){
            remote_promoted_=promoted;
            if(display!=candidates_){
              display_order_.swap(slots);
              candidates_.swap(display);
              highlighted_=0;
            }else{
              // Equal labels can still designate different native slots.
              // Do not infer a source index from text alone.
              for(size_t i=0;i<slots.size();++i)if(slots[i]!=i){
                display_order_.swap(slots);
                break;
              }
            }
          }
        }catch(...){ /* Supplemental ranking failed. Keep the intact native page. */ }
      }
#endif
    }
    else preedit_.clear();
    const bool partial=selection && status==corewire::Status::SelectedWithoutCommit &&
                       handled && commit.empty() && !preedit_.empty();
    if(!partial && (status!=corewire::Status::Ok || (selection && (!handled || commit.empty())))){
      HandleCoreFailure();return E_FAIL;
    }
    if(!commit.empty()){preedit_.clear();candidates_.clear();has_more_=false;}
    if(preedit_.empty() && candidates_.empty())nonce_=0;
    const bool replacing=target_.selected;
    if(commit.empty() && preedit_.empty())target_={};
#if defined(SUPERASSIST_ENABLE_CONFIRMED_HABITS) || defined(SUPERASSIST_HABIT_TEST_ONLY)
    CloudSyncReply(selection,has_view,commit.empty(),status==corewire::Status::Ok);
#endif
    RefreshCandidateUi();
    if(!commit.empty()){
      if(generation_!=write_generation || revision!=preedit_revision_)return TF_E_DISCONNECTED;
      const HRESULT hr=QueueEdit(context,wide,chosen_code,chosen_code.empty()?std::string{}:commit,token,proof,{},phraseCode);
      if(FAILED(hr))return hr;
    }
    else {
#ifdef SUPERASSIST_ISOLATED_TEST
      if(!suppress_inline_for_real_document_test_)
#endif
      if(generation_==write_generation && revision==preedit_revision_ && !replacing){
        ITfContextComposition* api=nullptr;
        if(SUCCEEDED(context->QueryInterface(IID_ITfContextComposition,reinterpret_cast<void**>(&api))) && api){
          api->Release();
          // Let pending activation/focus messages drain before starting the
          // first one-letter composition. The core and candidate page are
          // ready immediately. No delay, replay, extra thread or timer.
          bool defer=false;
#ifdef SUPERASSIST_DESKTOP
          defer=first_inline_ && core_==quick_client_.get() && preedit_.size()==1 &&
                !composition_ && pending_commits_.use_count()<=1;
          if(!preedit_.empty())first_inline_=false;
#endif
          if(generation_==write_generation && revision==preedit_revision_){
            auto* edit=new(std::nothrow) PreeditEdit(this,context,write_generation,preedit_,revision,defer,target_);
            if(edit){
              HRESULT result=E_FAIL;
              const bool ordered=QueueAfterPending(context);
              if(generation_!=write_generation || revision!=preedit_revision_){
                edit->Release();
                return TF_E_DISCONNECTED;
              }
              const auto flags=(defer || ordered?TF_ES_ASYNC:TF_ES_ASYNCDONTCARE)|TF_ES_READWRITE;
              const auto hr=context->RequestEditSession(client_id_,edit,flags,&result);
              if(defer && !ordered && (FAILED(hr) || FAILED(result)) && !edit->Attempted() &&
                 generation_==write_generation && revision==preedit_revision_)
                (void)context->RequestEditSession(client_id_,edit,TF_ES_ASYNCDONTCARE|TF_ES_READWRITE,&result);
              edit->Release();
            }
          }
        }
      }
    }
    *eaten=handled?TRUE:FALSE;
    return S_OK;
}
#ifdef SUPERASSIST_DESKTOP
void NativeProcessor::ArmShiftTap(){
  if(shift_claimed_)return;
  if(!ReadDesktopOptions().shift || ShortcutModifierDown())return;
  shift_claimed_=true;shift_tap_=true;
  POINT pt{};
  shift_cursor_valid_=GetCursorPos(&pt)!=FALSE;
  if(shift_cursor_valid_){shift_cursor_x_=pt.x;shift_cursor_y_=pt.y;}
}
HRESULT NativeProcessor::CommitActiveForShift(ITfContext* context){
  if(!context || !SameComObject(context,focus_))return E_FAIL;
  if(!candidates_.empty()){
    unsigned index=highlighted_>=0?static_cast<unsigned>(highlighted_):0u;
    if(index>=candidates_.size())index=0;
    return SelectFromPage(context,index,false);
  }
  if(local_kind_!=kLocalNone){
    if(preedit_.empty()){CancelLocal(context);return S_OK;}
    return CommitLocal(context,preedit_);
  }
  const std::wstring raw=raw_input_.empty()?preedit_:raw_input_;
  if(raw.empty()){if(!preedit_.empty())CancelActiveInput();return S_OK;}
  const auto generation=generation_,revision=preedit_revision_;
  CancelActiveInput();
  if(generation!=generation_ || revision+1!=preedit_revision_)return TF_E_DISCONNECTED;
  return QueueCommit(context,raw);
}
#endif
STDMETHODIMP NativeProcessor::OnKeyUp(ITfContext* context,WPARAM key,LPARAM,BOOL* eaten){
  if(!eaten)return E_POINTER;
  *eaten=FALSE;
#ifdef SUPERASSIST_DESKTOP
  if(ShiftKey(key)){
    if(shift_claimed_&&context&&SameComObject(context,focus_)){
      bool tap=shift_tap_&&!ShortcutModifierDown();
      if(tap&&shift_cursor_valid_){
        POINT pt{};
        if(GetCursorPos(&pt)){
          const LONG dx=pt.x-shift_cursor_x_,dy=pt.y-shift_cursor_y_;
          if(dx<-2||dx>2||dy<-2||dy>2)tap=false;
        }
      }
      if(tap&&((GetKeyState(VK_LBUTTON)&0x8000)||(GetKeyState(VK_RBUTTON)&0x8000)||
               (GetKeyState(VK_MBUTTON)&0x8000)||(GetKeyState(VK_XBUTTON1)&0x8000)||
               (GetKeyState(VK_XBUTTON2)&0x8000)))tap=false;
      if(tap){
        // A Shift tap during an active composition first commits the
        // highlighted candidate (or the raw spelling when no candidate exists),
        // then switches modes. A plain Shift+letter tap clears shift_tap_ on
        // the letter's keydown and therefore never commits or toggles here.
        if(!preedit_.empty() || local_kind_!=kLocalNone)
          (void)CommitActiveForShift(context);
        english_=!english_;toolbar_signal_.Update(english_,!ascii_punctuation_,fullwidth_);
      }
      *eaten=TRUE;
    }
    shift_tap_=false;shift_claimed_=false;shift_cursor_valid_=false;
  }
#else
  (void)context;(void)key;
#endif
  return S_OK;
}
STDMETHODIMP NativeProcessor::OnPreservedKey(ITfContext*,REFGUID,BOOL* eaten){if(!eaten)return E_POINTER;*eaten=FALSE;return S_OK;}
STDMETHODIMP NativeProcessor::OnCompositionTerminated(TfEditCookie cookie,ITfComposition* ended){
#ifdef SUPERASSIST_DESKTOP
  if(ended && live_voice_ && live_voice_->composition.p==ended){
    auto live=live_voice_;
    if(!live->ended){
      live->terminated=true;
      CancelVoice();
      (void)dictation::EraseLive(ended,cookie,live->expected);
    }
    return S_OK;
  }
#endif
  HidePrediction();
  if(ended && composition_==ended){
    composition_=nullptr;
    auto* context=composition_context_;composition_context_=nullptr;
    auto expected=std::move(inline_preedit_);inline_preedit_.clear();
    InvalidatePreedit();
    (void)EraseOwnPreedit(ended,cookie,expected);
    if(context)context->Release();
    ended->Release();
  }
  return S_OK;
}
HRESULT NativeProcessor::EndLocalComposition(TfEditCookie cookie){
  // Core has already finished this composition. A later key may be queued
  // by the time this edit runs. Detach before the reentrant TSF callback
  // so only an external termination invalidates the current Core input.
  auto* ending=composition_;
  auto* context=composition_context_;
  inline_preedit_.clear();
  const auto generation=generation_;
  composition_=nullptr;
  composition_context_=nullptr;
  const HRESULT hr=ending->EndComposition(cookie);
  ending->Release();
  if(context)context->Release();
  if(FAILED(hr)&&generation==generation_&&!composition_)InvalidatePreedit();
  return hr;
}
void NativeProcessor::InvalidatePreedit(){
  ++generation_;
  pending_commits_.reset();
  watched_selection_.reset();
  target_={};
  CancelActiveInput();
}
void NativeProcessor::RejectSensitiveEdit(ITfContext* context,unsigned long long generation,TfEditCookie cookie){
  if(!context || generation!=generation_ || !SameComObject(context,focus_) || generation!=generation_)return;
  ForgetToken();correction_.Clear();
  HidePrediction();
#if defined(SUPERASSIST_DESKTOP) && (defined(SUPERASSIST_ENABLE_CONFIRMED_HABITS) || defined(SUPERASSIST_HABIT_TEST_ONLY))
  CloudInvalidate();cloud_context_.clear();intel_prev_.clear();intel_prev_until_=0;
#endif
#ifdef SUPERASSIST_DESKTOP
  CancelVoice();
  shift_tap_=false;shift_claimed_=false;punctuation_=0;
#endif
  if(!composition_ && !target_.range && preedit_.empty() && !nonce_ && pending_commits_.use_count()<=1)return;
  // A field can switch to a private or read-only scope without TSF moving
  // focus. Invalidate delayed callbacks before calling the host. Only our own
  // previously acknowledged composition may be relinquished, with the same
  // bounded equality check used on an actual focus loss.
  auto* current=composition_;composition_=nullptr;
  auto* origin=composition_context_;composition_context_=nullptr;
  const auto client=client_id_;
  auto expected=std::move(inline_preedit_);inline_preedit_.clear();
  InvalidatePreedit();
  if(current && origin){
    if(cookie!=TF_INVALID_COOKIE && SameComObject(origin,context)){
      (void)EraseOwnPreedit(current,cookie,expected);
      (void)current->EndComposition(cookie);
    }else{
      RequestCleanup(current,origin,client,std::move(expected));
    }
  }
  if(current)current->Release();
  if(origin)origin->Release();
}
void NativeProcessor::CancelActiveInput(){
  ++preedit_revision_;
  HidePrediction();
  ForgetToken();
  correction_.Clear();
#if defined(SUPERASSIST_ENABLE_CONFIRMED_HABITS) || defined(SUPERASSIST_HABIT_TEST_ONLY)
  CloudInvalidate();
#endif
  selection_code_.clear();display_order_.clear();highlight_moved_=false;
#ifdef SUPERASSIST_DESKTOP
  raw_input_.clear();
  local_kind_=kLocalNone;local_code_.clear();local_all_.clear();local_page_=0;local_highlight_=0;
#endif
  preedit_.clear();candidates_.clear();nonce_=0;has_more_=false;highlighted_=-1;core_page_=0;
  EndCandidateUi();
  if(core_ && session_){
    try{ (void)core_->Call(corewire::Op::Cancel,session_); }
    catch(...){ HandleCoreFailure(); }
  }
}
#ifdef SUPERASSIST_DESKTOP
bool NativeProcessor::ConfirmInEngine(const std::wstring& text,const std::string& phrase,const std::string& repair) noexcept{
  if(!core_ || !session_ || !core_->engine())return false;
  learned_next_=0;
  try{
    if(private_lead_ || !intel::Store::Get().features().learning || text.empty() || text.size()>32 ||
       !std::all_of(text.begin(),text.end(),intel::IsCjkChar))return true;
    const auto word=intel::Narrow(text);
    if(smart::CorrectionSearch::Sensitive(phrase,word) || smart::CorrectionSearch::Sensitive(repair,word))return true;
    std::string previous;
    if(intel_prev_.size()<=8 && GetTickCount64()<=intel_prev_until_ &&
       std::all_of(intel_prev_.begin(),intel_prev_.end(),intel::IsCjkChar)){
      auto p=intel::Narrow(intel_prev_);
      if(!smart::CorrectionSearch::Sensitive({},p))previous=std::move(p);
    }
    std::vector<uint8_t> ack;
    corewire::Put32(ack,++core_->learnSeq);
    for(const auto* str:{static_cast<const std::string*>(&previous),&word,&phrase,&repair})corewire::PutString(ack,*str);
    core_->Call(corewire::Op::PostLearn,session_,ack);
  }catch(...){/* never resubmit an ambiguous ACK or repeat the document edit */}
  return true;
}
void NativeProcessor::AfterCommitIntel(const std::wstring& text,bool delegated){
#if defined(SUPERASSIST_ENABLE_CONFIRMED_HABITS) || defined(SUPERASSIST_HABIT_TEST_ONLY)
  {
    // Keep only the most recent committed text as cloud context; it never
    // leaves the process unless the user enabled include_context and the
    // service gate (enabled + privacy_consent + endpoint + api_key) passes.
    std::wstring clean;clean.reserve(text.size());
    for(wchar_t c:text)if(c>=0x20 && c!=0x7f && !(c>=0x80&&c<=0x9f))clean.push_back(c);
    if(clean.size()>64){
      size_t cut=clean.size()-64;
      if(clean[cut]>=0xdc00&&clean[cut]<=0xdfff)++cut;
      clean.erase(0,cut);
    }
    cloud_context_=std::move(clean);
  }
  try{
    const auto f=intel::Store::Get().features();
    const bool cjk=std::any_of(text.begin(),text.end(),[](wchar_t c){return intel::IsCjkChar(c);});
    if(cjk && text.size()<=64){
      const std::wstring prev=(GetTickCount64()<=intel_prev_until_)?intel_prev_:std::wstring();
      if(delegated){
        if(text.size()<=8 && !private_lead_){intel_prev_=text;intel_prev_until_=GetTickCount64()+10000;}
        else intel_prev_.clear();
        return;
      }
      learned_next_=0;
      if(f.learning && f.personal_weight>0 && text.size()==1 && intel::IsCjkChar(text[0]) && smart::Builtin().Ready()){
        // Only learn adjacent characters that form a known dictionary word.
        auto& store=intel::Store::Get();
        const auto next=intel::Narrow(text);
        if(prev.size()==1 && intel::IsCjkChar(prev[0]) && smart::Builtin().Lookup(intel::Narrow(prev+text))!=smart::None &&
           !smart::CorrectionSearch::Sensitive({},intel::Narrow(prev+text)))
          store.learnPersonal(intel::Narrow(prev),next);
        uint64_t best=1,runner=0;
        const auto history=store.personal();
        for(const auto& row:*history){
          if(row.prev!=next || row.next.size()!=3)continue;
          if(row.count<=best){runner=std::max(runner,row.count);continue;}
          const auto w=intel::Widen(row.next);
          if(w.size()==1 && intel::IsCjkChar(w[0])){runner=best;best=row.count;learned_next_=w[0];}
        }
        if(best<=runner)learned_next_=0;
      }else intel::LearnAccepted(prev,text,f.learning);
      intel_prev_=text;
      intel_prev_until_=GetTickCount64()+10000;
    }else intel_prev_.clear();
  }catch(...){}
#else
  (void)text;
#endif
}

bool NativeProcessor::LocalAcceptsKey(WPARAM key,bool shifted) const{
  if(key==VK_OEM_3 && !shifted)return true;
  if(local_kind_==kLocalCalc){
    if(key==VK_BACK||key==VK_ESCAPE||key==VK_RETURN||key==VK_SPACE||key==VK_UP||key==VK_DOWN||
       key==VK_NEXT||key==VK_PRIOR)return true;
    if((key>=L'A'&&key<=L'Z')||(key>=L'0'&&key<=L'9'))return true;
    if(key==VK_OEM_PLUS||key==VK_OEM_MINUS||key==VK_OEM_2||key==VK_OEM_PERIOD||
       key==VK_MULTIPLY||key==VK_ADD||key==VK_SUBTRACT||key==VK_DIVIDE||key==VK_DECIMAL)return true;
    return false;
  }
  if(local_kind_==kLocalDict){
    if((key>=L'A'&&key<=L'Z')||(key>=L'0'&&key<=L'9'))return true;
    if(key==VK_BACK||key==VK_ESCAPE||key==VK_RETURN||key==VK_SPACE||key==VK_UP||key==VK_DOWN||
       key==VK_NEXT||key==VK_PRIOR)return true;
    return false;
  }
  return false;
}

void NativeProcessor::LocalApplyPage(){
  const size_t pageSize=9;
  const size_t pages=(local_all_.size()+pageSize-1)/pageSize;
  if(pages==0)local_page_=0;
  else if(local_page_>=pages)local_page_=pages-1;
  candidates_.clear();display_order_.clear();
  const size_t start=local_page_*pageSize;
  for(size_t i=start;i<local_all_.size()&&i<start+pageSize;++i){
    candidates_.push_back(local_all_[i]);
    display_order_.push_back(intel::kSynCalc);
  }
  if(candidates_.empty())local_highlight_=0;
  else if(local_highlight_<0)local_highlight_=0;
  else if(local_highlight_>=static_cast<int>(candidates_.size()))local_highlight_=static_cast<int>(candidates_.size())-1;
  highlighted_=candidates_.empty()?-1:local_highlight_;
  core_page_=static_cast<unsigned>(local_page_);
  has_more_=local_page_+1<pages;
}

void NativeProcessor::LocalRecompute(){
  local_all_.clear();
  try{
    if(local_kind_==kLocalCalc){
      const std::string expr=local_code_.size()>1?local_code_.substr(1):std::string();
      local_all_=intel::calc::Candidates(expr);
      preedit_=L"="+intel::Widen(expr);
    }else if(local_kind_==kLocalDict){
      const auto scheme=intel::Store::Get().settings().scheme;
      const auto rows=intel::Store::Get().dict(scheme);
      const auto found=intel::DictLookup(*rows,local_code_,60);
      local_all_.reserve(found.size());
      for(const auto& r:found){
        auto w=intel::Widen(r.text);
        if(!w.empty()&&std::find(local_all_.begin(),local_all_.end(),w)==local_all_.end())local_all_.push_back(std::move(w));
      }
      preedit_=intel::Widen(local_code_);
    }else{ preedit_.clear(); }
  }catch(...){ local_all_.clear(); if(local_kind_==kLocalDict)preedit_=intel::Widen(local_code_); }
  LocalApplyPage();
}

void NativeProcessor::LocalPresent(ITfContext* context){
  const auto write_generation=generation_,revision=preedit_revision_;
  const std::wstring text=preedit_;
  RefreshCandidateUi();
  if(generation_!=write_generation || revision!=preedit_revision_ || target_.selected)return;
  ITfContextComposition* api=nullptr;
  if(FAILED(context->QueryInterface(IID_ITfContextComposition,reinterpret_cast<void**>(&api)))||!api){
    if(api)api->Release();
    return;
  }
  api->Release();
  auto* edit=new(std::nothrow) PreeditEdit(this,context,write_generation,text,revision,false,target_);
  if(!edit)return;
  HRESULT result=E_FAIL;
  const bool ordered=QueueAfterPending(context);
  if(generation_!=write_generation || revision!=preedit_revision_){edit->Release();return;}
  const auto flags=(ordered?TF_ES_ASYNC:TF_ES_ASYNCDONTCARE)|TF_ES_READWRITE;
  (void)context->RequestEditSession(client_id_,edit,flags,&result);
  edit->Release();
}

void NativeProcessor::CancelLocal(ITfContext* context){
  if(local_kind_==kLocalNone)return;
  const bool replacing=target_.selected;
  target_={};
  local_kind_=kLocalNone;local_code_.clear();local_all_.clear();local_page_=0;local_highlight_=0;
  ++preedit_revision_;
  preedit_.clear();candidates_.clear();display_order_.clear();highlighted_=-1;has_more_=false;core_page_=0;
  const auto write_generation=generation_,revision=preedit_revision_;
  EndCandidateUi();
  if(replacing || generation_!=write_generation || revision!=preedit_revision_)return;
  auto* edit=new(std::nothrow) PreeditEdit(this,context,write_generation,std::wstring(),revision,false);
  if(edit){
    HRESULT result=E_FAIL;
    const bool ordered=QueueAfterPending(context);
    if(generation_==write_generation && revision==preedit_revision_){
      const auto flags=(ordered?TF_ES_ASYNC:TF_ES_ASYNCDONTCARE)|TF_ES_READWRITE;
      (void)context->RequestEditSession(client_id_,edit,flags,&result);
    }
    edit->Release();
  }
}

HRESULT NativeProcessor::CommitLocal(ITfContext* context,std::wstring text){
  if(local_kind_==kLocalNone)return E_UNEXPECTED;
  if(text.empty())return E_INVALIDARG;
  const auto generation=generation_,revision=++preedit_revision_;
  local_kind_=kLocalNone;local_code_.clear();local_all_.clear();local_page_=0;local_highlight_=0;
  preedit_.clear();candidates_.clear();display_order_.clear();highlighted_=-1;has_more_=false;core_page_=0;
  EndCandidateUi();
  if(generation!=generation_ || revision!=preedit_revision_)return TF_E_DISCONNECTED;
  return QueueEdit(context,text,{},{});
}

void NativeProcessor::LocalKeyDown(ITfContext* context,WPARAM key,BOOL* eaten){
  if(!eaten)return;
  *eaten=TRUE;
  if(local_kind_==kLocalNone){*eaten=FALSE;return;}
  auto present=[&](){ LocalPresent(context); };
  if(key==VK_ESCAPE){ CancelLocal(context); return; }
  if(key==VK_BACK){
    if(local_code_.size()<=1){ CancelLocal(context); return; }
    local_code_.pop_back();local_page_=0;local_highlight_=0;
    LocalRecompute();present();
    return;
  }
  if(key==VK_NEXT||key==VK_PRIOR){
    const size_t pages=(local_all_.size()+8)/9;
    if(key==VK_NEXT && local_page_+1<pages){++local_page_;local_highlight_=0;LocalApplyPage();present();}
    else if(key==VK_PRIOR && local_page_>0){--local_page_;local_highlight_=0;LocalApplyPage();present();}
    return;
  }
  if(key==VK_UP||key==VK_DOWN){
    if(local_all_.empty())return;
    const size_t pages=(local_all_.size()+8)/9;
    if(key==VK_DOWN){
      if(local_highlight_+1<static_cast<int>(candidates_.size()))++local_highlight_;
      else if(local_page_+1<pages){++local_page_;local_highlight_=0;LocalApplyPage();present();return;}
    }else{
      if(local_highlight_>0)--local_highlight_;
      else if(local_page_>0){
        --local_page_;
        local_highlight_=static_cast<int>(std::min<size_t>(9,local_all_.size()-local_page_*9))-1;
        LocalApplyPage();present();return;
      }
    }
    highlighted_=local_highlight_;
    RefreshCandidateUi();
    return;
  }
  const auto separator=key==VK_OEM_3?ChinesePunctuation(key):0;
  if(key==VK_RETURN||key==VK_SPACE||separator){
    std::wstring text;
    if(!candidates_.empty()){
      int idx=local_highlight_;
      if(idx<0||idx>=static_cast<int>(candidates_.size()))idx=0;
      text=candidates_[static_cast<size_t>(idx)];
    }else text=preedit_;
    if(text.empty()){CancelLocal(context);return;}
    if(separator)text+=static_cast<wchar_t>(separator);
    *eaten=SUCCEEDED(CommitLocal(context,std::move(text)));
    return;
  }
  if(local_kind_==kLocalDict){
    if(key>=L'A'&&key<=L'Z'){
      if(local_code_.size()<64){
        local_code_.push_back(static_cast<char>('a'+key-L'A'));
        local_page_=0;local_highlight_=0;LocalRecompute();present();
      }
      return;
    }
    if(key>=L'1'&&key<=L'9'){
      const size_t idx=static_cast<size_t>(key-L'1');
      if(idx<candidates_.size())*eaten=SUCCEEDED(CommitLocal(context,candidates_[idx]));
      return;
    }
    return;
  }
  // ---- calculator mode ----
  wchar_t ch=0;
  if(key>=L'A'&&key<=L'Z')ch=static_cast<wchar_t>('a'+key-L'A');
  else if(key>=L'0'&&key<=L'9'){
    if((GetKeyState(VK_SHIFT)&0x8000)!=0){
      if(key==L'8')ch=L'*';
      else if(key==L'5')ch=L'%';
      else if(key==L'9')ch=L'(';
      else if(key==L'0')ch=L')';
    }else ch=static_cast<wchar_t>(key);
  }else if(key==VK_OEM_PLUS)ch=((GetKeyState(VK_SHIFT)&0x8000)!=0)?L'+':L'=';
  else if(key==VK_OEM_MINUS)ch=L'-';
  else if(key==VK_OEM_2)ch=L'/';
  else if(key==VK_OEM_PERIOD)ch=L'.';
  else if(key==VK_MULTIPLY)ch=L'*';
  else if(key==VK_ADD)ch=L'+';
  else if(key==VK_SUBTRACT)ch=L'-';
  else if(key==VK_DIVIDE)ch=L'/';
  else if(key==VK_DECIMAL)ch=L'.';
  if(ch==0||ch==L'=')return;
  if(local_code_.size()<100){
    local_code_.push_back(static_cast<char>(ch));
    local_page_=0;local_highlight_=0;
    LocalRecompute();present();
  }
}
#endif

HRESULT NativeProcessor::QueueCommit(ITfContext* context,const std::wstring& text){
  return QueueEdit(context,text,{},{});
}
HRESULT NativeProcessor::QueueEdit(ITfContext* context,const std::wstring& text,
                                   const std::string& code,const std::string& chosen,unsigned token,
                                   const correction::Proof& proof,const std::string& repairCode,
                                   const std::string& phraseCode,bool fromPrediction){
  if(!proof.epoch)correction_.Clear();
  if(!context||!SameComObject(context,focus_))return E_FAIL;
  if(text.empty())return E_INVALIDARG;
  const bool replacing=target_.selected;
  const auto generation=generation_,revision=++preedit_revision_;
  ForgetToken();
  const bool ordered=QueueAfterPending(context);
  if(generation!=generation_ || revision!=preedit_revision_)return TF_E_DISCONNECTED;
  if(!pending_commits_ || *pending_commits_!=generation_){
    try{pending_commits_=std::make_shared<const unsigned long long>(generation_);}
    catch(const std::bad_alloc&){return E_OUTOFMEMORY;}
  }
  CommitEdit* edit=nullptr;
  try{edit=new CommitEdit(this,context,pending_commits_,text,code,chosen,token,proof,revision,repairCode,phraseCode,
                          fromPrediction,std::exchange(target_,{}));}
  catch(...){return E_OUTOFMEMORY;}
  if(!edit)return E_OUTOFMEMORY;
  HRESULT session=E_FAIL;
  // A synchronous successor must not overtake an accepted queued commit.
  const auto flags=(ordered?TF_ES_ASYNC:TF_ES_ASYNCDONTCARE)|TF_ES_READWRITE;
  HRESULT hr=context->RequestEditSession(client_id_,edit,flags,&session);
  edit->Release();
  if(FAILED(hr) || FAILED(session)){
    correction_.Clear();
    // No fallback keystroke into the host if it rejected a replacement.
    // The edit callback still reports failure and cannot trigger learning.
    if(replacing)return S_FALSE;
  }
  return FAILED(hr)?hr:session;
}
correction::Proof NativeProcessor::StageCorrection(unsigned index,bool explicitAlternative) noexcept {
#ifdef SUPERASSIST_CORRECTION_WINDOW
  if(explicitAlternative && index<candidates_.size() && !private_lead_ && !punctuation_ &&
     !core_page_ && !remote_promoted_ && core_!=quick_client_.get() && pending_commits_.use_count()<=1 &&
     ReadDesktopOptions().smart && smart::Builtin().Ready()){
    return index ? correction_.Stage(selection_code_,candidates_.front(),candidates_[index])
                 : correction_.Reaffirm(selection_code_,candidates_.front());
  }
#else
  (void)index;(void)explicitAlternative;
#endif
  correction_.Clear();
  return {};
}
void NativeProcessor::FinishCorrection(const correction::Proof& proof,bool accepted) noexcept {
#ifdef SUPERASSIST_CORRECTION_WINDOW
  if(proof.epoch)correction_.Finish(proof,accepted && pending_commits_.use_count()<=2 && preedit_.empty() &&
                                   !private_lead_ && ReadDesktopOptions().smart);
#else
  (void)proof;(void)accepted;
#endif
}
bool NativeProcessor::CommitSucceeded(ITfContext* context,unsigned long long generation,unsigned token,
                                      bool scope_ok,TfEditCookie cookie) noexcept {
  if(generation!=generation_ || !SameComObject(context,focus_) || generation!=generation_)return false;
#ifdef SUPERASSIST_DESKTOP
  if(!scope_ok || input_window_!=InputWindow()){
    // The host can change the field type inside SetText/Insert. Drop every
    // unexecuted callback from that context before it can become public again.
    RejectSensitiveEdit(context,generation,cookie);return false;
  }
#else
  (void)scope_ok;(void)cookie;
#endif
  if(token!=UINT32_MAX && pending_commits_.use_count()<=2){
    previous_token_=token;
    previous_until_=GetTickCount64()+10000;
  }
  return true;
}
void NativeProcessor::RequestPrediction(ITfContext* context,unsigned long long generation,
                                        const std::wstring& text,bool afterPrediction){
#if defined(SUPERASSIST_DESKTOP) && (defined(SUPERASSIST_ENABLE_CONFIRMED_HABITS) || defined(SUPERASSIST_HABIT_TEST_ONLY))
  if(!ReadDesktopOptions().smart || !context || generation!=generation_ || !SameComObject(context,focus_))return;
  try{
    const auto f=intel::Store::Get().features();
    if(!f.prediction)return;
    if(afterPrediction && !f.continuous)return;
  }catch(...){return;}
  if(text.empty() || text.size()>128)return;
  PredictionEdit* edit=nullptr;
  try{edit=new PredictionEdit(this,context,generation,text);}catch(...){return;}
  if(!edit)return;
  HRESULT session=E_FAIL;
  (void)context->RequestEditSession(client_id_,edit,TF_ES_ASYNCDONTCARE|TF_ES_READ,&session);
  edit->Release();
#else
  (void)context;(void)generation;(void)text;(void)afterPrediction;
#endif
}
void NativeProcessor::PresentPrediction(ITfContext* context,unsigned long long generation,const std::wstring& text){
#if defined(SUPERASSIST_DESKTOP) && (defined(SUPERASSIST_ENABLE_CONFIRMED_HABITS) || defined(SUPERASSIST_HABIT_TEST_ONLY))
  if(!ReadDesktopOptions().smart || !smart::Builtin().Ready() || english_ || generation!=generation_ ||
     !context || !SameComObject(context,focus_) || !focus_ || input_window_!=InputWindow() ||
     !CanType(context,client_id_) || input_window_!=InputWindow() || !preedit_.empty() || composition_ ||
     nonce_ || !candidates_.empty() || text.empty() || text.size()>128)return;
  try{
    std::string utf8;
    const int bytes=WideCharToMultiByte(CP_UTF8,WC_ERR_INVALID_CHARS,text.data(),int(text.size()),nullptr,0,nullptr,nullptr);
    if(bytes<=0)return;
    utf8.resize(static_cast<size_t>(bytes));
    if(WideCharToMultiByte(CP_UTF8,WC_ERR_INVALID_CHARS,text.data(),int(text.size()),utf8.data(),bytes,nullptr,nullptr)!=bytes)return;
    const auto words=intel::MergePredict(utf8,5);
    if(words.empty())return;
    std::vector<std::wstring> display;
    display.reserve(words.size());
    for(const auto& word:words){
      auto wide=StrictUtf8ToWide(word);
      if(!wide.empty())display.push_back(std::move(wide));
    }
    if(display.empty())return;
    predicting_=true;
    highlighted_=-1;
    selection_code_.clear();display_order_.clear();core_page_=0;has_more_=false;
    candidates_.swap(display);
    RefreshCandidateUi();
  }catch(...){HidePrediction();}
#else
  (void)context;(void)generation;(void)text;
#endif
}
void NativeProcessor::HidePrediction(){
  if(!predicting_)return;
  predicting_=false;
  highlighted_=-1;
  if(preedit_.empty())candidates_.clear();
  EndCandidateUi();
}
HRESULT NativeProcessor::CommitPrediction(ITfContext* context,unsigned int page_index){
  if(!predicting_ || page_index>=candidates_.size())return E_INVALIDARG;
  const std::wstring word=candidates_[page_index];
#ifdef SUPERASSIST_DESKTOP
  const auto generation=generation_;
  if(!context || !SameComObject(context,focus_) || generation!=generation_ || input_window_!=InputWindow() ||
     !CanType(context,client_id_)){HidePrediction();return E_ACCESSDENIED;}
#endif
  HidePrediction();
  // The callback may run before QueueEdit returns, or behind another
  // commit. The continuous-prediction setting belongs to this pick only.
  return QueueEdit(context,word,{},{},UINT32_MAX,{},{},{},true);
}
HRESULT NativeProcessor::SelectCandidate(ITfContext* context,unsigned int page_index){
  if(predicting_)return CommitPrediction(context,page_index);
  return SelectFromPage(context,page_index,true);
}
HRESULT NativeProcessor::SelectFromPage(ITfContext* context,unsigned int page_index,bool explicit_pick,
                                         [[maybe_unused]] bool keyboard){
  if(page_index>=candidates_.size())return E_INVALIDARG;
#ifdef SUPERASSIST_DESKTOP
  if(local_kind_!=kLocalNone){
    if(!context||!SameComObject(context,focus_))return E_FAIL;
    const auto generation=generation_,revision=preedit_revision_;
    if(input_window_!=InputWindow() || !CanType(context,client_id_)){
      RejectSensitiveEdit(context,generation);return E_ACCESSDENIED;
    }
    if(!SameComObject(context,focus_) || generation!=generation_ || revision!=preedit_revision_ ||
       page_index>=candidates_.size() || input_window_!=InputWindow())return TF_E_DISCONNECTED;
    const std::wstring text=candidates_[page_index];
    return CommitLocal(context,text);
  }
#endif
  if(!core_||!session_||!nonce_||!context||!SameComObject(context,focus_))return E_FAIL;
  const auto generation=generation_;
  const auto nonce=nonce_;
#ifdef SUPERASSIST_DESKTOP
  if(input_window_!=InputWindow() || !CanType(context,client_id_) || input_window_!=InputWindow()){
    RejectSensitiveEdit(context,generation);return E_ACCESSDENIED;
  }
#endif
  if(!core_ || !session_ || generation!=generation_ || nonce!=nonce_ ||
     !SameComObject(context,focus_) || page_index>=candidates_.size() ||
     (!display_order_.empty() && page_index>=display_order_.size()))return TF_E_DISCONNECTED;
  const auto slot=display_order_.empty()?size_t(page_index):display_order_[page_index];
  auto* const sender=core_;
  [[maybe_unused]] const auto revision=preedit_revision_;
  [[maybe_unused]] const auto requestSession=session_;
  [[maybe_unused]] bool exchanging=false;
  try{
#if defined(SUPERASSIST_DESKTOP) && (defined(SUPERASSIST_ENABLE_CONFIRMED_HABITS) || defined(SUPERASSIST_HABIT_TEST_ONLY))
    if(slot==smart::Synthetic || slot==smart::RepairSlot || slot>=smart::Synthetic-16){
      auto text=candidates_[page_index];
      const bool intelSlot=intel::IsIntelSlot(slot);
      if(text.empty() || (!intelSlot && text.size()>smart::MaxCode) || selection_code_.empty() || core_page_)
        return E_INVALIDARG;
      std::string word(text.size()*4,'\0');
      const int count=WideCharToMultiByte(CP_UTF8,WC_ERR_INVALID_CHARS,text.data(),int(text.size()),
                                          word.data(),int(word.size()),nullptr,nullptr);
      if(!count)return E_INVALIDARG;
      word.resize(size_t(count));
      const bool repair=slot==smart::RepairSlot;
      const auto token=repair?smart::None:ContextToken(selection_code_,word,private_lead_ || punctuation_);
      const bool learn=!repair && explicit_pick && !punctuation_ && !private_lead_ && AllowedChoice(selection_code_,word);
      const auto proof=intelSlot?correction::Proof{}:StageCorrection(page_index,!repair && explicit_pick && !learn);
      std::string code=learn?selection_code_:std::string{};
      if(punctuation_)text+=punctuation_;
      const auto phraseCode=(slot==intel::kSynConfirmed || (slot==smart::Synthetic && page_index>0)) &&
          explicit_pick && !private_lead_ && !punctuation_ && !intel::IsDoubleScheme(intel::Store::Get().settings().scheme)
          ?selection_code_:std::string{};
      const auto repairCode=(repair || slot==intel::kSynFuzzy) && explicit_pick &&
          !punctuation_ && !private_lead_ && selection_code_.size()>=5 && selection_code_.size()<=32 &&
          text.size()<=8 && intel::Store::Get().features().learning?selection_code_:std::string{};
      // The model did not obtain a Rime candidate index. Do not send an
      // invented index or train a different native candidate. Check the
      // session's incremented nonce before touching the TSF document.
      exchanging=true;
      const auto reply=core_->Call(corewire::Op::Cancel,session_);
      exchanging=false;
      size_t pos=5;
      bool ok=corewire::Get8(reply,pos)==static_cast<unsigned>(corewire::Status::Ok);
      (void)corewire::Get8(reply,pos);
      ok=ok && corewire::Get8(reply,pos)==1 && corewire::Get32(reply,pos)==session_ &&
         corewire::Get32(reply,pos)==nonce+1 && corewire::GetString(reply,pos).empty();
      if(!ok){HandleCoreFailure();return E_FAIL;}
      private_lead_=learning::PrivateLead(word);
      display_order_.clear();selection_code_.clear();highlight_moved_=false;
      raw_input_.clear();preedit_.clear();candidates_.clear();
      nonce_=0;has_more_=false;highlighted_=-1;core_page_=0;
      EndCandidateUi();
      if(!SameComObject(context,focus_) || generation!=generation_ || revision!=preedit_revision_)return TF_E_DISCONNECTED;
      return QueueEdit(context,text,code,learn?word:std::string{},token,proof,repairCode,phraseCode);
    }
#endif
    std::vector<uint8_t> payload;corewire::Put32(payload,nonce_);corewire::Put32(payload,static_cast<uint32_t>(slot));
    exchanging=true;
    const auto reply=core_->Call(corewire::Op::Select,session_,payload);
    exchanging=false;
    BOOL handled=FALSE;
    return ApplyCoreReply(context,reply,true,&handled,explicit_pick?page_index:UINT32_MAX);
  }catch(...){
#ifdef SUPERASSIST_DESKTOP
    // Only a keyboard pick on this exact page. Never reinterpret a click,
    // a rejected selection, a post-commit error or a newly focused document.
    if(keyboard && exchanging && core_==sender && sender==owned_client_.get() &&
       sender->disconnected() && nonce_==nonce && session_==requestSession &&
       SpellingRecovery::Run(*this,context,generation,revision,VK_SPACE)){
      if(core_==sender)HandleCoreFailure();
      return S_FALSE; // consume the key; the candidate was not committed
    }
#endif
    if(core_==sender)HandleCoreFailure();
    return E_FAIL;
  }
}
HRESULT NativeProcessor::ApplyCommit(ITfContext* context,TfEditCookie cookie,unsigned long long generation,
                                    const std::wstring& text,unsigned long long ticket,SelectionTarget target){
  auto valid=[&]{return SameComObject(context,focus_) && generation==generation_ &&
                        (!ticket || ticket>=last_edit_);};
  if(!valid())return TF_E_DISCONNECTED;
  if(!ticket)target=std::exchange(target_,{});
  last_edit_=std::max(last_edit_,ticket);
  const auto edit=last_edit_;
#ifdef SUPERASSIST_DESKTOP
  if(input_window_!=InputWindow() || !AllowedInEdit(context,cookie) || input_window_!=InputWindow()){
    RejectSensitiveEdit(context,generation,cookie);
    return E_ACCESSDENIED;
  }
  if(!valid())return TF_E_DISCONNECTED;
#endif
  if(composition_ && SameComObject(composition_context_,context)){
    if(target.selected)return TF_E_DISCONNECTED;
    auto* current=composition_;
    current->AddRef();
    ITfRange* range=nullptr;
    HRESULT hr=current->GetRange(&range);
    if(SUCCEEDED(hr) && !range)hr=E_FAIL;
#ifdef SUPERASSIST_DESKTOP
    if(SUCCEEDED(hr) && valid() && (input_window_!=InputWindow() || !AllowedInEdit(context,cookie) ||
                                    input_window_!=InputWindow())){
      RejectSensitiveEdit(context,generation,cookie);hr=E_ACCESSDENIED;
    }
#endif
    if(SUCCEEDED(hr) && (!valid() || current!=composition_))hr=TF_E_DISCONNECTED;
    if(SUCCEEDED(hr)){
      auto previous=std::move(inline_preedit_);inline_preedit_.clear();
      hr=range->SetText(cookie,0,text.c_str(),static_cast<LONG>(text.size()));
      if(FAILED(hr) && valid() && current==composition_)inline_preedit_=std::move(previous);
    }
    if(hr==S_OK && valid() && current==composition_){
      // EndComposition can itself reset the selection. Retain the written
      // range across that call, within this same read/write edit session.
      hr=EndLocalComposition(cookie);
      if(hr==S_OK)PlaceCaretAfterWrite(context,cookie,range,nullptr,generation,edit);
    }
    if(range)range->Release();
    current->Release();
    return hr;
  }
  ITfInsertAtSelection* insert=nullptr;
  HRESULT hr=context->QueryInterface(IID_ITfInsertAtSelection,reinterpret_cast<void**>(&insert));
  if(FAILED(hr) || !insert)return FAILED(hr)?hr:E_NOINTERFACE;
#ifdef SUPERASSIST_DESKTOP
  if(valid() && (input_window_!=InputWindow() || !AllowedInEdit(context,cookie) || input_window_!=InputWindow())){
    insert->Release();RejectSensitiveEdit(context,generation,cookie);return E_ACCESSDENIED;
  }
#endif
  // Use the host's normal replacement/undo path exactly once. Never fall
  // back to inserting at the new caret or passing the pick key through.
  const bool same=valid() && target.MatchesCurrent(context,cookie);
  if(!same || !valid() || composition_
#ifdef SUPERASSIST_DESKTOP
     || input_window_!=InputWindow()
#endif
     ){
    insert->Release();
    if(valid() && !composition_)InvalidatePreedit();
    return S_FALSE;
  }
  ITfRange* range=nullptr;
  hr=insert->InsertTextAtSelection(cookie,0,text.c_str(),static_cast<LONG>(text.size()),&range);
  if(hr==S_OK)PlaceCaretAfterWrite(context,cookie,range,nullptr,generation,edit);
  if(range)range->Release();
  insert->Release();
  return hr;
}
HRESULT NativeProcessor::ApplyPreedit(ITfContext* context,TfEditCookie cookie,unsigned long long generation,
                                     const std::wstring& text,unsigned long long ticket,bool startup,SelectionTarget target){
  if(!SameComObject(context,focus_)||generation!=generation_)return TF_E_DISCONNECTED;
  // Do not revive a spelling when a later edit (including cancellation)
  // has already run. Ordinary FIFO edits stay intact across consecutive
  // compositions and earlier accepted commits.
  const auto stale=[&]{return (ticket && ticket<last_edit_) ||
                             (startup && (ticket!=preedit_revision_ || preedit_!=text || composition_));};
#ifdef SUPERASSIST_DESKTOP
  // Even an obsolete spelling can be the first callback to observe a
  // temporary private scope. Invalidate queued picks before returning.
  if(input_window_!=InputWindow() || !AllowedInEdit(context,cookie) || input_window_!=InputWindow()){
    RejectSensitiveEdit(context,generation,cookie);
    return E_ACCESSDENIED;
  }
  if(generation!=generation_)return TF_E_DISCONNECTED;
#endif
  if(stale())return S_OK;
  last_edit_=std::max(last_edit_,ticket);
  if(!composition_){
    if(text.empty()){
      if(!ticket)target_={};
      return S_OK;
    }
    if(!ticket)target=target_;
    TF_SELECTION selection{};ULONG fetched=0;
    HRESULT hr=context->GetSelection(cookie,TF_DEFAULT_SELECTION,1,&selection,&fetched);
    struct SelectionRef {ITfRange* p;~SelectionRef(){if(p)p->Release();}} pos{selection.range};
    // A direct edit can bind its target in the current lock. A deferred
    // edit must never acquire a new replacement target here.
    const bool match=hr==S_OK && fetched==1 &&
        (!ticket && !target.range ? target.Capture(cookie,selection) : target.Matches(cookie,selection));
    auto current=[&]{return SameComObject(context,focus_) && generation==generation_ && !composition_ && !stale();};
    if(!current())return TF_E_DISCONNECTED;
    if(!match){InvalidatePreedit();return S_FALSE;}
    if(target.selected){
      target_=std::move(target);
      watched_selection_=target_.range;
      return S_OK;
    }
    ITfContextComposition* api=nullptr;
    hr=context->QueryInterface(IID_ITfContextComposition,reinterpret_cast<void**>(&api));
    if(FAILED(hr)||!api){
      if(api)api->Release();
      if(generation==generation_ && !stale() && !composition_)InvalidatePreedit();
      return FAILED(hr)?hr:E_NOINTERFACE;
    }
    ITfComposition* created=nullptr;
    hr=current()?api->StartComposition(cookie,selection.range,this,&created):TF_E_DISCONNECTED;
    api->Release();
    // The host can call back into TSF and focus a different document while
    // StartComposition is running. Publish the local handle only after
    // checking the original generation and edit ticket again.
    auto discard=[&]{
      if(!created)return;
      if(created!=composition_)(void)created->EndComposition(cookie);
      created->Release();created=nullptr;
    };
    if(!current()){discard();return TF_E_DISCONNECTED;}
    if(FAILED(hr)||!created){
      discard();
      if(current())InvalidatePreedit();
      return FAILED(hr)?hr:E_ACCESSDENIED;
    }
    composition_=created;
    composition_context_=context;context->AddRef();
    if(target_.range==target.range)target_={};
  }
  auto* current=composition_;
  current->AddRef();
  ITfRange* range=nullptr;HRESULT hr=current->GetRange(&range);
  if(SUCCEEDED(hr) && !range)hr=E_FAIL;
  if(SUCCEEDED(hr) && (generation!=generation_ || current!=composition_ ||
                      (ticket && ticket<last_edit_)))hr=TF_E_DISCONNECTED;
#ifdef SUPERASSIST_DESKTOP
  if(SUCCEEDED(hr) && (input_window_!=InputWindow() || !AllowedInEdit(context,cookie) || input_window_!=InputWindow())){
    RejectSensitiveEdit(context,generation,cookie);hr=E_ACCESSDENIED;
  }
  if(SUCCEEDED(hr) && (generation!=generation_ || current!=composition_ ||
                      (ticket && ticket<last_edit_)))hr=TF_E_DISCONNECTED;
#endif
  if(SUCCEEDED(hr))hr=WritePreedit(context,current,range,cookie,text);
  if(range)range->Release();
  const bool attached=current==composition_ && generation==generation_ && (!ticket || ticket>=last_edit_);
  current->Release();
  if(attached && hr==S_OK){
    try{inline_preedit_=text;}catch(...){inline_preedit_.clear();}
    if(text.empty())return EndLocalComposition(cookie);
#ifdef SUPERASSIST_DESKTOP
    if(input_window_!=InputWindow() || !AllowedInEdit(context,cookie) || input_window_!=InputWindow()){
      RejectSensitiveEdit(context,generation,cookie);return E_ACCESSDENIED;
    }
#endif
  }
  return hr;
}
HRESULT NativeProcessor::ResolveCandidateAnchor(ITfContext* context,TfEditCookie cookie,unsigned long long generation){
  if(!SameComObject(context,focus_)||generation!=generation_||!self_draw_allowed_)return TF_E_DISCONNECTED;
  TF_SELECTION selection{};ULONG fetched=0;HRESULT hr=context->GetSelection(cookie,TF_DEFAULT_SELECTION,1,&selection,&fetched);
  if(FAILED(hr)||fetched!=1||!selection.range)return FAILED(hr)?hr:E_FAIL;
  ITfContextView* view=nullptr;hr=context->GetActiveView(&view);
  if(FAILED(hr)||!view){selection.range->Release();return FAILED(hr)?hr:E_FAIL;}
  // Multi-line selections can be larger than the viewport. Only collapse
  // our local range, leaving the selected text and active end untouched.
  if(target_.selected)selection.range->Collapse(cookie,selection.style.ase==TF_AE_START?TF_ANCHOR_START:TF_ANCHOR_END);
  RECT caret{};BOOL clipped=FALSE;hr=view->GetTextExt(cookie,selection.range,&caret,&clipped);
  selection.range->Release();
  HWND host=nullptr;(void)view->GetWnd(&host);view->Release();
  if(FAILED(hr)||clipped){
#ifdef SUPERASSIST_DESKTOP
    if(ReadDesktopOptions().follow||!host||!IsWindowVisible(host)||
       GetAncestor(host,GA_ROOT)!=GetAncestor(GetForegroundWindow(),GA_ROOT)||
       !GetWindowRect(host,&caret))return FAILED(hr)?hr:E_FAIL;
#else
    return FAILED(hr)?hr:E_FAIL;
#endif
  }
  MONITORINFO monitor{};monitor.cbSize=sizeof(monitor);
  const HMONITOR screen=MonitorFromRect(&caret,MONITOR_DEFAULTTONEAREST);
  if(!screen||!GetMonitorInfoW(screen,&monitor))return E_FAIL;
  UINT dpi=96;
  if(host){using GetDpi=UINT (WINAPI *)(HWND);const auto entry=GetProcAddress(GetModuleHandleW(L"user32.dll"),"GetDpiForWindow");if(entry){GetDpi get=nullptr;std::memcpy(&get,&entry,sizeof(get));dpi=get(host);}}
  if(!SameComObject(context,focus_)||generation!=generation_)return TF_E_DISCONNECTED;
  SetCandidateAnchor(caret,monitor.rcWork,dpi?dpi:96);return S_OK;
}
} // namespace superassist::recovery
#endif
