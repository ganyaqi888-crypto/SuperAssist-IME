#pragma once
#ifdef _WIN32
#include <windows.h>
#include <msctf.h>
#include <atomic>
#include <string>
#include <vector>
#include "tsf_candidate_ui.h"
#include "tsf_selection.h"
#include "candidate_window.h"
#ifdef SUPERASSIST_DESKTOP
#include "desktop_options.h"
#include "engine_release.h"
#include "dictation_endpoint.h"
#include "toolbar_endpoint.h"
#include "cloud_endpoint.h"
#endif
#include "core_pipe_transport.h"
#include "core_ipc_client.h"
#include "tsf_layout_sink_compat.h"
#include "correction_window.h"
#include <memory>
#include <array>
#include <cstdint>

namespace superassist::recovery {
namespace dictation {struct Live;}
class CoreStartup;
// Constructed only by an isolated host. No registration or activation export.
class NativeProcessor final : public ITfTextInputProcessor, public ITfKeyEventSink, public ITfCompositionSink, public ITfTextLayoutSink, public ITfThreadMgrEventSink, public ITfTextEditSink {
 public:
  NativeProcessor() = default;
  STDMETHODIMP QueryInterface(REFIID, void**) override;
  STDMETHODIMP_(ULONG) AddRef() override;
  STDMETHODIMP_(ULONG) Release() override;
  STDMETHODIMP Activate(ITfThreadMgr*, TfClientId) override;
#ifdef SUPERASSIST_ISOLATED_TEST
  HRESULT ActivateForIsolatedRealDocumentTest(ITfThreadMgr*, TfClientId);
#endif
  STDMETHODIMP Deactivate() override;
  STDMETHODIMP OnSetFocus(BOOL) override;
  STDMETHODIMP OnTestKeyDown(ITfContext*, WPARAM, LPARAM, BOOL*) override;
  STDMETHODIMP OnTestKeyUp(ITfContext*, WPARAM, LPARAM, BOOL*) override;
  STDMETHODIMP OnKeyDown(ITfContext*, WPARAM, LPARAM, BOOL*) override;
  STDMETHODIMP OnKeyUp(ITfContext*, WPARAM, LPARAM, BOOL*) override;
  STDMETHODIMP OnPreservedKey(ITfContext*, REFGUID, BOOL*) override;
  STDMETHODIMP OnCompositionTerminated(TfEditCookie, ITfComposition*) override;
  STDMETHODIMP OnLayoutChange(ITfContext*, TfLayoutCode, ITfContextView*) override;
  STDMETHODIMP OnEndEdit(ITfContext*, TfEditCookie, ITfEditRecord*) override;
  STDMETHODIMP OnInitDocumentMgr(ITfDocumentMgr*) override;
  STDMETHODIMP OnUninitDocumentMgr(ITfDocumentMgr*) override;
  STDMETHODIMP OnSetFocus(ITfDocumentMgr*, ITfDocumentMgr*) override;
  STDMETHODIMP OnPushContext(ITfContext*) override;
  STDMETHODIMP OnPopContext(ITfContext*) override;
  // Queue a document replacement. The edit session checks the captured focus
  // generation and context again inside DoEditSession before any write.
  HRESULT QueueCommit(ITfContext*, const std::wstring&);
  HRESULT SelectCandidate(ITfContext*, unsigned int page_index);
  // Next-word prediction after a committed word. RequestPrediction only
  // enqueues a read edit session; PresentPrediction updates the candidate UI
  // on that session and never retains document text.
  void RequestPrediction(ITfContext*, unsigned long long, const std::wstring&,bool afterPrediction=false);
  void PresentPrediction(ITfContext*, unsigned long long, const std::wstring&);
  const std::wstring& Preedit() const { return preedit_; }
  const std::vector<std::wstring>& Candidates() const { return candidates_; }
  static bool AcceptsKey(WPARAM key,bool composing,bool shortcut_modifier);
  void SetFocusForIsolatedTest(ITfContext*, TfClientId);
  void BindUiManager(ITfUIElementMgr* manager);
  void BindCandidateWindow(CandidateWindow* window);
  void SetCandidateAnchor(RECT caret,RECT work_area,UINT dpi);
  void BindCore(superassist::corewire::Client* client, unsigned int session) { core_=client; session_=session; }
  HRESULT ApplyCommit(ITfContext*, TfEditCookie, unsigned long long, const std::wstring&,
                      unsigned long long ticket=0,SelectionTarget target={});
  bool CommitSucceeded(ITfContext*, unsigned long long, unsigned int,bool scope_ok=true,
                       TfEditCookie cookie=TF_INVALID_COOKIE) noexcept;
  void FinishCorrection(const correction::Proof&,bool) noexcept;
#ifdef SUPERASSIST_DESKTOP
  // Input-intelligence learning hook, called from CommitEdit after a
  // successful document commit (personal history, throttled atomic save).
  void AfterCommitIntel(const std::wstring&,bool delegated=false);
  bool ConfirmInEngine(const std::wstring&,const std::string&,const std::string&) noexcept;
#endif
  HRESULT ApplyPreedit(ITfContext*, TfEditCookie, unsigned long long, const std::wstring&,
                       unsigned long long ticket=0,bool startup=false,SelectionTarget target={});
  HRESULT ResolveCandidateAnchor(ITfContext*, TfEditCookie, unsigned long long);
 private:
  ~NativeProcessor() = default;
  std::atomic<ULONG> refs_{1};
  ITfThreadMgr* manager_=nullptr; ITfContext* focus_=nullptr;
#ifdef SUPERASSIST_DESKTOP
  ITfDocumentMgr* focus_document_=nullptr;
  HWND input_window_=nullptr;
  bool checking_focus_=false;
  class SpellingRecovery;
  bool plain_keys_=false;
  bool partial_spelling_=false;
  bool repair_keys_=false;
#endif
  ITfSource* layout_source_=nullptr;DWORD layout_cookie_=0;
  DWORD edit_cookie_=TF_INVALID_COOKIE;
  SelectionTarget target_;
  std::weak_ptr<ITfRange> watched_selection_;
  ITfSource* thread_source_=nullptr;DWORD thread_cookie_=0;
  TfClientId client_id_=0;
  bool key_sink_advised_=false;
#ifdef SUPERASSIST_ISOLATED_TEST
  bool suppress_inline_for_real_document_test_=false;
#endif
  unsigned long long generation_=0;
  unsigned long long preedit_revision_=0,last_edit_=0;
#ifdef SUPERASSIST_DESKTOP
  bool first_inline_=true;
#endif
  // Shared only with document commits that have not completed yet.
  std::shared_ptr<const unsigned long long> pending_commits_;
  // Weak lifetime markers only. Never retain a detached document or its
  // text. A rapid return to the same context queues behind its cleanup.
  // Valid only while writing preedit text and its selection.
  struct PreeditWrite {
    ITfComposition* composition;
    bool detached=false;
    std::wstring prior;
  };
  PreeditWrite* writing_preedit_=nullptr;
  HRESULT WritePreedit(ITfContext*,ITfComposition*,ITfRange*,TfEditCookie,const std::wstring&);
  void PlaceCaretAfterWrite(ITfContext*,TfEditCookie,ITfRange*,ITfComposition*,
                            unsigned long long generation,unsigned long long edit);
  using CleanupToken=std::uintptr_t;
  std::array<std::weak_ptr<const CleanupToken>,8> cleanup_pending_{};
  bool QueueAfterPending(ITfContext*) const noexcept;
  void RequestCleanup(ITfComposition*,ITfContext*,TfClientId,std::wstring,bool voice=false);
  superassist::corewire::Client* core_=nullptr;
  std::unique_ptr<superassist::corewire::PrivatePipeTransport> owned_transport_;
  std::unique_ptr<superassist::corewire::Client> owned_client_;
  unsigned int session_=0;
  unsigned int retired_session_=0;
  unsigned long long last_restart_ms_=0;
  unsigned int nonce_=0;
  // Only an immutable, curated token ID and expiry. No document text.
  unsigned int previous_token_=UINT32_MAX;
  unsigned long long previous_until_=0;
  void ForgetToken() noexcept {previous_token_=UINT32_MAX;previous_until_=0;}
  correction::Window correction_;
  correction::Proof StageCorrection(unsigned int,bool) noexcept;
  std::wstring preedit_;
#ifdef SUPERASSIST_DESKTOP
  std::shared_ptr<CoreStartup> startup_;
  std::shared_ptr<release::Watch> release_watch_;
  std::string engine_version_,failed_version_,seen_version_;
  ULONGLONG next_probe_=0,drain_retry_=0;
#ifdef SUPERASSIST_HABIT_TEST_ONLY
 public:
  bool hot_test_=false;
  void AttachFocusTest(ITfThreadMgr* manager,ITfDocumentMgr* doc){
    manager_=manager;manager_->AddRef();focus_document_=doc;doc->AddRef();
  }
  std::wstring StateTest()const{return raw_input_+L" flags="+std::to_wstring(partial_spelling_)+std::to_wstring(plain_keys_)+std::to_wstring(private_lead_)+std::to_wstring(highlight_moved_)+std::to_wstring(remote_promoted_)+std::to_wstring(core_page_);}
  std::string FailedTest()const{return failed_version_;}
  bool QuickTest()const{return core_ && core_==quick_client_.get();}
  std::string last_failure_test_;
  std::string BuildTest()const{return LiveTest()?core_->build_:"";}
  bool PreparedTest()const;
  bool LiveTest()const{return core_ && core_==owned_client_.get();}
  void DisconnectTest(){if(owned_transport_)owned_transport_->Disconnect();}
  std::string EngineTestVersion()const{return engine_version_;}
  void PollForTest(){RecoverPrivateCoreIfDue();}
 private:
#endif
  std::unique_ptr<superassist::corewire::Client> quick_client_;
  bool english_=false,shift_tap_=false,shift_claimed_=false;
  bool shift_cursor_valid_=false;
  LONG shift_cursor_x_=0,shift_cursor_y_=0;
  void ArmShiftTap();
  HRESULT CommitActiveForShift(ITfContext*);
  bool ascii_punctuation_=false,fullwidth_=false;
  ToolbarSignal toolbar_signal_;
  toolbar::Endpoint toolbar_;
  static LRESULT ToolbarCommand(void*,UINT,WPARAM,LPARAM) noexcept;
  LRESULT OnToolbarCommand(UINT,WPARAM,LPARAM);
  dictation::Endpoint voice_;
  std::shared_ptr<dictation::Live> live_voice_;
  void CancelVoice();
  DWORD voice_generation_=dictation::NextGeneration();
  bool voice_busy_=false;
  static LRESULT Voice(void*,UINT,WPARAM,LPARAM) noexcept;
  static bool VoiceReady(void*,ITfContext*,DWORD) noexcept;
  LRESULT OnVoice(UINT,WPARAM,LPARAM);
  std::wstring raw_input_;
  wchar_t punctuation_=0;
  // ---- input-intelligence local composition: dictionary schemes (wubi86 /
  //      cangjie / quick) and the "=" numeric/unit calculator ----
  enum LocalKind { kLocalNone=0,kLocalDict=1,kLocalCalc=2 };
  int local_kind_=kLocalNone;
  std::string local_code_;
  std::vector<std::wstring> local_all_;
  size_t local_page_=0;
  int local_highlight_=0;
  std::wstring intel_prev_;
  wchar_t learned_next_=0;
  unsigned long long intel_prev_until_=0;
  bool LocalAcceptsKey(WPARAM,bool) const;
  void LocalRecompute();
  void LocalApplyPage();
  void LocalPresent(ITfContext*);
  void LocalKeyDown(ITfContext*,WPARAM,BOOL*);
  void CancelLocal(ITfContext*);
  HRESULT CommitLocal(ITfContext*,std::wstring);
#if defined(SUPERASSIST_ENABLE_CONFIRMED_HABITS) || defined(SUPERASSIST_HABIT_TEST_ONLY)
  // ---- optional cloud candidates (cloud_client.h / cloud_endpoint.h) ----
  // Worker threads only hold a shared_ptr<cloud::State>; the window and the
  // Reply slot live in that state and are cleared when the endpoint stops.
  cloud::Endpoint cloud_endpoint_;
  std::shared_ptr<cloud::State> cloud_state_;
  std::atomic<uint64_t> cloud_generation_{0};
  std::vector<std::wstring> cloud_candidates_;
  std::string cloud_code_;
  unsigned cloud_max_=0;
  std::string cloud_request_code_;
  std::string cloud_request_context_;
  ULONGLONG cloud_due_=0;
  bool cloud_automatic_=false;
  bool cloud_request_active_=false;
  uint64_t cloud_accepted_seq_=0;
  std::wstring cloud_context_;
  static LRESULT CloudCommand(void*,UINT,WPARAM,LPARAM) noexcept;
  LRESULT OnCloudCommand(UINT,WPARAM,LPARAM);
  bool EnsureCloudEndpoint();
  void CloudInvalidate();
  void CloudShutdown();
  bool CloudStripDisplayed();
  void CloudAppendCandidates();
  void CloudSyncReply(bool selection,bool has_view,bool commit_empty,bool status_ok);
  void CloudRequest(const cloud::Config&,const std::string&,const std::string&,bool debounce);
  bool CloudHotkey(WPARAM key,bool trigger);
#endif
#endif
  ITfComposition* composition_=nullptr;
  ITfContext* composition_context_=nullptr;
  std::wstring inline_preedit_;
  std::vector<std::wstring> candidates_;
  // Displayed slot -> Core slot for the current nonce. Empty means identity.
  std::vector<size_t> display_order_;
  std::string selection_code_;
  bool private_lead_=false;
  bool remote_promoted_=false;
  bool highlight_moved_=false;
  bool has_more_=false;
  unsigned int core_page_=0;
  int highlighted_=-1;
  void RefreshFocus();
  HRESULT ActivateInternal(ITfThreadMgr*,TfClientId,bool);
  void RefreshFocusForDocument(ITfDocumentMgr*,bool confirm_same=true);
  void StartPrivateCore();
  void RecoverPrivateCoreIfDue();
  void QuarantineEngine();
  void HandleCoreFailure();
  void LoseFocus();
  void InvalidatePreedit();
  void RejectSensitiveEdit(ITfContext*,unsigned long long,TfEditCookie cookie=TF_INVALID_COOKIE);
  void CancelActiveInput();
  HRESULT EndLocalComposition(TfEditCookie cookie);
  void RefreshCandidateUi();
  void UpdateCandidateWindow();
  HRESULT SelectFromPage(ITfContext*, unsigned int page_index, bool explicit_pick, bool keyboard=false);
  HRESULT ApplyCoreReply(ITfContext*, const std::vector<uint8_t>&, bool selection, BOOL* eaten,
                         unsigned int explicit_index=UINT32_MAX);
  HRESULT QueueEdit(ITfContext*, const std::wstring&, const std::string& code, const std::string& chosen,
                    unsigned int token=UINT32_MAX,const correction::Proof& proof={},const std::string& repairCode={},
                    const std::string& phraseCode={},bool fromPrediction=false);
  void RequestCandidateAnchor();
  void InstallCandidateClick();
  void EndCandidateUi();
  ITfUIElementMgr* ui_manager_=nullptr;
  CandidateUi* candidate_ui_=nullptr;
  DWORD ui_id_=0;
  bool ui_active_=false;
  bool self_draw_allowed_=false;
  CandidateWindow* candidate_window_=nullptr; // owned by the isolated/production host
  std::unique_ptr<CandidateWindow> owned_candidate_window_;
  RECT candidate_caret_{},candidate_work_area_{};UINT candidate_dpi_=96;
  bool has_anchor_=false;
  bool predicting_=false;
  void HidePrediction();
  HRESULT CommitPrediction(ITfContext*, unsigned int page_index);
};
} // namespace superassist::recovery
#endif
