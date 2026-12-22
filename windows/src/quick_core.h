#pragma once
#include "core_ipc_client.h"
#include "phrase_extra.h"
#include "quick_readings.h"
#include "smart_pinyin.h"
#include "desktop_options.h"

namespace superassist::recovery {
// A session-local, read-only candidate page while the private Rime worker
// opens. The ordinary TSF selection/acknowledgment code handles its edits.
// No external IPC endpoints or changes to installed Rime assets.
class QuickCore final {
  static constexpr size_t width=9;
  unsigned page_=0;
  size_t readingBytes_=0;
  bool More()const{return (page_+1)*width*3<readingBytes_;}
  unsigned nonce_=0;
  std::string code_;
  std::vector<std::string> words_;

  template<class List> static auto Find(const List& list,std::string_view code){
    return std::lower_bound(std::begin(list),std::end(list),code,[](const auto& row,auto key){return row.code<key;});
  }
  void Add(std::string_view word){
    if(word.empty() || words_.size()>=width || std::find(words_.begin(),words_.end(),word)!=words_.end())return;
    words_.emplace_back(word);
  }
  template<class List> void Append(const List& list){
    for(auto* row=Find(list,code_);row!=std::end(list) && row->code==code_ && words_.size()<width;++row)
      Add(row->word);
  }
  void Compose(bool supplement=true,unsigned page=0){
    page_=page;readingBytes_=0;
    using namespace phrase_detail;
    words_.clear();
    if(code_.empty())return;
    auto* row=Find(quickReadings,code_);
    if(row!=std::end(quickReadings) && row->code==code_){
      readingBytes_=row->word.size();
      for(size_t j=page_*width*3;j+3<=readingBytes_ && words_.size()<width;j+=3)
        Add(row->word.substr(j,3));
    }
    if(page_)return;
    Append(approved);Append(extra);
    if(supplement && words_.empty() && ReadDesktopOptions().smart)Add(smart::Builtin().Decode(code_).text);
  }

  bool Exchange(const std::vector<uint8_t>& request,std::vector<uint8_t>& reply){
    using namespace corewire;
    size_t pos=5;
    const auto op=static_cast<Op>(Get8(request,pos));
    const auto id=Get32(request,pos);
    if(id!=1 && op!=Op::Create)return false;
    Status status=Status::Ok;
    bool handled=true;
    std::string result;
    switch(op){
      case Op::Key:{
        const auto c=Get32(request,pos);
        if(c<'a' || c>'z' || Get32(request,pos)!=0)return false;
        if(code_.size()>=smart::MaxCode){handled=false;break;}
        code_.push_back(char(c));Compose();break;
      }
      case Op::Backspace:
        if(!code_.empty())code_.pop_back();
        Compose();break;
      case Op::Delete:break;
      case Op::NextPage:
        if(More())Compose(false,page_+1);else handled=false;
        break;
      case Op::PrevPage:
        if(page_)Compose(false,page_-1);else handled=false;
        break;
      case Op::Select:{
        const auto nonce=Get32(request,pos),slot=Get32(request,pos);
        if(nonce!=nonce_ || slot>=words_.size()){
          status=Status::StaleSnapshot;handled=false;break;
        }
        result=words_[slot];
        code_.clear();Compose(false);break;
      }
      case Op::Commit:
        result=words_.empty()?code_:words_.front();
        code_.clear();Compose(false);break;
      case Op::Create:case Op::Cancel:case Op::Destroy:
        code_.clear();Compose(false);break;
      default:return false;
    }
    if(pos!=request.size())return false;
    ++nonce_;
    reply.clear();
    PutMagic(reply);Put8(reply,kVersion);Put8(reply,static_cast<uint8_t>(status));
    Put8(reply,static_cast<uint8_t>(op));Put8(reply,handled?1:0);
    Put32(reply,1);Put32(reply,nonce_);
    PutString(reply,result);Put8(reply,1);
    PutString(reply,code_);PutString(reply,code_);Put32(reply,unsigned(code_.size()));
    Put32(reply,page_);Put32(reply,width);Put32(reply,words_.empty()?UINT32_MAX:0);
    Put8(reply,More()?1:0);Put8(reply,static_cast<uint8_t>(words_.size()));
    for(const auto& word:words_){PutString(reply,word);PutString(reply,"");}
    return true;
  }
 public:
  // Initialize the current unpublished spelling directly. Never submit a
  // historical event or query user files while the document is locked.
  static std::unique_ptr<corewire::Client> Resume(std::string code,unsigned nonce,
                                                  std::vector<std::string>& words,bool& more){
    QuickCore snapshot;
    snapshot.code_=std::move(code);
    snapshot.nonce_=nonce;
    snapshot.Compose(false);
    words=snapshot.words_;more=snapshot.More();
    return std::make_unique<corewire::Client>(
        [state=std::move(snapshot)](const auto& q,auto& r) mutable {return state.Exchange(q,r);});
  }
  static std::unique_ptr<corewire::Client> Create(){
    return std::make_unique<corewire::Client>(
        [state=QuickCore{}](const auto& q,auto& r) mutable {return state.Exchange(q,r);});
  }
};
}
