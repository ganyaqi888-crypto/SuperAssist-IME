#pragma once
#include <cstdint>
#include <stdexcept>
#include <string>
#include <vector>

namespace superassist::corewire {
constexpr uint32_t kMaxRequest = 4096;
constexpr uint32_t kMaxReply = 65536;
constexpr uint8_t kVersion = 2;
enum class Op : uint8_t { Create=1, Key=2, Backspace=3, Delete=4, NextPage=5, PrevPage=6,
                          Select=7, Commit=8, Cancel=9, Destroy=10, SetCaret=11, Hello=12, Learn=13, Drain=14, PostLearn=15, TestDelay=250 };
constexpr uint32_t kEngineCapabilities=0x43590407u; // CY, revision 4: ranking, learning, one-way commit notification
enum class Status : uint8_t { Ok=0, BadFrame=1, BadOperation=2, NoSession=3, StaleSnapshot=4,
                              EngineFailure=5, BadPayload=6, SelectedWithoutCommit=7 };

inline void Put8(std::vector<uint8_t>& b, uint8_t v) { b.push_back(v); }
inline void Put16(std::vector<uint8_t>& b, uint16_t v) { b.push_back(v&255); b.push_back(v>>8); }
inline void Put32(std::vector<uint8_t>& b, uint32_t v) { for(int i=0;i<4;++i)b.push_back((v>>(i*8))&255); }
inline uint8_t Get8(const std::vector<uint8_t>& b, size_t& p) { if(p>=b.size())throw std::runtime_error("short u8"); return b[p++]; }
inline uint16_t Get16(const std::vector<uint8_t>& b, size_t& p) { uint16_t a=Get8(b,p),c=Get8(b,p);return a|(c<<8); }
inline uint32_t Get32(const std::vector<uint8_t>& b, size_t& p) { uint32_t x=0;for(int i=0;i<4;++i)x|=uint32_t(Get8(b,p))<<(i*8);return x; }
inline void PutString(std::vector<uint8_t>& b, const std::string& s) {
  if(s.size()>4096) throw std::length_error("string too long");
  Put16(b,static_cast<uint16_t>(s.size()));
  b.insert(b.end(),s.begin(),s.end());
}
inline std::string GetString(const std::vector<uint8_t>& b,size_t& p) {
  const auto n=Get16(b,p); if(p>b.size()||n>b.size()-p)throw std::runtime_error("short string");
  std::string s(reinterpret_cast<const char*>(b.data()+p),n);p+=n;return s;
}
inline void PutMagic(std::vector<uint8_t>& b) { b.insert(b.end(),{'C','I','P','1'}); }
inline bool HasMagic(const std::vector<uint8_t>& b) { return b.size()>=4&&b[0]=='C'&&b[1]=='I'&&b[2]=='P'&&b[3]=='1'; }
}  // namespace superassist::corewire
