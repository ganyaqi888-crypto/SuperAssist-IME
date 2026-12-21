#pragma once
#include "smart_pinyin.h"
#include "phonetic_graph.h"
#include <chrono>

namespace superassist::recovery::smart {
// A suggestion is never a selectable native slot. It uses the same bounded
// cancellation path as other synthetic candidates, without any learning.
constexpr size_t RepairSlot=Synthetic-1;

struct CorrectionSearch {
  static constexpr unsigned MaxLetters=44, MaxSyllables=16, Width=3;
  struct Parse {
    unsigned count=0,single=0;
    std::array<unsigned char,MaxSyllables+1> at{};
    explicit operator bool()const noexcept{return count>0;}
  };
  struct Hit {
    std::string text;
    float score=-10000,mean=-10000,gap=0;
    unsigned syllables=0,linked=0,single=0;
    bool swapped=false;
  };
  struct Result {
    Hit first{},second{};
    unsigned visible=0;
#ifdef SUPERASSIST_TYPO_DIAGNOSTIC
    Hit original{};
    unsigned attempts=0,work=0;
#endif
  };
  static Parse ParseFull(std::string_view key) noexcept {
    // Acyclic segmentation on the original model's 411 vowel-bearing
    // syllables. Prefer fewer syllables and fewer isolated vowels on ties.
    const auto& graph=phonetic::graph;
    std::array<unsigned char,MaxLetters+2> cost{},back{};
    if(key.size()>MaxLetters+1 || key.empty())return {};
    cost[0]=1;
    for(unsigned pos=0;pos<key.size();++pos){
      if(!cost[pos])continue;
      unsigned id=graph.root;
      for(unsigned end=pos;end<key.size() && end-pos<6;++end){
        const auto index=unsigned(key[end]-'a');
        if(index>=26)return {};
        id=graph.nodes[id].next[index];
        if(!id)break;
        if(!graph.nodes[id].end)continue;
        const unsigned c=cost[pos]+8+(pos==end);
        if(c<=8*MaxSyllables+7 && (!cost[end+1] || c<cost[end+1])){
          cost[end+1]=static_cast<unsigned char>(c);back[end+1]=static_cast<unsigned char>(pos);
        }
      }
    }
    if(!cost[key.size()])return {};
    Parse answer;
    unsigned n=0;
    for(unsigned j=unsigned(key.size());j;j=back[j]){
      if(++n>MaxSyllables)return {};
      answer.single+=back[j]+1u==j;
    }
    answer.count=n;
    for(unsigned j=unsigned(key.size());j;j=back[j])answer.at[n--]=static_cast<unsigned char>(j);
    return answer;
  }

  struct Work {
    const Model& m;
    unsigned budget=28000,attempts=0;
    // Cache unchanged slices of the original spelling in this call only.
    // No submitted text or key survives in global or thread-local storage.
    struct Entry { unsigned tag=0;const Reading* ptr=nullptr; };
    std::array<Entry,256> cache{};
    const Reading* Read(std::string_view key,unsigned a,unsigned b,unsigned pos,unsigned span,bool inserted){
      if(a<pos+span && b>pos)return m.Find(key.substr(a,b-a));
      const unsigned adjust=inserted && a>pos;
      const unsigned tag=(a-adjust)*64+(b-adjust);
      auto& item=cache[(tag*37u+(a-adjust)*11u)&255u];
      if(item.tag==tag)return item.ptr;
      item={tag,m.Find(key.substr(a,b-a))};
      return item.ptr;
    }
    Hit Evaluate(std::string_view key,const Parse& p,unsigned pos,bool inserted,bool original=false){
      if(p.count<3 || p.count>MaxSyllables || p.single>2 || p.count*2>key.size()+1 || !budget)return {};
      ++attempts;
      std::array<Model::Column,MaxSyllables+1> states{};
      Model::State begin;states[0].Insert(begin);
      const unsigned span=inserted?1:2;
      for(unsigned i=0;i<p.count;++i){
        auto& from=states[i];
        if(!from.size)continue;
        for(unsigned j=i+1;j<=p.count && j-i<=6;++j){
          auto* r=Read(key,p.at[i],p.at[j],pos,span,inserted);
          if(!r || !r->exact || !m.Valid(*r))continue;
          auto& next=states[j];
          unsigned taken=0;
          for(unsigned k=0;k<r->exact && taken<9;++k){
            auto a=m.arcs_[r->first+k];
            if(a.syllables!=j-i || a.token<=SentenceStart || a.token>=m.words_)continue;
            ++taken;
            for(unsigned h=0;h<from.size;++h){
              if(!budget)return {};
              --budget;
              const auto& past=from.paths[h];
              const auto* pair=m.FindPair(past.last,a.token);
              int prob=m.Probability(past,a.token,pair);
              float score=past.score+.92f*prob+.08f*m.tokens_[a.token].prior+a.penalty;
              if(next.size==Width && next.paths[Width-1].score>=score)continue;
              Model::State child;
              child.last=a.token;child.pair=pair;child.length=j;child.score=score;
              child.full=static_cast<unsigned short>(past.full+(j-i>1?j-i:(pair?1:0)));
              child.pos=i;child.index=h;
              next.Insert(child);
              if(next.size>Width)next.size=Width;
            }
          }
        }
      }
      auto& row=states[p.count];
      if(!row.size)return {};
      for(unsigned i=0;i<row.size;++i){
        auto& tail=row.paths[i];
        tail.score+=.35f*m.Probability(tail,SentenceEnd,m.FindPair(tail.last,SentenceEnd));
      }
      unsigned best=0;
      for(unsigned i=1;i<row.size;++i)if(row.paths[i].score>row.paths[best].score)best=i;
      const auto& tail=row.paths[best];
      float gap=12;
      for(unsigned i=0;i<row.size;++i)if(i!=best)gap=std::min(gap,(tail.score-row.paths[i].score)/1024);
      Hit hit;
      hit.mean=tail.score/(1024*(p.count+.35f));
      hit.score=tail.score/1024-.6f*p.single+(inserted || original ? 0.f:1.8f);
      hit.gap=gap;hit.syllables=p.count;hit.linked=tail.full;hit.single=p.single;
      hit.swapped=!inserted && !original;
      std::array<Id,MaxSyllables> words{};
      unsigned n=0;
      for(unsigned j=p.count;j;){
        auto& history=states[j].paths[best];
        if(n>=words.size() || history.pos>=j)return {};
        words[n++]=history.last;
        best=history.index;j=history.pos;
      }
      while(n)hit.text+=m.Text(m.tokens_[words[--n]].text);
      if(hit.text.size()!=p.count*3)return {};
      return hit;
    }
  };

  static bool Sensitive(std::string_view code,std::string_view text) noexcept {
    // Privacy labels only. Never propose or learn a credential correction.
    constexpr std::string_view stems[]={"mima","zhanghao","zhanghu","shenfenzheng","yinhangka",
      "yanzhengma","dongtaima","zhifuma","anquanma","kouling","shoujihao","password","passcode",
      "token","secret","identity","creditcard","captcha","apikey","signin","login"};
    constexpr std::string_view labels[]={u8"密码",u8"账号",u8"账户",u8"身份证",u8"银行卡",u8"验证码",
      u8"动态码",u8"支付码",u8"安全码",u8"口令",u8"密钥",u8"手机号"};
    if(!code.empty())for(auto word:stems)if(code.find(word)!=code.npos)return true;
    if(!text.empty())for(auto word:labels)if(text.find(word)!=text.npos)return true;
    return false;
  }
  // QWERTY centres on rows shifted 0, 1/4 and 3/4 key widths.
  // Only one adjacent substitution. Never alter the raw composition.
  static constexpr std::string_view keys[]={
      "qswz","ghnv","dfvx","cefrsx","drsw","cdgrtv","bfhtvy","bgjnuy","jkou",
      "hikmnu","ijlmo","kop","jkn","bhjm","iklp","lo","aw","deft","adewxz",
      "fgry","hijy","bcfg","aeqs","cdsz","ghtu","asx"};
  static void Nearby(Work& work,std::string_view code,std::string_view head,Result& current){
    if(code.size()<9 || code.size()>32 ||
       code.find_first_not_of("abcdefghijklmnopqrstuvwxyz")!=code.npos)return;
    const unsigned n=unsigned(code.size());
    using Clock=std::chrono::steady_clock;
    const auto emergency=Clock::now()+std::chrono::milliseconds(3);
    // Exact reachability both ways. Protect all full readings, even a path
    // with many short syllables, and a still-valid partial final syllable.
    std::array<std::uint64_t,MaxLetters+1> edges{};
    std::uint64_t left=1,right=1ull<<n;
    for(unsigned i=0;i<n;++i){
      unsigned node=phonetic::graph.root;
      for(unsigned j=i;j<n&&j<i+6;++j){
        node=phonetic::graph.nodes[node].next[unsigned(code[j]-'a')];
        if(!node)break;
        if(j+1==n && (left&(1ull<<i)))return;
        if(phonetic::graph.nodes[node].end)edges[i]|=1ull<<(j+1);
      }
      if(left&(1ull<<i))left|=edges[i];
    }
    for(unsigned i=n-1;i;--i)if(edges[i]&right)right|=1ull<<i;
    // Reserve all but 4,096 of the original 28,000 transitions. Cap the
    // total number of new dictionary reads, counting even cache hits.
    const auto reserved=work.budget-std::min(4096u,work.budget);
    work.budget-=reserved;
    unsigned edgesLeft=192,candidatesLeft=12,keysLeft=96;
    std::array<char,MaxLetters> raw{};
    std::copy(code.begin(),code.end(),raw.begin());
    Hit best,runner;
    bool exhausted=false;
    for(unsigned i=0;i<n&&!exhausted&&work.budget;++i){
      // The changed syllable has at most five other letters.
      if(!(left&((1ull<<(i+1))-1)&(~0ull<<(i>5?i-5:0))) || !(right&(63ull<<(i+1))))continue;
      for(auto key:keys[unsigned(code[i]-'a')]){
        if(!keysLeft || !work.budget){exhausted=true;break;}
        --keysLeft;
        raw[i]=key;
        const std::string_view fixed(raw.data(),n);
        const auto parsed=ParseFull(fixed);
        const auto count=parsed.count;
        if(count<3 || count>13 || parsed.single || count*5>2*n || Sensitive(fixed,{}))continue;
        const auto cost=count<6?count*(count+1)/2:6*count-15;
        if(cost>edgesLeft || !candidatesLeft || Clock::now()>=emergency){exhausted=true;break;}
        --candidatesLeft;edgesLeft-=cost;
        // No offset shift or transposition bonus. The two-byte cache
        // exclusion in Evaluate also covers this single changed byte.
        auto vote=work.Evaluate(fixed,parsed,i,false,true);
        if(vote.text.empty())continue;
        if(vote.text==best.text){
          if(vote.score>best.score)best=std::move(vote);
        }else if(vote.score>best.score){
          runner=std::move(best);best=std::move(vote);
        }else if(vote.score>runner.score)runner=std::move(vote);
      }
      raw[i]=code[i];
    }
    exhausted=exhausted || !work.budget || Clock::now()>=emergency;
    work.budget+=reserved;
    if(exhausted || best.text.empty() || best.text==head || Sensitive({},best.text) ||
       best.linked+1<best.syllables || best.mean< -4.1f || best.gap<.75f ||
       best.score-runner.score<2.25f || best.score-current.first.score<1.25f)return;
    if(best.syllables==3 && (best.mean< -3.25f || best.linked<3 ||
       best.gap<1.f || best.score-runner.score<3.5f))return;
    current.first=std::move(best);current.second=std::move(runner);
    current.visible=1;
  }

  static Result Search(const Model& model,std::string_view code,std::string_view head={}){
    Result result;
    const unsigned n=unsigned(code.size());
    if(!model.Ready() || code.size()<7 || code.size()>MaxLetters ||
       code.find_first_not_of("abcdefghijklmnopqrstuvwxyz")!=std::string_view::npos ||
       std::string_view("aeiouvgnr").find(code.back())==std::string_view::npos ||
       std::any_of(head.begin(),head.end(),[](unsigned char c){return c<128;}))return result;
    unsigned vowels=0;
    for(char c:code)vowels+=std::string_view("aeiouv").find(c)!=std::string_view::npos;
    if(vowels<2 || vowels*6<n || Sensitive(code,head))return result;
    // Do not reinterpret a complete known dictionary reading.
    if(const auto* r=model.Find(code);r && model.Valid(*r) && r->exact)return result;
    Work work{model};
    const auto shape=ParseFull(code);
    Hit original;
    if(shape){
      original=work.Evaluate(code,shape,n+1,false,true);
#ifdef SUPERASSIST_TYPO_DIAGNOSTIC
      result.original=original;
#endif
      if(shape.count<=3 || n<11 || original.text.empty() || original.mean>-4.3f)return result;
    }
    const auto consider=[&](std::string_view proposal,unsigned pos,bool insert){
      const auto parse=ParseFull(proposal);
      if(!parse || parse.count<3 || (shape && parse.count>shape.count) ||
         (shape && insert && parse.single>shape.single))return;
      auto hit=work.Evaluate(proposal,parse,pos,insert);
      if(hit.text.empty())return;
      if(hit.text==result.first.text){if(hit.score>result.first.score)result.first=std::move(hit);return;}
      if(hit.score>result.first.score){
        result.second=std::move(result.first);result.first=std::move(hit);
      }else if(hit.score>result.second.score)result.second=std::move(hit);
    };
    std::array<char,MaxLetters+1> raw{};
    std::copy(code.begin(),code.end(),raw.begin());
    for(unsigned i=0;i+1<n && work.budget;++i){
      if(raw[i]==raw[i+1])continue;
      std::swap(raw[i],raw[i+1]);consider({raw.data(),n},i,false);std::swap(raw[i],raw[i+1]);
    }
    // Never finish an incomplete trailing syllable by guessing a final key.
    for(unsigned i=n-1;i>0 && work.budget;--i){
      raw[i+1]=raw[i];
      for(char c='a';c<='z' && work.budget;++c){
        if(c==code[i-1])continue;
        raw[i]=c;consider({raw.data(),n+1},i,true);
      }
    }
#ifdef SUPERASSIST_TYPO_DIAGNOSTIC
    result.attempts=work.attempts;result.work=28000-work.budget;
#endif
    if(!work.budget)return result;
    const auto accepted=[&]() noexcept {
      const auto& a=result.first;
      const auto& b=result.second;
      if(a.text.empty() || a.text==head || a.linked<2 || Sensitive({},a.text))return false;
      // Dense two-letter syllables can parse ordinary Latin words by accident.
      // They must pass the regular threshold, never the lower swap threshold.
      if(a.mean < -4.5f && !(a.swapped && n>2*a.syllables && a.mean>=-5.25f &&
          a.linked+1>=a.syllables && a.score-b.score>3.f))return false;
      if(shape && (a.mean< -4.1f || a.score-original.score<6.5f))return false;
      // A legitimate mixed spelling can deliberately omit the final of a
      // syllable. Preserve the entire page if the existing result fits it.
      if(!shape && !a.swapped && (a.text.size()==head.size() ||
         (a.text.size()>head.size() && a.score-b.score<1.f)))return false;
      return true;
    };
    result.visible=accepted();
    // An extra copy of a key often prevents the original spelling from
    // being segmented at all. Only test deletions inside a repeated run.
    // A valid original reading still has priority. Never alter raw input.
    if(n>=8 && std::adjacent_find(code.begin(),code.end())!=code.end()){
      Result repeat;
      std::array<char,MaxLetters> less{};
      for(unsigned i=1;i<n && work.budget;++i){
        if(code[i]!=code[i-1] || (i>=2 && code[i]==code[i-2]))continue;
        std::copy(code.begin(),code.begin()+i,less.begin());
        std::copy(code.begin()+i+1,code.end(),less.begin()+i);
        std::string_view fixed{less.data(),n-1};
        const auto parts=ParseFull(fixed);
        if(!parts || parts.count<3 || 2*parts.count>n-1 || parts.single>1 ||
           (shape && parts.count>shape.count) || Sensitive(fixed,{}))continue;
        // Positions after the deleted key are shifted. Do not reuse
        // cached slices under a different offset or spend a new budget.
        Work local{model};
        local.budget=work.budget;
        auto vote=local.Evaluate(fixed,parts,n+1,false,true);
        work.budget=local.budget;work.attempts+=local.attempts;
        if(vote.text.empty())continue;
        if(vote.score>repeat.first.score){
          if(vote.text!=repeat.first.text)repeat.second=std::move(repeat.first);
          repeat.first=std::move(vote);
        }else if(vote.text!=repeat.first.text && vote.score>repeat.second.score)repeat.second=std::move(vote);
      }
      const auto& r=repeat.first;
      if(work.budget && !r.text.empty() &&
         (!result.visible || r.mean > result.first.mean+(r.syllables==result.first.syllables ? .4f:.05f)) && r.text!=head && !Sensitive({},r.text) &&
         r.linked>=2 && r.mean>=-4.5f && r.score-repeat.second.score>=1.25f &&
         (!shape || (r.mean>=-4.0f && r.score-original.score>=6.5f))){
#ifdef SUPERASSIST_TYPO_DIAGNOSTIC
        repeat.original=original;repeat.attempts=work.attempts;repeat.work=28000-work.budget;
#endif
        repeat.visible=1;
        return repeat;
      }
    }
    if(!result.visible && !shape && work.budget &&
       std::adjacent_find(code.begin(),code.end())==code.end())
      Nearby(work,code,head,result);
#ifdef SUPERASSIST_TYPO_DIAGNOSTIC
    result.attempts=work.attempts;result.work=28000-work.budget;
#endif
    return result;
  }

  // One edit to a whole dictionary word. No beam search for speculative
  // spellings. Prefer adjacent swaps over omissions and cap the search.
  struct Repair { std::string text; bool promote=false; };
#ifdef SUPERASSIST_ENGINE_RANK_V3
  static bool Spells(const Model& model,std::string_view code,std::string_view text){
    if(!model.Ready())return false;
    const auto* r=model.Find(code);
    if(!r || !model.Valid(*r))return false;
    const auto id=model.Lookup(text);
    if(id==None)return false;
    for(unsigned i=0;i<r->exact;++i)if(model.arcs_[r->first+i].token==id)return true;
    return false;
  }
  static bool Exact(const Model& model,std::string_view code){
    if(!model.Ready())return false;
    const auto* r=model.Find(code);
    return r && model.Valid(*r) && r->exact;
  }
#endif
  static Repair WordRepair(const Model& model,std::string_view code,std::string_view head){
    const size_t n=code.size();
    if(!model.Ready() || n<5 || n>10 || LatinCode(code) || Sensitive(code,head) ||
       code.find_first_not_of("abcdefghijklmnopqrstuvwxyz")!=code.npos ||
       std::any_of(head.begin(),head.end(),[](unsigned char c){return c<128;}))return {};
    if(const auto* r=model.Find(code);r && model.Valid(*r) && r->exact)return {};
    const auto literal=ParseFull(code);
    const bool known=model.Lookup(head)!=None;
    float best=-100,second=-100;
    std::string word;
    bool strong=false;
    float winnerCost=0;
    auto consider=[&](const std::string& key,float cost,bool swap){
      const auto* r=model.Find(key);
      if(!r || !r->exact || !model.Valid(*r))return;
      for(unsigned j=0;j<r->exact;++j){
        const auto& a=model.arcs_[r->first+j];
        if(a.syllables<2 || a.syllables>4 || a.token<=SentenceStart || a.token>=model.words_)continue;
        const auto& token=model.tokens_[a.token];
        const auto text=model.Text(token.text);
        if(text.size()!=3*a.syllables || Sensitive(key,text))continue;
        const float score=(.65f*token.unigram+.35f*token.prior+a.penalty)/1024.f-cost;
        if(score>best){
          if(word!=text)second=best;
          best=score;word=text;winnerCost=cost;
          strong=swap || !literal || literal.single || cost<1.f;
        }else if(text!=word)second=std::max(second,score);
      }
    };
    std::string key(code);
    for(size_t i=1;i<n;++i){
      if(key[i-1]==key[i])consider(key.substr(0,i)+key.substr(i+1),.3f,true);
      else{std::swap(key[i-1],key[i]);consider(key,0,true);std::swap(key[i-1],key[i]);}
    }
    // Common omitted h/g (retroflex and nasal finals) and interior vowels.
    for(size_t i=1;i<n;++i){
      const char prev=code[i-1];
      if(prev=='s'||prev=='c'||prev=='z')consider(key.substr(0,i)+"h"+key.substr(i),.6f,false);
      if(prev=='n')consider(key.substr(0,i)+"g"+key.substr(i),.6f,false);
      if(!literal)for(char v:std::string_view("aeiou"))consider(key.substr(0,i)+v+key.substr(i),1.5f,false);
    }
#ifdef SUPERASSIST_ENGINE_RANK_V3
    // Only expand broken syllables. Reject speculative spellings with no
    // complete phonetic path before touching the model's dictionary.
    if(!literal && n>=5 && best< -8.f){
      auto alt=key;
      for(size_t i=1;i<n;++i){
        for(char c:keys[key[i]-'a']){
          alt[i]=c;
          if(ParseFull(alt))consider(alt,1.25f,false);
        }
        alt[i]=key[i];
      }
      for(size_t i=1;i<n;++i){
        auto fixed=key.substr(0,i)+key.substr(i+1);
        if(ParseFull(fixed))consider(fixed,1.25f,false);
        for(char c:std::string_view("ndtglshrzjymb")){
          if(c==key[i-1] || c==key[i])continue;
          fixed=key.substr(0,i)+c+key.substr(i);
          if(ParseFull(fixed))consider(fixed,1.45f,false);
        }
      }
    }
#endif
    // One pronunciation error at a time. A valid literal dictionary
    // reading has already returned above. Never expand n/l in a final.
    if(literal){
      for(unsigned j=0;j<literal.count;++j){
        const size_t start=literal.at[j],end=literal.at[j+1];
        const char c=key[start];
        if(c=='n'||c=='l'||c=='f'||c=='h'){
          auto alt=key;
          alt[start]=c=='n'?'l':c=='l'?'n':c=='h'?'f':'h';
          consider(alt,1.1f,false);
        }
        if(end>start+2 && key[end-1]=='g' && key[end-2]=='n')
          consider(key.substr(0,end-1)+key.substr(end),.7f,false);
        if(end==start+2 && c=='m' && key[end-1]=='o')
          consider(key.substr(0,start)+"me"+key.substr(end),.7f,false);
        if(end>start+2 && key[start+1]=='h' && (c=='s'||c=='z'||c=='c'))
          consider(key.substr(0,start+1)+key.substr(start+2),.7f,false);
      }
    }
    if(word.empty() || word==head || best< -12.f)return {};
#ifdef SUPERASSIST_ENGINE_RANK_V3
    // An impossible full spelling and a fragmented native expansion provide
    // independent evidence. Require a strong clean-word prior, a unique
    // penalized winner, plus support from the native phrase itself.
    if(!known && !literal && strong && word.size()<head.size() && word.size()>=6 &&
       best-second>=.85f && winnerCost>0 && best+winnerCost>=-9.5f &&
       (head.substr(0,3)==word.substr(0,3) || head.substr(head.size()-3)==word.substr(word.size()-3)))
      return {word,true};
#endif
    return {word,!known && strong && best>=-9.5f && best-second>=.85f &&
      (!literal || literal.single || literal.count>word.size()/3 || head.size()==word.size())};
  }
  static std::string ShortSearch(const Model& m,std::string_view code,std::string_view head={}){
    return WordRepair(m,code,head).text;
  }
};
} // namespace superassist::recovery::smart
