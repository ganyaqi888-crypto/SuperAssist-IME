#include "rime_session.h"
#ifdef SUPERASSIST_DESKTOP
#include "safe_learning.h"
#undef Bool
#include "intel_store.h"
#endif
#include <atomic>
#include <utility>

namespace superassist::recovery {
namespace {
std::string Copy(const char* value) { return value ? std::string(value) : std::string(); }
const char* CurrentInput(RimeApi* api, RimeSessionId id) {
  return RIME_API_AVAILABLE(api, get_input) ? api->get_input(id) : nullptr;
}
struct ContextGuard {
  RimeApi* api; RimeContext* context;
  ~ContextGuard() { api->free_context(context); }
};
struct CommitGuard {
  RimeApi* api; RimeCommit* commit;
  ~CommitGuard() { api->free_commit(commit); }
};
uint64_t NewOwnerToken() {
  static std::atomic<uint64_t> next{1};
  return next.fetch_add(1, std::memory_order_relaxed);
}
}

RimeSession::RimeSession(RimeApi* api) : api_(api), owner_(NewOwnerToken()) {
  if (api_ && RIME_API_AVAILABLE(api_, create_session) && RIME_API_AVAILABLE(api_, destroy_session) &&
      RIME_API_AVAILABLE(api_, process_key) && RIME_API_AVAILABLE(api_, get_context) &&
      RIME_API_AVAILABLE(api_, free_context) && RIME_API_AVAILABLE(api_, select_candidate_on_current_page) &&
      RIME_API_AVAILABLE(api_, get_commit) && RIME_API_AVAILABLE(api_, free_commit))
    id_ = api_->create_session();
  if (!id_) api_ = nullptr;
}
RimeSession::~RimeSession() { Reset(); }
RimeSession::RimeSession(RimeSession&& other) noexcept : api_(other.api_), id_(other.id_), revision_(other.revision_), owner_(other.owner_) {
  private_lead_ = other.private_lead_;
  other.api_ = nullptr; other.id_ = 0; other.revision_ = 0; other.owner_ = 0;
}
RimeSession& RimeSession::operator=(RimeSession&& other) noexcept {
  if (this != &other) {
    Reset(); api_ = other.api_; id_ = other.id_; revision_ = other.revision_; owner_ = other.owner_;
    private_lead_ = other.private_lead_;
    other.api_ = nullptr; other.id_ = 0; other.revision_ = 0; other.owner_ = 0;
  }
  return *this;
}
void RimeSession::Reset() {
  if (valid() && api_->destroy_session) api_->destroy_session(id_);
  id_ = 0; api_ = nullptr; revision_ = 0; owner_ = 0;
}
bool RimeSession::SelectSchema(const char* schema_id) {
  if (!valid() || !schema_id || !RIME_API_AVAILABLE(api_, select_schema) ||
      api_->select_schema(id_, schema_id) == False) return false;
  ++revision_;
  return true;
}

bool RimeSession::ProcessKey(int keycode, int mask, SessionSnapshot* snapshot) {
  if (!valid() || !snapshot) return false;
  ++revision_;
  *snapshot = SessionSnapshot{};
  const bool handled = api_->process_key(id_, keycode, mask) != False;
  return RefreshSnapshot(handled, snapshot);
}
bool RimeSession::RefreshSnapshot(bool handled, SessionSnapshot* snapshot) {
  if (!valid() || !snapshot || !RIME_API_AVAILABLE(api_, get_context) ||
      !RIME_API_AVAILABLE(api_, free_context)) return false;
  RimeContext context{};
  RIME_STRUCT_INIT(RimeContext, context);
  if (!api_->get_context(id_, &context)) return handled;
  ContextGuard guard{api_, &context};
  SessionSnapshot result;
  result.input = Copy(CurrentInput(api_, id_));
  result.input_cursor = RIME_API_AVAILABLE(api_, get_caret_pos) ? api_->get_caret_pos(id_) : 0;
  result.preedit = Copy(context.composition.preedit);
  result.cursor = context.composition.cursor_pos;
  result.selection_start = context.composition.sel_start;
  result.selection_end = context.composition.sel_end;
  result.page = context.menu.page_no;
  result.page_size = context.menu.page_size;
  result.highlighted = context.menu.highlighted_candidate_index;
  result.has_more = context.menu.is_last_page == False;
  for (int i = 0; i < context.menu.num_candidates && context.menu.candidates; ++i)
    result.candidates.push_back({Copy(context.menu.candidates[i].text), Copy(context.menu.candidates[i].comment)});
  if (result.candidates.empty()) {
    result.highlighted = -1;
    result.has_more = false;
  }
  result.owner_ = owner_;
  result.revision_ = revision_;
  *snapshot = std::move(result);
  return handled;
}
bool RimeSession::ProcessBackspace(int mask, SessionSnapshot* snapshot) {
  return ProcessKey(kRimeKeyBackspace, mask, snapshot);
}
bool RimeSession::ProcessDelete(int mask, SessionSnapshot* snapshot) {
  return ProcessKey(kRimeKeyDelete, mask, snapshot);
}
bool RimeSession::ProcessLeft(int mask, SessionSnapshot* snapshot) {
  return ProcessKey(kRimeKeyLeft, mask, snapshot);
}
bool RimeSession::SetCaretPosition(size_t input_position, SessionSnapshot* snapshot) {
  if (!valid() || !snapshot || !RIME_API_AVAILABLE(api_, set_caret_pos) ||
      !RIME_API_AVAILABLE(api_, get_caret_pos) || input_position > Copy(CurrentInput(api_, id_)).size())
    return false;
  api_->set_caret_pos(id_, input_position);
  ++revision_;
  *snapshot = SessionSnapshot{};
  if (!RefreshSnapshot(true, snapshot)) return false;
  return snapshot->input_cursor == input_position;
}
bool RimeSession::ChangePage(bool backward, SessionSnapshot* snapshot) {
  if (!valid() || !snapshot || !RIME_API_AVAILABLE(api_, change_page)) return false;
  ++revision_;
  *snapshot = SessionSnapshot{};
  const bool changed = api_->change_page(id_, backward ? True : False) != False;
  if (!changed) return false;
  return RefreshSnapshot(true, snapshot);
}
CommitResult RimeSession::CommitComposition(std::string* committed_text) {
  if (committed_text) committed_text->clear();
  if (!valid() || !RIME_API_AVAILABLE(api_, commit_composition)) return CommitResult::Rejected;
  ++revision_;
  if (api_->commit_composition(id_) == False) return CommitResult::Rejected;
  if (!committed_text) return CommitResult::Committed;
  return TakeCommit(committed_text) ? CommitResult::Committed : CommitResult::CommittedWithoutText;
}
bool RimeSession::CancelComposition() {
  if (!valid() || !RIME_API_AVAILABLE(api_, clear_composition)) return false;
  ++revision_;
  api_->clear_composition(id_);
  return true;
}

bool RimeSession::TakeCommit(std::string* committed_text) {
  if (committed_text) committed_text->clear();
  if (!valid() || !committed_text || !RIME_API_AVAILABLE(api_, get_commit) ||
      !RIME_API_AVAILABLE(api_, free_commit)) return false;
  RimeCommit commit{};
  RIME_STRUCT_INIT(RimeCommit, commit);
  if (!api_->get_commit(id_, &commit)) return false;
  CommitGuard guard{api_, &commit};
  *committed_text = Copy(commit.text);
  return true;
}
CandidateSelectionResult RimeSession::SelectCandidate(const SessionSnapshot& snapshot, size_t page_index,
                                                      std::string* committed_text) {
  if (committed_text) committed_text->clear();
  if (!valid() || snapshot.owner_ != owner_ || snapshot.revision_ != revision_ ||
      page_index >= snapshot.candidates.size()) return CandidateSelectionResult::Rejected;
  RimeContext context{};
  RIME_STRUCT_INIT(RimeContext, context);
  if (!api_->get_context(id_, &context)) return CandidateSelectionResult::Rejected;
  ContextGuard guard{api_, &context};
  if (Copy(CurrentInput(api_, id_)) != snapshot.input ||
      Copy(context.composition.preedit) != snapshot.preedit ||
      context.composition.cursor_pos != snapshot.cursor ||
      (RIME_API_AVAILABLE(api_, get_caret_pos) && api_->get_caret_pos(id_) != snapshot.input_cursor))
    return CandidateSelectionResult::Rejected;
  if (context.menu.page_no != snapshot.page || context.menu.num_candidates < 0 ||
      static_cast<size_t>(context.menu.num_candidates) != snapshot.candidates.size() || !context.menu.candidates)
    return CandidateSelectionResult::Rejected;
  for (int i = 0; i < context.menu.num_candidates; ++i) {
    if (Copy(context.menu.candidates[i].text) != snapshot.candidates[static_cast<size_t>(i)].text ||
        Copy(context.menu.candidates[i].comment) != snapshot.candidates[static_cast<size_t>(i)].comment)
      return CandidateSelectionResult::Rejected;
  }
#ifdef SUPERASSIST_DESKTOP
  // This pinned librime accepts arbitrary option names; reading back an
  // "incognito" option does NOT imply that its translators suppress learning.
  // Preview before selection. A partial segment is not committed yet. When
  // the final result isn't trusted, deliver it without Rime's learning event.
  if (!RIME_API_AVAILABLE(api_, highlight_candidate_on_current_page) ||
      !RIME_API_AVAILABLE(api_, get_candidate_preview) ||
      !RIME_API_AVAILABLE(api_, free_candidate_preview) ||
      !RIME_API_AVAILABLE(api_, clear_composition)) return CandidateSelectionResult::Rejected;
  if (snapshot.highlighted != static_cast<int>(page_index) &&
      !api_->highlight_candidate_on_current_page(id_, page_index))
    return CandidateSelectionResult::Rejected;
  RimeCandidatePreview preview{};
  RIME_STRUCT_INIT(RimeCandidatePreview, preview);
  if (!api_->get_candidate_preview(id_, &preview)) return CandidateSelectionResult::Rejected;
  {
    struct Guard {
      RimeApi* api;
      RimeCandidatePreview* value;
      ~Guard() { api->free_candidate_preview(value); }
    } cleanup{api_, &preview};
    const std::string chosen=Copy(preview.selected_text);
    if (chosen != snapshot.candidates[page_index].text || chosen.empty())
      return CandidateSelectionResult::Rejected;
    if (!preview.text_after_selection || !*preview.text_after_selection) {
      const std::string full=Copy(preview.text_before_selection)+chosen;
      const bool learn=!private_lead_ && learning::SafeSelection(snapshot.input, full) && intel::Store::Get().features().learning;
      private_lead_=learning::PrivateLead(full);
      if (!learn) {
        api_->clear_composition(id_);
        ++revision_;
        if (committed_text) *committed_text=full;
        return CandidateSelectionResult::Selected;
      }
    }
  }
#endif
  if (!api_->select_candidate_on_current_page(id_, page_index)) return CandidateSelectionResult::Rejected;
  ++revision_;  // Selection consumes the snapshot even when commit retrieval fails.
  if (!committed_text) return CandidateSelectionResult::Selected;
  return TakeCommit(committed_text) ? CandidateSelectionResult::Selected
                                    : CandidateSelectionResult::SelectedWithoutCommit;
}
}  // namespace superassist::recovery
