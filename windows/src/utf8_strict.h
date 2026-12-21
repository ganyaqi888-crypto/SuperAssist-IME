#pragma once
#ifdef _WIN32
#include <windows.h>
#include <climits>
#include <stdexcept>
#include <string>
namespace superassist::recovery {
inline std::wstring StrictUtf8ToWide(const std::string& bytes) {
  if(bytes.empty())return {};
  if(bytes.find('\0')!=std::string::npos)throw std::runtime_error("embedded NUL in UTF-8");
  if(bytes.size()>static_cast<size_t>(INT_MAX))throw std::length_error("UTF-8 too long");
  const int n=MultiByteToWideChar(CP_UTF8,MB_ERR_INVALID_CHARS,bytes.data(),static_cast<int>(bytes.size()),nullptr,0);
  if(n==0)throw std::runtime_error("invalid UTF-8");
  std::wstring out(static_cast<size_t>(n),L'\0');
  if(MultiByteToWideChar(CP_UTF8,MB_ERR_INVALID_CHARS,bytes.data(),static_cast<int>(bytes.size()),out.data(),n)!=n)
    throw std::runtime_error("UTF-8 conversion failed");
  return out;
}
}
#endif
