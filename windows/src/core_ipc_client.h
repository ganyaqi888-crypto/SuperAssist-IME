#pragma once
#include "core_wire.h"
#include <functional>
#include <stdexcept>

namespace superassist::corewire {
// Transport is supplied by the host (anonymous pipe in tests, private pipe in
// the service). A failed/partial exchange poisons the connection: callers must
// discard it rather than retry a possibly executed stateful request.
class Client {
 public:
  using Exchange = std::function<bool(const std::vector<uint8_t>&, std::vector<uint8_t>&)>;
  explicit Client(Exchange exchange) : exchange_(std::move(exchange)) {}
  std::vector<uint8_t> Call(Op op, uint32_t session, const std::vector<uint8_t>& payload = {}) {
    if(op==Op::PostLearn && !engine_)throw std::logic_error("notification before handshake");
    if (poisoned_ || !exchange_) throw std::runtime_error("IPC connection unavailable");
    std::vector<uint8_t> request; PutMagic(request); Put8(request,kVersion);
    Put8(request,static_cast<uint8_t>(op)); Put32(request,session);
    request.insert(request.end(),payload.begin(),payload.end());
    if(request.size()>kMaxRequest){poisoned_=true;throw std::length_error("IPC request too large");}
    std::vector<uint8_t> reply;
    try { if(!exchange_(request,reply)){disconnected_=poisoned_=true;throw std::runtime_error("IPC timeout or disconnect; connection discarded");} }
    catch(...) { poisoned_=true; throw; }
    try {
    if(op==Op::PostLearn && reply.empty())return {};
    if(reply.size()>kMaxReply||reply.size()<19||!HasMagic(reply))throw std::runtime_error("invalid IPC reply size or magic");
    size_t p=4;
    if(Get8(reply,p)!=kVersion)throw std::runtime_error("IPC version mismatch");
    const auto status=Get8(reply,p);
    if(status>static_cast<uint8_t>(Status::SelectedWithoutCommit))throw std::runtime_error("invalid IPC status");
    if(Get8(reply,p)!=static_cast<uint8_t>(op))throw std::runtime_error("IPC operation mismatch");
    if(Get8(reply,p)>1)throw std::runtime_error("invalid IPC handled flag");
    const uint32_t reply_id=Get32(reply,p); (void)Get32(reply,p); // snapshot nonce
    if(op==Op::Create ? reply_id==0 : reply_id!=session)throw std::runtime_error("IPC session mismatch");
    (void)GetString(reply,p); // commit
    const auto has_view=Get8(reply,p); if(has_view>1)throw std::runtime_error("invalid view marker");
    if(has_view) {
      (void)GetString(reply,p); (void)GetString(reply,p); (void)Get32(reply,p); (void)Get32(reply,p);
      const auto page_size=Get32(reply,p);const auto highlighted=Get32(reply,p); if(Get8(reply,p)>1)throw std::runtime_error("invalid IPC more flag"); const auto count=Get8(reply,p);
      if(count>64)throw std::runtime_error("candidate count limit");
      if(page_size>64||count>page_size||(highlighted!=UINT32_MAX&&highlighted>=count))throw std::runtime_error("invalid candidate page or highlight");
      for(uint8_t i=0;i<count;++i){(void)GetString(reply,p);(void)GetString(reply,p);}
    }
    if(p!=reply.size())throw std::runtime_error("IPC reply trailing bytes");
    return reply;
    } catch(...) { poisoned_=true; throw; }
  }
  bool Negotiate(uint32_t id){
    auto reply=Call(Op::Hello,id);
    size_t p=12;
    engine_=reply[5]==0 && reply[7]==1 && Get32(reply,p)==kEngineCapabilities;
    if(engine_){
      build_=GetString(reply,p);
      if(build_.empty() || build_.size()>16 || build_.find_first_not_of("0123456789")!=std::string::npos)engine_=false;
    }
    return engine_;
  }
  std::string build_;
  uint32_t learnSeq=0;
  bool engine() const noexcept{return engine_;}
  bool poisoned() const { return poisoned_; }
  bool disconnected() const noexcept { return disconnected_; }
 private:
  Exchange exchange_; bool engine_=false; bool poisoned_=false,disconnected_=false;
};
} // namespace superassist::corewire
