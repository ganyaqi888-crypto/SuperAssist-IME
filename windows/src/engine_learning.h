#pragma once
#include "engine_rank.h"
#include <condition_variable>
#include <deque>
#include <thread>

namespace superassist::recovery {
struct LearnDelta {
  std::string word,phrase,repair,previous;
  bool personal=false;
};
// One FIFO per private server. Only this worker touches write-through files.
// Read the latest durable counts under a cross-process lock before merging.
class HistoryWriter {
  std::mutex mutex_;
  std::condition_variable wake_;
  std::deque<LearnDelta> queue_;
  bool stop_=false,busy_=false,failed_=false;
  std::thread worker_;
  static bool merge(const std::vector<LearnDelta>& batch){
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
    const auto lockFile=intel::RootFile(L"history-writer.lock");
    if(lockFile.empty())return false;
    struct Lock{HANDLE h;~Lock(){if(h!=INVALID_HANDLE_VALUE)CloseHandle(h);}};
    Lock lock{CreateFileW(lockFile.c_str(),GENERIC_WRITE|DELETE,0,nullptr,OPEN_ALWAYS,
      FILE_ATTRIBUTE_TEMPORARY|FILE_FLAG_DELETE_ON_CLOSE,nullptr)};
    if(lock.h==INVALID_HANDLE_VALUE)return false;
    intel::Store disk;
    disk.lastFlush=GetTickCount64();
    for(const auto& d:batch){
      if(!d.phrase.empty() && !disk.confirmPhrase(d.phrase,d.word))return false;
      if(!d.repair.empty())disk.learnCorrection(d.repair,d.word);
      if(d.personal)disk.learnPersonal(d.previous,d.word);
    }
    disk.flush();
    // The two counters are independent: do not replay a partially written
    // batch and count a successful increment twice.
    if(disk.dirtyPersonal || disk.dirtyCorr){
      for(int i=0;i<4 && (disk.dirtyPersonal || disk.dirtyCorr);++i){Sleep(8);disk.flush();}
      if(disk.dirtyPersonal || disk.dirtyCorr)throw std::runtime_error("history write");
    }
    return true;
  }
  void run(){
    for(;;){
      std::unique_lock<std::mutex> lock(mutex_);
      wake_.wait(lock,[&]{return stop_ || !queue_.empty();});
      if(queue_.empty())return;
      busy_=true;
      // Batch only queued counters. Phrase writes use separate atomic
      // files and must remain isolated so a retry never replays a counter.
      std::vector<LearnDelta> batch;
      do{
        batch.push_back(std::move(queue_.front()));queue_.pop_front();
      }while(batch.front().phrase.empty() && batch.size()<32 &&
             !queue_.empty() && queue_.front().phrase.empty());
      lock.unlock();
      bool ok=false;
      try{
        for(unsigned i=0;i<60 && !ok;++i){
          ok=merge(batch);
          if(!ok)Sleep(std::min(50u,i*4+2));
        }
      }catch(...){}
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
    queue_.push_back(std::move(d));wake_.notify_one();return true;
  }
  bool idle(){
    std::lock_guard<std::mutex> lock(mutex_);
    return !busy_ && queue_.empty() && !failed_;
  }
};
class EngineLearning {
  HistoryWriter writer_;
  ULONGLONG nextCheck_=0;
  bool dirty_=false;
 public:
  bool drained(){return writer_.idle();}
  void refresh(){
    auto now=GetTickCount64();
    if(!dirty_ && now<nextCheck_)return;
    if(writer_.idle()){
      auto& st=intel::Store::Get();
      st.memoryOnly=true;
      st.refreshHistory();nextCheck_=now+500;dirty_=false;
    }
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
      dirty_=true;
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
