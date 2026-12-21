#pragma once
#include <windows.h>
#include <algorithm>
#include <cstring>
#include <string>
#include <string_view>

// Native equivalents of Fluent.xaml. No WPF dependency inside a TSF host.
namespace superassist::recovery::candidate_theme {
constexpr int surfaceRadius=8,fieldRadius=5,gutter=4,spacing=8;
constexpr COLORREF Color(unsigned rgb){return RGB((rgb>>16)&255,(rgb>>8)&255,rgb&255);}
inline COLORREF Mix(COLORREF a,COLORREF b,int percent) {
  const auto blend=[percent](int x,int y){return (x*(100-percent)+y*percent)/100;};
  return RGB(blend(GetRValue(a),GetRValue(b)),blend(GetGValue(a),GetGValue(b)),blend(GetBValue(a),GetBValue(b)));
}
struct Palette {
  COLORREF surface,text,muted,highlight,selected,selectedNote,line,accent,hover,pressed;
};
enum class Mode { Default,System,Light,Dark };
struct Preference {
  Mode mode=Mode::Default;
  bool useAccent=true;
};
inline Preference Parse(std::string_view data) {
  Preference p;
  if(data.size()>=128 || data.find('\0')!=std::string_view::npos)return p;
  while(!data.empty()){
    const auto end=data.find('\n');
    auto line=data.substr(0,end);
    if(!line.empty() && line.back()=='\r')line.remove_suffix(1);
    if(line=="mode=light")p.mode=Mode::Light;
    if(line=="mode=dark")p.mode=Mode::Dark;
    if(line=="mode=system")p.mode=Mode::System;
    if(line=="accent=0")p.useAccent=false;
    if(end==std::string_view::npos)break;
    data.remove_prefix(end+1);
  }
  return p;
}
inline Mode CandidateMode(std::string_view data){
  Mode mode=Mode::Default;
  if(data.find('\0')!=std::string_view::npos)return mode;
  bool schema=false;
  if(data.substr(0,3)=="\xef\xbb\xbf")data.remove_prefix(3);
  while(!data.empty()){
    const auto end=data.find('\n');
    auto line=data.substr(0,end);
    if(!line.empty() && line.back()=='\r')line.remove_suffix(1);
    if(line=="schema=1")schema=true;
    if(line=="theme=light")mode=Mode::Light;
    if(line=="theme=dark")mode=Mode::Dark;
    if(line=="theme=system")mode=Mode::System;
    if(end==std::string_view::npos)break;
    data.remove_prefix(end+1);
  }
  return schema?mode:Mode::Default;
}
// Metadata only. Reopen the bounded settings files only when they change.
struct Stamp {
  FILETIME modified{};
  DWORD size=0;
  bool loaded=false;
  bool Load(const std::wstring& folder,const wchar_t* name,DWORD limit,std::string& text){
    const auto attrs=GetFileAttributesW(folder.c_str());
    if(attrs!=INVALID_FILE_ATTRIBUTES && (attrs&FILE_ATTRIBUTE_REPARSE_POINT))return false;
    const auto path=folder+name;
    WIN32_FILE_ATTRIBUTE_DATA info{};
    if(!GetFileAttributesExW(path.c_str(),GetFileExInfoStandard,&info)){
      const auto err=GetLastError();
      if(err!=ERROR_FILE_NOT_FOUND && err!=ERROR_PATH_NOT_FOUND)return false;
      loaded=false;text.clear();return true;
    }
    if((info.dwFileAttributes&(FILE_ATTRIBUTE_DIRECTORY|FILE_ATTRIBUTE_REPARSE_POINT)) ||
        info.nFileSizeHigh || info.nFileSizeLow>limit ||
        (loaded && size==info.nFileSizeLow && !CompareFileTime(&modified,&info.ftLastWriteTime)))return false;
    text.resize(info.nFileSizeLow);
    HANDLE f=CreateFileW(path.c_str(),GENERIC_READ,FILE_SHARE_READ|FILE_SHARE_WRITE|FILE_SHARE_DELETE,
                         nullptr,OPEN_EXISTING,FILE_FLAG_OPEN_REPARSE_POINT,nullptr);
    if(f==INVALID_HANDLE_VALUE)return false;
    DWORD got=0;
    const bool ok=ReadFile(f,text.data(),info.nFileSizeLow,&got,nullptr)!=FALSE;
    CloseHandle(f);
    if(!ok || got!=info.nFileSizeLow)return false;
    size=got;modified=info.ftLastWriteTime;loaded=true;
    return true;
  }
};
inline DWORD Setting(const wchar_t* path,const wchar_t* key,DWORD fallback){
  DWORD v=0,n=sizeof(v);
  return RegGetValueW(HKEY_CURRENT_USER,path,key,RRF_RT_REG_DWORD,nullptr,&v,&n)==ERROR_SUCCESS?v:fallback;
}
struct State {
  Preference global;
  Mode local=Mode::Default;
  Stamp settings,appearance;
  bool systemDark=false,contrast=false;
  COLORREF systemAccent=CLR_INVALID;
  int textScale=100;
  void SystemColors(){
    HIGHCONTRASTW hc{};hc.cbSize=sizeof(hc);
    contrast=SystemParametersInfoW(SPI_GETHIGHCONTRAST,sizeof(hc),&hc,0)&&(hc.dwFlags&HCF_HIGHCONTRASTON);
    systemDark=!Setting(L"Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize",L"AppsUseLightTheme",1);
    const auto argb=Setting(L"Software\\Microsoft\\Windows\\DWM",L"ColorizationColor",0);
    systemAccent=argb?Color(argb):GetSysColor(COLOR_HIGHLIGHT);
    textScale=std::clamp<int>(Setting(L"Software\\Microsoft\\Accessibility",L"TextScaleFactor",100),100,225);
  }
  // Invoked only by a low-priority window timer. Never open a file from
  // PaintTo or pointer events. The existing input settings parser collapses
  // explicit dark/light and system into one bool. Preserve that distinction.
  void Refresh(){
    wchar_t base[1024]={};
    const auto n=GetEnvironmentVariableW(L"LOCALAPPDATA",base,1024);
    if(n<3 || n>=1024 || base[1]!=L':' || base[2]!=L'\\')return;
    std::string text;
    if(appearance.Load(std::wstring(base)+L"\\SuperAssist",L"\\appearance.ini",127,text))
      global=Parse(text);
    if(settings.Load(std::wstring(base)+L"\\SuperAssist-Windows",L"\\settings.ini",65536,text))
      local=CandidateMode(text);
  }
  Palette Resolve(bool dark,const std::string& name)const{
    if(contrast){
      auto fg=GetSysColor(COLOR_WINDOWTEXT),sel=GetSysColor(COLOR_HIGHLIGHTTEXT);
      return {GetSysColor(COLOR_WINDOW),fg,fg,GetSysColor(COLOR_HIGHLIGHT),sel,sel,fg,sel,
              GetSysColor(COLOR_WINDOW),GetSysColor(COLOR_WINDOW)};
    }
    if(local==Mode::Dark || local==Mode::Light)dark=local==Mode::Dark;
    else if(global.mode!=Mode::Default)
      dark=global.mode==Mode::Dark || (global.mode==Mode::System && systemDark);
    else if(local==Mode::System || systemAccent!=CLR_INVALID)dark=systemDark;
    const auto bg=Color(dark?0x282828:0xffffff),fg=Color(dark?0xffffff:0x1b1b1b);
    COLORREF accent=Color(dark?0x60cdff:0x0067c0);
    // Respect the installed theme's explicit accent when no global override exists.
    if(global.mode==Mode::Default && name!="system"){
      struct Tint{const char* key;unsigned night,day;};
      constexpr Tint custom[]={{"purple_gray",0xd0bcff,0x6852ac},{"lavender",0xd0bcff,0x6852ac},
        {"pure_black",0xffffff,0x000000},{"blue",0xb4cafa,0x42639c},{"sakura_pink",0xffbdc6,0x8b173b},
        {"mint_green",0x98e898,0x015e11},{"cream_beige",0xebc8bc,0x62453b},
        {"sunset_gradient",0xffc0ad,0x882700},{"aurora_gradient",0x60eae1,0x005955},
        {"olivcelso_desert",0xf5cb70,0x624800}};
      for(const auto& t:custom)if(name==t.key){accent=Color(dark?t.night:t.day);break;}
    }else if(global.useAccent && systemAccent!=CLR_INVALID)accent=systemAccent;
    // The stripe is a shape cue. Keep all text neutral, including numbers,
    // even if Windows supplies an almost white or almost black accent.
    const int light=(GetRValue(accent)*3+GetGValue(accent)*6+GetBValue(accent))/10;
    if(dark && light<152)accent=Mix(accent,fg,55);
    if(!dark && light>130)accent=Mix(accent,fg,55);
    const auto active=Mix(bg,accent,dark?20:12);
    return {bg,fg,Color(dark?0xc5c5c5:0x616161),active,fg,Mix(active,fg,78),
            Color(dark?0x505050:0xcbcbcb),accent,Color(dark?0x363636:0xefefef),Color(dark?0x424242:0xe6e6e6)};
  }
};
}
