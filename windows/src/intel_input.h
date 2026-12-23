#pragma once
// Candidate-decoration layer for the SuperAssist input-intelligence upgrade.
// Included by tsf_native_processor.cpp only (and by the standalone unit tests).
#include "intel_store.h"
#include "smart_pinyin.h"
#include <limits>

namespace superassist::recovery::intel {

// Synthetic slot ids owned by this layer (all distinct from smart::Synthetic
// and smart::RepairSlot = Synthetic-1, and all >= kSynPin so the processor's
// synthetic-commit branch recognises them).
inline constexpr size_t kSynFuzzy   = smart::Synthetic - 2;
inline constexpr size_t kSynLong    = smart::Synthetic - 3;
inline constexpr size_t kSynEnglish = smart::Synthetic - 4;
inline constexpr size_t kSynDateTime= smart::Synthetic - 5;
inline constexpr size_t kSynPhrase  = smart::Synthetic - 6;
inline constexpr size_t kSynUser    = smart::Synthetic - 7;
inline constexpr size_t kSynPin     = smart::Synthetic - 8;
inline constexpr size_t kSynFloor   = kSynPin;
inline constexpr size_t kSynDouble  = smart::Synthetic - 9;
inline constexpr size_t kSynDict    = smart::Synthetic - 10;
inline constexpr size_t kSynCalc    = smart::Synthetic - 11;
// Optional cloud candidates. They are deliberately inside the local synthetic
// range so selection follows the same synthetic-commit branch as the offline
// candidates; the matching is by slot, never by candidate text.
inline constexpr size_t kSynConfirmed = smart::Synthetic - 13;
inline constexpr size_t kSynCloud   = smart::Synthetic - 12;
inline constexpr size_t kSynLocalFloor = smart::Synthetic - 16;
inline bool IsIntelSlot(size_t slot){ return slot>=kSynLocalFloor && slot<smart::Synthetic-1; }
inline constexpr size_t kMaxCandidates = 40;

inline bool IsCjkWord(const std::wstring& w){
  if(w.size()<2||w.size()>32)return false;
  for(wchar_t c:w){ if(c<0x3400||c>0x9FFF)return false; }
  return true;
}
inline bool IsCjkChar(wchar_t c){ return c>=0x3400&&c<=0x9FFF; }

inline bool IsFillerStart(wchar_t c){
  static constexpr wchar_t fillers[]=L"哈啊呀吧呢哦嗯嘛啦哇呵嘿唉哎哟喽咯吗";
  for(const wchar_t* p=fillers;*p;++p) if(*p==c) return true;
  return false;
}

// A completion tail must be plausible Han text, not an interjection loop.
inline bool AcceptableCompletion(const std::string& base,const std::string& add){
  const auto b=Widen(base);
  const auto a=Widen(add);
  if(a.empty()||a.size()>12||b.empty()) return false;
  for(wchar_t c:a) if(!IsCjkChar(c)) return false;
  if(!IsCjkChar(b.back())||b.back()==a.front()) return false;
  if(IsFillerStart(a.front())) return false;
  if(a.size()>=2&&a[0]==a[1]) return false;
  bool same=true;
  for(wchar_t c:a) if(c!=a[0]){ same=false; break; }
  return !same;
}

// Personal prediction text: short Han words/phrases only, never filler loops.
inline bool AcceptablePrediction(const std::string& text,size_t minChars,size_t maxChars){
  const auto w=Widen(text);
  if(w.size()<minChars||w.size()>maxChars) return false;
  for(wchar_t c:w) if(!IsCjkChar(c)) return false;
  if(IsFillerStart(w.front())) return false;
  if(w.size()>=2&&w[0]==w[1]) return false;
  return true;
}

// Main decoration pass. `d`/`slots` must have equal sizes. `rawDouble` is the
// untranslated double-pinyin key string (empty for full pinyin).
inline void ApplyCorrection(const std::string&,std::vector<std::wstring>&,std::vector<size_t>&,bool);
#ifdef SUPERASSIST_ENGINE_RANK_V3
#include "adaptive_local.inc"
#endif
inline void Decorate(const std::string& code,const std::string& rawDouble,unsigned prevToken,bool smartOn,bool pinyinFamily,
                     std::vector<std::wstring>& d,std::vector<size_t>& slots,const std::wstring& parts={}){
  if(d.size()!=slots.size())return;
  auto& st=Store::Get();
  const Features f=st.features();
  const AppSettings set=st.settings();

  auto find=[&](const std::wstring& t)->int{
    for(size_t i=0;i<d.size();++i) if(d[i]==t)return static_cast<int>(i);
    return -1;
  };
  auto insertAt=[&](size_t pos,const std::wstring& t,size_t slot){
    if(t.empty()||d.size()>=kMaxCandidates||find(t)>=0)return false;
    if(pos>d.size())pos=d.size();
    d.insert(d.begin()+static_cast<long long>(pos),t);
    slots.insert(slots.begin()+static_cast<long long>(pos),slot);
    return true;
  };

  // ---- 1. date / time candidates ("rq"/"riqi"/"sj"/"shijian") ----
  std::vector<std::pair<std::wstring,size_t>> front;
  auto pushFront=[&](const std::wstring& t,size_t slot){
    if(t.empty())return;
    for(const auto& p:front) if(p.first==t)return;
    if(find(t)>=0)return;
    front.emplace_back(t,slot);
  };
  if(pinyinFamily&&f.numeric&&set.datetime_candidates&&!code.empty()){
    auto hit=[&](const char* a,const char* b){ return code==a||code==b||(!rawDouble.empty()&&(rawDouble==a||rawDouble==b)); };
    if(hit("rq","riqi")){ for(const auto& t:DateCandidates()){if(code=="riqi")insertAt(d.size(),t,kSynDateTime);else pushFront(t,kSynDateTime);} }
    else if(hit("sj","shijian")){ for(const auto& t:TimeCandidates()){if(code=="shijian")insertAt(d.size(),t,kSynDateTime);else pushFront(t,kSynDateTime);} }
  }
  // ---- 2. custom phrases (exact code) ----
  if(!code.empty()){
    const auto phrases=st.phrases();
    size_t added=0;
    for(const auto& r:*phrases){
      if(r.code!=code)continue;
      const auto w=Widen(r.text);
      if(w.empty())continue;
      bool dup=false; for(const auto& p:front) if(p.first==w){dup=true;break;}
      if(!dup)front.emplace_back(w,kSynPhrase);
      if(++added>=12)break;
    }
  }
  for(auto it=front.rbegin();it!=front.rend();++it) insertAt(0,it->first,it->second);

  // ---- 3. user dictionary (exact code, weight-desc, max 5, after native #1) ----
  if(!code.empty()){
    const auto rows=st.userDict();
    auto it=std::lower_bound(rows->begin(),rows->end(),code,[](const UserRow& row,const std::string& c){return row.code<c;});
    {
      size_t pos=1;
      for(;it!=rows->end()&&it->code==code&&pos<=5;++it){
        const auto w=Widen(it->text);
        if(w.empty()||find(w)>=0)continue;
        const size_t at=std::min(pos,d.size());
        if(insertAt(at,w,kSynUser))++pos;
      }
    }
  }

  // ---- 4. spelling-fuzzy candidates (from user-selected groups) ----
  if(!code.empty()){
    const auto groups=st.spellingGroups();
    if(!groups.empty()){
      const auto variants=SpellingVariants(code,groups);
      std::vector<std::wstring> fuzzy;
      const bool ready=smart::Builtin().Ready();
      auto cjkAny=[&](const std::wstring& t)->bool{
        if(t.empty()||t.size()>16)return false;
        for(wchar_t c:t) if(!IsCjkChar(c))return false;
        return true;
      };
      for(size_t i=1;i<variants.size()&&fuzzy.size()<4&&ready;++i){
        std::vector<std::string> got;
        const auto ch=smart::Builtin().Decode(variants[i],smart::None,{});
        if(!ch.text.empty()) got.push_back(ch.text);
        else if(variants[i].size()>=2&&variants[i].size()<=7){
          for(const auto& sw:smart::Builtin().SyllableWords(variants[i],2)) got.push_back(sw);
        }
        for(const auto& raw:got){
          auto w=Widen(raw);
          if(!cjkAny(w))continue;
          if(!d.empty()&&w==d[0])continue;
          if(find(w)>=0)continue;
          if(std::find(fuzzy.begin(),fuzzy.end(),w)!=fuzzy.end())continue;
          if(smart::CorrectionSearch::Sensitive(code,raw))continue;
          fuzzy.push_back(w);
          if(fuzzy.size()>=4)break;
        }
      }
      // Keep short-code native choices intact. For a complete word,
      // make the best dictionary-backed reading easy to reach.
      auto known=[](const std::wstring& w){return w.size()>=2 && smart::Builtin().Lookup(Narrow(w))!=smart::None;};
      std::stable_partition(fuzzy.begin(),fuzzy.end(),known);
      if(fuzzy.size()>2)fuzzy.resize(2);
      size_t pos=code.size()>=5 && !fuzzy.empty() && known(fuzzy.front())?1:3;
      for(const auto& w:fuzzy){ insertAt(std::min(pos,d.size()),w,kSynFuzzy); ++pos; }
    }
  }

  // Decide the repair once, before completion. Explicit pins are applied last.
  if(pinyinFamily && rawDouble.empty())ApplyCorrection(code,d,slots,smartOn);

  if(front.empty() && f.learning && smartOn && pinyinFamily && rawDouble.empty() && code.size()>=2 && IsLowerCode(code)){
    bool missing=false;
    const auto history=st.confirmed();
    const std::string* matched=nullptr;
    bool ambiguous=false;
    auto words=history->lookup(code,missing,&matched,&ambiguous);
    for(const auto& row:st.inFlight){
      if(row.code!=code)continue;
      if(missing)words.clear();
      missing=false;
      words.erase(std::remove(words.begin(),words.end(),row.text),words.end());
      words.insert(words.begin(),row.text);
      if(words.size()>3)words.resize(3);
      break;
    }
    if((words.empty() || missing) && !d.empty() && IsCjkWord(d.front()) && !parts.empty()){
      auto composed=history->within(code,parts,d.front());
      if(!composed.empty()){words={Narrow(composed)};missing=false;}
    }
#ifdef SUPERASSIST_ENGINE_RANK_V3
    if(words.empty() && !d.empty() && IsCjkWord(d.front()) && !smart::LatinCode(code) &&
       !smart::CorrectionSearch::Sensitive(code,Narrow(d.front()))){
      const auto restored=RecallSpan(*history,code,parts,d.front());
      if(!restored.empty()){
        // A unique internal reading with matching prefix and suffix is strong
        // enough to lead only when the typed sequence is not fully spellable.
        const bool confident=restored.size()>=6 && restored.size()==d.front().size() &&
           !restored.compare(0,2,d.front(),0,2) &&
           !restored.compare(restored.size()-2,2,d.front(),restored.size()-2,2) &&
           code.size()<=smart::CorrectionSearch::MaxLetters &&
           !smart::CorrectionSearch::ParseFull(code) &&
           smart::Builtin().Lookup(Narrow(d.front()))==smart::None &&
           !smart::CorrectionSearch::Exact(smart::Builtin(),code) &&
           (slots.front()<smart::Synthetic-16 || slots.front()==smart::Synthetic);
        words={Narrow(restored)};missing=!confident;matched=nullptr;
      }
    }
    if(words.empty() && f.prediction && f.personal_weight>0 && prevToken!=smart::None &&
       code.size()>=4 && code.size()<=24 && !smart::LatinCode(code)){
      const auto i=ContextPick(st,prevToken,code,d,slots);
      if(i>0){
        std::rotate(d.begin(),d.begin()+i,d.begin()+i+1);
        std::rotate(slots.begin(),slots.begin()+i,slots.begin()+i+1);
      }
    }
#endif
    size_t pos=missing && !d.empty()?1:0;
#ifdef SUPERASSIST_ENGINE_RANK_V3
    // Do not override a valid vocabulary reading for a near match.
    if(pos && !ambiguous && matched && words.size()==1 && code.size()>=8 && code.size()<=smart::CorrectionSearch::MaxLetters &&
       words.front().size()>=9 && !smart::LatinCode(code) &&
       !smart::CorrectionSearch::Exact(smart::Builtin(),code) &&
       smart::Builtin().Lookup(Narrow(d.front()))==smart::None &&
       !smart::CorrectionSearch::Sensitive(code,Narrow(d.front()))){
      const auto full=smart::CorrectionSearch::ParseFull(*matched);
      const auto typed=smart::CorrectionSearch::ParseFull(code);
      // Match a complete remembered phrase, never finish its trailing key.
      if(full && full.count*3==words.front().size() && matched->compare(0,code.size(),code)!=0){
        bool prefer=!typed || d.front().size()!=full.count;
        if(typed && typed.count==full.count && full.count>=4 && matched->size()==code.size()+1){
          unsigned changed=0;
          for(unsigned j=0;j<full.count;++j){
            const auto a=typed.at[j],b=full.at[j];
            if(code.compare(a,typed.at[j+1]-a,*matched,b,full.at[j+1]-b))++changed;
          }
          // Require corroboration from the current reading outside the altered syllable.
          auto known=Widen(words.front());
          if(changed==1 && known.size()==d.front().size() && known.size()>=4 &&
             (known.compare(0,2,d.front(),0,2)==0 ||
              known.compare(known.size()-2,2,d.front(),known.size()-2,2)==0))prefer=true;
        }
        if(prefer)pos=0;
      }
    }
#endif
    for(const auto& raw:words){
      auto w=Widen(raw);
      if(!IsCjkWord(w) || smart::CorrectionSearch::Sensitive(code,raw))continue;
      int at=find(w);
      if(at>=0){
        if(size_t(at)<pos)continue;
        d.erase(d.begin()+at);slots.erase(slots.begin()+at);
      }
      if(insertAt(pos,w,kSynConfirmed))++pos;
    }
#ifdef SUPERASSIST_ENGINE_RANK_V3
    if(words.empty() && !d.empty() && f.prediction && f.personal_weight>0){
      auto next=PersonalContinuation(*history,code,d.front());
      if(!next.empty())insertAt(3,next,kSynLong);
    }
#endif
  }

  // ---- 5. long-sentence / phrase completion from the local LM ----
  // Inline LM completion follows the prediction (联想) switch; appended text
  // must not be a filler loop or repeat the previous character.
  if(smartOn&&smart::Builtin().Ready()&&code.size()>=2&&f.prediction){
    const auto ch=smart::Builtin().Decode(code,static_cast<smart::Id>(prevToken),{});
    if(!ch.text.empty() && !d.empty() && Widen(ch.text)==d.front() && smart::Builtin().Lookup(ch.text)!=smart::None){
      size_t added=0;
      const auto nexts=smart::Builtin().PredictNext(ch.text,4);
      std::vector<std::string> accepted;
      for(const auto& n:nexts){
        if(added>=2)break;
        if(!AcceptableCompletion(ch.text,n))continue;
        const auto w=Widen(ch.text+n);
        if(!IsCjkWord(w)||w.size()<3)continue;
        if(find(w)>=0)continue;
        if(insertAt(d.size(),w,kSynLong)){ ++added; accepted.push_back(n); }
      }
      if(!accepted.empty()&&added<3){
        const auto second=smart::Builtin().PredictNext(ch.text+accepted[0],3);
        for(const auto& n:second){
          if(added>=3)break;
          if(!AcceptableCompletion(ch.text+accepted[0],n))continue;
          const auto w=Widen(ch.text+accepted[0]+n);
          if(!IsCjkWord(w)||w.size()<4)continue;
          if(find(w)>=0)continue;
          if(insertAt(d.size(),w,kSynLong))++added;
        }
      }
    }
  }

  // ---- 6. English prefix completion (lowercase, >=2 letters, max 5, appended) ----
  if(f.english&&IsLowerCode(code)&&code.size()>=2){
    const auto words=st.english();
    const auto list=EnglishPrefix(*words,code,5);
    for(const auto& w:list) insertAt(d.size(),Widen(w),kSynEnglish);
  }

  // ---- 7. pins: place at index "place" (0..27) ----
  if(!code.empty()){
    const auto pins=st.pins();
    std::vector<const PinRow*> match;
    for(const auto& r:*pins) if(r.code==code)match.push_back(&r);
    if(!match.empty()){
      std::stable_sort(match.begin(),match.end(),[](const PinRow* a,const PinRow* b){ return a->place<b->place; });
      for(const PinRow* p:match){
        const auto w=Widen(p->text);
        if(w.empty())continue;
        const int fi=find(w);
        if(fi>=0){ d.erase(d.begin()+fi); slots.erase(slots.begin()+fi); }
        const size_t at=std::min<size_t>(static_cast<size_t>(p->place),d.size());
        d.insert(d.begin()+static_cast<long long>(at),w);
        slots.insert(slots.begin()+static_cast<long long>(at),kSynPin);
      }
    }
  }

  while(d.size()>kMaxCandidates){ d.pop_back(); slots.pop_back(); }
}

// Promote only unambiguous whole-word repairs. Preserve explicit choices.
inline void ApplyCorrection(const std::string& code,std::vector<std::wstring>& d,std::vector<size_t>& slots,bool smartOn){
  if(!smartOn||d.size()!=slots.size())return;
  if(code.size()<5||code.size()>44||!IsLowerCode(code))return;
  if(!smart::Builtin().Ready())return;
  auto& st=Store::Get();

  auto ensure=[&](const std::wstring& w,bool lead=false)->bool{
    if(w.empty()||d.size()!=slots.size())return false;
    int fi=-1;
    for(size_t i=0;i<d.size();++i) if(d[i]==w){ fi=static_cast<int>(i); break; }
    if(fi==0 || (fi==1&&!lead))return true;
    if(fi<0 && d.size()>=kMaxCandidates)return false;
    if(fi>=0){ d.erase(d.begin()+fi); slots.erase(slots.begin()+fi); }
    const size_t at=lead?0:std::min<size_t>(2,d.size());
    d.insert(d.begin()+static_cast<long long>(at),w);
    slots.insert(slots.begin()+static_cast<long long>(at),smart::RepairSlot);
    return true;
  };

  for(auto slot:slots)if(slot==kSynPin || slot==kSynPhrase || slot==kSynDouble || slot==kSynDict)return;
  if(d.empty() || smart::LatinCode(code) || smart::CorrectionSearch::Sensitive(code,Narrow(d.front())))return;
  auto existing=std::find(slots.begin(),slots.end(),smart::RepairSlot);
#ifndef SUPERASSIST_ENGINE_RANK_V3
  if(existing!=slots.end())return;
#else
  if(existing==slots.begin())return;
#endif
  auto fix=smart::CorrectionSearch::WordRepair(smart::Builtin(),code,Narrow(d.front()));
#ifdef SUPERASSIST_ENGINE_RANK_V3
  if(!fix.promote && !fix.text.empty() && st.features().learning &&
     st.features().personal_weight>0 && Narrow(d.front()).size()>=fix.text.size() &&
     smart::Builtin().Lookup(Narrow(d.front()))==smart::None &&
     !smart::CorrectionSearch::Exact(smart::Builtin(),code))
    fix.promote=RepeatedOmission(st,code,fix.text);
#endif
  uint64_t confirmations=0;
  const auto hist=st.features().learning?st.topCorrection(code,&confirmations):std::string{};
  if(!hist.empty() && !smart::CorrectionSearch::Sensitive(code,hist) && IsCjkWord(Widen(hist))){
    if(ensure(Widen(hist),confirmations>=2 || (hist==fix.text && fix.promote)))return;
  }
#ifdef SUPERASSIST_ENGINE_RANK_V3
  if(existing!=slots.end()){
    if(fix.promote && Widen(fix.text)==d[existing-slots.begin()])ensure(Widen(fix.text),true);
    return;
  }
#endif
  if(!fix.text.empty() && IsCjkWord(Widen(fix.text)))ensure(Widen(fix.text),fix.promote);
}

// Merge model predictions with personal history, weighted by personal_weight.
inline std::vector<std::string> MergePredict(const std::string& context,size_t maxCount=5){
  auto& st=Store::Get();
  const Features f=st.features();
  if(!f.prediction)return {};
  std::vector<std::string> base;
  if(smart::Builtin().Ready())base=smart::Builtin().PredictNext(context,8);
  const auto rows=st.personal();
  const double w=static_cast<double>(f.personal_weight)/100.0;
  struct Item{ std::string text; double score=0; };
  std::vector<Item> items;
  auto addScore=[&](const std::string& text,double sc){
    if(!AcceptablePrediction(text,2,8))return;
    for(auto& it:items) if(it.text==text){ it.score+=sc; return; }
    items.push_back({text,sc});
  };
  for(size_t i=0;i<base.size();++i) addScore(base[i],100.0-3.0*static_cast<double>(i));
  if(w>0){
    for(const auto& r:*rows){
      double sc=0;
      if(!r.prev.empty()&&r.prev==context) sc=w*(60.0+static_cast<double>(std::min<uint64_t>(r.count,100)));
      else if(r.prev.empty()) sc=w*(2.0+0.2*static_cast<double>(std::min<uint64_t>(r.count,100)));
      else continue;
      if(sc>0)addScore(r.next,sc);
    }
  }
  if(items.empty())return {};
  std::stable_sort(items.begin(),items.end(),[](const Item& a,const Item& b){ return a.score>b.score; });
  std::vector<std::string> out;
  for(const auto& it:items){
    if(out.size()>=maxCount)break;
    if(it.text==context)continue;
    out.push_back(it.text);
  }
  return out;
}

// Learning on a successful commit. `predicted` marks that the committed text
// came from the post-commit prediction candidates (or a continue-prediction).
inline void LearnAccepted(const std::wstring& prev,const std::wstring& next,bool learning){
  if(!learning||next.empty())return;
  const auto n=Narrow(next);
  if(n.empty()||n.size()>200)return;
  if(!AcceptablePrediction(n,2,8))return;
  // Never learn a garbled prediction that is not a real word in the
  // reviewed offline vocabulary unless it already has a personal history row.
  // This keeps a one-off wrong selection from being reinforced without
  // breaking user-seeded personal phrases.
  if(smart::Builtin().Ready() && smart::Builtin().Lookup(n)==smart::None){
    bool known=false;
    for(const auto& r:*Store::Get().personal()) if(r.next==n){ known=true; break; }
    if(!known)return;
  }
  std::string p;
  if(!prev.empty()){ p=Narrow(prev); if(p.size()>200||!AcceptablePrediction(p,1,8))p.clear(); }
  Store::Get().learnPersonal(p,n);
}

// Convenience for tests: force a history flush.
inline void FlushHistory(){ Store::Get().flush(); }

} // namespace superassist::recovery::intel
