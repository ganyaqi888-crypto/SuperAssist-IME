#include "core_pipe_transport.h"
#include "core_wire.h"
#ifdef _WIN32
#include <algorithm>
#include <array>
#include <chrono>
#include <cstring>
#include <stdexcept>
#include <string>
#include <utility>

namespace superassist::corewire {
namespace {
struct Handle {
  HANDLE value;
  explicit Handle(HANDLE v) noexcept : value(v) {}
  Handle(const Handle&)=delete;
  Handle& operator=(const Handle&)=delete;
  HANDLE release() noexcept { return std::exchange(value,nullptr); }
  ~Handle(){ if(value && value!=INVALID_HANDLE_VALUE) CloseHandle(value); }
};

struct Attributes {
  LPPROC_THREAD_ATTRIBUTE_LIST value;
  ~Attributes(){DeleteProcThreadAttributeList(value);}
};
}
PrivatePipeTransport::PrivatePipeTransport(const std::filesystem::path& server,const std::filesystem::path& scratch){
  SECURITY_ATTRIBUTES sa{sizeof(sa),nullptr,TRUE};
  // Out parameters on failure are unspecified. Never publish them into
  // members or pass them to CloseHandle. All acquired resources are RAII.
  HANDLE r=nullptr,w=nullptr;
  if(!CreatePipe(&r,&w,&sa,65536)) throw std::runtime_error("input pipe");
  Handle input(r),writer(w);
  if(!CreatePipe(&r,&w,&sa,65536)) throw std::runtime_error("output pipe");
  Handle reader(r),output(w);
  if(!SetHandleInformation(writer.value,HANDLE_FLAG_INHERIT,0) ||
     !SetHandleInformation(reader.value,HANDLE_FLAG_INHERIT,0))
    throw std::runtime_error("private handles");
  Handle null_sink(CreateFileW(L"NUL",GENERIC_WRITE,FILE_SHARE_READ|FILE_SHARE_WRITE,&sa,
                              OPEN_EXISTING,FILE_ATTRIBUTE_NORMAL,nullptr));
  if(null_sink.value==INVALID_HANDLE_VALUE) throw std::runtime_error("private stderr");

  STARTUPINFOEXW si{};
  si.StartupInfo.cb=sizeof(si);
  si.StartupInfo.dwFlags=STARTF_USESTDHANDLES;
  si.StartupInfo.hStdInput=input.value;
  si.StartupInfo.hStdOutput=output.value;
  si.StartupInfo.hStdError=null_sink.value;
  SIZE_T bytes=0;
  InitializeProcThreadAttributeList(nullptr,1,0,&bytes);
  if(!bytes || bytes>65536) throw std::runtime_error("attribute size");
  std::vector<uint8_t> storage(bytes);
  si.lpAttributeList=reinterpret_cast<LPPROC_THREAD_ATTRIBUTE_LIST>(storage.data());
  if(!InitializeProcThreadAttributeList(si.lpAttributeList,1,0,&bytes)) throw std::runtime_error("attribute init");
  Attributes guard{si.lpAttributeList};
  HANDLE allowed[3]={input.value,output.value,null_sink.value};
  if(!UpdateProcThreadAttribute(si.lpAttributeList,0,PROC_THREAD_ATTRIBUTE_HANDLE_LIST,
                                allowed,sizeof(allowed),nullptr,nullptr))
    throw std::runtime_error("handle allowlist");
  auto exe=server.wstring();
  std::wstring command=L"\""+exe+L"\" \""+scratch.wstring()+L"\"";
  PROCESS_INFORMATION pi{};
  if(!CreateProcessW(exe.c_str(),command.data(),nullptr,nullptr,TRUE,
                    CREATE_NO_WINDOW|EXTENDED_STARTUPINFO_PRESENT,nullptr,nullptr,&si.StartupInfo,&pi))
    throw std::runtime_error("start private Core");
  Handle thread(pi.hThread);
  process_=pi.hProcess;
  read_=reader.release();
  write_=writer.release();
  // A private timer avoids changing global timer resolution. On older
  // systems CreateWaitableTimerExW can reject HIGH_RESOLUTION (0x2).
  timer_=CreateWaitableTimerExW(nullptr,nullptr,0x2,TIMER_MODIFY_STATE|SYNCHRONIZE);
}
PrivatePipeTransport::~PrivatePipeTransport(){Disconnect();}
void PrivatePipeTransport::Disconnect(){
  // The private server exits at EOF. Never delay input, host deactivation
  // or shell process teardown waiting for the Rime database to flush.
  Handle writer(std::exchange(write_,nullptr));
  Handle reader(std::exchange(read_,nullptr));
  Handle process(std::exchange(process_,nullptr));
  Handle timer(std::exchange(timer_,nullptr));
}

bool PrivatePipeTransport::ReadUntil(void* dest,DWORD count,DWORD timeout){
  auto* p=static_cast<uint8_t*>(dest);
  using Clock=std::chrono::steady_clock;
  const auto end=Clock::now()+std::chrono::milliseconds(timeout);
  unsigned waits=0;
  while(count){
    DWORD available=0;
    if(!PeekNamedPipe(read_,nullptr,0,nullptr,&available,nullptr))return false;
    if(available){
      DWORD got=0;
      if(!ReadFile(read_,p,std::min(count,available),&got,nullptr)||!got)return false;
      p+=got;
      count-=got;
      continue;
    }
    if(Clock::now()>=end)return false;
    if(++waits==1){ SwitchToThread(); continue; }
    LARGE_INTEGER due{};
    due.QuadPart=waits<6 ? -3500 : -20000;
    if(timer_ && SetWaitableTimer(timer_,&due,0,nullptr,nullptr,FALSE)){
      if(WaitForSingleObject(timer_,20)==WAIT_FAILED)return false;
    }else Sleep(1);
  }
  return true;
}
bool PrivatePipeTransport::Exchange(const std::vector<uint8_t>& request,std::vector<uint8_t>& reply,DWORD timeout){
  if(!write_||!read_||request.size()>kMaxRequest)return false;
  uint32_t n=static_cast<uint32_t>(request.size());
  std::array<uint8_t,kMaxRequest+4> frame;
  for(int i=0;i<4;++i)frame[i]=static_cast<uint8_t>(n>>(8*i));
  std::copy(request.begin(),request.end(),frame.begin()+4);
  DWORD wrote=0;
  const auto start=std::chrono::steady_clock::now();
  if(!WriteFile(write_,frame.data(),n+4,&wrote,nullptr)||wrote!=n+4){Disconnect();return false;}
  uint8_t prefix[4]{};
  // The preceding key/pick exchange has already consumed its reply. A
  // confirmed edit notification has no response frame; FIFO ordering makes
  // the next lookup observe the change without another synchronous wait.
  if(request.size()>=10 && request[5]==static_cast<uint8_t>(Op::PostLearn)){reply.clear();return true;}
  if(!ReadUntil(prefix,4,timeout)){Disconnect();return false;}
  n=uint32_t(prefix[0])|(uint32_t(prefix[1])<<8)|(uint32_t(prefix[2])<<16)|(uint32_t(prefix[3])<<24);
  if(n<19||n>kMaxReply){Disconnect();return false;}
  reply.resize(n);
  const auto spent=std::chrono::duration_cast<std::chrono::milliseconds>(
    std::chrono::steady_clock::now()-start).count();
  if(spent>=timeout||!ReadUntil(reply.data(),n,timeout-static_cast<DWORD>(spent))){Disconnect();return false;}
  return true;
}
}
#endif
