#pragma once

#include "rime_session.h"

namespace superassist::recovery {
// Implementations must call these methods from an ITfEditSession::DoEditSession
// write transaction. Keeping TSF document mutation behind this interface lets
// the Core/session logic build and test without COM activation or registration.
class TsfEditSink {
 public:
  virtual ~TsfEditSink() = default;
  virtual bool ApplyComposition(const SessionSnapshot& snapshot) = 0;
  virtual bool ReplaceCompositionWithCommit(const std::string& text) = 0;
  virtual bool EndComposition() = 0;
  virtual bool UpdateCandidateUi(const SessionSnapshot& snapshot) = 0;
};

class TsfEditBoundary {
 public:
  explicit TsfEditBoundary(TsfEditSink* sink) : sink_(sink) {}
  bool Present(const SessionSnapshot& snapshot);
  bool Commit(const std::string& text);
  bool Cancel();
 private:
  TsfEditSink* sink_;
};
}  // namespace superassist::recovery
