#pragma once
#include "desktop_options.h"
#include "utf8_strict.h"
#include <cstring>
namespace superassist::recovery {
namespace candidate_notes {
struct Dictionary {
  const DWORD *table=nullptr;
  const char *start=nullptr,*end=nullptr;
  DWORD count=0;
  Dictionary(){
    MEMORY_BASIC_INFORMATION m{};
    static const int resourceAnchor=1127;
    if(!VirtualQuery(&resourceAnchor,&m,sizeof(m)))return;
    auto mod=static_cast<HMODULE>(m.AllocationBase);
    HRSRC res=FindResourceW(mod,MAKEINTRESOURCEW(902),MAKEINTRESOURCEW(10));if(!res)return;
    auto size=SizeofResource(mod,res);
    auto ptr=static_cast<const DWORD*>(LockResource(LoadResource(mod,res)));
    if(!ptr||size<8||*ptr>(size-4)/4)return;
    count=*ptr;table=ptr+1;start=reinterpret_cast<const char*>(table+count);end=reinterpret_cast<const char*>(ptr)+size;
  }
  std::wstring Find(const std::wstring& word,bool meaning) const {
    if(!count||word.empty()||word.size()>100)return {};
    char key[420]={};
    if(!WideCharToMultiByte(CP_UTF8,WC_ERR_INVALID_CHARS,word.c_str(),-1,key,sizeof(key),nullptr,nullptr))return {};
    for(auto& ch:key) if(ch>='A'&&ch<='Z')ch+=32;
    DWORD a=0,b=count;
    while(a<b){
      auto i=a+(b-a)/2;
      if(table[i]>=static_cast<size_t>(end-start))return {};
      const char* w=start+table[i];
      auto next=[&](const char* p)->const char*{return p&&p<end?static_cast<const char*>(memchr(p,0,end-p)):nullptr;};
      const char* k=next(w);if(!k)return {};
      int cmp=strcmp(w,key);
      if(cmp<0){a=i+1;continue;}if(cmp>0){b=i;continue;}
      const char* p=k+1; const char* q=next(p);if(!q)return {};
      if(meaning&&q+1<end&&q[1]){auto z=next(q+1);if(z)return StrictUtf8ToWide(std::string(q+1,z));}
      return StrictUtf8ToWide(std::string(p,q));
    }
    return {};
  }
};
}
inline std::wstring CandidateNote(const std::wstring& word,const DesktopOptions& opts) noexcept{
  if(opts.comments=="hide"||word.empty()||word.size()>40)return {};
  try{
    static const candidate_notes::Dictionary dictionary;
    auto note=dictionary.Find(word,opts.content=="gloss");
    if(!note.empty()||word.size()==1)return note;
    for(auto ch:word){
      auto part=dictionary.Find(std::wstring(1,ch),false);
      if(part.empty())return {};
      if(!note.empty())note+=L' ';
      note+=part;
    }
    return note;
  }catch(...){return {};}
}
}
