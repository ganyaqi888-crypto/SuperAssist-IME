// Run in an isolated profile. Exercise the fallback without a Rime process.
#include "src/tsf_native_processor.h"
#include "src/desktop_input.h"
#include "src/core_startup.h"
#include "src/quick_core.h"
#include <iostream>
using namespace superassist::corewire;
using namespace superassist::recovery;
#define CHECK(x) do{ if(!(x))return __LINE__; }while(false)
int main(){
  unsigned pages=0,words=0;
  for(auto row:phrase_detail::quickReadings){
    auto session=QuickCore::Create();
    std::vector<uint8_t> r;
    for(char c:row.code){
      std::vector<uint8_t> q;Put32(q,c);Put32(q,0);r=session->Call(Op::Key,1,q);
    }
    unsigned page=0;
    for(;;){
      size_t p=19;
      CHECK(GetString(r,p)==row.code);
      GetString(r,p);Get32(r,p);
      CHECK(Get32(r,p)==page);
      CHECK(Get32(r,p)==9);Get32(r,p);
      bool more=Get8(r,p)!=0;
      unsigned count=Get8(r,p);
      CHECK(count<=9 && count>0);
      ++pages;
      for(unsigned j=0;j<count;++j){
        auto text=GetString(r,p);GetString(r,p);
        size_t offset=(page*9+j)*3;
        if(offset<row.word.size()){
          CHECK(text==row.word.substr(offset,3));
          ++words;
        }
      }
      CHECK(more==((page+1)*27<row.word.size()));
      if(!more)break;
      r=session->Call(Op::NextPage,1);++page;
    }
    while(page){r=session->Call(Op::PrevPage,1);--page;}
    if(row.code=="lu"){
      std::vector<uint8_t> q;
      size_t p=12;Put32(q,Get32(r,p));Put32(q,5);
      auto result=session->Call(Op::Select,1,q);
      p=16;CHECK(GetString(result,p)==u8"卢");
    }
  }
  std::cout<<pages<<" pages, "<<words<<" readings verified\n";
}
