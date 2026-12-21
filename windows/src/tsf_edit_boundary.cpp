#include "tsf_edit_boundary.h"

namespace superassist::recovery {
bool TsfEditBoundary::Present(const SessionSnapshot& snapshot) {
  return sink_ && sink_->ApplyComposition(snapshot) && sink_->UpdateCandidateUi(snapshot);
}
bool TsfEditBoundary::Commit(const std::string& text) {
  return sink_ && sink_->ReplaceCompositionWithCommit(text) && sink_->EndComposition();
}
bool TsfEditBoundary::Cancel() { return sink_ && sink_->EndComposition(); }
}  // namespace superassist::recovery
