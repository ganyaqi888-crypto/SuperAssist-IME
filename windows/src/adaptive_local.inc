// Included inside intel, only in the private server. Use immutable snapshots,
// never rescan a directory, persist a keystroke stream or invent a spelling.
inline bool RepeatedOmission(Store& store,const std::string& code,const std::string& text){
  const auto history=store.corrections();
  if(history->size()<2 || code.size()>10 || text.size()<6)return false;
  const auto& model=smart::Builtin();
  using Search=smart::CorrectionSearch;
  // Require the same two surrounding keys in two distinct corrected words.
  unsigned attempts=0;
  for(size_t i=1;i<code.size();++i){
    const auto pair=code.substr(i-1,2);
    std::array<const CorrPair*,12> refs{};unsigned n=0,rows=0;
    for(const auto& row:*history){
      if(++rows>96 || n==refs.size())break;
      if(row.wrong!=code && row.right!=text && row.wrong.size()<=16 &&
         row.wrong.find(pair)!=std::string::npos)refs[n++]=&row;
    }
    if(n<2)continue;
    for(char c:std::string_view("uiahgnoe")){
      if(++attempts>40)return false;
      auto key=code;key.insert(i,1,c);
      if(!Search::Spells(model,key,text))continue;
      const CorrPair* first=nullptr;
      for(unsigned k=0;k<n;++k){
        const auto& row=*refs[k];
        if(first && (first->right==row.right || first->wrong==row.wrong))continue;
        auto alt=row.wrong;alt.insert(alt.find(pair)+1,1,c);
        if(Search::Spells(model,alt,row.right) && !Search::Exact(model,row.wrong)){
          if(first)return true;
          first=&row;
        }
      }
    }
  }
  return false;
}

// Align typed initials to actual syllables in a confirmed phrase. At most
// four abbreviations and one missing non-initial key. The first and final
// syllables must be intact. No synthetic spelling is decoded or stored.
inline bool MatchesReading(std::string_view full,std::string_view typed,
                           const smart::CorrectionSearch::Parse& parsed) {
  // State [consumed][missed] is the minimum abbreviation count, plus one.
  // A lower count dominates a higher count with the same remaining suffix.
  using State=std::array<std::array<unsigned char,2>,smart::CorrectionSearch::MaxLetters+1>;
  State state{};
  state[0][0]=1;
  for(unsigned k=0;k<parsed.count;++k) {
    const auto syllable=full.substr(parsed.at[k],parsed.at[k+1]-parsed.at[k]);
    const bool internal=k && k+1<parsed.count;
    State next{};
    bool advanced=false;
    for(size_t i=k;i<=parsed.at[k] && i<typed.size();++i) {
      if(typed[i]!=syllable.front() || !(state[i][0] || state[i][1]))continue;
      const auto rest=typed.substr(i);
      const auto push=[&](size_t length,unsigned miss,unsigned char value) {
        auto& entry=next[i+length][miss];
        if(!entry || entry>value)entry=value;
        advanced=true;
      };
      for(unsigned missed=0;missed<2;++missed) {
        const auto count=state[i][missed];
        if(!count)continue;
        if(rest.substr(0,syllable.size())==syllable)push(syllable.size(),missed,count);
        if(!internal)continue;
        if(count<=4 && syllable.size()>1)push(1,missed,count+1);
        if(missed || syllable.size()<3 || rest.size()+1<syllable.size())continue;
        // Repeated letters can place a deletion at either end of a run.
        size_t j=1;
        while(j+1<syllable.size() && rest[j]==syllable[j])++j;
        if(rest.substr(j,syllable.size()-j-1)==syllable.substr(j+1))
          push(syllable.size()-1,1,count);
      }
    }
    if(!advanced)return false;
    state=next;
  }
  if(state[typed.size()][1])return true;
  // Several initials alone give weaker evidence; require an intact
  // two-syllable ending before we offer this reading.
  if(!state[typed.size()][0] || parsed.count<2)return false;
  const auto ending=full.substr(parsed.at[parsed.count-2]);
  return typed.size()>=ending.size() && typed.substr(typed.size()-ending.size())==ending;
}

inline std::wstring JointReading(const ConfirmedIndex& history,const std::string& code){
  using Search=smart::CorrectionSearch;
  if(code.size()<13 || code.size()>Search::MaxLetters-2 || !IsLowerCode(code))return {};
  unsigned visits=0,parses=0;
  std::string answer;
  for(size_t extra=2;extra<=14 && code.size()+extra<=Search::MaxLetters;++extra){
    for(const auto& row:history.buckets[code.size()+extra]){
      if(++visits>384)return {};
      if(row.text.size()<18 || row.code.compare(0,2,code,0,2) ||
         row.code.compare(row.code.size()-3,3,code,code.size()-3,3))continue;
      if(++parses>32)return {};
      const auto full=Search::ParseFull(row.code);
      if(!full || full.count*3!=row.text.size() || full.single ||
         !MatchesReading(row.code,code,full))continue;
      if(!answer.empty() && answer!=row.text)return {};
      answer=row.text;
    }
  }
  return Widen(answer);
}

// A prefix is never trained as the complete phrase. Only offer one explicit
// completion if four complete syllables and their Han text agree and the
// stored continuation is unique. Leave the first three candidates alone.
inline std::wstring PersonalContinuation(const ConfirmedIndex& memory,
                                         const std::string& code,const std::wstring& lead){
  using Search=smart::CorrectionSearch;
  if(code.size()<10 || code.size()+4>Search::MaxLetters || lead.size()<4 ||
     lead.size()>14 || !IsCjkWord(lead) || smart::LatinCode(code))return {};
  const auto base=Narrow(lead);
  if(Search::Sensitive(code,base))return {};
  const auto prefix=Search::ParseFull(code);
  if(!prefix || prefix.count!=lead.size() || prefix.single)return {};
  unsigned visits=0;
  std::string answer;
  for(size_t size=code.size()+4;size<=Search::MaxLetters;++size){
    for(const auto& row:memory.buckets[size]){
      if(++visits>384)return {};
      if(row.code.compare(0,code.size(),code) || row.text.compare(0,base.size(),base))continue;
      if(!answer.empty() && answer!=row.text)return {};
      const auto full=Search::ParseFull(row.code);
      if(!full || full.count<lead.size()+2 || full.at[lead.size()]!=code.size() ||
         full.count*3!=row.text.size() || Search::Sensitive(row.code,row.text) ||
         !AcceptableCompletion(base,row.text.substr(base.size())))return {};
      answer=row.text;
    }
  }
  return Widen(answer);
}
// One shortened or damaged syllable, or both in a long confirmed phrase.
// Exact whole-code and exact span matches have already won. Never replace
// text outside the aligned span. Ambiguity suppresses the suggestion.
inline std::wstring RecallSpan(const ConfirmedIndex& memory,const std::string& code,
                              const std::wstring& parts,const std::wstring& lead){
  if(code.size()<9 || lead.size()<4 || lead.size()>24)return {};
  auto joint=JointReading(memory,code);
  if(!joint.empty() && IsCjkWord(joint))return joint==lead?std::wstring{}:joint;
  std::array<size_t,25> cut{};size_t n=0,j=0;
  for(wchar_t c:parts){
    if(c==' '){if(n>=23 || j==cut[n])return {};cut[++n]=j;}
    else if(j>=code.size() || code[j++]!=c)return {};
  }
  if(j!=code.size() || ++n!=lead.size())return {};
  cut[n]=j;
  unsigned visits=0;
  for(size_t len=std::min<size_t>(n,12);len>=3;--len){
    std::wstring best;
    for(size_t pos=0;pos+len<=n;++pos){
      const size_t bytes=cut[pos+len]-cut[pos];
      if(bytes<7 || bytes>=smart::CorrectionSearch::MaxLetters)continue;
      for(size_t add=1;add<=(len>=6?6u:5u) && bytes+add<=smart::CorrectionSearch::MaxLetters;++add){
        for(const auto& row:memory.buckets[bytes+add]){
          if(++visits>384)return {};
          if(row.text.size()!=3*len || row.code[0]!=code[cut[pos]])continue;
          auto full=smart::CorrectionSearch::ParseFull(row.code);
          if(!full || full.count!=len)continue;
          unsigned differences=0,initials=0;bool ok=true;
          for(size_t k=0;k<len;++k){
            auto want=std::string_view(row.code).substr(full.at[k],full.at[k+1]-full.at[k]);
            auto got=std::string_view(code).substr(cut[pos+k],cut[pos+k+1]-cut[pos+k]);
            if(want==got)continue;
            if(++differences>(len>=6?2u:1u) || got.empty() || got.front()!=want.front() || k+1==len){ok=false;break;}
            if(got.size()==1){++initials;continue;}
            size_t x=1;while(x<got.size() && got[x]==want[x])++x;
            if(want.size()!=got.size()+1 || want.substr(x+1)!=got.substr(x)){ok=false;break;}
          }
          if(!ok || !differences || (differences==2 && initials!=1))continue;
          auto word=Widen(row.text);
          if(word.size()!=len || !IsCjkWord(word))continue;
          auto result=lead;result.replace(pos,len,word);
          if(!best.empty() && result!=best)return {};
          best=std::move(result);
        }
      }
    }
    if(!best.empty())return best==lead?std::wstring{}:best;
  }
  return {};
}

// Only reorder existing exact homophones, never a dictionary override,
// a synthetic pin or a continuation from a different focus.
inline size_t ContextPick(Store& store,unsigned previous,const std::string& code,
                          const std::vector<std::wstring>& page,const std::vector<size_t>& slots){
  const auto& m=smart::Builtin();
  auto before=m.ContextWord(previous);
  if(before.empty() || page.size()<2 || smart::CorrectionSearch::Sensitive(code,Narrow(page.front())) || slots.front()>=smart::Synthetic-16 ||
     !smart::CorrectionSearch::Spells(m,code,Narrow(page.front())))return 0;
  auto rows=store.personal();
  uint64_t high=0,next=0;size_t winner=0,seen=0;
  for(const auto& row:*rows){
    if(++seen>512)break;
    if(row.prev!=before || row.next.size()<6 || smart::CorrectionSearch::Sensitive(code,row.next))continue;
    for(size_t i=0;i<page.size() && i<6;++i){
      if(slots[i]>=smart::Synthetic-16 || row.next!=Narrow(page[i]) ||
         !smart::CorrectionSearch::Spells(m,code,row.next))continue;
      if(row.count>high){next=high;high=row.count;winner=i;}
      else if(row.count>next)next=row.count;
    }
  }
  return high>=3 && next<=high/2 ? winner:0;
}
