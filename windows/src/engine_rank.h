#pragma once
#include "rank_pipeline.h"
#include "rime_session.h"
#include "core_wire.h"
namespace superassist::recovery {
struct RankRequest {
  bool enable=false,repair=false;
  uint32_t previous=UINT32_MAX,hintSequence=0;
  wchar_t learned=0;
  void read(const std::vector<uint8_t>& req,size_t& p){
    if(p==req.size())return;
    if(req.size()-p!=10||corewire::Get8(req,p)!=0xc3)throw std::runtime_error("rank extension");
    enable=true;repair=corewire::Get8(req,p)!=0;
    previous=corewire::Get32(req,p);
    hintSequence=corewire::Get32(req,p);
  }
  bool render(const SessionSnapshot& view,SessionSnapshot& page)const{
    const auto& code=view.input;
    if(!enable || view.page || view.candidates.empty() || code.empty() || code.size()>smart::MaxCode ||
       view.input_cursor!=code.size() || !intel::IsLowerCode(code) ||
       (code.size()==1 && !std::strchr("bpmfdtnlgkhjqxzcsryw",code[0])) ||
       !std::all_of(view.preedit.begin(),view.preedit.end(),[](unsigned char c){return c<128;}))return false;
    std::vector<std::string> raw;
    for(const auto& item:view.candidates)raw.push_back(item.text);
    const auto preedit=StrictUtf8ToWide(view.preedit);
    bool promoted=false,recall=false;
    std::vector<size_t> slots;
    NativeTail tail(raw,true);
    RankPage(code,raw,true,previous,true,false,slots,promoted,recall,preedit);
    std::vector<std::wstring> display;
    for(const auto& word:raw)display.push_back(StrictUtf8ToWide(word));
    SupplementPage(code,preedit,display,slots,raw,previous,promoted,recall,learned,repair,nullptr);
    tail.Append(display,slots);
    if(display.empty() || display.size()>64 || display.size()!=slots.size())return false;
    page=view;
    page.candidates.clear();
    page.page_size=std::max(view.page_size,int(display.size()));
    page.highlighted=0;
    for(size_t i=0;i<display.size();++i){
      // Metadata is sent only on negotiated ranked replies. The original
      // Rime snapshot (including comments and owner token) stays untouched.
      const size_t slot=slots[i];
      const size_t tag=slot>=smart::Synthetic-16?128+(smart::Synthetic-slot):slot;
      if(tag>=64 && (tag<128 || tag>144))return false;
      page.candidates.push_back({intel::Narrow(display[i]),std::string{'C','3',char(tag),char(promoted+2*recall)}});
    }
    return true;
  }
};
}
