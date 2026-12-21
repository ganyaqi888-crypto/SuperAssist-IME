#pragma once
#include <cstdint>
#include <stdexcept>
#include <string>
#include <vector>

// Reconstructed from windows-current/SuperAssist.Settings/CoreManagement.cs.
// This is only its management message, NOT the undocumented key/candidate API.
// Pure codec: no named pipes, process launching, or access to the live profile.
namespace superassist::recovery {
using Bytes = std::vector<std::uint8_t>;
inline void U32(Bytes& b, std::uint32_t n) {
    for (int i=0; i<4; ++i) b.push_back(static_cast<std::uint8_t>(n >> (8*i)));
}
inline Bytes ManagementRequest(const std::string& action) {
    if (action.size()>4096) throw std::length_error("action exceeds recovery limit");
    Bytes b{'C','Y','R','2'};
    for (auto v : {12u,0u,0u,5u,1u,0u,0u}) U32(b,v);
    U32(b,static_cast<std::uint32_t>(action.size()));
    b.insert(b.end(),action.begin(),action.end());
    return b;
}
struct ManagementResult { bool success; std::string first,second,message; };
inline ManagementResult ManagementReply(const Bytes& b) {
    if (b.size()>16384 || b.size()<4 || b[0]!='C' || b[1]!='Y' || b[2]!='R' || b[3]!='2')
        throw std::invalid_argument("invalid management frame");
    std::size_t p=4;
    auto read32=[&]() {
        if (b.size()-p<4) throw std::invalid_argument("truncated integer");
        std::uint32_t n=0;
        for(int i=0;i<4;++i) n |= std::uint32_t(b[p++]) << (8*i);
        return n;
    };
    ManagementResult r{};
    r.success=read32()==1;
    for(int i=0;i<7;++i) read32(); // Fields have no assigned semantics yet.
    auto text=[&]() {
        auto n=read32();
        if(n>4096 || n>b.size()-p) throw std::invalid_argument("invalid text length");
        std::string s(b.begin()+p,b.begin()+p+n); p+=n; return s;
    };
    r.first=text(); r.second=text(); r.message=text();
    // Original managed reader permits trailers. Recovery parser deliberately
    // fails closed until a real versioned extension is documented.
    if(p!=b.size()) throw std::invalid_argument("unknown frame trailer");
    return r;
}
}
