#ifdef _WIN32
#define SUPERASSIST_ENGINE_RANK_V3 1
#include "rime_session.h"
#include "core_wire.h"
#ifdef SUPERASSIST_DESKTOP
#include "desktop_profile.h"
#undef Bool
#include "engine_learning.h"
#ifndef SUPERASSIST_ENGINE_BUILD
#define SUPERASSIST_ENGINE_BUILD 2026122107
#endif
#endif
#include <windows.h>
#include <filesystem>
#include <iostream>
#include <map>
#include <memory>
#include <cstring>
#include <cwctype>
#include <string>

using namespace superassist::recovery;
using namespace superassist::corewire;
namespace {
struct CoreSession { explicit CoreSession(RimeApi* a):ime(a){} RimeSession ime; SessionSnapshot view; uint32_t nonce=0; bool negotiated=false; uint32_t lastLearn=0; wchar_t lastHint=0; };
bool ReadAll(HANDLE h, void* data, DWORD size) {
  auto* p=static_cast<uint8_t*>(data);
  while(size) { DWORD n=0; if(!ReadFile(h,p,size,&n,nullptr)||n==0)return false; p+=n;size-=n; }
  return true;
}
bool WriteAll(HANDLE h,const void* data,DWORD size) {
  auto* p=static_cast<const uint8_t*>(data);
  while(size) { DWORD n=0; if(!WriteFile(h,p,size,&n,nullptr)||n==0)return false;p+=n;size-=n; }
  return true;
}
bool ReadFrame(std::vector<uint8_t>& body) {
  uint8_t prefix[4]; if(!ReadAll(GetStdHandle(STD_INPUT_HANDLE),prefix,4))return false;
  uint32_t n=uint32_t(prefix[0])|(uint32_t(prefix[1])<<8)|(uint32_t(prefix[2])<<16)|(uint32_t(prefix[3])<<24);
  if(n>kMaxRequest||n<10)return false;
  body.resize(n); return ReadAll(GetStdHandle(STD_INPUT_HANDLE),body.data(),n);
}
bool Send(const std::vector<uint8_t>& body) {
  if(body.size()>kMaxReply)return false;
  uint32_t n=static_cast<uint32_t>(body.size());uint8_t prefix[4];
  for(int i=0;i<4;++i)prefix[i]=(n>>(i*8))&255;
  return WriteAll(GetStdHandle(STD_OUTPUT_HANDLE),prefix,4)&&WriteAll(GetStdHandle(STD_OUTPUT_HANDLE),body.data(),n);
}
std::vector<uint8_t> Reply(Status status,Op op,bool handled,uint32_t id,uint32_t nonce,const SessionSnapshot* view,const std::string& commit={}) {
  std::vector<uint8_t> b;PutMagic(b);Put8(b,kVersion);Put8(b,static_cast<uint8_t>(status));Put8(b,static_cast<uint8_t>(op));Put8(b,handled?1:0);Put32(b,id);Put32(b,nonce);
  PutString(b,commit);
  if(!view){Put8(b,0);return b;}
  Put8(b,1);PutString(b,view->input);PutString(b,view->preedit);Put32(b,static_cast<uint32_t>(view->input_cursor));
  Put32(b,static_cast<uint32_t>(view->page));Put32(b,static_cast<uint32_t>(view->page_size));Put32(b,static_cast<uint32_t>(view->highlighted));Put8(b,view->has_more?1:0);
  if(view->candidates.size()>64)throw std::length_error("candidate list limit");
  Put8(b,static_cast<uint8_t>(view->candidates.size()));
  for(const auto& c:view->candidates){PutString(b,c.text);PutString(b,c.comment);if(b.size()>kMaxReply)throw std::length_error("reply exceeds frame limit");}
  return b;
}
bool UnderTempFresh(const std::filesystem::path& p) {
  if(!p.is_absolute()||std::filesystem::exists(p))return false;
  for(const auto& part:p)if(part=="..")return false;
  if(!std::filesystem::is_directory(p.parent_path()))return false;
  auto fold=[](std::wstring s){for(auto&c:s)c=static_cast<wchar_t>(towlower(c));return s;};
  auto resolved=[](const std::filesystem::path& path)->std::wstring{
    HANDLE handle=CreateFileW(path.c_str(),0,FILE_SHARE_READ|FILE_SHARE_WRITE|FILE_SHARE_DELETE,nullptr,OPEN_EXISTING,FILE_FLAG_BACKUP_SEMANTICS,nullptr);
    if(handle==INVALID_HANDLE_VALUE)return {};
    wchar_t buffer[32768];const DWORD n=GetFinalPathNameByHandleW(handle,buffer,32768,FILE_NAME_NORMALIZED);
    CloseHandle(handle);return n&&n<32768?std::wstring(buffer,n):std::wstring();
  };
  const auto parent=fold(resolved(p.parent_path()));
  auto temp=fold(resolved(std::filesystem::temp_directory_path()));
  if(parent.empty()||temp.empty())return false;
  if(!temp.empty()&&temp.back()!=L'\\')temp.push_back(L'\\');
  if((parent+L"\\").rfind(temp,0)!=0)return false;
  const auto temp_path=std::filesystem::absolute(std::filesystem::temp_directory_path()).lexically_normal();
  const auto lexical_parent=std::filesystem::absolute(p.parent_path()).lexically_normal();
  const auto relative=lexical_parent.lexically_relative(temp_path);
  if(relative.empty()&&lexical_parent!=temp_path)return false;
  auto current=temp_path;
  const DWORD root_attributes=GetFileAttributesW(current.c_str());
  if(root_attributes==INVALID_FILE_ATTRIBUTES||(root_attributes&FILE_ATTRIBUTE_REPARSE_POINT))return false;
  for(const auto& part:relative){
    if(part==L".")continue;
    if(part==L"..")return false;
    current/=part;
    const DWORD attributes=GetFileAttributesW(current.c_str());
    if(attributes==INVALID_FILE_ATTRIBUTES||(attributes&FILE_ATTRIBUTE_REPARSE_POINT))return false;
  }
  return true;
}
}

int wmain(int argc,wchar_t**argv) {
  if(argc!=2){std::cerr<<"usage: core_test_server <new-temp-root>\n";return 2;}
#ifdef SUPERASSIST_DESKTOP
  DesktopProfile profile;
#endif
  HMODULE dll=nullptr;DLL_DIRECTORY_COOKIE cookie=nullptr;RimeApi*api=nullptr;bool initialized=false;int exit_code=0;
  try {
    std::filesystem::path root(argv[1]);
#ifdef SUPERASSIST_DESKTOP
    // Desktop is a fixed per-user location. Test harnesses still use fresh TEMP.
    if(root==L"--desktop") root=profile.Open();
    else
#endif
    if(!UnderTempFresh(root))return 3;
    auto user=(root/"user").u8string(),stage=(root/"stage").u8string(),log=root.u8string();
    std::filesystem::create_directories(user);std::filesystem::create_directories(stage);
    wchar_t module[MAX_PATH];const DWORD module_length=GetModuleFileNameW(nullptr,module,MAX_PATH);
    if(!module_length||module_length>=MAX_PATH)throw std::runtime_error("Core executable path unavailable");
    std::filesystem::path engine=std::filesystem::path(module).parent_path()/"core";
    // Isolated tests may point at read-only public assets while the package is
    // assembled. Normal launch always resolves from the executable directory.
#ifdef SUPERASSIST_ISOLATED_TEST
    if(const wchar_t* test_root=_wgetenv(L"SUPERASSIST_TEST_ASSET_ROOT"))engine=test_root;
#endif
    const auto dll_path=engine/L"rime.dll",shared_path=engine/L"rime-data";
    if(!std::filesystem::is_regular_file(dll_path)||!std::filesystem::is_directory(shared_path))
      throw std::runtime_error("package Core assets missing");
    cookie=AddDllDirectory(engine.c_str());dll=LoadLibraryExW(dll_path.c_str(),nullptr,LOAD_LIBRARY_SEARCH_DEFAULT_DIRS|LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR);
    if(!dll)throw std::runtime_error("cannot load shared librime");
    using GetApi=RimeApi*(*)();const FARPROC entry=GetProcAddress(dll,"rime_get_api");GetApi get=nullptr;
    std::memcpy(&get,&entry,sizeof(get));if(!get||(api=get())==nullptr)throw std::runtime_error("rime api missing");
    if(!RIME_API_AVAILABLE(api,setup)||!RIME_API_AVAILABLE(api,initialize)||!RIME_API_AVAILABLE(api,finalize))throw std::runtime_error("rime init API missing");
    const std::string shared=shared_path.u8string(),prebuilt=(shared_path/"build").u8string();
    RimeTraits traits{};RIME_STRUCT_INIT(RimeTraits,traits);traits.shared_data_dir=shared.c_str();traits.prebuilt_data_dir=prebuilt.c_str();
    traits.user_data_dir=user.c_str();traits.staging_dir=stage.c_str();traits.log_dir=log.c_str();traits.app_name="rime.superassist.coretest";
    api->setup(&traits);api->initialize(&traits);initialized=true;
    EngineLearning history;
    std::map<uint32_t,std::unique_ptr<CoreSession>> sessions;uint32_t next_id=1;
    for(;;) {
      std::vector<uint8_t> req;if(!ReadFrame(req))break;
      size_t p=0;Status status=Status::Ok;Op op=static_cast<Op>(0);uint32_t id=0,nonce=0;std::string commit;bool handled=false;
      CoreSession* s=nullptr;RankRequest rank;
      try {
        if(!HasMagic(req)) throw std::runtime_error("magic");
        p=4;
        if(Get8(req,p)!=kVersion) throw std::runtime_error("version");
        op=static_cast<Op>(Get8(req,p));id=Get32(req,p);
        if(op==Op::TestDelay){
#ifdef SUPERASSIST_ISOLATED_TEST
          Sleep(1000);
#else
          status=Status::BadOperation;
#endif
        }
        else if(op==Op::Create){
          if(id!=0||p!=req.size())throw std::runtime_error("create payload");
          id=next_id++;auto item=std::make_unique<CoreSession>(api);if(!item->ime.valid()||!item->ime.SelectSchema("superassist_pinyin_5")){status=Status::EngineFailure;id=0;}
          else {s=item.get();sessions.emplace(id,std::move(item));++s->nonce;handled=true;}
        } else {
          const auto it=sessions.find(id);if(it==sessions.end())status=Status::NoSession;else s=it->second.get();
          if(s&&status==Status::Ok) {
            if(op==Op::Hello && p==req.size()){
              if(smart::loader::stage.load()==0)smart::loader::Load(nullptr);
              if(!smart::Builtin().Ready()){status=Status::EngineFailure;}
              else{s->negotiated=true;handled=true;}
              if(!Send(Reply(status,op,handled,id,kEngineCapabilities,nullptr,std::to_string(SUPERASSIST_ENGINE_BUILD))))break;
              continue;
            }
            if(op==Op::Drain && s->negotiated && p==req.size()){
              if(!Send(Reply(Status::Ok,op,history.drained(),id,0,nullptr)))break;
              continue;
            }
            if((op==Op::Learn || op==Op::PostLearn) && s->negotiated){
              auto sequence=Get32(req,p);
              auto prev=GetString(req,p),word=GetString(req,p),phrase=GetString(req,p),repair=GetString(req,p);
              if(p!=req.size() || !sequence || sequence<s->lastLearn)throw std::runtime_error("stale learning");
              if(sequence>s->lastLearn){
                s->lastLearn=sequence;
                s->lastHint=history.accept(prev,word,phrase,repair);
              }
              if(op==Op::PostLearn)continue;
              if(!Send(Reply(Status::Ok,op,true,id,s->lastHint,nullptr)))break;
              continue;
            }
            if(s->negotiated && (op==Op::Key || op==Op::Backspace || op==Op::Delete || op==Op::PrevPage)){
              size_t ext=p+(op==Op::Key?8:0);
              if(ext>req.size())throw std::runtime_error("short op");
              const size_t end=ext;rank.read(req,ext);req.resize(end);
              rank.learned=rank.hintSequence && rank.hintSequence==s->lastLearn?s->lastHint:0;
            }
            switch(op){
              case Op::Key:{auto key=Get32(req,p);auto mask=Get32(req,p);
#ifdef SUPERASSIST_HABIT_TEST_ONLY
                if(const char* stall=std::getenv("SUPERASSIST_QA_STALL")){
                  if((key|32)==unsigned(*stall=='q'?'q':'n'))Sleep(700);
                }
#endif
#ifdef SUPERASSIST_DESKTOP
                // Desktop sends candidate selections via Op::Select, never as
                // arbitrary Rime keystrokes which could bypass preview.
                if (key<'a'||key>'z'||mask!=0) {status=Status::BadPayload;break;}
#endif
                handled=s->ime.ProcessKey(static_cast<int>(key),static_cast<int>(mask),&s->view);break;}
              case Op::Backspace:
#ifdef SUPERASSIST_HABIT_TEST_ONLY
                if(const auto* fault=std::getenv("SUPERASSIST_QA_OP");fault && *fault=='b')Sleep(700);
#endif
                handled=s->ime.ProcessBackspace(0,&s->view);break;
              case Op::Delete:handled=s->ime.ProcessDelete(0,&s->view);break;
              case Op::SetCaret:{auto pos=Get32(req,p);handled=s->ime.SetCaretPosition(pos,&s->view);break;}
              case Op::NextPage:handled=s->ime.ChangePage(false,&s->view);break;
              case Op::PrevPage:handled=s->ime.ChangePage(true,&s->view);break;
              case Op::Select:{
#ifdef SUPERASSIST_HABIT_TEST_ONLY
                if(const auto* fault=std::getenv("SUPERASSIST_QA_OP");fault && *fault=='p')Sleep(700);
#endif
                nonce=Get32(req,p);auto index=Get32(req,p);if(nonce!=s->nonce){status=Status::StaleSnapshot;break;}
                auto result=s->ime.SelectCandidate(s->view,index,&commit);
                if(result==CandidateSelectionResult::Rejected) {
                  // A rejected engine-side validation means the serialized
                  // candidate view can no longer be trusted. Expire it even
                  // when the caller supplied the current transport nonce.
                  status=Status::StaleSnapshot; s->view=SessionSnapshot{}; ++s->nonce;
                }
                else {
                  ++s->nonce;
                  s->view=SessionSnapshot{};
                  handled=true;
                  if(result==CandidateSelectionResult::SelectedWithoutCommit){
                    // Rime can confirm just one segment. Publish the remaining
                    // composition under a fresh nonce, never the consumed page.
                    if(s->ime.ReadSnapshot(&s->view) && !s->view.preedit.empty())
                      status=Status::SelectedWithoutCommit;
                    else {status=Status::EngineFailure;handled=false;}
                  }
                }
                break;}
              case Op::Commit:{auto result=s->ime.CommitComposition(&commit);if(result==CommitResult::Rejected)status=Status::EngineFailure;else {++s->nonce;s->view=SessionSnapshot{};handled=true;}break;}
              case Op::Cancel:if(!s->ime.CancelComposition())status=Status::EngineFailure;else{++s->nonce;s->view=SessionSnapshot{};handled=true;}break;
              case Op::Destroy:sessions.erase(it);s=nullptr;break;
              default:status=Status::BadOperation;break;
            }
            if(op!=Op::Select&&op!=Op::Commit&&op!=Op::Cancel&&op!=Op::Destroy&&status==Status::Ok)++s->nonce;
            (void)handled;
          }
        }
        if(p!=req.size()&&status==Status::Ok)status=Status::BadPayload;
      } catch(...) {status=Status::BadFrame;}
#ifdef SUPERASSIST_ISOLATED_TEST
      if(op==Op::TestDelay)status=Status::Ok;
#endif
      if(op==Op::PostLearn)break; // malformed one-way message: never desynchronise subsequent replies
      SessionSnapshot page;
      const auto* view=s?&s->view:nullptr;
      try{if(rank.enable)history.refresh();if(view && status==Status::Ok && rank.render(*view,page))view=&page;}catch(...){/* native fallback */}
      auto resp=Reply(status,op,handled,id,s?s->nonce:nonce,view,commit);
      if(!Send(resp))break;
    }
  } catch(const std::exception&e){std::cerr<<e.what()<<'\n';exit_code=1;}
  if(initialized&&api) api->finalize();
  if(dll) FreeLibrary(dll);
  if(cookie) RemoveDllDirectory(cookie);
  return exit_code;
}
#else
int main(){return 2;}
#endif

