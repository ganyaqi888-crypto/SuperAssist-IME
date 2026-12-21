#pragma once

#include "rime_api.h"
#include <string>
#include <cstdint>
#include <vector>

namespace superassist::recovery {
// librime consumes X11/Rime keysyms, not Windows virtual-key codes.
constexpr int kRimeKeyBackspace = 0xff08;
constexpr int kRimeKeyDelete = 0xffff;
constexpr int kRimeKeyLeft = 0xff51;
struct Candidate { std::string text; std::string comment; };
struct SessionSnapshot {
  std::string input;
  std::string preedit;
  int cursor = 0;
  size_t input_cursor = 0;
  int selection_start = 0;
  int selection_end = 0;
  int page = 0;
  int page_size = 0;
  int highlighted = -1;
  bool has_more = false;
  std::vector<Candidate> candidates;
 private:
  friend class RimeSession;
  uint64_t owner_ = 0;
  size_t revision_ = 0;
};
enum class CandidateSelectionResult { Rejected, Selected, SelectedWithoutCommit };
enum class CommitResult { Rejected, Committed, CommittedWithoutText };

// Thin ownership and snapshot adapter over librime's public C API. API and engine
// lifetime remain owned by the caller; a live session is destroyed by this object.
class RimeSession {
 public:
  explicit RimeSession(RimeApi* api);
  ~RimeSession();
  RimeSession(const RimeSession&) = delete;
  RimeSession& operator=(const RimeSession&) = delete;
  RimeSession(RimeSession&& other) noexcept;
  RimeSession& operator=(RimeSession&& other) noexcept;

  bool valid() const { return api_ && id_ != 0; }
  bool SelectSchema(const char* schema_id);
  bool ProcessKey(int keycode, int mask, SessionSnapshot* snapshot);
  bool ProcessBackspace(int mask, SessionSnapshot* snapshot);
  bool ProcessDelete(int mask, SessionSnapshot* snapshot);
  bool ProcessLeft(int mask, SessionSnapshot* snapshot);
  bool SetCaretPosition(size_t input_position, SessionSnapshot* snapshot);
  bool ChangePage(bool backward, SessionSnapshot* snapshot);
  CommitResult CommitComposition(std::string* committed_text);
  bool CancelComposition();
  // index is local to the visible page. Only the latest snapshot from this session is accepted.
  CandidateSelectionResult SelectCandidate(const SessionSnapshot& snapshot, size_t page_index,
                                           std::string* committed_text);
  bool TakeCommit(std::string* committed_text);
  bool ReadSnapshot(SessionSnapshot* snapshot) { return RefreshSnapshot(true, snapshot); }

 private:
  bool RefreshSnapshot(bool handled, SessionSnapshot* snapshot);
  void Reset();
  RimeApi* api_ = nullptr;
  RimeSessionId id_ = 0;
  size_t revision_ = 0;
  uint64_t owner_ = 0;
  bool private_lead_ = false;
};
}  // namespace superassist::recovery
