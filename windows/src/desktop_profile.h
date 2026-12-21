#pragma once
#include <windows.h>
#include <shlobj.h>
#include <filesystem>
#include <string>
#include <stdexcept>

// Each concurrently active private librime instance needs a single-writer
// userdb. Reuse the lowest available persistent slot on subsequent starts.
class DesktopProfile final {
  HANDLE lock_=INVALID_HANDLE_VALUE;
  static void Directory(const std::filesystem::path& path) {
    if(!CreateDirectoryW(path.c_str(),nullptr) && GetLastError()!=ERROR_ALREADY_EXISTS)
      throw std::runtime_error("cannot create profile");
    const auto a=GetFileAttributesW(path.c_str());
    if(a==INVALID_FILE_ATTRIBUTES || !(a&FILE_ATTRIBUTE_DIRECTORY) || (a&FILE_ATTRIBUTE_REPARSE_POINT))
      throw std::runtime_error("invalid profile directory");
  }
public:
  DesktopProfile()=default;
  DesktopProfile(const DesktopProfile&)=delete;
  ~DesktopProfile(){if(lock_!=INVALID_HANDLE_VALUE)CloseHandle(lock_);}
  std::filesystem::path Open(){
    PWSTR local=nullptr;
    if(FAILED(SHGetKnownFolderPath(FOLDERID_LocalAppData,0,nullptr,&local)) || !local)
      throw std::runtime_error("no per-user directory");
    std::filesystem::path base(local); CoTaskMemFree(local);
    base/=L"SuperAssist-Native";Directory(base);
    base/=L"rime-v1";Directory(base);
    for(unsigned i=0;i<64;++i){
      auto dir=base/(L"profile-"+std::to_wstring(i));
      Directory(dir);
      lock_=CreateFileW((dir/L"writer.lock").c_str(),GENERIC_WRITE,0,nullptr,OPEN_ALWAYS,
                        FILE_ATTRIBUTE_NORMAL|FILE_FLAG_OPEN_REPARSE_POINT,nullptr);
      if(lock_==INVALID_HANDLE_VALUE){
        if(GetLastError()==ERROR_SHARING_VIOLATION)continue;
        throw std::runtime_error("profile lock failed");
      }
      Directory(dir/L"user");Directory(dir/L"stage");
      return dir;
    }
    throw std::runtime_error("profile limit");
  }
};
