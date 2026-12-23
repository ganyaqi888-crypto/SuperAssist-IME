#pragma once
#include "engine_rank.h"
#include <condition_variable>
#include <deque>
#include <thread>
#include <sddl.h>

namespace superassist::recovery {
struct LearnDelta {
  std::string word,phrase,repair,previous;
  bool personal=false;
  LONG ticket=0;
};
// Volatile, per-user and per-profile handoff for accepted phrases only.
// A producer never waits for a reader. If a slot is busy, durable history
// remains authoritative. Old tickets cannot erase a newer entry.
class PendingPhrases {
  struct Slot {
    volatile LONG busy;
    LONG ticket;
    ULONGLONG expires;
    char code[97],word[97];
  };
  struct Page { volatile LONG serial,revision; Slot rows[128]; };
  HANDLE handle_=nullptr;
  HANDLE turn_=nullptr;
  Page* page_=nullptr;
  LONG seen_=0;
  ULONGLONG deadline_=0;
 public:
  PendingPhrases()=default;
  PendingPhrases(const PendingPhrases&)=delete;
  HANDLE turn()const noexcept{return turn_;}
  ~PendingPhrases(){if(turn_)CloseHandle(turn_);if(page_)UnmapViewOfFile(page_);if(handle_)CloseHandle(handle_);}
  void open(const BY_HANDLE_FILE_INFORMATION& file){
    HANDLE token=nullptr;
    if(!OpenProcessToken(GetCurrentProcess(),TOKEN_QUERY,&token))return;
    alignas(TOKEN_USER) BYTE buf[sizeof(TOKEN_USER)+SECURITY_MAX_SID_SIZE]{};
    DWORD n=0;
    BOOL ok=GetTokenInformation(token,TokenUser,buf,sizeof(buf),&n);
    CloseHandle(token);
    LPWSTR sid=nullptr;
    if(!ok || !ConvertSidToStringSidW(reinterpret_cast<TOKEN_USER*>(buf)->User.Sid,&sid))return;
    wchar_t name[320]{},acl[240]{};
    swprintf_s(name,L"Local\\SuperAssist.Pending.164.%ls.%lx.%lx.%lx",sid,
      file.dwVolumeSerialNumber,file.nFileIndexHigh,file.nFileIndexLow);
    swprintf_s(acl,L"O:%lsD:P(A;;GA;;;%ls)",sid,sid);
    LocalFree(sid);
    PSECURITY_DESCRIPTOR sd=nullptr;
    if(!ConvertStringSecurityDescriptorToSecurityDescriptorW(acl,SDDL_REVISION_1,&sd,nullptr))return;
    SECURITY_ATTRIBUTES sa{sizeof(sa),sd,FALSE};
    handle_=CreateFileMappingW(INVALID_HANDLE_VALUE,&sa,PAGE_READWRITE,0,sizeof(Page),name);
    wcscat_s(name,L".writer");
    turn_=CreateMutexW(&sa,FALSE,name);
    LocalFree(sd);
    // Reject a pre-created section owned by a different account.
    if(handle_){
      alignas(SECURITY_DESCRIPTOR) BYTE owner[512]{};
      PSID actual=nullptr;
      BOOL defaulted=FALSE;
      if(!GetKernelObjectSecurity(handle_,OWNER_SECURITY_INFORMATION,owner,sizeof(owner),&n) ||
         !GetSecurityDescriptorOwner(owner,&actual,&defaulted) || !actual ||
         !EqualSid(actual,reinterpret_cast<TOKEN_USER*>(buf)->User.Sid))return;
    }
    if(handle_)page_=static_cast<Page*>(MapViewOfFile(handle_,FILE_MAP_WRITE,0,0,sizeof(Page)));
  }
  LONG offer(const LearnDelta& d){
    if(!page_ || d.phrase.empty() || d.phrase.size()>96 || d.word.size()>96)return 0;
    const LONG ticket=InterlockedIncrement(&page_->serial);
    if(!ticket)return 0;
    auto& row=page_->rows[DWORD(ticket)%128];
    if(InterlockedCompareExchange(&row.busy,1,0))return 0;
    row.ticket=ticket;row.expires=GetTickCount64()+10000;
    memcpy(row.code,d.phrase.c_str(),d.phrase.size()+1);
    memcpy(row.word,d.word.c_str(),d.word.size()+1);
    InterlockedExchange(&row.busy,0);
    InterlockedIncrement(&page_->revision);
    return ticket;
  }
  void retire(LONG ticket){
    if(!ticket || !page_)return;
    auto& row=page_->rows[DWORD(ticket)%128];
    for(int retry=0;retry<16;++retry){
      if(!InterlockedCompareExchange(&row.busy,1,0)){
        if(row.ticket==ticket){
          row.ticket=0;
          SecureZeroMemory(row.code,sizeof(row.code));SecureZeroMemory(row.word,sizeof(row.word));
        }
        InterlockedExchange(&row.busy,0);InterlockedIncrement(&page_->revision);return;
      }
      SwitchToThread();
    }
  }
  bool read(intel::Store& st,ULONGLONG now){
    if(!page_)return false;
    LONG revision=InterlockedCompareExchange(&page_->revision,0,0);
    if(seen_==revision && (!deadline_ || now<deadline_))return false;
    const DWORD latest=InterlockedCompareExchange(&page_->serial,0,0);
    std::vector<intel::PhraseRow> rows;
    ULONGLONG expiry=0;
    for(DWORD i=0;i<128;++i){
      auto& row=page_->rows[(latest-i)%128];
      if(InterlockedCompareExchange(&row.busy,1,0))return false;
      const auto until=row.expires;
      const bool active=row.ticket && DWORD(row.ticket)==latest-i && now<until && until-now<=10000;
      char code[98]{},word[98]{};
      if(active){memcpy(code,row.code,97);memcpy(word,row.word,97);}
      InterlockedExchange(&row.busy,0);
      if(!active)continue;
      if(!expiry || until<expiry)expiry=until;
      if(intel::IsLowerCode(code) && intel::IsCjkWord(intel::Widen(word)))
        rows.push_back({code,word});
    }
    st.inFlight.swap(rows);seen_=revision;deadline_=expiry;
    return true;
  }
};
// Only the three numeric version counters touch disk.
// File ACLs and the same directory as the TSVs scope it to this profile.
// A lost mapping is harmless: files are authoritative and polled as fallback.
class HistoryClock {
  volatile LONG* view_=nullptr;
 public:
  PendingPhrases recent;
  HistoryClock() noexcept {
    try{
      auto root=intel::DataRoot();
      if(root.empty())return;
      if(!CreateDirectoryW(root.c_str(),nullptr) && GetLastError()!=ERROR_ALREADY_EXISTS)return;
      if(GetFileAttributesW(root.c_str())&FILE_ATTRIBUTE_REPARSE_POINT)return;
      auto file=CreateFileW((root+L"\\learning-v1.epoch").c_str(),GENERIC_READ|GENERIC_WRITE,
          FILE_SHARE_READ|FILE_SHARE_WRITE,nullptr,OPEN_ALWAYS,FILE_FLAG_OPEN_REPARSE_POINT,nullptr);
      if(file==INVALID_HANDLE_VALUE)return;
      BY_HANDLE_FILE_INFORMATION info{};
      HANDLE map=nullptr;
      if(GetFileInformationByHandle(file,&info) && info.nNumberOfLinks==1 &&
         !(info.dwFileAttributes&(FILE_ATTRIBUTE_REPARSE_POINT|FILE_ATTRIBUTE_DIRECTORY)) &&
         !info.nFileSizeHigh && (info.nFileSizeLow==0 || info.nFileSizeLow==12))
        map=CreateFileMappingW(file,nullptr,PAGE_READWRITE,0,12,nullptr);
      CloseHandle(file);
      if(map){
        recent.open(info);
        view_=static_cast<LONG*>(MapViewOfFile(map,FILE_MAP_WRITE,0,0,12));
        CloseHandle(map);
      }
    }catch(...){}
  }
  HistoryClock(const HistoryClock&)=delete;
  ~HistoryClock(){if(view_)UnmapViewOfFile(const_cast<LONG*>(view_));}
  using Versions=std::array<LONG,3>;
  Versions read()const noexcept {
    Versions v{};
    if(view_)for(int i=0;i<3;i++)v[i]=InterlockedCompareExchange(view_+i,0,0);
    return v;
  }
  void publish(unsigned mask) noexcept {
    if(view_)for(int i=0;i<3;i++)if(mask&(1u<<i))InterlockedIncrement(view_+i);
  }
};
// One FIFO per private server. Only this worker touches write-through files.
// Read the latest durable counts under a cross-process lock before merging.
class HistoryWriter {
  std::mutex mutex_;
  std::condition_variable wake_;
  std::deque<LearnDelta> queue_;
  bool stop_=false,busy_=false,failed_=false;
  std::thread worker_;
  HistoryClock clock_;
  bool merge(const std::vector<LearnDelta>& batch){
    // First use can precede opening Settings. Only the background writer
    // creates this leaf, never the synchronous keystroke path.
    const auto root=intel::DataRoot();
    if(root.empty())return false;
    auto attr=GetFileAttributesW(root.c_str());
    if(attr==INVALID_FILE_ATTRIBUTES){
      if(!CreateDirectoryW(root.c_str(),nullptr) && GetLastError()!=ERROR_ALREADY_EXISTS)return false;
      attr=GetFileAttributesW(root.c_str());
    }
    if(attr==INVALID_FILE_ATTRIBUTES || !(attr&FILE_ATTRIBUTE_DIRECTORY) ||
       (attr&FILE_ATTRIBUTE_REPARSE_POINT))return false;
    // Block the worker (never the rank thread) on a kernel wait queue
    // instead of racing all other processes on every close. Keep the
    // file lock as the authority for old clients and different sessions.
    struct Turn {HANDLE h;~Turn(){if(h)ReleaseMutex(h);}} turn{nullptr};
    if(auto h=clock_.recent.turn()){
      auto ready=WaitForSingleObject(h,250);
      if(ready==WAIT_TIMEOUT)return false;
      if(ready==WAIT_OBJECT_0 || ready==WAIT_ABANDONED)turn.h=h;
    }
    const auto lockFile=intel::RootFile(L"history-writer.lock");
    if(lockFile.empty())return false;
    struct Lock{HANDLE h;~Lock(){if(h!=INVALID_HANDLE_VALUE)CloseHandle(h);}};
    Lock lock{CreateFileW(lockFile.c_str(),GENERIC_WRITE|DELETE,0,nullptr,OPEN_ALWAYS,
      FILE_ATTRIBUTE_TEMPORARY|FILE_FLAG_DELETE_ON_CLOSE,nullptr)};
    if(lock.h==INVALID_HANDLE_VALUE)return false;
    intel::Store disk;
    disk.lastFlush=GetTickCount64();
    unsigned changed=0;
    for(const auto& d:batch)changed|=(!d.phrase.empty()?1u:0u)|(d.personal?2u:0u)|(!d.repair.empty()?4u:0u);
    // A read failure must never turn an existing table into an empty one.
    if((changed&2) && !disk.loadHistoryForMerge(true))return false;
    if((changed&4) && !disk.loadHistoryForMerge(false))return false;
    const auto& first=batch.front();
    if(!first.phrase.empty() && !disk.confirmPhrase(first.phrase,first.word))return false;
    for(const auto& d:batch){
      if(!d.repair.empty())disk.learnCorrection(d.repair,d.word);
      if(d.personal)disk.learnPersonal(d.previous,d.word);
    }
    if(changed&1)clock_.publish(1);
    disk.flush();
    // The two counters are independent: do not replay a partially written
    // batch and count a successful increment twice.
    if(disk.dirtyPersonal || disk.dirtyCorr){
      for(int i=0;i<4 && (disk.dirtyPersonal || disk.dirtyCorr);++i){Sleep(8);disk.flush();}
      if(disk.dirtyPersonal || disk.dirtyCorr)throw std::runtime_error("history write");
    }
    clock_.publish(changed&6);
    return true;
  }
  void run(){
    for(;;){
      std::unique_lock<std::mutex> lock(mutex_);
      wake_.wait(lock,[&]{return stop_ || !queue_.empty();});
      if(queue_.empty())return;
      busy_=true;
      // Identical adjacent confirmations share a single phrase replacement.
      // Their personal/correction increments still count individually.
      std::vector<LearnDelta> batch;
      do{
        batch.push_back(std::move(queue_.front()));queue_.pop_front();
      }while(batch.size()<32 && !queue_.empty() &&
             queue_.front().phrase==batch.front().phrase &&
             (batch.front().phrase.empty() || queue_.front().word==batch.front().word));
      lock.unlock();
      bool ok=false;
      try{
        for(unsigned i=0;i<60 && !ok;++i){
          ok=merge(batch);
          if(!ok)Sleep(std::min(50u,i*4+2));
        }
      }catch(...){}
      for(const auto& d:batch)clock_.recent.retire(d.ticket);
      lock.lock();busy_=false;failed_|=!ok;
    }
  }
 public:
  ~HistoryWriter(){
    {std::lock_guard<std::mutex> lock(mutex_);stop_=true;}
    wake_.notify_one();if(worker_.joinable())worker_.join();
  }
  bool enqueue(LearnDelta d){
    std::lock_guard<std::mutex> lock(mutex_);
    if(queue_.size()>=256)return false;
    if(!worker_.joinable())worker_=std::thread(&HistoryWriter::run,this);
    queue_.push_back(std::move(d));
    queue_.back().ticket=clock_.recent.offer(queue_.back());
    wake_.notify_one();return true;
  }
  bool updatePending(intel::Store& st,ULONGLONG now){return clock_.recent.read(st,now);}
  HistoryClock::Versions versions()const{return clock_.read();}
  bool idle(bool requireSuccess=true){
    std::lock_guard<std::mutex> lock(mutex_);
    return !busy_ && queue_.empty() && (!requireSuccess || !failed_);
  }
};
class EngineLearning {
  HistoryWriter writer_;
  ULONGLONG nextCheck_=0;
  HistoryClock::Versions seen_{};
  unsigned pending_=0;
 public:
  bool drained(){return writer_.idle();}
  void refresh(){
    auto& st=intel::Store::Get();
    st.memoryOnly=true;
    const auto now=GetTickCount64();
    const bool handoff=writer_.updatePending(st,now);
    const auto current=writer_.versions();
    unsigned mask=now>=nextCheck_?7u:0u;
    for(unsigned i=0;i<3;i++)if(current[i]!=seen_[i])mask|=1u<<i;
    if(handoff)mask|=1;
    if(!mask && !pending_)return;
    // Never clear the local write-through view before its queue drains.
    // A busy counter writer must not hide another process's phrase.
    if(pending_ && writer_.idle(false)){mask|=pending_;pending_=0;}
    mask&=~pending_;
    if(!mask)return;
    st.refreshHistory(mask);
    for(unsigned i=0;i<3;i++)if(mask&(1u<<i))seen_[i]=current[i];
    if(now>=nextCheck_)nextCheck_=now+500;
  }
  wchar_t accept(const std::string& previous,const std::string& word,
                  const std::string& phrase,const std::string& repair){
    refresh();
    auto& st=intel::Store::Get();
    auto features=st.features();
    if(!features.learning || word.empty() || word.size()>96 ||
       smart::CorrectionSearch::Sensitive(phrase,word) ||
       smart::CorrectionSearch::Sensitive(repair,word))return 0;
    auto text=StrictUtf8ToWide(word);
    if(text.size()>32 || !std::all_of(text.begin(),text.end(),intel::IsCjkChar))return 0;
    LearnDelta d;d.word=word;
    if(text.size()>=2){
      if(phrase.size()>=2 && phrase.size()<=96 && intel::IsLowerCode(phrase))d.phrase=phrase;
      if(repair.size()>=5 && repair.size()<=32 && intel::IsLowerCode(repair))d.repair=repair;
      d.personal=intel::AcceptablePrediction(word,2,8) && smart::Builtin().Lookup(word)!=smart::None;
      if(!d.personal && intel::AcceptablePrediction(word,2,8)){
        auto rows=st.personal();
        for(const auto& r:*rows)if(r.next==word){d.personal=true;break;}
      }
      if(d.personal && intel::AcceptablePrediction(previous,1,8))d.previous=previous;
    }else if(features.personal_weight>0 && previous.size()==3 &&
             smart::Builtin().Lookup(previous+word)!=smart::None &&
             !smart::CorrectionSearch::Sensitive({},previous+word)){
      d.personal=true;d.previous=previous;
    }
    if(d.personal || !d.phrase.empty() || !d.repair.empty()){
      if(!writer_.enqueue(d))throw std::runtime_error("history queue full");
      pending_|=(!d.phrase.empty()?1u:0u)|(d.personal?2u:0u)|(!d.repair.empty()?4u:0u);
      if(d.personal)st.learnPersonal(d.previous,word);
      if(!d.phrase.empty())st.confirmPhrase(d.phrase,word);
      if(!d.repair.empty())st.learnCorrection(d.repair,word);
    }
    if(text.size()!=1 || features.personal_weight<=0)return 0;
    uint64_t best=1,runner=0;wchar_t next=0;
    auto rows=st.personal();
    for(const auto& row:*rows){
      if(row.prev!=word || row.next.size()!=3)continue;
      if(row.count<=best){runner=std::max(runner,row.count);continue;}
      auto w=intel::Widen(row.next);
      if(w.size()==1 && intel::IsCjkChar(w[0])){runner=best;best=row.count;next=w[0];}
    }
    return best>runner?next:0;
  }
};
}
