#pragma once
#include <windows.h>
#include <msctf.h>
#include <memory>

namespace superassist::recovery {
// Only TSF endpoints. Never copy selected document text into the IME, even
// for cancellation. A live range can move as its store is edited, so also
// invalidate replacements on external edits when the store offers a sink.
struct SelectionTarget {
  std::shared_ptr<ITfRange> range;
  bool selected=false;

  bool Capture(TfEditCookie cookie,const TF_SELECTION& s) noexcept {
    BOOL empty=FALSE;
    if(!s.range || s.style.fInterimChar || s.range->IsEmpty(cookie,&empty)!=S_OK)return false;
    ITfRange* copy=nullptr;
    if(s.range->Clone(&copy)!=S_OK || !copy){
      if(copy)copy->Release();
      return false;
    }
    try{range.reset(copy,[](ITfRange* r){r->Release();});}
    catch(...){return false;}
    selected=!empty;
    return true;
  }

  bool Matches(TfEditCookie cookie,const TF_SELECTION& s) const {
    BOOL empty=FALSE,start=FALSE,end=FALSE;
    if(!s.range || s.style.fInterimChar || s.range->IsEmpty(cookie,&empty)!=S_OK)return false;
    // A successor queued behind another commit has no reliable endpoints
    // yet. It may insert at a caret, never overwrite a new selection.
    if(!range)return empty!=FALSE;
    return selected==(!empty) &&
           range->IsEqualStart(cookie,s.range,TF_ANCHOR_START,&start)==S_OK && start &&
           range->IsEqualEnd(cookie,s.range,TF_ANCHOR_END,&end)==S_OK && end;
  }
  bool MatchesCurrent(ITfContext* context,TfEditCookie cookie) const {
    TF_SELECTION s{};ULONG n=0;
    const auto hr=context->GetSelection(cookie,TF_DEFAULT_SELECTION,1,&s,&n);
    const bool ok=hr==S_OK && n==1 && Matches(cookie,s);
    if(s.range)s.range->Release();
    return ok;
  }
};
} // namespace superassist::recovery
