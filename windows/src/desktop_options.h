#pragma once
#include <windows.h>
#include <string>
#include <cstdio>
#include <algorithm>
#include <cstring>
namespace superassist::recovery {
struct DesktopOptions {
  bool dark=true,follow=true,below=false,punctuation=true,shift=true;
  bool minus=false,brackets=false,chinese=true,smart=true;
  int font=18,width=360;
  std::string layout="vertical",comments="show",content="pinyin",accent="lavender";
};
inline DesktopOptions ParseDesktopOptions(const std::string& text){
  DesktopOptions r;
  if(text.size()>65536||text.find('\0')!=std::string::npos)return r;
  bool valid=false;
  for(size_t a=0,b;a<text.size();a=b+1){
    b=text.find('\n',a); if(b==std::string::npos)b=text.size();
    auto end=b>a&&text[b-1]=='\r'?b-1:b;
    if(end<=a||end-a>160)continue;
    auto row=text.substr(a,end-a);
    if(a==0&&row.compare(0,3,"\xef\xbb\xbf")==0)row.erase(0,3);
    auto cut=row.find('=');if(cut==std::string::npos)continue;
    auto k=row.substr(0,cut),v=row.substr(cut+1);
    auto flag=[&](bool& target){if(v=="1"||v=="0")target=v=="1";};
    auto number=[&](int& target,int lo,int hi){
      if(v.empty()||v.size()>3||v.find_first_not_of("0123456789")!=std::string::npos)return;
      int x=std::atoi(v.c_str());if(x>=lo&&x<=hi)target=x;
    };
    if(k=="schema")valid=v=="1";
    if(k=="theme"){
      if(v=="light")r.dark=false;
      else if(v=="system"){
        DWORD n=1,sz=sizeof(n);
        if(RegGetValueW(HKEY_CURRENT_USER,L"Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize",L"AppsUseLightTheme",RRF_RT_REG_DWORD,nullptr,&n,&sz)==ERROR_SUCCESS)r.dark=!n;
      }
    }
    if(k=="accent"&&v.size()<32)r.accent=v;
    if(k=="candidate_layout"&&(v=="horizontal"||v=="wrap"))r.layout=v;
    if(k=="candidate_comments"&&(v=="hide"||v=="auto"))r.comments=v;
    if(k=="candidate_comment_content"&&(v=="gloss"||v=="code"))r.content=v;
    if(k=="comment_position")r.below=v=="below";
    if(k=="font_size")number(r.font,12,24);
    if(k=="max_width")number(r.width,200,800);
    if(k=="candidate_follow")flag(r.follow);
    if(k=="punctuation_paging")flag(r.punctuation);
    if(k=="minus_paging")flag(r.minus);
    if(k=="bracket_paging")flag(r.brackets);
    if(k=="shift_toggle")flag(r.shift);
    if(k=="default_chinese")flag(r.chinese);
    if(k=="smart_pinyin")flag(r.smart);
  }
  return valid?r:DesktopOptions{};
}
inline DesktopOptions ReadDesktopOptions() noexcept {
  try{
    struct Cache {ULONGLONG next=0; FILETIME stamp{}; DWORD size=0;DesktopOptions opts;};
    static thread_local Cache c;
    auto now=GetTickCount64();if(now<c.next)return c.opts;
    c.next=now+140;
    wchar_t base[1024]={};
    auto n=GetEnvironmentVariableW(L"LOCALAPPDATA",base,1024);
    if(n<3||n>=1024||base[1]!=L':'||base[2]!=L'\\')return c.opts;
    auto path=std::wstring(base)+L"\\SuperAssist-Windows\\settings.ini";
    WIN32_FILE_ATTRIBUTE_DATA a{};
    if(!GetFileAttributesExW(path.c_str(),GetFileExInfoStandard,&a)||a.nFileSizeHigh||a.nFileSizeLow>65536||
       (a.dwFileAttributes&(FILE_ATTRIBUTE_REPARSE_POINT|FILE_ATTRIBUTE_DIRECTORY)))return c.opts;
    if(c.size==a.nFileSizeLow&&!CompareFileTime(&c.stamp,&a.ftLastWriteTime))return c.opts;
    std::string text(a.nFileSizeLow,'\0');
    HANDLE f=CreateFileW(path.c_str(),GENERIC_READ,FILE_SHARE_READ|FILE_SHARE_WRITE|FILE_SHARE_DELETE,nullptr,OPEN_EXISTING,FILE_FLAG_OPEN_REPARSE_POINT,nullptr);
    if(f==INVALID_HANDLE_VALUE)return c.opts;
    DWORD bytes=0;BOOL ok=ReadFile(f,text.data(),a.nFileSizeLow,&bytes,nullptr); CloseHandle(f);
    if(ok&&bytes==a.nFileSizeLow){c.opts=ParseDesktopOptions(text);c.stamp=a.ftLastWriteTime;c.size=bytes;}
    return c.opts;
  }catch(...){return {};}
}
// Plain - and = are always available during Chinese composition. Preserve
// the legacy option for profiles that also paged with the shifted keys.
inline WPARAM SymbolPageKey(WPARAM key,bool shifted,bool legacy=false) noexcept{
  if((!shifted || legacy) && (key==VK_OEM_MINUS || key==VK_OEM_PLUS))
    return key==VK_OEM_PLUS?VK_NEXT:VK_PRIOR;
  return key;
}
inline WPARAM PagingKey(WPARAM key,bool composing,const DesktopOptions& o) noexcept{
  if(!composing)return key;
  if(o.punctuation&&(key==VK_OEM_PERIOD||key==VK_OEM_COMMA))return key==VK_OEM_PERIOD?VK_NEXT:VK_PRIOR;
  if(o.brackets&&(key==VK_OEM_4||key==VK_OEM_6))return key==VK_OEM_6?VK_NEXT:VK_PRIOR;
  return SymbolPageKey(key,(GetKeyState(VK_SHIFT)&0x8000)!=0,o.minus);
}
// No document, key or candidate data crosses this boundary. Presence and mode
// bits live only for the active text processor on this thread. The toolbar
// never sets these events; it only observes them and sends commands through
// toolbar_endpoint.h.
class ToolbarSignal{
  HANDLE event_=nullptr;
  HANDLE focus_event_=nullptr,punct_event_=nullptr,wide_event_=nullptr;
  bool focused_=true;
  static HANDLE Make(const wchar_t* kind) noexcept{
    wchar_t name[100];
    if(swprintf(name,100,L"Local\\SuperAssist.%ls.1127.%lu.%lu",kind,GetCurrentProcessId(),GetCurrentThreadId())<=0)return nullptr;
    return CreateEventW(nullptr,TRUE,FALSE,name);
  }
  void UpdateEvents(bool english,bool chinesePunctuation,bool fullwidth) noexcept{
    if(event_){if(focused_&&!english)SetEvent(event_);else ResetEvent(event_);}
    if(focus_event_){if(focused_)SetEvent(focus_event_);else ResetEvent(focus_event_);}
    if(punct_event_){if(chinesePunctuation)SetEvent(punct_event_);else ResetEvent(punct_event_);}
    if(wide_event_){if(fullwidth)SetEvent(wide_event_);else ResetEvent(wide_event_);}
  }
 public:
  void Start(bool english,bool chinesePunctuation,bool fullwidth) noexcept{
    if(!event_)event_=Make(L"Tip");
    if(!focus_event_)focus_event_=Make(L"Focus");
    if(!punct_event_)punct_event_=Make(L"Punct");
    if(!wide_event_)wide_event_=Make(L"Wide");
    UpdateEvents(english,chinesePunctuation,fullwidth);
  }
  void Focus(bool value,bool english,bool chinesePunctuation,bool fullwidth) noexcept {focused_=value; UpdateEvents(english,chinesePunctuation,fullwidth);}
  void Update(bool english,bool chinesePunctuation,bool fullwidth) noexcept {UpdateEvents(english,chinesePunctuation,fullwidth);}
  static void Close(HANDLE& h) noexcept {if(h){ResetEvent(h);CloseHandle(h);h=nullptr;}}
  void Stop() noexcept { Close(event_);Close(focus_event_);Close(punct_event_);Close(wide_event_);focused_=true; }
  ~ToolbarSignal(){Stop();}
};
}
