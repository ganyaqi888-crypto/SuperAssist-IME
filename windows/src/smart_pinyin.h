#pragma once
// Immutable offline pinyin supplement. Read-only, version-bound mappings.
// No document reads, networking, model updates or per-user text.
#include <algorithm>
#include <atomic>
#include <array>
#include <cstdint>
#include <cstring>
#include <limits>
#include <numeric>
#include <string>
#include <string_view>
#include <vector>
#if !defined(SUPERASSIST_MODEL_STANDALONE) || (__has_include("phrase_extra.h") && __has_include("phrase_allowlist.h"))
#include "phrase_extra.h"
#endif
#if defined(_WIN32) && !defined(SUPERASSIST_MODEL_STANDALONE)
#include <windows.h>
#include <wincrypt.h>
#include <filesystem>
#include "local_assets.h"
#include "smart_digest.h"
#endif

namespace superassist::recovery::smart {
using Id=std::uint32_t;
constexpr Id None=UINT32_MAX;
constexpr Id SentenceEnd=0, SentenceStart=1;
// Immutable model metadata, never user preferences or learning permissions.
constexpr Id ReviewedFlag=1u<<31,DictionaryFlag=1u<<30;
constexpr unsigned InitialFlag=1u<<15,RelatedFlag=1u<<14,MixedFlag=1u<<13;
constexpr size_t Synthetic=std::numeric_limits<size_t>::max();
constexpr size_t MaxCode=96;
constexpr unsigned MaxWord=32;
constexpr unsigned Beam=10;
struct Token {
  Id text,first;
  std::int16_t lower,unigram,backoff,prior;
};
struct Pair {
  Id token;
  std::int16_t score,backoff;
  Id first;
};
struct Triple {
  Id token;
  std::int16_t score;
  std::uint16_t reserved;
};
struct Reading {
  Id text,first;
  std::uint16_t exact,alias;
};
struct Arc {
  Id token;
  std::int16_t penalty;
  std::uint16_t syllables;
};
struct Term { Id text,word,weight; };
static_assert(sizeof(Token)==16 && sizeof(Pair)==12 && sizeof(Triple)==8 &&
              sizeof(Reading)==12 && sizeof(Arc)==8 && sizeof(Term)==12);
struct Choice {
  std::string text;
  unsigned syllables=0;
  bool promote=false;
  float margin=0;
  std::string alternate{};
  bool initials=false;
  float perSyllable=0;
  bool completeToken=false;
  std::string lexical{};
  std::string retained{};
  std::array<std::string,3> terms{};
  unsigned termSlot=2;
  std::string continuation{};
};

inline bool LatinCode(std::string_view key) noexcept {
  // Preserve raw entry of common file formats, protocols and editor
  // shortcuts in Chinese mode as well as the regular Latin-mode guard.
  constexpr std::string_view reserved[]={
    "abc","app","bmp","cmd","com","cpu","css","csv","dll","dns","doc","docx","exe","file",
    "ftp","gif","git","htm","html","http","https","jpg","jpeg","js","json",
    "mac","md","mkv","net","pc","pdf","php","png","ppt","pptm","pptx","psd",
    "qq","rar","rtf","sms","sql","ssh","ssl","tcp","txt","url","usb","vpn",
    "web","win","www","xls","xlsx","xml","zip"
  };
  if(key.size()>5)return false;
  for(auto word:reserved)if(key==word)return true;
  return false;
}

class Model final {
#if defined(_WIN32) && !defined(SUPERASSIST_MODEL_STANDALONE)
  friend class MappedModel;
  struct Table { const unsigned char* bytes=nullptr; size_t size=0; };
  Table context_{};
#endif
  friend struct CorrectionSearch;
 public:
  Model()=default;
#ifdef SUPERASSIST_ENGINE_RANK_V3
  static constexpr size_t MixedMin=6;
#else
  static constexpr size_t MixedMin=10;
#endif
  std::string Segmented(std::string_view code,Id previous,std::string_view preedit)const{
    if(!Ready() || code.size()<MixedMin || code.size()>MaxCode || preedit.empty() ||
       code.find_first_not_of("abcdefghijklmnopqrstuvwxyz")!=code.npos ||
       code.find_first_of("aeiouv")==code.npos)return {};
    return Constrained(code,previous,{}, {},preedit);
  }
  // Rescore homophones against words to their right. No text-specific rules.
  std::string Contextual(std::string_view code,std::string_view parts,std::string_view base)const{
#if defined(_WIN32) && !defined(SUPERASSIST_MODEL_STANDALONE)
    if(!Ready() || code.size()<7 || code.size()>MaxCode || base.size()<9 ||
       base.size()>3*32 || !HanText(base) || Lookup(base)!=None)return {};
    const unsigned n=unsigned(base.size()/3);
    std::array<size_t,33> cut{};
    unsigned count=0;
    for(size_t i=0;i<parts.size();){
      size_t start=i;
      while(i<parts.size() && parts[i]!=' ')++i;
      const auto len=i-start;
      if(!len || count>=n || code.substr(cut[count],len)!=parts.substr(start,len))return {};
      cut[count+1]=cut[count]+len;++count;
      if(i<parts.size())++i;
    }
    if(count!=n || cut[n]!=code.size())return {};
    static const auto embedded=[](){
      HMODULE m=nullptr;
      static const char anchor=0;
      if(!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS|GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,reinterpret_cast<LPCWSTR>(&anchor),&m))return Table{};
      auto r=FindResourceW(m,MAKEINTRESOURCEW(903),MAKEINTRESOURCEW(10));
      if(!r)return Table{};
      auto bytes=static_cast<const unsigned char*>(LockResource(LoadResource(m,r)));
      return Table{bytes,SizeofResource(m,r)/8};
    }();
    const auto& table=context_.bytes ? context_ : embedded;
    if(!table.bytes)return {};
    auto evidence=[&table](Id left,Id right){
      const uint64_t key=(uint64_t(right)<<18)|left;
      size_t lo=0,hi=table.size;
      while(lo<hi){
        size_t mid=(lo+hi)/2;uint64_t row;
        std::memcpy(&row,table.bytes+8*mid,8);
        if((row>>3)==key)return unsigned(row&7);
        if((row>>3)<key)lo=mid+1;else hi=mid;
      }
      return 0u;
    };
    // Only change a whole word on a unique, supported reading. Prefer
    // nearby pairs. Protect established longer words and exact phrases.
    #ifdef SUPERASSIST_ENGINE_RANK_V3
    // Later clauses should not hide strong adjacent pairs in earlier clauses.
    constexpr unsigned contextDepth=31;
#else
    constexpr unsigned contextDepth=5;
#endif
    for(unsigned end=n;end>=3 && end+contextDepth>=n;--end){
      const Id right=Lookup(base.substr(3*(end-2),6));
      if(right==None)continue;
      for(unsigned gap=0;gap<=4 && gap+3<=end;++gap){
        const unsigned k=end-2-gap;
        for(unsigned width=std::min(2u,k);width;--width){
          if(width==1 && gap)continue;
          const auto start=k-width;
          if(cut[k]-cut[start]<2*width)continue;
          const auto* r=Find(code.substr(cut[start],cut[k]-cut[start]));
          if(!r || !Valid(*r) || r->exact<2)continue;
          auto current=base.substr(start*3,3*width);
          const Id old=Lookup(current);
          // Frequent grammatical words are resolved by the normal language
          // model. A phrase list is insufficient grounds to replace them.
          if(old==None || tokens_[old].unigram>-8*1024 || evidence(old,right))continue;
          if(start){
            const auto overlap=Lookup(base.substr((start-1)*3,6));
            if(overlap!=None && (width==1 || tokens_[overlap].unigram>-8*1024))continue;
          }
          if(width==2 && gap && Lookup(base.substr(k*3,6))==None)continue;
          bool literal=false,tie=false;
          unsigned strength=0;Id best=None;
          for(unsigned j=0;j<r->exact && j<5;++j){
            const auto& a=arcs_[r->first+j];
            if(a.syllables!=width || a.token>=words_)continue;
            if(a.token==old){literal=true;continue;}
            const auto score=evidence(a.token,right);
            if(!score || (gap && score<7))continue;
            if(score>strength){strength=score;best=a.token;tie=false;}
            else if(score==strength && best!=a.token)tie=true;
          }
          if(!literal || tie || best==None)continue;
          const auto word=Text(tokens_[best].text);
          if(word.size()!=current.size() || !HanText(word))continue;
          auto result=std::string(base);
          result.replace(3*start,3*width,word);
          return result;
        }
      }
    }
#endif
    return {};
  }
  Model(const void* buffer,size_t length) noexcept { Parse(buffer,length); }
  bool Ready() const noexcept { return strings_!=nullptr; }
  std::string_view ContextWord(Id id) const noexcept {
    return Ready() && id>SentenceStart && id<words_ ? Text(tokens_[id].text) : std::string_view{};
  }
  Id Lookup(std::string_view word) const noexcept {
    if(!Ready() || word.empty() || word.size()>24)return None;
    const auto i=LowerBound(tokens_,words_,word);
    return i>SentenceStart && i<words_ && Text(tokens_[i].text)==word?i:None;
  }
  // Next-word suggestions for text that has just been committed. Uses only
  // the immutable offline bigram/trigram model and never reads user data.
  // The trailing one or two known words of `context` are the condition;
  // results are full Han words of two to four characters, best first.
  std::vector<std::string> PredictNext(std::string_view context,unsigned max=5) const {
    std::vector<std::string> out;
    if(!Ready() || context.empty() || !max)return out;
    Id last=None,before=None;
    size_t used=TrailingWord(context,last);
    if(last==None)return out;
    if(used && used<context.size())TrailingWord(context.substr(0,context.size()-used),before);
    State state;
    state.last=last;
    state.pair=before==None?nullptr:FindPair(before,last);
    struct Row{Id token;int score;};
    std::vector<Row> rows;
    rows.reserve(64);
    const auto lastText=Text(tokens_[last].text);
    for(Id i=tokens_[last].first;i<tokens_[last+1].first;++i){
      const auto& p=pairs_[i];
      if(p.token<=SentenceStart || p.token>=words_)continue;
      const auto text=Text(tokens_[p.token].text);
      if(!Predictable(text,lastText))continue;
      rows.push_back({p.token,Probability(state,p.token,&p)});
    }
    // Trigram-only successors can be absent from the bigram table.
    if(state.pair){
      for(Id i=state.pair->first;i<state.pair[1].first;++i){
        const auto& t=triples_[i];
        if(t.token<=SentenceStart || t.token>=words_)continue;
        if(FindPair(last,t.token))continue;
        const auto text=Text(tokens_[t.token].text);
        if(!Predictable(text,lastText))continue;
        rows.push_back({t.token,Probability(state,t.token,nullptr)});
      }
    }
    std::sort(rows.begin(),rows.end(),[this](const Row& a,const Row& b){
      if(a.score!=b.score)return a.score>b.score;
      const auto& x=Text(tokens_[a.token].text);
      const auto& y=Text(tokens_[b.token].text);
      return x.size()!=y.size()?x.size()<y.size():x<y;
    });
    int floor=-9*1024;
    if(!rows.empty())floor=std::max(floor,rows.front().score-1400);
    for(const auto& row:rows){
      if(static_cast<int>(out.size())>=static_cast<int>(max))break;
      if(row.score<floor)break;
      const auto text=Text(tokens_[row.token].text);
      const std::string word(text);
      if(std::find(out.begin(),out.end(),word)!=out.end())continue;
      out.push_back(word);
    }
    return out;
  }
  // Single-syllable homophones for an exact full spelling. Used only by the
  // optional fuzzy-spelling candidate layer (never changes core ranking).
  std::vector<std::string> SyllableWords(std::string_view code,unsigned max=4) const {
    std::vector<std::string> out;
    if(!Ready()||code.empty()||code.size()>7||!max)return out;
    if(code.find_first_not_of("abcdefghijklmnopqrstuvwxyz")!=std::string_view::npos)return out;
    const auto* r=Find(code);
    if(!r||!r->exact||!Valid(*r))return out;
    std::vector<std::pair<int,std::string>> rows;
    for(unsigned j=0;j<r->exact && j<64;++j){
      const auto a=arcs_[r->first+j];
      if(a.token<=SentenceStart||a.token>=words_)continue;
      const auto text=Text(tokens_[a.token].text);
      if(text.empty()||text.size()%3||text.size()>9)continue;
      bool han=true;
      for(char c:text)han=han&&static_cast<unsigned char>(c)>=0x80;
      if(!han)continue;
      rows.emplace_back(int(tokens_[a.token].unigram)+int(a.penalty),std::string(text));
    }
    std::sort(rows.begin(),rows.end(),[](const auto& x,const auto& y){
      if(x.first!=y.first)return x.first>y.first;
      return x.second<y.second;
    });
    for(const auto& row:rows){
      if(out.size()>=max)break;
      if(std::find(out.begin(),out.end(),row.second)!=out.end())continue;
      out.push_back(row.second);
    }
    return out;
  }
  Choice Decode(std::string_view code,Id previous=None,std::string_view native={}) const {
    if(!Ready() || code.empty() || code.size()>MaxCode ||
       code.find_first_not_of("abcdefghijklmnopqrstuvwxyz")!=std::string_view::npos)return {};
    if(previous>=words_ || previous<=SentenceStart)previous=None;
    if(code.size()<3 && previous==None)return {};
    if(code.size()<2 || LatinCode(code))return {};
    bool exact=false;
    float score=-1e30f;
    auto best=Predict(code,previous,native,exact,&score);
    bool tailCompleted=false;
    if(exact && code.size()>=3 && !best.text.empty()){
      std::string_view weak;
      if(WeakTail(best.text,weak)){
        auto completed=CompleteTail(code,previous,native,weak,score,best.text);
        if(!completed.text.empty()){
          best=std::move(completed);
          tailCompleted=true;
        }
      }
    }
    const bool mixed=!exact && code.size()>=4 && code.size()<=32 &&
       code.find_first_of("aeiouv")!=std::string_view::npos &&
       code.find_first_not_of("aeiouv")!=std::string_view::npos &&
       std::none_of(native.begin(),native.end(),[](unsigned char c){return c<128;});
    if(mixed)best=Mixed(code,previous,native,std::move(best));
    if(mixed || (code.size()>=3 && code.size()<=7))AddTerms(best,code,native,mixed);
    // A completed trailing syllable is a real word-level correction, not a
    // candidate for the native list to outrank. Keep it on top after terms.
    if(tailCompleted)best.promote=true;
    if(!native.empty() && !exact && !best.completeToken && best.terms[0].empty() &&
       code.size()>=8 && code.size()<=40 &&
       std::none_of(native.begin(),native.end(),[](unsigned char c){return c<128;}))
      best.continuation=Constrained(code,previous,best,native);
    // One vowel-initial syllable, for example an, er or ou, cannot use
    // the consonant-only index. Never borrow a second vowel, a full spelling
    // or an earlier complete/mixed suggestion for this fallback.
    if(code.size()>=4 && code.size()<=10 && !exact && !native.empty() &&
       !best.completeToken && best.terms[0].empty() && best.continuation.empty() &&
       (native.size()<3*code.size() || Lookup(native)==None) &&
       code.find_first_not_of("bpmfdtnlgkhjqxzcsrywaeo")==code.npos &&
       std::none_of(native.begin(),native.end(),[](unsigned char c){return c<128;})){
      auto at=code.find_first_of("aeo");
      // Protect plausible short English syllables. At least one unusual
      // boundary or consonant run is needed to justify a Chinese alternative.
      const bool onset=at<=1 || (at==2 && (code.front()=='s' ||
              std::string_view("lrhw").find(code[1])!=code.npos)) ||
              (at==3 && code.front()=='s');
      if(at!=code.npos && code.find_first_of("aeo",at+1)==code.npos &&
         !(code.size()<=6 && onset && code.size()-at<=4) &&
         !Find(code) && UnreservedInitials(code)){
        auto other=Initials(code,previous,native,true);
        if(other.text!=best.text && other.text!=native)best.continuation=std::move(other.text);
      }
    }
    return best;
  }
 private:
  static bool HanText(std::string_view text) noexcept {
    if(text.empty() || text.size()%3)return false;
    for(size_t i=0;i<text.size();i+=3){
      const auto a=static_cast<unsigned char>(text[i]);
      const auto b=static_cast<unsigned char>(text[i+1]);
      const auto c=static_cast<unsigned char>(text[i+2]);
      if(a<0xE4 || a>0xE9 || (b&0xC0)!=0x80 || (c&0xC0)!=0x80)return false;
    }
    return true;
  }
  bool Predictable(std::string_view text,std::string_view previous) const noexcept {
    return text.size()>=6 && text.size()<=12 && text!=previous && HanText(text);
  }
  // Longest trailing model word of at most eight Han characters.
  size_t TrailingWord(std::string_view text,Id& id) const noexcept {
    id=None;
    const size_t limit=std::min<size_t>(text.size(),24);
    for(size_t len=limit/3*3;len>=3;len-=3){
      const auto word=text.substr(text.size()-len,len);
      if(!HanText(word))continue;
      const auto found=Lookup(word);
      if(found!=None){id=found;return len;}
    }
    return 0;
  }
  // The two compile-time inventories are immutable. A standalone tool
  // without them keeps the baseline behaviour rather than guessing.
  static bool UnreservedInitials(std::string_view code) noexcept {
#if !defined(SUPERASSIST_MODEL_STANDALONE) || (__has_include("phrase_extra.h") && __has_include("phrase_allowlist.h"))
    auto contains=[code](const auto& table) {
      auto end=table+sizeof(table)/sizeof(table[0]);
      auto i=std::lower_bound(table,end,code,[](const auto& a,std::string_view b){return a.code<b;});
      return i!=end && i->code==code;
    };
    return !contains(phrase_detail::approved) && !contains(phrase_detail::extra);
#else
    (void)code;return false;
#endif
  }
  // A standalone nasal syllable (m/n/ng) exists only for a few interjection
  // characters. When an exact parse ends in one of them the user almost
  // certainly stopped inside the final syllable, e.g. shenm for shenme.
  // Report the interjection syllable so the caller can complete it.
  bool WeakTail(std::string_view text,std::string_view& syllable) const noexcept {
    if(text.size()<3)return false;
    static constexpr std::string_view keys[]={"m","n","ng"};
    for(auto key:keys){
      const auto* r=Find(key);
      if(!r || !Valid(*r))continue;
      for(unsigned j=0;j<r->exact;++j){
        const auto tok=arcs_[r->first+j].token;
        if(tok>=words_)continue;
        const auto word=Text(tokens_[tok].text);
        if(word.size()!=3 || text.size()<3)continue;
        if(text.substr(text.size()-3)==word){syllable=key;return true;}
      }
    }
    return false;
  }
  // Complete the final unfinished syllable with the model's own word
  // readings that start with the typed code. Only a full word reading that
  // is clearly better than the nasal-interjection parse is accepted, and it
  // must win clearly over the runner-up completion.
  Choice CompleteTail(std::string_view code,Id previous,std::string_view native,
                      std::string_view syllable,float baseScore,
                      std::string_view baseText) const {
    if(code.size()<=syllable.size() ||
       code.compare(code.size()-syllable.size(),syllable.size(),syllable)!=0)return {};
    const Id first=LowerBound(keys_,readings_,code);
    Choice winner;
    float best=-1e30f,second=-1e30f;
    for(Id i=first;i<readings_;++i){
      const auto key=Text(keys_[i].text);
      if(key.size()<code.size() || key.compare(0,code.size(),code)!=0)break;
      if(key.size()<=code.size() || key.size()>code.size()+4)continue;
      if(!keys_[i].exact || !Valid(keys_[i]))continue;
      bool complete=false;float path=-1e30f;
      auto choice=Predict(key,previous,native,complete,&path);
      if(!complete || choice.text.empty() || choice.text==baseText || path<=baseScore)continue;
      if(path>best){second=best;best=path;winner=std::move(choice);}
      else if(path>second)second=path;
    }
    if(winner.text.empty() || best-baseScore<4096.f)return {};
    if(second>-1e29f && best-second<1024.f)return {};
    winner.promote=true;
    winner.margin=std::min(12.f,(best-baseScore)/1024.f);
    return winner;
  }
  Choice Predict(std::string_view code,Id previous,std::string_view native,bool& exact,
                 float* scoreOut=nullptr) const {
    if(code.size()>=3 && code.size()<=10 &&
       code.find_first_not_of("bpmfdtnlgkhjqxzcsryw")==std::string_view::npos &&
       code.find_first_not_of(code.front())!=std::string_view::npos){
      auto choice=Initials(code,previous,native);
      if(!choice.text.empty())return choice;
      return Alias(code,Find(code),previous);
    }
    const auto* whole=Find(code);
    if(previous!=None && whole && Valid(*whole)){
      // The language model was trained on words. A user may commit a
      // compound in two pieces, where character-to-character statistics
      // would prefer an unrelated homophone. Require a complete known
      // lexical continuation before overriding a single-syllable default.
      auto continuation=Continue(previous,*whole);
      if(continuation.promote){exact=true;return continuation;}
    }
    const size_t n=code.size();
    if(!whole && std::string_view("aeiouvgnmr").find(code.back())==std::string_view::npos)return {};
    std::vector<Suffix> suffix(n+1);
    suffix[n].minimum=0;
    for(size_t pos=n;pos-->0;){
      auto& s=suffix[pos];
      for(size_t end=pos+1;end<=n && end-pos<=MaxWord;++end){
        if(suffix[end].minimum==None)continue;
        const auto* r=pos==0 && end==n?whole:Find(code.substr(pos,end-pos));
        if(!r || !r->exact || !Valid(*r))continue;
        unsigned minimum=None;
        for(unsigned j=0;j<r->exact;++j){
          const auto count=arcs_[r->first+j].syllables;
          if(!count || count>8)return {};
          minimum=std::min<unsigned>(minimum,count);
        }
        s.edges.push_back({r,static_cast<unsigned>(end)});
        s.minimum=std::min<unsigned>(s.minimum,minimum+suffix[end].minimum);
      }
    }
    if(suffix[0].minimum==None){
      auto alias=Alias(code,whole,previous);
      if(!native.empty() && alias.syllables==code.size() && native.size()<alias.text.size() &&
         Reviewed(Lookup(alias.text)))alias.promote=true;
      return alias;
    }
    exact=true;
    if(suffix[0].minimum<2 && previous==None)return {};
    // Keep one path per distinct last-two-word history. Older tokens
    // cannot affect the next transition of this backoff trigram model.
    std::vector<Column> states(n+1);
    State root;
    root.last=previous;
    states[0].Insert(root);
    unsigned budget=60000;
    for(unsigned pos=0;pos<n;++pos){
      const auto& row=states[pos];
      if(!row.size)continue;
      for(auto edge:suffix[pos].edges){
        auto& next=states[edge.end];
        const auto& r=*edge.reading;
        for(unsigned j=0;j<r.exact;++j){
          const auto a=arcs_[r.first+j];
          if(a.token<=SentenceStart || a.token>=words_)return {};
          for(unsigned i=0;i<row.size;++i){
            if(!budget--)return {};
            const auto& h=row.paths[i];
            unsigned size=h.length+a.syllables;
            if(size+suffix[edge.end].minimum>suffix[0].minimum+1)continue;
            auto pair=FindPair(h.last,a.token);
            int p=Probability(h,a.token,pair);
            float score=h.score+0.92f*p+0.08f*tokens_[a.token].prior+a.penalty;
            State child;
            child.last=a.token;
            child.pair=pair;
            child.length=size;
            child.score=score;
            child.pos=pos;
            child.index=i;
            next.Insert(child);
          }
        }
      }
    }
    auto& last=states.back();
    if(!last.size)return {};
    auto best=last.paths[0];
    if(scoreOut)*scoreOut=best.score;
    auto text=Render(states,0);
    if(text.size()!=best.length*3)return {};
    float gap=12;
    for(unsigned j=1;j<last.size;++j){
      if(Render(states,j)==text)continue;
      gap=(best.score-last.paths[j].score)/1024;
      break;
    }
    if(best.length==1)return {};
    // Short homophones should preserve the user's familiar first slot
    // unless a recent, verified word provides strong contextual evidence.
    bool promote=best.length>4 || (best.length==4 && gap>=1.5f) ||
                 (previous!=None && gap>=1.0f);
    if(promote && previous==None && !native.empty() && native!=text &&
       PreferNative(native,text,states,best.score))promote=false;
    return {text,best.length,promote,gap};
  }

 private:
  const Token* tokens_=nullptr;
  const Pair* pairs_=nullptr;
  const Triple* triples_=nullptr;
  const Reading* keys_=nullptr;
  const Arc* arcs_=nullptr;
  const Term* terms_=nullptr;
  const char* strings_=nullptr;
  Id words_=0,pairCount_=0,tripleCount_=0,readings_=0,arcCount_=0,termCount_=0,bytes_=0;
  struct Edge { const Reading* reading; unsigned end; };
  struct Suffix { std::vector<Edge> edges; unsigned minimum=None; };
  struct State {
    const Pair* pair=nullptr;
    Id last=None;
    unsigned length=0,pos=0,index=0;
    float score=0;
    unsigned short full=0,shortened=0;
  };
  struct Column {
    std::array<State,Beam> paths;
    unsigned size=0;
    void Insert(const State& x) noexcept {
      if(size==Beam && paths.back().score>=x.score)return;
      unsigned i=0;
      while(i<size && paths[i].score>=x.score){
        if(paths[i].last==x.last && paths[i].pair==x.pair)return;
        ++i;
      }
      unsigned j=i;
      while(j<size && !(paths[j].last==x.last && paths[j].pair==x.pair))++j;
      if(j==size){
        if(size<Beam)++size;
        else --j;
      }
      if(j>i)std::move_backward(paths.begin()+i,paths.begin()+j,paths.begin()+j+1);
      paths[i]=x;
    }
  };
  void Parse(const void* ptr,size_t length) noexcept {
    if(!ptr || length<36 || length>64*1024*1024 || (reinterpret_cast<uintptr_t>(ptr)&3) ||
       std::memcmp(ptr,"CYSM25M1",8))return;
    const auto* p=static_cast<const char*>(ptr)+8;
    Id sizes[7]{};
    std::memcpy(sizes,p,sizeof(sizes));
    p+=sizeof(sizes);
    size_t remain=length-36;
    for(auto size:sizes){
      if(!size || size>remain)return;
      remain-=size;
    }
    if(remain || sizes[0]%16 || sizes[1]%12 || sizes[2]%8 ||
       sizes[3]%12 || sizes[4]%8 || sizes[5]%12 || sizes[5]>65536*12)return;
    tokens_=reinterpret_cast<const Token*>(p);words_=sizes[0]/16-1;p+=sizes[0];
    pairs_=reinterpret_cast<const Pair*>(p);pairCount_=sizes[1]/12-1;p+=sizes[1];
    triples_=reinterpret_cast<const Triple*>(p);tripleCount_=sizes[2]/8;p+=sizes[2];
    keys_=reinterpret_cast<const Reading*>(p);readings_=sizes[3]/12;p+=sizes[3];
    arcs_=reinterpret_cast<const Arc*>(p);arcCount_=sizes[4]/8;p+=sizes[4];
    terms_=reinterpret_cast<const Term*>(p);termCount_=sizes[5]/12;p+=sizes[5];
    bytes_=sizes[6];
    if(words_<=2 || !pairCount_ || tokens_[words_].first!=pairCount_ ||
       pairs_[pairCount_].first!=tripleCount_ || p[bytes_-1]!=0)return;
    strings_=p;
    if(Text(tokens_[SentenceEnd].text)!="</s>" || Text(tokens_[SentenceStart].text)!="<s>")strings_=nullptr;
    if(!strings_)return;
    std::string_view last{};
    unsigned count=0;
    for(Id i=0;i<termCount_;++i){
      const auto& entry=terms_[i];
      const auto key=Text(entry.text),word=Text(entry.word);
      count=key==last?count+1:1;
      const bool mixed=(entry.weight&0x100)!=0;
      const auto weight=entry.weight&~0x100u;
      if(entry.text>=bytes_ || entry.word>=bytes_ || !weight || weight>3 ||
         key<last || count>3 || word.size()<9 || word.size()>21 || word.size()%3 ||
         (mixed?key.size()<=word.size()/3:key.size()!=word.size()/3) ||
         key.find_first_not_of("abcdefghijklmnopqrstuvwxyz")!=std::string_view::npos || LatinCode(key)){
        strings_=nullptr;return;
      }
      last=key;
    }
  }
  bool Valid(const Reading& r) const noexcept {
    return r.exact<=32 && r.alias<=78 && r.first<arcCount_ && r.exact+r.alias<=arcCount_-r.first;
  }
  std::string_view Text(Id offset) const noexcept {
    offset&=~(ReviewedFlag|DictionaryFlag);
    if(offset>=bytes_)return {};
    auto* text=strings_+offset;
    auto* end=static_cast<const char*>(std::memchr(text,0,std::min<unsigned>(bytes_-offset,MaxWord+1)));
    if(!end)return {};
    return {text,size_t(end-text)};
  }
  template<class T> Id LowerBound(const T* list,Id count,std::string_view key) const noexcept {
    Id a=0,b=count;
    while(a<b){
      Id i=a+(b-a)/2;
      if(Text(list[i].text)<key)a=i+1;else b=i;
    }
    return a;
  }
  const Reading* Find(std::string_view code) const noexcept {
    if(code.size()>MaxWord)return nullptr;
    Id i=LowerBound(keys_,readings_,code);
    return i<readings_ && Text(keys_[i].text)==code?keys_+i:nullptr;
  }
  template<class T> static const T* Match(const T* array,Id count,Id a,Id b,Id id) noexcept {
    if(a>=b || b>count)return nullptr;
    Id end=b;
    while(a<b){
      Id i=a+(b-a)/2;
      if(array[i].token<id)a=i+1;else b=i;
    }
    return a<end && array[a].token==id?array+a:nullptr;
  }
  const Pair* FindPair(Id prev,Id current) const noexcept {
    if(prev>=words_)return nullptr;
    return Match(pairs_,pairCount_,tokens_[prev].first,tokens_[prev+1].first,current);
  }
  int Probability(const State& state,Id next,const Pair* pair) const noexcept {
    if(state.last==None)return tokens_[next].unigram;
    if(state.pair){
      if(auto* triple=Match(triples_,tripleCount_,state.pair->first,state.pair[1].first,next))
        return triple->score;
    }
    int bi=pair?pair->score:(tokens_[state.last].backoff+tokens_[next].lower);
    return bi+(state.pair?state.pair->backoff:0);
  }
  std::string Render(const std::vector<Column>& states,unsigned index) const {
    std::array<Id,MaxCode> words;
    size_t n=0;
    for(unsigned pos=unsigned(states.size()-1);pos;){
      const auto& x=states[pos].paths[index];
      words[n++]=x.last;
      pos=x.pos;
      index=x.index;
    }
    std::string text;
    while(n)text+=Text(tokens_[words[--n]].text);
    return text;
  }
  bool Reviewed(Id token) const noexcept {
    return token<words_ && (tokens_[token].text&ReviewedFlag);
  }
  // An exact native compound at the edge can be a much stronger clue than
  // a plausible next-word association, especially without prior context.
  // Require agreement from *both* public sources. Never protect a mere
  // character frequency against a recognized multi-character continuation.
  bool KeepBoundary(std::string_view source,std::string_view proposed,bool mixed) const noexcept {
    if(source.size()!=proposed.size() || source.size()<9 || source==proposed)return false;
    const bool prefix=source.substr(6)==proposed.substr(6);
    const size_t edge=prefix?0:source.size()-6;
    if(!prefix && (!mixed || source.substr(0,edge)!=proposed.substr(0,edge)))return false;
    if(!mixed && (source.substr(0,3)==proposed.substr(0,3) ||
                  source.substr(3,3)==proposed.substr(3,3)))return false;
    const auto from=Lookup(source.substr(edge,6)),to=Lookup(proposed.substr(edge,6));
    if(from==None || to==None || Reviewed(to) || (!prefix && !Reviewed(from)))return false;
    const auto& a=tokens_[from];const auto& b=tokens_[to];
    return (a.text&DictionaryFlag) && a.prior>b.prior+768 && a.unigram+512>=b.unigram &&
           a.unigram>=-11*1024;
  }
  // Once two paths have the same recent history, the beam can merge them
  // and overstate the margin for a homophone in the middle of a sentence.
  // Re-score the actual original first choice, retaining it on close calls
  // involving a reviewed lexical item or competing multi-character words.
  bool PreferNative(std::string_view original,std::string_view predicted,
                    const std::vector<Column>& candidates,float score) const {
    if(original.size()!=predicted.size() || original.size()%3 || original.size()>3*48)return false;
    unsigned n=unsigned(original.size()/3),first=0,last=n;
    while(first<last && original.substr(3*first,3)==predicted.substr(3*first,3))++first;
    while(last>first && original.substr(3*(last-1),3)==predicted.substr(3*(last-1),3))--last;
    if(last<=first || last-first>2)return false;
    if(!first && KeepBoundary(original,predicted,false))return true;
    std::vector<Column> source(n+1);
    source[0].Insert(State{});
    unsigned budget=6000;
    for(unsigned pos=0;pos<n;++pos){
      const auto& row=source[pos];
      if(!row.size)continue;
      for(unsigned end=pos+1;end<=n && end<=pos+8;++end){
        const auto id=Lookup(original.substr(pos*3,(end-pos)*3));
        if(id==None)continue;
        for(unsigned j=0;j<row.size;++j){
          if(!budget--)return false;
          const auto& parent=row.paths[j];
          const auto* pair=FindPair(parent.last,id);
          State nested;
          nested.last=id;nested.pair=pair;nested.score=parent.score+
            .92f*Probability(parent,id,pair)+.08f*tokens_[id].prior;
          nested.length=end;nested.pos=pos;nested.index=j;
          source[end].Insert(nested);
        }
      }
    }
    if(!source.back().size)return false;
    const float gap=(score-source.back().paths[0].score)/1024;
    if(gap>2.5f)return false;
    auto span=[&](const std::vector<Column>& state){
      std::pair<unsigned,Id> found{0,None};
      unsigned index=0;
      for(unsigned p=unsigned(state.size()-1);p;){
        const auto& node=state[p].paths[index];
        unsigned length=unsigned(Text(tokens_[node.last].text).size()/3);
        if(node.length>=last && node.length-length<=first)return std::pair<unsigned,Id>{length,node.last};
        p=node.pos;index=node.index;
      }
      return found;
    };
    auto a=span(source),b=span(candidates);
    if(a.first>=2 && Reviewed(a.second) && !Reviewed(b.second))return true;
    if(a.first==2 && b.first==2 && gap<.8f &&
       (tokens_[a.second].text&DictionaryFlag))return true;
    return gap<1.8f && a.first>=2 && b.first>a.first &&
           Text(tokens_[source.back().paths[0].last].text).size()>=6 &&
           Text(tokens_[candidates.back().paths[0].last].text).size()==3;
  }
  // The n-gram model receives only complete readings whose syllable count
  // equals the length of a consonant span. Do not mix full-spelling arcs
  // into this graph, or accept a trailing unmatched letter.
  void AddTerms(Choice& best,std::string_view key,std::string_view native,bool allowMixed) const {
    // This narrow, exact-key index has no influence on training, word
    // segmentation, free text, remote votes or any subsequent keystroke.
    const auto pos=LowerBound(terms_,termCount_,key);
    if(pos>=termCount_ || Text(terms_[pos].text)!=key)return;
    const auto mixed=(terms_[pos].weight&0x100)!=0;
    if(mixed && !allowMixed)return;
    if(std::any_of(native.begin(),native.end(),[](unsigned char ch){return ch<128;}))return;
    bool matches=false;
    for(size_t i=0;i<best.terms.size() && pos+i<termCount_;++i){
      const auto& entry=terms_[pos+i];
      if(Text(entry.text)!=key)break;
      best.terms[i]=std::string(Text(entry.word));
      if(native==best.terms[i])matches=true;
    }
    const auto* whole=Find(key);
    const bool exactPinyin=whole && Valid(*whole) && whole->exact;
    const auto length=best.terms[0].size()/3;
    const bool knownNative=matches || (native.size()==3*length && Lookup(native)!=None) ||
                           (mixed && KeepBoundary(native,best.terms[0],true));
    if(knownNative)best.promote=false;
    const bool confident=best.promote && (best.completeToken || best.perSyllable>=-2.8f);
    const bool field=(terms_[pos].weight&0xff)==1;
    const bool single=best.terms[1].empty();
    const bool full=mixed || (key.size()>=4 && (!field || key.size()>=5));
    if(full && single && !exactPinyin && !knownNative && !confident)best.termSlot=0;
    else if(key.size()>=4 && !exactPinyin && !knownNative)best.termSlot=1;
    // A cold local core starting without a base candidate needs a primary
    // word. The regular page ranker will still decide its final position.
    if(native.empty() && best.text.empty()){
      best.text=best.terms[0];best.syllables=unsigned(length);
      best.initials=best.completeToken=true;
    }
  }
  // Only decide whether to show the already winning path. Do not fish
  // through lower-ranked homophones to fill the third slot.
  bool Supported(const std::vector<Column>& rows,unsigned index) const noexcept {
    unsigned gaps=0;
    for(unsigned pos=unsigned(rows.size()-1);pos;){
      const auto& state=rows[pos].paths[index];
      if(state.pos && !state.pair){
        const auto* history=rows[state.pos].paths[state.index].pair;
        if((!history || !Match(triples_,tripleCount_,history->first,history[1].first,state.last)) &&
           ++gaps>=2)return false;
      }
      pos=state.pos;
      index=state.index;
    }
    return true;
  }
  // Rank suffix segmentations before exploring the word graph. A consonant
  // can stand for one initial; a literal requires a single-character reading
  // that contains a vowel. Do not reinterpret any all-literal segmentation.
  template<class Emit> void VariableCuts(std::string_view code,Emit emit) const {
    constexpr unsigned K=3, Max=16;
    const auto n=unsigned(code.size());
    if(n<10 || n>40)return;
    struct Path {
      unsigned char cost=0,width=0,link=0,count=0,literals=0,longs=0;
    };
    struct Node {
      std::array<Path,K> paths{};
      unsigned count=0;
      bool spelled=false;
      void Insert(Path p){
        unsigned at=0;
        while(at<count && paths[at].cost<=p.cost)++at;
        if(at==K)return;
        if(count<K)++count;
        for(unsigned j=count-1;j>at;--j)paths[j]=paths[j-1];
        paths[at]=p;
      }
    };
    std::array<Node,41> suffix{};
    suffix[n].count=1;suffix[n].spelled=true;
    constexpr std::string_view vowels="aeiouv",starts="bpmfdtnlgkhjqxzcsryw";
    for(unsigned at=n;at--;){
      auto& node=suffix[at];
      const bool vowel=vowels.find(code[at])!=vowels.npos;
      for(unsigned w=std::min(6u,n-at);w;--w){
        const auto& tail=suffix[at+w];
        if(!tail.count && !tail.spelled)continue;
        const bool literal=w>1 || vowel;
        auto part=code.substr(at,w);
        if(literal?part.find_first_of(vowels)==part.npos:starts.find(code[at])==starts.npos)continue;
        const auto* r=Find(part);
        if(!r || !Valid(*r))continue;
        if(literal){
          bool one=false;
          for(unsigned i=0;i<r->exact;++i)
            if(arcs_[r->first+i].syllables==1){one=true;break;}
          if(!one)continue;
          node.spelled|=tail.spelled;
        }else if(!r->alias)continue;
        for(unsigned j=0;j<tail.count;++j){
          auto p=tail.paths[j];
          if(p.count>=Max)continue;
          // Prefer compact parses; a lone vowel is possible but can also
          // represent a spurious split of the preceding full syllable.
          p.cost+=3+(!literal?2:w==1?6:0);
          ++p.count;p.literals+=literal;p.longs+=w>1;
          p.width=static_cast<unsigned char>(w);p.link=static_cast<unsigned char>(j);
          node.Insert(p);
        }
      }
    }
    if(suffix[0].spelled)return;
    std::array<unsigned,Max+1> cuts{};
    std::array<bool,Max> literal{};
    unsigned used=0;
    for(unsigned rank=0;rank<suffix[0].count && used<2;++rank){
      const auto& p=suffix[0].paths[rank];
      // A single vowel might be an abbreviation of a longer vowel-initial
      // syllable. Keep the all-literal veto but do not guess this boundary.
      if(p.count<6 || p.longs<2 || p.literals!=p.longs || p.count-p.literals<2)continue;
      if(p.cost>suffix[0].paths[0].cost+3)continue;
      unsigned at=0,link=rank;
      bool repeated=false;
      for(unsigned k=0;k<p.count;++k){
        const auto& edge=suffix[at].paths[link];
        literal[k]=edge.width>1 || vowels.find(code[at])!=vowels.npos;
        if(k && literal[k]==literal[k-1])repeated=true;
        at+=edge.width;link=edge.link;
        cuts[k+1]=at;
      }
      if(!repeated || at!=n)continue;
      ++used;
      emit(unsigned(p.count),cuts,literal);
    }
  }

  // A long, regular mixture can admit many accidental shorter parses. Keep
  // that existing beam intact. Offer one bounded path whose word boundaries
  // also agree with the observed pattern of initials and complete syllables.
  std::string Constrained(std::string_view code,Id previous,const Choice& stable,
                          std::string_view native,std::string_view segmented={}) const {
    constexpr unsigned Limit=32;
    const unsigned n=unsigned(code.size());
    const auto initial=[](char c){return std::string_view("bpmfdtnlgkhjqxzcsryw").find(c)!=std::string_view::npos;};
    if(code.find_first_of("aeiouv")==code.npos){
      // The regular initialism beam already covers strings of up to ten
      // letters. Longer sequences require a confident path to earn a slot.
      if(n<=10 || n>16 || !stable.text.empty() || code.find_first_not_of(code[0])==code.npos)return {};
      auto choice=Initials(code,previous,native);
      if(choice.perSyllable>=-3.f && choice.margin>=1.75f)
        return choice.text;
      return {};
    }
    std::array<unsigned,Limit+1> cut{};
    std::array<const Reading*,Limit> key{};
    std::array<char,Limit> initials{};
    std::string suggestion;
    float maximum=-1e9f;
    unsigned budget=19500,probes=128,parses=0,comparisons=24000;
#ifdef SUPERASSIST_ENGINE_RANK_V3
    bool requireEvidence=false;
#endif
    bool variable=false;
    std::array<bool,Limit> literal{};
    float runner=-1e9f;
    std::string winner;
    const auto solve=[&](unsigned count,bool firstFull){
      if(count<(segmented.empty()?6u:4u) || count>Limit)return;
      ++parses;
      const auto expanded=[&](unsigned k){return variable?literal[k]:((k&1)==0)==firstFull;};
      std::vector<Column> rows(count+1);
      State root;root.last=previous==None?SentenceStart:previous;rows[0].Insert(root);
      for(unsigned pos=0;pos<count;++pos){
        const auto& row=rows[pos];
        if(!row.size)continue;
        const auto extend=[&](const Arc& a,unsigned end){
          if(a.token<=SentenceStart || a.token>=words_)return;
          auto& next=rows[end];
          for(unsigned i=0;i<row.size;++i){
            if(!budget)return;
            --budget;
            auto& parent=row.paths[i];
            const auto* pair=FindPair(parent.last,a.token);
            float p=Probability(parent,a.token,pair);
            if(!pos && previous==None)p=.65f*p+.35f*tokens_[a.token].unigram;
            State child;
            child.last=a.token;child.pair=pair;child.pos=pos;child.index=i;child.length=end;
            child.score=parent.score+.92f*p+.08f*tokens_[a.token].prior+a.penalty;
            next.Insert(child);
          }
        };
        auto single=key[pos];
        const auto begin=expanded(pos)?0u:unsigned(single->exact);
        const auto last=expanded(pos)?unsigned(single->exact):unsigned(single->exact+single->alias);
        for(unsigned j=begin;j<last;++j){
          const auto& a=arcs_[single->first+j];
          if(expanded(pos)?a.syllables==1:(a.syllables&~RelatedFlag)==(InitialFlag|1))extend(a,pos+1);
        }
        for(unsigned end=pos+2;end<=count && end<=pos+6;++end){
          const unsigned width=end-pos;
          {
            auto* r=Find(code.substr(cut[pos],cut[end]-cut[pos]));
            if(r && Valid(*r)){
              unsigned expected=(width+unsigned(expanded(pos)))/2;
              if(variable){
                expected=0;
                for(unsigned k=pos;k<end;++k)expected+=unsigned(expanded(k));
                if(expected==width){
                  for(unsigned j=0;j<r->exact;++j){
                    const auto& a=arcs_[r->first+j];
                    if(a.syllables==width)extend(a,end);
                  }
                }
              }
              for(unsigned j=0;j<r->alias;++j){
                const auto& a=arcs_[r->first+r->exact+j];
                if(a.syllables==(MixedFlag|(expected<<4)|width))extend(a,end);
              }
            }
          }
          auto* r=Find(std::string_view(initials.data()+pos,width));
          if(!r || !r->alias || !Valid(*r))continue;
          for(unsigned j=0;j<r->alias;++j){
            const auto& a=arcs_[r->first+r->exact+j];
            if((a.syllables&~RelatedFlag)!=(InitialFlag|width) || a.token>=words_)continue;
            {
              const auto word=Text(tokens_[a.token].text);
              if(word.size()!=3*width)continue;
              bool ok=true;
              for(unsigned k=pos;k<end && ok;++k){
                if(!expanded(k))continue;
                ok=false;
                const auto* r=key[k];
                for(unsigned l=0;l<r->exact;++l){
                  if(variable && !comparisons){budget=0;return;}
                  if(variable)--comparisons;
                  const auto& c=arcs_[r->first+l];
                  if(c.syllables==1 && c.token<words_ && Text(tokens_[c.token].text)==word.substr(3*(k-pos),3)){
                    ok=true;break;
                  }
                }
              }
              if(!ok)continue;
            }
            extend(a,end);
          }
        }
        if(!budget)return;
      }
      auto& last=rows.back();
      float top=-1e9f;
      for(unsigned i=0;i<last.size;++i){
        auto& s=last.paths[i];
        s.score+=.55f*Probability(s,SentenceEnd,FindPair(s.last,SentenceEnd));
        top=std::max(top,s.score);
      }
      for(unsigned i=0;i<last.size;++i){
        const auto score=last.paths[i].score;
        float normalized=score/(1024.f*(count+.55f));
        if(!segmented.empty() && score==top){
#ifdef SUPERASSIST_ENGINE_RANK_V3
          if(requireEvidence){
            if(!Supported(rows,i))return;
            const auto bestPath=Render(rows,i);
            for(unsigned j=0;j<last.size;++j){
              if(i!=j && score-last.paths[j].score<1536.f && Render(rows,j)!=bestPath)return;
            }
          }
#endif
          maximum=normalized;winner=Render(rows,i);return;
        }
        if(variable && score==top){
          auto path=Render(rows,i);
          if(normalized>=maximum){
            if(path!=winner)runner=maximum;
            winner=std::move(path);
          }else if(path!=winner)runner=std::max(runner,normalized);
        }
        if(score<top || normalized<maximum || normalized < -4.15f)continue;
        auto text=Render(rows,i);
        if(text.size()!=count*3)continue;
        maximum=normalized;
        suggestion.clear();
        if(text==stable.text || text==native || !Supported(rows,i))continue;
        // A lower mean probability needs stronger separation. Only render
        // near competitors so duplicate tokenizations do not veto a phrase.
        auto need=normalized < -3.25f?1.5f:.5f;
        if(variable){
          if(normalized < -4.f)continue;
          const bool sparse=2*std::count(literal.begin(),literal.begin()+count,true)<count;
          need=normalized < -3.5f?2.5f:sparse?1.5f:1.f;
          // An isolated single character across a missing link is unreliable
          // if its own pronunciation is abbreviated.
          bool weak=false;
          for(unsigned at=count,ix=i;at;){
            const auto& x=rows[at].paths[ix];
            const auto& parent=rows[x.pos].paths[x.index];
            if(x.pos && !x.pair && (!parent.pair ||
               !Match(triples_,tripleCount_,parent.pair->first,parent.pair[1].first,x.last))){
              if((at==x.pos+1 && !literal[x.pos]) ||
                 (parent.pos+1==x.pos && !literal[parent.pos]))weak=true;
            }
            at=x.pos;ix=x.index;
          }
          if(weak)continue;
        }
        bool uncertain=false;
        for(unsigned j=0;j<last.size;++j){
          if(i!=j && score-last.paths[j].score<1024.f*need && Render(rows,j)!=text){
            uncertain=true;break;
          }
        }
        if(!uncertain)suggestion=std::move(text);
      }
    };
    const auto walk=[&](const auto& self,unsigned at,unsigned step,bool firstFull)->void{
      if(!probes || !budget || parses>=2)return;
      --probes;
      cut[step]=at;
      if(at==n){solve(step,firstFull);return;}
      if(step>=16)return;
      initials[step]=code[at];
      if(((step&1)==0)==firstFull){
        for(unsigned width=std::min(6u,n-at);width>=2;--width){
          if(at+width<n && !initial(code[at+width]))continue;
          auto* r=Find(code.substr(at,width));
          if(!r || !r->exact || !Valid(*r))continue;
          bool ok=false;
          for(unsigned i=0;i<r->exact;++i)if(arcs_[r->first+i].syllables==1){ok=true;break;}
          if(!ok)continue;
          key[step]=r;self(self,at+width,step+1,firstFull);
        }
      }else if(initial(code[at])){
        auto* r=Find(code.substr(at,1));
        if(!r || !r->alias || !Valid(*r))return;
        key[step]=r;self(self,at+1,step+1,firstFull);
      }
    };
    // Rime has already segmented the actual keystrokes. Run exactly one
    // constrained beam for this path, without enumerating possible cuts.
    if(!segmented.empty()){
      unsigned count=0,at=0,shorts=0;
      for(size_t i=0;i<segmented.size();){
        const size_t start=i;
        while(i<segmented.size() && segmented[i]!=' ')++i;
        auto part=segmented.substr(start,i-start);
        if(i<segmented.size())++i;
        if(part.empty() || count>=Limit || part.size()>6 || code.substr(at,part.size())!=part)return {};
        const auto* r=Find(part);
        if(!r || !Valid(*r))return {};
        bool full=part.size()>1 || !initial(part.front());
        if(full?!r->exact:!r->alias)return {};
        initials[count]=part.front();literal[count]=full;key[count]=r;
        if(!full)++shorts;
        at+=unsigned(part.size());cut[++count]=at;
      }
      if(at!=n || !shorts)return {};
#ifdef SUPERASSIST_ENGINE_RANK_V3
      const bool sparse=2*shorts>count || (count>=6 && 2*shorts==count) || n<10;
      if(sparse && (count<3 || count>10 || shorts>=count))return {};
      // An unanchored run at the end has no right-hand pronunciation
      // evidence. Let the general mixed decoder rank such abbreviations.
      if(sparse && count>=3 && !literal[count-1] && !literal[count-2] && !literal[count-3])return {};
      requireEvidence=sparse;
#else
      if(2*shorts>count || (count>=6 && 2*shorts==count))return {};
#endif
      variable=true;
      solve(count,false);
#ifdef SUPERASSIST_ENGINE_RANK_V3
      if(sparse && maximum < -3.45f)return {};
#endif
      if(!budget || winner.size()!=count*3 || maximum < -4.65f)return {};
      return winner;
    }
    walk(walk,0,0,true);
    walk(walk,0,0,false);
    if(!parses && probes && budget){
      variable=true;
      VariableCuts(code,[&](unsigned count,const auto& offsets,const auto& mask){
        if(!budget)return;
        std::copy_n(offsets.begin(),count+1,cut.begin());std::copy_n(mask.begin(),count,literal.begin());
        for(unsigned j=0;j<count;++j){
          initials[j]=code[cut[j]];
          key[j]=Find(code.substr(cut[j],cut[j+1]-cut[j]));
          if(!key[j] || !Valid(*key[j]))return;
        }
        solve(count,false);
      });
      if(!budget || maximum-runner<.12f)suggestion.clear();
    }
    return suggestion;
  }
  Choice Mixed(std::string_view code,Id previous,std::string_view native,Choice fallback) const {
    const unsigned n=unsigned(code.size());
    std::vector<Column> state(n+1);
    State root;root.last=previous==None?SentenceStart:previous;
    state[0].Insert(root);
    unsigned budget=24000;
    for(unsigned pos=0;pos<n;++pos){
      const auto& row=state[pos];
      if(!row.size)continue;
      for(unsigned end=pos+1;end<=n && end<=pos+MaxWord;++end){
        const auto width=end-pos;
        const auto* r=Find(code.substr(pos,width));
        if(!r || !Valid(*r))continue;
        auto& next=state[end];
        for(unsigned j=0;j<r->exact+r->alias;++j){
          const auto& a=arcs_[r->first+j];
          if(a.token<=SentenceStart || a.token>=words_)continue;
          unsigned initial=0,full=0;
          if(j<r->exact){
            if(!a.syllables || a.syllables>8 || width==1)continue;
            full=a.syllables;
          }else if((a.syllables&~RelatedFlag)==(InitialFlag|width)){
            initial=width;
          }else if((a.syllables&0xff00)==MixedFlag){
            const auto count=unsigned(a.syllables&15);
            full=(a.syllables>>4)&15;
            if(count<2 || count>5 || !full || full>=count || width<=count)continue;
            initial=count-full;
          }else if(a.syllables>=2 && a.syllables<=8 && a.syllables<width && Reviewed(a.token)){
            full=1;initial=a.syllables-1;
          }else continue;
          for(unsigned i=0;i<row.size;++i){
            if(!budget--)return fallback;
            const auto& parent=row.paths[i];
            const auto* pair=FindPair(parent.last,a.token);
            float value=Probability(parent,a.token,pair);
            if(parent.last==SentenceStart)value=.65f*value+.35f*tokens_[a.token].unigram;
            State child;
            child.last=a.token;child.pair=pair;
            child.full=static_cast<unsigned short>(parent.full+full);
            child.shortened=static_cast<unsigned short>(parent.shortened+initial);
            child.length=child.full+child.shortened;
            child.pos=pos;child.index=i;
            child.score=parent.score+.92f*value+.08f*tokens_[a.token].prior+a.penalty-500.f*initial;
            next.Insert(child);
          }
        }
      }
    }
    auto& last=state.back();
    if(!last.size)return fallback;
    for(unsigned i=0;i<last.size;++i){
      auto& tail=last.paths[i];
      tail.score+=.55f*Probability(tail,SentenceEnd,FindPair(tail.last,SentenceEnd));
    }
    std::sort(last.paths.begin(),last.paths.begin()+last.size,
              [](const State& a,const State& b){
                if(a.score!=b.score)return a.score>b.score;
                if(a.last!=b.last)return a.last<b.last;
                if(a.pos!=b.pos)return a.pos<b.pos;
                return a.index<b.index;
              });
    const auto& best=last.paths[0];
    if(!best.full || !best.shortened || best.length<3 || best.length>14)return fallback;
    Choice choice;
    choice.text=Render(state,0);
    if(choice.text.size()!=3*best.length)return fallback;
    choice.syllables=best.length;
    choice.margin=12;
    choice.completeToken=best.pos==0;
    choice.perSyllable=(best.score+500.f*best.shortened)/1024/(best.length+.55f);
    if(!choice.completeToken && choice.perSyllable < -4.3f)return fallback;
    // Short, singly expanded runs are especially ambiguous with English.
    // A rare complete dictionary match alone must not win that contest.
    if(n<=6 && !Reviewed(best.last) && (best.full<2 || choice.completeToken) &&
       choice.perSyllable < -3.1f)return fallback;
    if(n<=5 && !choice.completeToken && choice.perSyllable < -3.1f)return fallback;
    for(unsigned j=1;j<last.size;++j){
      auto other=Render(state,j);
      if(other==choice.text || other.size()!=choice.text.size())continue;
      choice.margin=(best.score-last.paths[j].score)/1024;
      if(choice.margin<3.5f)choice.alternate=std::move(other);
      break;
    }
    const bool commonNative=(Lookup(native)!=None && native.size()>=choice.text.size()) ||
                            KeepBoundary(native,choice.text,true);
    const bool brief=n<=5 && best.full==1 && !choice.completeToken;
    choice.promote=!commonNative && (choice.completeToken ||
            (choice.perSyllable>=-3.65f &&
             (brief?choice.margin>=2.f:(choice.margin>=.6f || choice.perSyllable>=-3.f))));
    if(fallback.text!=choice.text)choice.retained=std::move(fallback.text);
    return choice;
  }
  Choice Initials(std::string_view code,Id previous,std::string_view native,bool vowel=false) const {
    const auto n=unsigned(code.size());
    std::vector<Column> state(n+1);
    State root;root.last=previous==None?SentenceStart:previous;state[0].Insert(root);
    unsigned budget=16000;
    for(unsigned pos=0;pos<n;++pos){
      auto& row=state[pos];
      if(!row.size)continue;
      for(unsigned end=pos+1;end<=n && end<=pos+8;++end){
        auto& next=state[end];
        bool spent=false;
        const auto extend=[&](const Arc& a){
          if(a.token<=SentenceStart || a.token>=words_)return;
          for(unsigned i=0;i<row.size;++i){
            if(!budget){spent=true;return;}
            --budget;
            const auto& parent=row.paths[i];
            const auto* pair=FindPair(parent.last,a.token);
            float value=Probability(parent,a.token,pair);
            if(parent.last==SentenceStart)value=.65f*value+.35f*tokens_[a.token].unigram;
            State child;
            child.last=a.token;child.pair=pair;
            child.length=end;child.pos=pos;child.index=i;
            child.score=parent.score+.92f*value+.08f*tokens_[a.token].prior+a.penalty;
            next.Insert(child);
          }
        };
        auto part=code.substr(pos,end-pos);
        const bool contains=vowel && part.find_first_of("aeo")!=part.npos;
        if(contains && part.size()==1){
          constexpr std::string_view roots[]={"a","ai","an","ang","ao","e","ei","en","eng","er","o","ou"};
          for(auto full:roots){
            if(full[0]!=part[0])continue;
            auto* r=Find(full);if(!r || !Valid(*r))continue;
            for(unsigned j=0;j<r->exact;++j){
              const auto& a=arcs_[r->first+j];
              if(a.syllables==1 && a.token<words_ && tokens_[a.token].unigram>=-15000 && a.penalty>=-1200)extend(a);
            }
          }
        }else{
          auto* key=Find(part);
          if(!key || !key->alias || !Valid(*key))continue;
          for(unsigned j=0;j<key->alias;++j){
            const auto& a=arcs_[key->first+key->exact+j];
            if(contains?a.syllables==end-pos:(a.syllables&~RelatedFlag)==((end-pos)|InitialFlag))extend(a);
          }
        }
        if(spent)return {};
      }
    }
    auto& last=state.back();
    if(!last.size)return {};
    for(unsigned i=0;i<last.size;++i){
      auto& tail=last.paths[i];
      tail.score+=.55f*Probability(tail,SentenceEnd,FindPair(tail.last,SentenceEnd));
    }
    std::sort(last.paths.begin(),last.paths.begin()+last.size,
              [](const State& a,const State& b){
                if(a.score!=b.score)return a.score>b.score;
                if(a.last!=b.last)return a.last<b.last;
                if(a.pos!=b.pos)return a.pos<b.pos;
                return a.index<b.index;
              });
    const auto& best=last.paths[0];
    Choice choice;
    if(n>10 && !Supported(state,0))return {};
    choice.text=Render(state,0);
    if(choice.text.size()!=3*n)return {};
    choice.syllables=n;
    choice.margin=12;
    choice.initials=true;
    choice.completeToken=best.pos==0;
    choice.perSyllable=best.score/1024/(n+.55f);
    for(unsigned j=1;j<last.size;++j){
      auto other=Render(state,j);
      if(other==choice.text || other.size()!=3*n)continue;
      choice.margin=(best.score-last.paths[j].score)/1024;
      if(choice.margin<3.5f)choice.alternate=std::move(other);
      break;
    }
    if(vowel){
      // The single-vowel fallback must have both independent support and
      // a substantial margin over other equal-length readings.
      if(!Supported(state,0) || choice.perSyllable < -3.6f || choice.margin<1.5f)return {};
      if(n==4 && !best.pair)return {};
      return choice;
    }
    const auto original=Lookup(native);
    const bool protectedWord=original!=None && native.size()==3*n;
    const bool reviewed=choice.completeToken && Reviewed(best.last);
    // Avoid displacing confident, complete dictionary words with a weak
    // conversational guess. Strong sentence boundaries can still win.
    if(protectedWord && !choice.completeToken && (tokens_[original].text&DictionaryFlag))
      choice.promote=choice.margin>=2.5f && choice.perSyllable>=-2.9f;
    else if(reviewed)choice.promote=!protectedWord || choice.margin>=1.5f;
    else if(protectedWord)
      choice.promote=(choice.margin>=1.5f && choice.perSyllable>=-3.5f) || choice.perSyllable>=-3.0f;
    else
      choice.promote=(native.size()<3*n && choice.completeToken) ||
                     (choice.completeToken && choice.perSyllable>=-3.5f) ||
                     (choice.margin>=.65f && choice.perSyllable>=-3.6f);
    auto* whole=Find(code);
    auto prior=Alias(code,whole,previous);
    if(prior.text!=choice.text)choice.retained=std::move(prior.text);
    if(whole && Valid(*whole)){
      for(unsigned i=0;i<whole->alias;++i){
        const auto& arc=arcs_[whole->first+whole->exact+i];
        if((arc.syllables&~RelatedFlag)!=(n|InitialFlag) || arc.token>=words_)continue;
        bool known=Reviewed(arc.token);
        if(!known && ((arc.syllables&RelatedFlag)==0 || !choice.lexical.empty()))continue;
        auto term=Text(tokens_[arc.token].text);
        if(term.size()==3*n && term!=choice.text)choice.lexical=std::string(term);
        if(known)break;
      }
    }
    return choice;
  }
  Choice Alias(std::string_view code,const Reading* key,Id previous) const {
    if(!key || !Valid(*key) || !key->alias || code.size()<3)return {};
    Id which=None;
    float best=-1e7f;
    for(unsigned i=0;i<key->alias;++i){
      auto& arc=arcs_[key->first+key->exact+i];
      if(arc.token<=SentenceStart || arc.token>=words_ || arc.syllables<2 || arc.syllables>8)continue;
      State h;
      h.last=previous;
      float score=Probability(h,arc.token,FindPair(previous,arc.token))+arc.penalty;
      if(score>best){best=score;which=arc.token;}
    }
    if(which==None)return {};
    const auto word=Text(tokens_[which].text);
    return {std::string(word),unsigned(word.size()/3),false};
  }
  Choice Continue(Id previous,const Reading& key) const {
    const auto prefix=Text(tokens_[previous].text);
    if(prefix.empty() || prefix.size()>12)return {};
    float best=-100.f,second=-100.f;
    Id winner=None;
    for(unsigned i=0;i<key.exact;++i){
      const auto& arc=arcs_[key.first+i];
      if(arc.token<=SentenceStart || arc.token>=words_ || arc.penalty< -2048 || arc.syllables>3)continue;
      const auto suffix=Text(tokens_[arc.token].text);
      if(suffix.empty() || suffix.size()!=arc.syllables*3)continue;
      std::array<char,24> joined{};
      std::memcpy(joined.data(),prefix.data(),prefix.size());
      std::memcpy(joined.data()+prefix.size(),suffix.data(),suffix.size());
      auto id=Lookup(std::string_view(joined.data(),prefix.size()+suffix.size()));
      if(id==None)continue;
      const auto& entry=tokens_[id];
      const float score=(.65f*entry.unigram+.35f*entry.prior+arc.penalty)/1024.f;
      if(score>best){second=best;best=score;winner=arc.token;}
      else if(arc.token!=winner && score>second)second=score;
    }
    if(winner==None || best< -12.0f || best-second<.9f)return {};
    auto text=Text(tokens_[winner].text);
    return {std::string(text),unsigned(text.size()/3),true,std::min(12.f,best-second)};
  }
};

inline void Place(std::vector<std::string>& words,std::vector<size_t>& slots,
                  const std::string& word,size_t target) {
  if(word.empty() || words.empty() || words.size()!=slots.size())return;
  auto found=std::find(words.begin(),words.end(),word);
  target=std::min(target,words.size());
  if(found!=words.end()){
    auto index=size_t(found-words.begin());
    if(index<=target)return;
    std::rotate(words.begin()+target,found,found+1);
    std::rotate(slots.begin()+target,slots.begin()+index,slots.begin()+index+1);
  }else if(words.size()<9){
    words.insert(words.begin()+target,word);
    slots.insert(slots.begin()+target,Synthetic);
  }
}
inline void Suggest(std::vector<std::string>& words,std::vector<size_t>& slots,
                    const std::string& word,bool first) {
  Place(words,slots,word,first?0u:1u);
}

inline void Apply(std::vector<std::string>& words,std::vector<size_t>& slots,
                  const Choice& choice) {
  bool preserveSecond=choice.initials && !choice.promote && !choice.completeToken &&
                      words.size()>1 && words[1].size()==choice.text.size();
  Place(words,slots,choice.text,choice.promote?0u:preserveSecond?2u:1u);
  if(!words.empty() && words.size()==slots.size()){
    size_t target=std::min<size_t>(preserveSecond?3:2,words.size());
    if(words.front()==choice.text && words.size()>1 && words[1].size()<choice.text.size())target=1;
    for(const auto* text:{&choice.lexical,&choice.retained,&choice.alternate}){
      if(text->empty() || words.size()>=8)continue;
      if(text==&choice.alternate){
        while(target<3 && target<words.size() && words[target].size()>=choice.text.size())++target;
      }
      auto it=std::find(words.begin(),words.end(),*text);
      if(it==words.end()){
        words.insert(words.begin()+target,*text);
        slots.insert(slots.begin()+target,Synthetic);
        ++target;
      }else if(text!=&choice.alternate && size_t(it-words.begin())>=target){
        Place(words,slots,*text,target);
        ++target;
      }
    }
    if(!choice.terms[0].empty()){
      // Short keys are ambiguous. Keep the established lead, and leave a
      // complete lexical candidate beside a complementary industry term.
      size_t position=choice.termSlot;
      if(position==2 && words.size()>=3){
        if(words[2]==choice.lexical || (choice.completeToken && words[2]==choice.text))
          Place(words,slots,words[2],1);
      }
      for(const auto& term:choice.terms){
        if(term.empty())break;
        auto item=std::find(words.begin(),words.end(),term);
        if(item==words.end() && words.size()>=8){
          // Supplementary candidates may trade positions within their
          // three slots. Never evict or fabricate a native index. Keep a
          // ninth slot free for an explicit, allowlisted personal choice.
          size_t i=words.size();
          while(i){
            --i;
            if(slots[i]==Synthetic &&
               std::find(choice.terms.begin(),choice.terms.end(),words[i])==choice.terms.end())break;
          }
          if(slots[i]!=Synthetic ||
             std::find(choice.terms.begin(),choice.terms.end(),words[i])!=choice.terms.end())continue;
          words.erase(words.begin()+i);slots.erase(slots.begin()+i);
        }
        Place(words,slots,term,position++);
      }
    }
    if(!choice.continuation.empty() && words.size()>=2 && words.size()<8 &&
       std::find(words.begin(),words.end(),choice.continuation)==words.end())
      Place(words,slots,choice.continuation,2);
  }
}

#if defined(_WIN32) && !defined(SUPERASSIST_MODEL_STANDALONE)
class MappedModel final {
  struct Handle {
    HANDLE h=nullptr;
    ~Handle(){if(h && h!=INVALID_HANDLE_VALUE)CloseHandle(h);}
  };
  static bool Verified(const void* data,DWORD length,const BYTE (&expected)[32]) noexcept {
    HCRYPTPROV provider=0;HCRYPTHASH hash=0;
    BYTE actual[32]{};DWORD size=sizeof(actual);
    bool ok=CryptAcquireContextW(&provider,nullptr,nullptr,PROV_RSA_AES,CRYPT_VERIFYCONTEXT) &&
       CryptCreateHash(provider,CALG_SHA_256,0,0,&hash) &&
       CryptHashData(hash,static_cast<const BYTE*>(data),length,0) &&
       CryptGetHashParam(hash,HP_HASHVAL,actual,&size,0) &&
       size==sizeof(expected) && std::memcmp(actual,expected,size)==0;
    if(hash)CryptDestroyHash(hash);
    if(provider)CryptReleaseContext(provider,0);
    return ok;
  }
  struct View {
    const BYTE* data=nullptr;
    void Reset() noexcept { if(data)UnmapViewOfFile(data); data=nullptr; }
    ~View(){ Reset(); }
    bool Open(const std::filesystem::path& path,DWORD length,const BYTE (&sha)[32]) noexcept {
      Handle source{CreateFileW(path.c_str(),GENERIC_READ,FILE_SHARE_READ|FILE_SHARE_DELETE,
          nullptr,OPEN_EXISTING,FILE_FLAG_OPEN_REPARSE_POINT,nullptr)};
      if(source.h==INVALID_HANDLE_VALUE)return false;
      BY_HANDLE_FILE_INFORMATION meta{};
      if(!GetFileInformationByHandle(source.h,&meta) || meta.nFileSizeHigh ||
         meta.nFileSizeLow!=length || meta.nNumberOfLinks!=1 ||
         (meta.dwFileAttributes&(FILE_ATTRIBUTE_DIRECTORY|FILE_ATTRIBUTE_REPARSE_POINT)))return false;
      Handle mapping{CreateFileMappingW(source.h,nullptr,PAGE_READONLY,0,0,nullptr)};
      if(!mapping.h)return false;
      data=static_cast<const BYTE*>(MapViewOfFile(mapping.h,FILE_MAP_READ,0,0,length));
      if(data && Verified(data,length,sha))return true;
      Reset();
      return false;
    }
  } index_,context_;

  bool OpenLocal(const std::filesystem::path& home){
    // Previously installed data only. The public build does not contain
    // either blob and uses its bundled index if one is absent or invalid.
    static constexpr DWORD indexSize=26167990,contextSize=6483800;
    static constexpr BYTE indexSha[32]={
      0xc7,0x66,0xb7,0xb3,0x6d,0x34,0xe1,0x74,0x6a,0xe2,0x96,0x70,0xec,0xd2,0xa0,0x7c,
      0xc6,0x76,0xc0,0x61,0x80,0xd9,0x35,0x76,0x34,0xbe,0xce,0x8e,0x4b,0xa0,0xd7,0xf4};
    static constexpr BYTE contextSha[32]={
      0x1c,0x38,0x2f,0x76,0x11,0x27,0xc7,0x29,0xbd,0x71,0x82,0xd8,0xad,0xd6,0x6b,0xa8,
      0xdf,0x5c,0xd1,0x5c,0x73,0x8a,0x1f,0x9c,0x4e,0x63,0x15,0x06,0x6d,0x8a,0x58,0xe6};
    if(!index_.Open(home/L"SuperAssist.Local.1127.bin",indexSize,indexSha))return false;
    if(context_.Open(home/L"SuperAssist.Local.Context.1127.bin",contextSize,contextSha)){
      Model local(index_.data,indexSize);
      if(local.Ready()){
        local.context_={context_.data,contextSize/8};
        model=local;
        return true;
      }
    }
    index_.Reset();
    context_.Reset();
    return false;
  }
  void Open(){
    static const int anchor=1127;
    MEMORY_BASIC_INFORMATION info{};
    if(!VirtualQuery(&anchor,&info,sizeof(info)))return;
    auto module=static_cast<HMODULE>(info.AllocationBase);
    wchar_t file[1024]{};
    DWORD n=GetModuleFileNameW(module,file,1024);
    if(!n || n>=1024)return;
    const auto home=std::filesystem::path(file).parent_path();
    if(!home.is_absolute() || home.root_name().native().size()!=2 ||
       GetDriveTypeW(home.root_path().c_str())!=DRIVE_FIXED)return;
    auto current=home.root_path();
    for(const auto& part:home.relative_path()){
      current/=part;
      const DWORD attrs=GetFileAttributesW(current.c_str());
      if(attrs==INVALID_FILE_ATTRIBUTES || !(attrs&FILE_ATTRIBUTE_DIRECTORY) ||
         (attrs&FILE_ATTRIBUTE_REPARSE_POINT))return;
    }
    // Never mix token IDs across different models.
    if(OpenLocal(LocalAssetsDirectory(home)))return;
    if(index_.Open(home/modelFile,modelSize,modelSha))
      model=Model(index_.data,modelSize);
  }
 public:
  Model model;
  MappedModel() noexcept {try{Open();}catch(...){}}
  MappedModel(const MappedModel&)=delete;
  MappedModel& operator=(const MappedModel&)=delete;
};
namespace loader {
inline std::atomic<unsigned> stage{0};
inline std::atomic<const Model*> published{nullptr};
inline DWORD WINAPI Load(void* self) noexcept {
  static const MappedModel file;
  published.store(&file.model,std::memory_order_release);
  stage.store(2,std::memory_order_release);
  if(self && self!=GetModuleHandleW(nullptr))FreeLibraryAndExitThread(static_cast<HMODULE>(self),0);
  return 0;
}
}
inline void Prepare() noexcept {
  if(loader::stage.load(std::memory_order_acquire))return;
  unsigned empty=0;
  if(!loader::stage.compare_exchange_strong(empty,1))return;
  HMODULE module=nullptr;
  if(GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS,
       reinterpret_cast<LPCWSTR>(&loader::stage),&module)){
    HANDLE thread=CreateThread(nullptr,0,&loader::Load,module,0,nullptr);
    if(thread){CloseHandle(thread);return;}
    if(module!=GetModuleHandleW(nullptr))FreeLibrary(module);
  }
  loader::stage.store(2,std::memory_order_release);
}
inline const Model& Builtin() noexcept {
  static const Model empty;
  const auto* model=loader::published.load(std::memory_order_acquire);
  return model?*model:empty;
}
#if defined(SUPERASSIST_HABIT_TEST_ONLY)
inline bool WaitForIsolatedTest() noexcept {
  Prepare();
  const auto start=GetTickCount64();
  while(loader::stage.load(std::memory_order_acquire)==1 && GetTickCount64()-start<30000)Sleep(1);
  return Builtin().Ready();
}
#endif
#endif
}
