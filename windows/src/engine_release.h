#pragma once
#include <windows.h>
#include <wincrypt.h>
#include <filesystem>
#include <fstream>
#include <array>
#include <string>
#include <memory>
namespace superassist::recovery::release {
namespace fs=std::filesystem;
// The install directory and releases are admin-written. Hashes detect torn
// copies, they are not signatures. No executable paths from user settings.
inline bool regular(const fs::path& p,bool dir=false){
  auto a=GetFileAttributesW(p.c_str());
  return a!=INVALID_FILE_ATTRIBUTES && !(a&FILE_ATTRIBUTE_REPARSE_POINT) &&
         bool(a&FILE_ATTRIBUTE_DIRECTORY)==dir;
}
inline std::string digest(const fs::path& file){
  if(!regular(file))return {};
  struct Context{
    HCRYPTPROV provider=0; HCRYPTHASH hash=0;
    ~Context(){if(hash)CryptDestroyHash(hash);if(provider)CryptReleaseContext(provider,0);}
  } c;
  if(!CryptAcquireContextW(&c.provider,nullptr,nullptr,PROV_RSA_AES,CRYPT_VERIFYCONTEXT) ||
     !CryptCreateHash(c.provider,CALG_SHA_256,0,0,&c.hash))return {};
  std::ifstream in(file,std::ios::binary);
  if(!in)return {};
  std::array<char,16384> buf;
  while(in){
    in.read(buf.data(),buf.size());
    if(in.gcount() && !CryptHashData(c.hash,reinterpret_cast<BYTE*>(buf.data()),DWORD(in.gcount()),0))return {};
  }
  BYTE hash[32];DWORD n=32;
  if(!in.eof() || !CryptGetHashParam(c.hash,HP_HASHVAL,hash,&n,0) || n!=32)return {};
  std::string result;
  for(auto b:hash){result+="0123456789abcdef"[b>>4];result+="0123456789abcdef"[b&15];}
  return result;
}
inline std::string desired(const fs::path& home){
  const auto path=home/L"engines"/L"engine.active";
  if(!regular(path)||fs::file_size(path)>48)return "!";
  std::ifstream stream(path);std::string id;
  if(!(stream>>id)||id.empty()||id.size()>32||
     id.find_first_not_of("0123456789abcdefghijklmnopqrstuvwxyz-")!=std::string::npos)return "!";
  std::string extra;if(stream>>extra)return "!";
  if(id=="base")return {};
  return id;
}
inline bool verify(const fs::path& folder){
  const auto list=folder/L"engine.sha256";
  for(auto dir:{"","core","core/rime-data","core/rime-data/build","dicts"})
    if(!regular(folder/dir,true))return false;
  if(!regular(list)||fs::file_size(list)>4096)return false;
  std::ifstream in(list);std::string hash,name;
  for(auto file:{"core_private_server.exe","SuperAssist.Smart.1127.bin","core/rime.dll",
      "core/rime-data/build/superassist_pinyin_5.schema.yaml","core/rime-data/build/default.yaml",
      "core/rime-data/build/pinyin_simp.prism.bin","core/rime-data/build/pinyin_simp.reverse.bin",
      "core/rime-data/build/pinyin_simp.table.bin","english.txt","dicts/wubi86.tsv","dicts/wubi98.tsv","dicts/cangjie.tsv","dicts/quick.tsv"}){
    if(!(in>>hash>>name)||name!=file||hash.size()!=64||digest(folder/file)!=hash)return false;
  }
  return !(in>>name);
}
struct Watch {
  fs::path root;
  HANDLE event=INVALID_HANDLE_VALUE;
  Watch(const fs::path& home):root(home),event(FindFirstChangeNotificationW((home/L"engines").c_str(),FALSE,
      FILE_NOTIFY_CHANGE_FILE_NAME)){}
  ~Watch(){if(event!=INVALID_HANDLE_VALUE)FindCloseChangeNotification(event);}
  Watch(const Watch&)=delete;
  bool changed(const std::string& seen){
    if(event==INVALID_HANDLE_VALUE || WaitForSingleObject(event,0)!=WAIT_OBJECT_0)return false;
    FindNextChangeNotification(event);
    try{return desired(root)!=seen;}catch(...){return false;}
  }
};
}
