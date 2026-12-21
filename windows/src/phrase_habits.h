#pragma once

#include "confirmed_habits.h"
#include "phrase_allowlist.h"
#include "phrase_extra.h"
#include <algorithm>
#include <iterator>
#include <numeric>
#include <string_view>

namespace superassist::recovery {
namespace phrase_detail {
template<class List>
inline bool Contains(const List& list,std::string_view code,std::string_view word) noexcept {
  const auto p=std::lower_bound(std::begin(list),std::end(list),AllowedPair{code,word},
    [](const AllowedPair& a,const AllowedPair& b){
      return a.code!=b.code ? a.code<b.code : a.word<b.word;
    });
  return p!=std::end(list) && p->code==code && (word.empty() || p->word==word);
}
inline bool Allowed(std::string_view code, std::string_view word) noexcept {
  if(code.size()<2 || code.size()>24 || word.empty() || word.size()>18)return false;
  return Contains(approved,code,word) || Contains(extra,code,word);
}
inline char Shard(std::string_view code) noexcept {
  return code.size()>=2 && code.size()<=24 && Contains(extra,code,{})?code[0]:0;
}
}  // namespace phrase_detail

inline bool AllowPhrase(const std::string& code,const std::string& word) noexcept {
  return phrase_detail::Allowed(code,word);
}

#if defined(_WIN32) && (defined(SUPERASSIST_HABIT_TEST_ONLY) || defined(SUPERASSIST_ENABLE_CONFIRMED_HABITS))
namespace phrase_detail {
inline constexpr char schema[]="phr_v1";
inline constexpr wchar_t filename[]=L"phrase-local-v1.tsv";
inline constexpr wchar_t staging[]=L"phrase-local-v1.tsv.tmp";
// Even the complete allowlist would fit the existing private-file bound.
static_assert(std::size(approved)*48+32 < 65536);

inline std::wstring Filename(char shard){
  if(!shard)return filename;
  return std::wstring(L"phrase-extra-v1-")+wchar_t(shard)+L".tsv";
}
inline bool Load(const std::filesystem::path& path,habit::HabitEngine& engine,bool allow_new,char shard=0,
                 FILETIME* remote_stamp=nullptr) {
  // Open the exact object once, then validate its metadata and contents. The
  // peer's atomic replacement can detach this handle. Retry that lookup once.
  std::string bytes;
  for(int attempt=0;attempt<2;++attempt){
    struct Handle {
      HANDLE value;
      ~Handle(){ if(value!=INVALID_HANDLE_VALUE) CloseHandle(value); }
    } input{CreateFileW(path.c_str(),GENERIC_READ,FILE_SHARE_READ|FILE_SHARE_DELETE|(remote_stamp?0:FILE_SHARE_WRITE),
                         nullptr,OPEN_EXISTING,FILE_FLAG_OPEN_REPARSE_POINT,nullptr)};
    if(input.value==INVALID_HANDLE_VALUE) return allow_new && GetLastError()==ERROR_FILE_NOT_FOUND;
    DWORD length=0,read=0;
    bool detached=false;
    if(!confirmed_detail::PrivateHandle(input.value,length,&detached)||!length){
      if(detached && attempt==0) continue;
      return false;
    }
    if(remote_stamp && !GetFileTime(input.value,nullptr,nullptr,remote_stamp))return false;
    bytes.resize(length+1);
    if(!ReadFile(input.value,bytes.data(),length+1,&read,nullptr)||read!=length) return false;
    bytes.resize(length);
    break;
  }
  std::istringstream in(bytes);
  if(!engine.LoadFromStream(in)) return false;
  // HabitEngine accepts partial legacy files. Reject noncanonical or foreign
  // rows here so they cannot influence ranking or propagate into a new file.
  const auto entries=engine.Entries();
  if(entries.size()>(shard?1000:std::size(approved))) return false;
  std::string canonical=std::string(habit::kFileHeader)+'\n';
  std::string_view previous;
  unsigned seen=0;
  for(const auto& e:entries){
    if(remote_stamp && (!shard || e.commitCount!=2))return false;
    if(e.schemaId!=schema || e.lastUsed!=0 || e.pinOrder!=0 ||
       e.commitCount<1 || e.commitCount>2 || !Allowed(e.code,e.candidate) ||
       Shard(e.code)!=shard) return false;
    if(e.code!=previous){ previous=e.code; seen=0; }
    const auto bit=1u<<e.commitCount;
    if(seen&bit) return false;
    seen|=bit;
    canonical+=e.schemaId+'\t'+e.code+'\t'+e.candidate+'\t'+std::to_string(e.commitCount)+"\t0\t0\n";
  }
  return canonical==bytes;
}

inline bool Save(const std::string& code,const std::string& word,DWORD ms,bool& retry) noexcept {
  retry=false;
  try{
    if(!Allowed(code,word)) return false;
    const auto directory=confirmed_detail::StoreDirectory(true);
    if(directory.empty()) return false;
    confirmed_detail::FileLock lock(directory,true,ms);
    if(!lock){retry=lock.TimedOut();return false;}
    const char shard=Shard(code);
    const auto target=directory/Filename(shard);
    habit::HabitEngine previous;
    if(!Load(target,previous,true,shard)) return false;
    // No timestamps, selection history, or unbounded frequency totals. One
    // explicit pick wins immediately for a new spelling. A second confirms it.
    // A confirmed winner survives a single slip. Two consecutive selections
    // for that spelling can always replace even a very old preference.
    const auto entries=previous.Entries();
    const auto chosen=previous.Count(schema,code,word);
    habit::HabitEngine next([]{return std::int64_t{0};});
    auto record=[&](const std::string& key,const std::string& text,std::uint64_t weight){
      for(std::uint64_t i=0;i<weight;++i)
        next.Observe(schema,key,text,habit::EventType::Commit);
    };
    bool had_challenger=false;
    for(const auto& e:entries){
      if(e.code!=code) record(e.code,e.candidate,e.commitCount);
      else if(!chosen && e.commitCount==2) record(code,e.candidate,2);
      else if(e.commitCount==1) had_challenger=true;
    }
    if(chosen==2 && !had_challenger) return true;
    record(code,word,chosen?2:1);
    const auto tmp=directory/(Filename(shard)+L".tmp");
    if(GetFileAttributesW(tmp.c_str())==INVALID_FILE_ATTRIBUTES){
      if(GetLastError()!=ERROR_FILE_NOT_FOUND) return false;
    }else if(!confirmed_detail::PrivateFile(tmp)) return false;
    return next.SaveSnapshot(confirmed_detail::Utf8Path(target));
  }catch(...){return false;}
}
// Infer a third suggestion from a confirmed local spelling of the very
// same word. No lookups outside the file already read for the exact code.
// A challenger invalidates transfer from its source spelling. Contradictory
// confirmed words cancel one another. No votes are manufactured here.
inline std::string_view ConfirmedSpelling(const std::vector<habit::Entry>& rows,
                                          std::string_view code) noexcept {
  std::string_view result;
  for(size_t i=0;i<rows.size();){
    size_t end=i+1;
    const auto& row=rows[i];
    while(end<rows.size() && rows[end].code==row.code)++end;
    if(row.code==code)return {};
    if(end==i+1 && row.commitCount==2 && row.candidate.size()>=6 &&
       Allowed(code,row.candidate)){
      if(!result.empty() && result!=row.candidate)return {};
      result=row.candidate;
    }
    i=end;
  }
  return result;
}
}  // namespace phrase_detail
#endif

class PhraseHabits {
 public:
  std::vector<std::size_t> Order(const std::string& code,const std::vector<std::string>& raw,
                                 std::string* preferred=nullptr,bool* localAbsent=nullptr,
                                 std::string* spelling=nullptr) const noexcept {
    if(spelling)spelling->clear();
    if(preferred)preferred->clear();
    if(localAbsent)*localAbsent=false;
    if(raw.size()>64) return {};
    try{
      std::vector<std::size_t> order(raw.size());
      std::iota(order.begin(),order.end(),std::size_t{0});
#if defined(_WIN32) && (defined(SUPERASSIST_HABIT_TEST_ONLY) || defined(SUPERASSIST_ENABLE_CONFIRMED_HABITS))
      if(raw.empty() || code.size()<2 || code.size()>24)return order;
      const char shard=phrase_detail::Shard(code);
      if(!shard && !phrase_detail::Contains(phrase_detail::approved,code,{}))return order;
      const auto directory=confirmed_detail::StoreDirectory(false);
      habit::HabitEngine engine;
      if(directory.empty() || !phrase_detail::Load(directory/phrase_detail::Filename(shard),engine,true,shard))
        return order;
      if(preferred){
        std::uint64_t winner=0;
        const auto rows=engine.Entries();
        for(const auto& row:rows){
          if(row.code==code && row.commitCount>winner){
            winner=row.commitCount;
            *preferred=row.candidate;
          }
        }
        if(localAbsent && shard && !winner)*localAbsent=true;
        if(spelling && !winner)*spelling=phrase_detail::ConfirmedSpelling(rows,code);
      }
      // Promote only present, approved candidates. Keep candidate identities
      // and native order for all other entries, including duplicate text.
      std::uint64_t score[64]{};
      for(std::size_t i=0;i<raw.size();++i) if(AllowPhrase(code,raw[i]))
        score[i]=engine.Count(phrase_detail::schema,code,raw[i]);
      std::stable_sort(order.begin(),order.end(),[&](auto a,auto b){return score[a]>score[b];});
#else
      (void)code;
#endif
      return order;
    }catch(...){
      if(preferred)preferred->clear();
      if(localAbsent)*localAbsent=false;
      if(spelling)spelling->clear();
      return {};
    }
  }

  // Called only after successful, explicit selection and the host privacy gate.
  // True means saved or accepted by the bounded retry queue.
  bool AfterCommit(const std::string& code,const std::string& word) const noexcept {
#if defined(_WIN32) && (defined(SUPERASSIST_HABIT_TEST_ONLY) || defined(SUPERASSIST_ENABLE_CONFIRMED_HABITS))
    bool busy=false;
    if(phrase_detail::Save(code,word,20,busy)) return true;
    if(!busy) return false;
    if(inFlight.fetch_add(1)>=8){--inFlight;return false;}
    Retry* task=nullptr;
    try{ task=new Retry{code,word,nullptr}; }
    catch(...){--inFlight;return false;}
    const auto location=reinterpret_cast<LPCWSTR>(&inFlight);
    if(GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS,location,&task->module)){
      if(TrySubmitThreadpoolCallback(&Run,task,nullptr)) return true;
      if(task->module!=GetModuleHandleW(nullptr)) FreeLibrary(task->module);
    }
    delete task;
    --inFlight;
#else
    (void)code;(void)word;
#endif
    return false;
  }
#if defined(_WIN32) && (defined(SUPERASSIST_HABIT_TEST_ONLY) || defined(SUPERASSIST_ENABLE_CONFIRMED_HABITS))
#if defined(SUPERASSIST_HABIT_TEST_ONLY)
  static unsigned PendingForTest() noexcept {return inFlight.load();}
#endif
 private:
  struct Retry {std::string code,word; HMODULE module;};
  static inline std::atomic<unsigned> inFlight{0};
  static void CALLBACK Run(PTP_CALLBACK_INSTANCE instance,PVOID data) noexcept {
    std::unique_ptr<Retry> task(static_cast<Retry*>(data));
    if(task->module!=GetModuleHandleW(nullptr))
      FreeLibraryWhenCallbackReturns(instance,task->module);
    bool ignored=false;
    (void)phrase_detail::Save(task->code,task->word,500,ignored);
    --inFlight;
  }
#endif
};
}  // namespace superassist::recovery
