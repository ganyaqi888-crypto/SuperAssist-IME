#pragma once
#ifdef _WIN32
#include "core_pipe_transport.h"
#include "core_ipc_client.h"
#include <atomic>
#include "engine_release.h"
#include <filesystem>
#include <memory>
namespace superassist::recovery {
// The worker holds no TSF, processor or document pointers. It may finish
// after Deactivate. Its result is transferred once, on the owning TSF thread.
class CoreStartup final {
  using Transport=corewire::PrivatePipeTransport;
  using Client=corewire::Client;
  struct Ticket {
    std::shared_ptr<CoreStartup> job;
    HMODULE module;
  };
  void Open(HMODULE module){
    wchar_t path[MAX_PATH],temp[MAX_PATH];
    DWORD n=GetModuleFileNameW(module,path,MAX_PATH);
    if(!n || n>=MAX_PATH)return;
    n=GetTempPathW(MAX_PATH,temp);
    if(!n || n>=MAX_PATH)return;
    const auto home=std::filesystem::path(path).parent_path();
    watch=std::make_shared<release::Watch>(home);
    seen=version=release::desired(home);
    if(version=="!"){failure="marker";if(checkOnly)return;version.clear();}
    if(version==reject)version.clear();
    if(checkOnly && version==current)return;
    if(!version.empty()){
      auto base=home/L"engines";
      auto folder=base/version;
      try{
        failure="integrity";
        if(release::regular(base,true) && release::verify(folder)){
          failure="startup";
          Connect(home,folder,temp,true);
          if(session)return;
        }
      }catch(...){}
      if(checkOnly)return; // failed preflight never evicts a healthy engine
      version.clear();
    }
    // Installed base and hot engines use the same learning/ranking protocol.
    // A missing model must still leave the native fallback available.
    if(std::filesystem::is_regular_file(home/L"installed.desktop")){
      try{Connect(home,home,temp,true);}catch(...){}
      if(session || abandoned.load())return;
    }
    Connect(home,home,temp,false);
  }
  void Connect(const std::filesystem::path& home,const std::filesystem::path& folder,
               const wchar_t* temp,bool negotiate){
    const auto exe=folder/L"core_private_server.exe";
    auto attrs=GetFileAttributesW(exe.c_str());
    if(attrs==INVALID_FILE_ATTRIBUTES || (attrs&(FILE_ATTRIBUTE_REPARSE_POINT|FILE_ATTRIBUTE_DIRECTORY)))return;
    static std::atomic<unsigned> count{1};
    auto scratch=std::filesystem::path(temp)/(L"superassist-pilot-"+std::to_wstring(GetCurrentProcessId())+L"-"+
                 std::to_wstring(GetTickCount64())+L"-"+std::to_wstring(count++));
#ifndef SUPERASSIST_HABIT_TEST_ONLY
    if(std::filesystem::is_regular_file(home/L"installed.desktop"))scratch=L"--desktop";
#endif
    if(abandoned.load())return;
    auto link=std::make_unique<Transport>(exe,scratch);
    auto remote=std::make_unique<Client>([wire=link.get(),negotiate](const auto& request,auto& reply){
      const auto op=static_cast<corewire::Op>(request.at(5));
      // Initial database creation runs only here. Interactive operations
      // retain the shorter deadline, including on focus changes.
      const DWORD timeout=(op==corewire::Op::Create||op==corewire::Op::Hello)?30000u:(negotiate?130u:(op==corewire::Op::Cancel?150u:450u));
      return wire->Exchange(request,reply,timeout);
    });
    if(abandoned.load())return;
    const auto reply=remote->Call(corewire::Op::Create,0);
    size_t pos=8;
    const auto id=corewire::Get32(reply,pos);
    if(reply[5]!=static_cast<unsigned>(corewire::Status::Ok) || !id || abandoned.load())return;
    if(negotiate){failure="protocol";if(!remote->Negotiate(id))return;}
    failure.clear();
    transport=std::move(link);
    client=std::move(remote);
    session=id;
  }
  static DWORD WINAPI Worker(void* context) noexcept {
    HMODULE module=nullptr;
    {
      std::unique_ptr<Ticket> ticket(static_cast<Ticket*>(context));
      module=ticket->module;
      try{ticket->job->Open(module);}catch(...){}
      ticket->job->done.store(true,std::memory_order_release);
    }
    if(module && module!=GetModuleHandleW(nullptr))FreeLibraryAndExitThread(module,0);
    return 0;
  }
 public:
  std::atomic<bool> done{false},abandoned{false};
  std::unique_ptr<Transport> transport;
  std::unique_ptr<Client> client;
  unsigned session=0;
  std::shared_ptr<release::Watch> watch;
  std::string current,version,reject,seen,failure;
  bool checkOnly=false;
  static std::shared_ptr<CoreStartup> Begin(bool check=false,std::string current={},std::string reject={}){
    auto job=std::make_shared<CoreStartup>();
    job->current=std::move(current);job->checkOnly=check;job->reject=std::move(reject);
    static const int anchor=1127;
    HMODULE module=nullptr;
    if(!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS,reinterpret_cast<LPCWSTR>(&anchor),&module))
      return {};
    auto* ticket=new(std::nothrow) Ticket{job,module};
    HANDLE thread=ticket?CreateThread(nullptr,0,&Worker,ticket,0,nullptr):nullptr;
    if(!thread){
      delete ticket;
      if(module!=GetModuleHandleW(nullptr))FreeLibrary(module);
      return {};
    }
    CloseHandle(thread);
    return job;
  }
};
}
#endif
