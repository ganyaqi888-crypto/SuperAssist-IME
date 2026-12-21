#pragma once
#ifdef _WIN32
#include <windows.h>
#include <filesystem>
#include <vector>
#include <cstdint>
namespace superassist::corewire {
class PrivatePipeTransport {
 public:
  PrivatePipeTransport(const std::filesystem::path& server,const std::filesystem::path& scratch);
  ~PrivatePipeTransport();
  PrivatePipeTransport(const PrivatePipeTransport&)=delete;
  PrivatePipeTransport& operator=(const PrivatePipeTransport&)=delete;
  bool Exchange(const std::vector<uint8_t>& request,std::vector<uint8_t>& reply,DWORD timeout_ms=3000);
  void Disconnect();
 private:
  HANDLE write_=nullptr,read_=nullptr,process_=nullptr,timer_=nullptr;
  bool ReadUntil(void*,DWORD,DWORD);
};
}
#endif
