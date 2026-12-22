#pragma once
#include "desktop_options.h"
#include "correction_window.h"
#include "phrase_remote.h"
#include "typo_decoder.h"
#include "intel_input.h"
#include "utf8_strict.h"
namespace superassist::recovery {
// Preserve the original five-slot scoring budget. A wider native page must
// not consume slots reserved for spelling recovery and learned phrases.
struct NativeTail {
  std::vector<std::string> extra;
  NativeTail(std::vector<std::string>& raw,bool first){
    if(first && raw.size()>5){
      extra.assign(raw.begin()+5,raw.end());
      raw.resize(5);
    }
  }
  void Append(std::vector<std::wstring>& display,std::vector<size_t>& slots)const{
    if(extra.empty() || display.size()!=slots.size())return;
    auto at=std::find(slots.begin(),slots.end(),intel::kSynEnglish)-slots.begin();
    for(size_t i=0;i<extra.size();++i){
      auto text=StrictUtf8ToWide(extra[i]);
      if(text.empty() || std::find(display.begin(),display.end(),text)!=display.end())continue;
      display.insert(display.begin()+at,std::move(text));
      slots.insert(slots.begin()+at,5+i);
      ++at;
    }
  }
};
inline void RankPage(const std::string& input,std::vector<std::string>& raw,
              bool firstPage,unsigned previous,bool nativePage,bool privateLead,
              std::vector<size_t>& slots,bool& remotePromoted,bool& recall,const std::wstring& preedit){
  remotePromoted=false;
  recall=false;
  slots.resize(raw.size());
  std::iota(slots.begin(),slots.end(),size_t{0});
  const bool smartActive=firstPage && ReadDesktopOptions().smart;
  const bool smartEnabled=smartActive && input.size()>1;
  std::string remote;
  if(smartEnabled && nativePage && !privateLead && phrase_detail::Shard(input)){
    auto word=phrase_remote::Find(input);
    if(!word.empty() && std::find(raw.begin(),raw.end(),word)!=raw.end())remote=word;
  }
  if(smartEnabled){
    smart::Choice choice;
    if(!privateLead && input.size()>=smart::Model::MixedMin && !raw.empty() && !smart::CorrectionSearch::Sensitive(input,raw.front())){
      // Only replace the unconstrained search for an actual initial.
      for(size_t i=0;i<preedit.size();++i){
        if((!i || preedit[i-1]==' ') && (i+1==preedit.size() || preedit[i+1]==' ') &&
           std::wstring_view(L"bpmfdtnlgkhjqxzcsryw").find(preedit[i])!=std::wstring_view::npos){
#ifdef SUPERASSIST_ENGINE_RANK_V3
          if(smart::Builtin().Lookup(raw.front())!=smart::None &&
             raw.front().size()==3*(1+std::count(preedit.begin(),preedit.end(),L' ')))break;
#endif
          choice.text=smart::Builtin().Segmented(input,previous,intel::Narrow(preedit));
          choice.promote=!choice.text.empty() && !smart::CorrectionSearch::Sensitive(input,choice.text);
          if(!choice.promote)choice.text.clear();
          break;
        }
      }
    }
    if(choice.text.empty())choice=smart::Builtin().Decode(input,previous,raw.empty()?std::string_view{}:raw.front());
    if(!privateLead && input.size()>=7 && !raw.empty()){
      const auto& lead=choice.promote && !choice.text.empty()?choice.text:raw.front();
      if(!smart::CorrectionSearch::Sensitive(input,lead)){
        auto better=smart::Builtin().Contextual(input,intel::Narrow(preedit),lead);
        if(!better.empty() && !smart::CorrectionSearch::Sensitive(input,better)){
          choice.retained=lead;choice.text=std::move(better);choice.promote=true;
        }
      }
    }
    smart::Apply(raw,slots,choice);
  }
  if(privateLead)return;
  std::string preferred,spelling;
  bool localAbsent=false;
  const bool useSpelling=smartEnabled && nativePage && remote.empty() && raw.size()>=2 &&
      !smart::LatinCode(input) && smart::Builtin().Ready() &&
      std::none_of(raw.front().begin(),raw.front().end(),[](unsigned char c){return c<128;});
  auto order=input.size()==1?ConfirmedHabits{}.Order(input,raw,smartActive && nativePage?&preferred:nullptr)
                             :PhraseHabits{}.Order(input,raw,smartEnabled?&preferred:nullptr,&localAbsent,
                                                  useSpelling?&spelling:nullptr);
  if(order.size()==raw.size()){
    std::vector<bool> used(raw.size());
    std::vector<std::string> ranked;
    std::vector<size_t> indices;
    for(auto index:order){
      if(index>=raw.size() || used[index])return;
      used[index]=true;
      ranked.push_back(raw[index]);
      indices.push_back(slots[index]);
    }
    raw.swap(ranked);slots.swap(indices);
  }
  // Confirmed, allowlisted choices made on a later native page can be
  // recalled directly. All native choices remain accessible.
  if(!preferred.empty())smart::Suggest(raw,slots,preferred,true);
  else if(localAbsent && !remote.empty() && phrase_remote::Find(input)==remote){
    // A rank-1 local correction already suppresses this path. A peer can
    // only promote an original first-page candidate and cannot add a word.
    // A prior remote pick can also have moved it to the front in Rime's
    // in-process cache. Keep the no-echo guard in that case as well.
    smart::Suggest(raw,slots,remote,true);
    remotePromoted=raw.front()==remote;
  }else if(!spelling.empty() && !learning::PrivateLead(spelling) &&
           (raw.size()<8 || std::find(raw.begin(),raw.end(),spelling)!=raw.end())){
    smart::Place(raw,slots,spelling,2);
  }
  recall=smartEnabled && nativePage && preferred.empty() && !phrase_detail::Shard(input) &&
         smart::Builtin().Ready();
}

inline void SupplementPage(const std::string& selection_code_,const std::wstring& preedit_,
        std::vector<std::wstring>& display,std::vector<size_t>& slots,const std::vector<std::string>& raw,
        unsigned previous_token_,bool promoted,bool recall,wchar_t learned_next_,
        bool allowRepair,correction::Window* window){
  if(!selection_code_.empty() && !display.empty() &&
     slots.size()==display.size() && ReadDesktopOptions().smart && !promoted){
    if(learned_next_ &&
       selection_code_.size()<=6 && display.front().size()==1 && intel::Store::Get().features().learning){
      auto it=std::find(display.begin(),display.end(),std::wstring(1,learned_next_));
      if(it!=display.end() && it!=display.begin()){
        std::rotate(slots.begin(),slots.begin()+(it-display.begin()),slots.begin()+(it-display.begin())+1);
        std::rotate(display.begin(),it,it+1);
      }
    }
  }
  if(recall && window)window->Apply(selection_code_,display,slots);
  // Append one opt-in alternative to the ranked page. Never alter
  // an existing choice, the leading two slots, or the native mapping.
  if(recall && !promoted && allowRepair &&
     display.size()>=2 && display.size()<8 && slots.size()==display.size() &&
     (slots.size()<3 || slots[2]!=smart::Synthetic)){
    try{
      const auto fix=smart::CorrectionSearch::Search(smart::Builtin(),selection_code_,raw.front());
      if(fix.visible && (display.size()<3 || display[2].size()<fix.first.syllables)){
        auto text=StrictUtf8ToWide(fix.first.text);
        if(!text.empty() && std::find(display.begin(),display.end(),text)==display.end()){
          display.reserve(display.size()+1);slots.reserve(slots.size()+1);
          size_t at=2;
#ifdef SUPERASSIST_ENGINE_RANK_V3
          // Use the already scored repair. Protect mixed initials, exact
          // vocabulary, custom and personal choices (applied below).
          const auto& a=fix.first;
          if(window==nullptr && a.syllables>=3 && a.linked+1>=a.syllables &&
             a.gap>=.6f && a.score-fix.second.score>=2.f &&
             !smart::LatinCode(selection_code_) && smart::Builtin().Lookup(raw.front())==smart::None &&
             (a.swapped || text.size()<display.front().size()) &&
             !smart::CorrectionSearch::ParseFull(selection_code_))at=0;
#endif
          display.insert(display.begin()+at,std::move(text));
          slots.insert(slots.begin()+at,smart::RepairSlot);
        }
      }
    }catch(...){ /* Keep the existing smart and personal rankings. */ }
  }
  // Supplemental, data-driven candidates: phrases, user dictionary,
  // fuzzy spelling, LM phrase completion, English, pins, dates.
  if(slots.size()==display.size() && !display.empty()){
    try{
      intel::Decorate(selection_code_,std::string(),previous_token_,ReadDesktopOptions().smart,true,display,slots,preedit_);
    }catch(...){}
  }

}
}
