#pragma once
// Toolbar mode conversions. Chinese punctuation keeps the existing table in
// desktop_input.h; ASCII punctuation and fullwidth output are derived here.
#include <windows.h>
#include "desktop_input.h"

namespace superassist::recovery {
inline wchar_t FullwidthAscii(wchar_t c) noexcept {
  if(c==L' ')return 0x3000;
  if(c>=0x21 && c<=0x7E)return static_cast<wchar_t>(c+0xFEE0);
  return 0;
}
inline wchar_t AsciiForChinesePunctuation(WPARAM key) noexcept {
  if(GetKeyState(VK_SHIFT)&0x8000){
    if(key==L'1')return L'!';
    if(key==VK_OEM_2)return L'?';
    if(key==VK_OEM_1)return L':';
    return 0;
  }
  if(key==VK_OEM_COMMA)return L',';
  if(key==VK_OEM_PERIOD)return L'.';
  if(key==VK_OEM_1)return L';';
  if(key==VK_OEM_5)return L'\\';
  return 0;
}
// Returns the punctuation mark implied by the current punctuation mode, or 0
// when the key is not a punctuation key handled by the toolbar modes.
inline wchar_t PunctuationMark(WPARAM key,bool asciiPunctuation,bool fullwidth) noexcept {
  const wchar_t chinese=ChinesePunctuation(key);
  if(!chinese)return 0;
  if(!asciiPunctuation)return chinese;
  const wchar_t ascii=AsciiForChinesePunctuation(key);
  if(!ascii)return chinese;
  return fullwidth?FullwidthAscii(ascii):ascii;
}
// Translates a direct (non-composing) key with the active keyboard layout.
// wFlags 0x4 keeps dead-key state untouched on Windows 10 1607+.
inline wchar_t DirectAsciiForKey(WPARAM key) noexcept {
  BYTE state[256]{};
  if(!GetKeyboardState(state))return 0;
  wchar_t buffer[8]{};
  const UINT scan=MapVirtualKeyW(static_cast<UINT>(key),MAPVK_VK_TO_VSC);
  const int count=ToUnicodeEx(static_cast<UINT>(key),scan,state,buffer,8,0x4,GetKeyboardLayout(0));
  if(count==1 && buffer[0]>=0x20 && buffer[0]<=0x7E)return buffer[0];
  return 0;
}
inline wchar_t FullwidthDirectKey(WPARAM key) noexcept {
  return FullwidthAscii(DirectAsciiForKey(key));
}
} // namespace superassist::recovery
