#include "candidate_window.h"
#ifdef _WIN32
#include "desktop_options.h"
#include "candidate_notes.h"
#include <windowsx.h>
#include <algorithm>
#include <cstdint>

namespace superassist::recovery {
namespace {
int Scale(int n,UINT dpi) { return MulDiv(n,static_cast<int>(dpi?std::clamp(dpi,48u,768u):96),96); }
int Width(const RECT& box) { return static_cast<int>(box.right-box.left); }
int Height(const RECT& box) { return static_cast<int>(box.bottom-box.top); }

RECT PlacePopup(RECT caret,RECT work,UINT dpi,int width,int height,bool follow) {
  if (work.right<=work.left||work.bottom<=work.top) return {};
  width=std::min(width,Width(work));
  height=std::min(height,Height(work));
  int left=work.left+(Width(work)-width)/2;
  int top=work.bottom-height-Scale(12,dpi);
  if (follow) {
    left=caret.left;
    top=caret.bottom+Scale(4,dpi);
    if (top+height>work.bottom) top=caret.top-Scale(4,dpi)-height;
  }
  left=std::clamp<int>(left,work.left,work.right-width);
  top=std::clamp<int>(top,work.top,work.bottom-height);
  return {left,top,left+width,top+height};
}

// Always measure and draw with the same face and DPI. No HWND or screen DC needed.
struct Fonts {
  static HFONT Make(int px) {
    return CreateFontW(-px,0,0,0,FW_NORMAL,FALSE,FALSE,FALSE,DEFAULT_CHARSET,
        OUT_DEFAULT_PRECIS,CLIP_DEFAULT_PRECIS,CLEARTYPE_QUALITY,DEFAULT_PITCH,L"Microsoft YaHei UI");
  }
  HFONT word,note;
  Fonts(int font,UINT dpi):word(Make(Scale(font,dpi))),note(Make(Scale(std::max(11,font*11/19),dpi))){}
  ~Fonts() { if (word) DeleteObject(word); if (note) DeleteObject(note); }
  Fonts(const Fonts&)=delete;
  Fonts& operator=(const Fonts&)=delete;
};

int Measure(HDC dc,HFONT font,const std::wstring& text,int fallback) {
  if (text.empty()) return 0;
  SIZE size{};
  if (dc&&font) {
    auto old=SelectObject(dc,font);
    if (old) {
      GetTextExtentPoint32W(dc,text.c_str(),static_cast<int>(text.size()),&size);
      SelectObject(dc,old);
    }
  }
  return size.cx>0?static_cast<int>(size.cx):fallback*static_cast<int>(text.size());
}

struct Metrics { int prefix,word,note,width; };

// Shrink the longest cells first. A long phrase must not push the other digits off screen.
void FitSingleLine(std::vector<Metrics>& sizes,int available) {
  int low=0,high=available;
  auto used=[&](int cap) {
    int64_t total=0;
    for (const auto& cell:sizes) total+=std::min(cap,cell.width);
    return total;
  };
  if (used(high)<=available) return;
  while (low+1<high) {
    const int mid=low+(high-low)/2;
    if (used(mid)<=available) low=mid;
    else high=mid;
  }
  int extra=available-static_cast<int>(used(low));
  for (auto& cell:sizes) if (cell.width>low) {
    cell.width=low+(extra>0?1:0);
    if (extra>0) --extra;
  }
}

CandidateGeometry Layout(RECT caret,RECT work,UINT dpi,const DesktopOptions& opt,int font,
                         const std::vector<std::wstring>& words,std::vector<std::wstring>& notes) {
  CandidateGeometry result;
  if (words.empty()||work.right<=work.left||work.bottom<=work.top) return result;
  const auto dp=[dpi](int px){return Scale(px,dpi);};
  const bool wrap=opt.layout=="wrap",vertical=!wrap&&opt.layout!="horizontal";
  const bool below=opt.below&&opt.follow&&!vertical;
  const int limit=(vertical||wrap)?std::min(dp(std::clamp(opt.width,200,800)),Width(work)):Width(work);
  const int pad=std::min(dp(5),limit/6),inset=dp(8),gap=dp(8);
  const int maxInner=limit-2*pad;
  std::vector<Metrics> sizes(words.size());
  notes.resize(words.size());
  for (size_t i=0;i<words.size();++i)
    if (opt.comments!="hide") notes[i]=CandidateNote(words[i],opt);
  Fonts fonts(font,dpi);
  HDC dc=CreateCompatibleDC(nullptr);
  for (size_t i=0;i<words.size();++i) {
    auto& m=sizes[i];
    m.prefix=Measure(dc,fonts.word,std::to_wstring(i+1)+L" ",dp(font));
    m.word=Measure(dc,fonts.word,words[i],dp(font));
    m.note=Measure(dc,fonts.note,notes[i],dp(12));
  }
  if (dc) DeleteDC(dc);

  auto measureWidth=[&]() {
    int inner=0;
    for (auto& m:sizes) {
      int text=below?std::max(m.word,m.note):m.word+(m.note?gap+m.note:0);
      m.width=std::min(maxInner,m.prefix+text+2*inset+dp(4));
      inner=vertical?std::max(inner,m.width):std::min(maxInner,inner+m.width);
    }
    return std::min(limit,std::max(dp(160),inner+2*pad));
  };
  int width=measureWidth();
  // Match the settings preview's logical-pixel threshold for automatic comments.
  if (opt.comments=="auto"&&width*19<dp(480)*std::max(19,font)) {
    for (auto& m:sizes) m.note=0;
    notes.assign(words.size(),{});
    width=measureWidth();
  }
  const bool secondLine=below&&std::any_of(sizes.begin(),sizes.end(),[](const Metrics& m){return m.note>0;});
  const int inner=width-2*pad;
  if (!vertical&&!wrap) FitSingleLine(sizes,inner);
  const int row=dp(secondLine?std::max(44,font+std::max(11,font*11/19)+14):std::max(36,font+16));
  const int yPad=dp(2);
  int x=pad,y=yPad;
  result.row_height=row;
  result.cells.reserve(words.size());
  for (const auto& m:sizes) {
    const int span=vertical?inner:m.width;
    if (x>pad&&(vertical||(wrap&&x+span>width-pad))) { x=pad; y+=row; }
    CandidateCell c;
    c.hit={x,y,x+span,y+row};
    const int margin=std::min(inset,span/8);
    const int right=x+span-margin;
    const int wordX=std::min(right,x+margin+m.prefix);
    const int baselineEnd=secondLine?y+dp(font+7):y+row;
    c.number={x+margin,y,wordX,baselineEnd};
    c.word={wordX,y,right,baselineEnd};
    if (m.note&&below) {
      c.note={wordX,baselineEnd,right,y+row-dp(2)};
    } else if (m.note) {
      const int space=right-wordX;
      const int annotationGap=std::min(gap,space/8);
      // Reserve room for the actual word, but keep short glosses visible when clipped.
      const int reserve=std::min(m.note,std::max(0,(space-annotationGap)/3));
      const int wordWidth=std::min(m.word,std::max(0,space-annotationGap-reserve));
      c.word.right=wordX+wordWidth;
      c.note={c.word.right+annotationGap,y+dp((font-std::max(11,font*11/19))/2),right,y+row};
    }
    result.cells.push_back(c);
    x+=span;
  }
  result.bounds=PlacePopup(caret,work,dpi,width,y+row+yPad,opt.follow);
  return result;
}

struct Palette {
  COLORREF surface,text,muted,highlight,selected,selectedNote,line;
};
COLORREF Mix(COLORREF a,COLORREF b,int percent) {
  const auto blend=[percent](int x,int y){return (x*(100-percent)+y*percent)/100;};
  return RGB(blend(GetRValue(a),GetRValue(b)),blend(GetGValue(a),GetGValue(b)),blend(GetBValue(a),GetBValue(b)));
}
Palette Theme(bool dark,const std::string& name) {
  HIGHCONTRASTW contrast{};
  contrast.cbSize=sizeof(contrast);
  if (SystemParametersInfoW(SPI_GETHIGHCONTRAST,sizeof(contrast),&contrast,0)&&(contrast.dwFlags&HCF_HIGHCONTRASTON)) {
    COLORREF text=GetSysColor(COLOR_WINDOWTEXT),sel=GetSysColor(COLOR_HIGHLIGHTTEXT);
    return {GetSysColor(COLOR_WINDOW),text,text,GetSysColor(COLOR_HIGHLIGHT),sel,sel,text};
  }
  // Surface, text, accent triples from the desktop Theme.cs palette (RGB notation).
  struct Scheme { const char* key; unsigned bg,fg,accent,lightBg,lightFg,lightAccent; };
  static constexpr Scheme themes[]={
    {"purple_gray",0x211e27,0xf0eaf5,0xd0bcff,0xf7f4fa,0x25212c,0x8f73e2},
    {"lavender",0x211e28,0xf0eaf5,0xd0bcff,0xeee8f4,0x25212c,0x8f73e2},
    {"pure_black",0x000000,0xffffff,0xffffff,0xe8e8ea,0x202020,0x000000},
    {"blue",0x191c22,0xe9edf5,0xb4cafa,0xeaeef5,0x20242c,0x42639c},
    {"sakura_pink",0x250b10,0xfcebed,0xffbdc6,0xffdce0,0x3e1820,0x8b173b},
    {"mint_green",0x071a07,0xe9f4e9,0x98e898,0xd3f0d2,0x112e12,0x015e11},
    {"cream_beige",0x1e110c,0xf6eeeb,0xebc8bc,0xf7e1d9,0x34211a,0x62453b},
    {"sunset_gradient",0x180a07,0xf7eeeb,0xffc0ad,0xfbe8e2,0x2e1913,0x882700},
    {"aurora_gradient",0x021210,0xe9f2f1,0x60eae1,0xddf2f0,0x072523,0x005955},
    {"olivcelso_desert",0x130d03,0xf3f0e9,0xf5cb70,0xf4ecdd,0x271e0a,0x624800}
  };
  auto p=&themes[0];
  for (const auto& theme:themes) if (name==theme.key) {p=&theme;break;}
  const auto rgb=[](unsigned v){return RGB((v>>16)&255,(v>>8)&255,v&255);};
  const COLORREF bg=rgb(dark?p->bg:p->lightBg),fg=rgb(dark?p->fg:p->lightFg);
  const COLORREF accent=name=="system"?GetSysColor(COLOR_HIGHLIGHT):rgb(dark?p->accent:p->lightAccent);
  const COLORREF highlight=Mix(bg,accent,dark?18:21);
  return {bg,fg,Mix(bg,fg,72),highlight,fg,Mix(highlight,fg,84),Mix(bg,fg,dark?7:19)};
}
void Rounded(HDC dc,RECT r,COLORREF fill,COLORREF line,int diameter) {
  if (IsRectEmpty(&r)) return;
  SelectObject(dc,GetStockObject(DC_BRUSH));
  SelectObject(dc,GetStockObject(DC_PEN));
  SetDCBrushColor(dc,fill);
  SetDCPenColor(dc,line);
  RoundRect(dc,r.left,r.top,r.right,r.bottom,diameter,diameter);
}
void Text(HDC dc,RECT r,HFONT font,COLORREF color,const std::wstring& text) {
  if (text.empty()||IsRectEmpty(&r)) return;
  if (font) SelectObject(dc,font);
  SetTextColor(dc,color);
  DrawTextW(dc,text.c_str(),static_cast<int>(text.size()),&r,
            DT_LEFT|DT_VCENTER|DT_SINGLELINE|DT_NOPREFIX|DT_END_ELLIPSIS);
}
}  // namespace

CandidateGeometry CandidateGeometry::Place(RECT caret,RECT work,UINT dpi,size_t count) {
  CandidateGeometry result;
  result.row_height=Scale(30,dpi);
  result.bounds=PlacePopup(caret,work,dpi,Scale(300,dpi),
      result.row_height*static_cast<int>(count)+2*Scale(8,dpi),true);
  return result;
}
int CandidateGeometry::HitTest(POINT point,size_t count)const {
  if (!PtInRect(&bounds,point)||row_height<=0) return -1;
  point.x-=bounds.left;
  point.y-=bounds.top;
  if (!cells.empty()) {
    for (size_t i=0;i<std::min(count,cells.size());++i)
      if (PtInRect(&cells[i].hit,point)) return static_cast<int>(i);
    return -1;
  }
  const int row=point.y/row_height;
  return static_cast<size_t>(row)<count?row:-1;
}

CandidateWindow::~CandidateWindow() { if(hwnd_) DestroyWindow(hwnd_); }
bool CandidateWindow::Create(HINSTANCE instance,std::function<void(unsigned)> select) {
  if (hwnd_) return false;
  select_=std::move(select);
  WNDCLASSW klass{};
  klass.lpfnWndProc=WindowProc;
  klass.hInstance=instance;
  // Hosts can retain the previous TIP until their next process start.
  // Never bind the new object layout to an old in-process window procedure.
  klass.lpszClassName=L"SuperAssist.SuperAssist.Candidate.1127";
  klass.hCursor=LoadCursorW(nullptr,MAKEINTRESOURCEW(32512));
  if(!RegisterClassW(&klass)){
    WNDCLASSW current{};
    if(GetLastError()!=ERROR_CLASS_ALREADY_EXISTS||
       !GetClassInfoW(instance,klass.lpszClassName,&current)||current.lpfnWndProc!=WindowProc)
      return false;
  }
  hwnd_=CreateWindowExW(WS_EX_NOACTIVATE|WS_EX_TOOLWINDOW|WS_EX_TOPMOST,klass.lpszClassName,
                        L"",WS_POPUP,0,0,1,1,nullptr,nullptr,instance,this);
  return hwnd_!=nullptr;
}
void CandidateWindow::Update(std::vector<std::wstring> candidates,unsigned highlighted,RECT caret,RECT work,UINT dpi) {
  UpdateWithOptions(std::move(candidates),highlighted,caret,work,dpi,ReadDesktopOptions());
}
void CandidateWindow::UpdateWithOptions(std::vector<std::wstring> candidates,unsigned highlighted,RECT caret,
                                        RECT work,UINT dpi,const DesktopOptions& options) {
  if (candidates.empty()||work.right<=work.left||work.bottom<=work.top) { Hide();return; }
  ++revision_;
  pressed_index_=-1;
  const auto old=geometry_.bounds;
  const bool dpiChanged=dpi_!=dpi;
  dpi_=dpi;
  font_=std::clamp(options.font,12,24);
  dark_=options.dark;
  accent_=options.accent;
  highlighted_=highlighted;
  std::vector<std::wstring> notes;
  geometry_=Layout(caret,work,dpi,options,font_,candidates,notes);
  candidates_=std::move(candidates);
  notes_=std::move(notes);
  shown_=true;
  if (!hwnd_) return;
  const auto box=geometry_.bounds;
  if (dpiChanged||Width(box)!=Width(old)||Height(box)!=Height(old)) {
    int d=Scale(12,dpi);
    HRGN region=CreateRoundRectRgn(0,0,Width(box)+1,Height(box)+1,d,d);
    if (region&&!SetWindowRgn(hwnd_,region,FALSE)) DeleteObject(region);
  }
  SetWindowPos(hwnd_,HWND_TOPMOST,box.left,box.top,Width(box),Height(box),SWP_NOACTIVATE|SWP_SHOWWINDOW);
  InvalidateRect(hwnd_,nullptr,FALSE);
}
void CandidateWindow::Hide() {
  ++revision_;
  pressed_index_=-1;
  shown_=false;
  candidates_.clear();
  notes_.clear();
  if (hwnd_) ShowWindow(hwnd_,SW_HIDE);
}
bool CandidateWindow::PressAt(POINT point) {
  pressed_index_=-1;
  if (!shown_||!select_) return false;
  const int index=geometry_.HitTest(point,candidates_.size());
  if (index<0) return false;
  pressed_index_=index;
  pressed_revision_=revision_;
  return true;
}
bool CandidateWindow::ReleaseAt(POINT point) {
  const int pressed=pressed_index_;
  pressed_index_=-1;
  if (pressed<0||!shown_||revision_!=pressed_revision_||!select_) return false;
  if (geometry_.HitTest(point,candidates_.size())!=pressed) return false;
  auto select=select_;  // Selection can dismiss the window and clear the stored callback.
  select(static_cast<unsigned>(pressed));
  return true;
}
bool CandidateWindow::ActivateAt(POINT point) { return PressAt(point)&&ReleaseAt(point); }
void CandidateWindow::PaintTo(HDC dc) const {
  if (!dc||!shown_||geometry_.row_height<=0) return;
  const int saved=SaveDC(dc);
  if (!saved) return;
  const auto dp=[this](int px){return Scale(px,dpi_);};
  const Palette palette=Theme(dark_,accent_);
  RECT box{0,0,Width(geometry_.bounds),Height(geometry_.bounds)};
  IntersectClipRect(dc,0,0,box.right,box.bottom);
  SetBkMode(dc,TRANSPARENT);
  Rounded(dc,box,palette.surface,palette.line,dp(12));
  Fonts fonts(font_,dpi_);
  for (size_t i=0;i<candidates_.size();++i) {
    const auto& c=geometry_.cells[i];
    if (c.hit.top>=box.bottom) break;
    const bool selected=i==highlighted_;
    if (selected) {
      auto area=c.hit;
      InflateRect(&area,-dp(1),-dp(2));
      Rounded(dc,area,palette.highlight,palette.highlight,dp(10));
    }
    const auto color=selected?palette.selected:palette.text;
    Text(dc,c.number,fonts.word,color,std::to_wstring(i+1));
    Text(dc,c.word,fonts.word,color,candidates_[i]);
    Text(dc,c.note,fonts.note,selected?palette.selectedNote:palette.muted,notes_[i]);
  }
  RestoreDC(dc,saved);
}
LRESULT CALLBACK CandidateWindow::WindowProc(HWND hwnd,UINT msg,WPARAM w,LPARAM l) {
  auto* self=reinterpret_cast<CandidateWindow*>(GetWindowLongPtrW(hwnd,GWLP_USERDATA));
  if (msg==WM_NCCREATE) {
    self=static_cast<CandidateWindow*>(reinterpret_cast<CREATESTRUCTW*>(l)->lpCreateParams);
    SetWindowLongPtrW(hwnd,GWLP_USERDATA,reinterpret_cast<LONG_PTR>(self));
  }
  if (msg==WM_MOUSEACTIVATE) return MA_NOACTIVATE;
  if (msg==WM_ERASEBKGND) return 1;
  if (self&&msg==WM_PAINT) {
    PAINTSTRUCT ps{};
    HDC dc=BeginPaint(hwnd,&ps);
    self->PaintTo(dc);
    EndPaint(hwnd,&ps);
    return 0;
  }
  if (self&&(msg==WM_LBUTTONDOWN||msg==WM_LBUTTONUP)) {
    POINT p{GET_X_LPARAM(l)+self->geometry_.bounds.left,GET_Y_LPARAM(l)+self->geometry_.bounds.top};
    if (msg==WM_LBUTTONDOWN) self->PressAt(p);
    else self->ReleaseAt(p);
    return 0;
  }
  if (self&&(msg==WM_CANCELMODE||msg==WM_CAPTURECHANGED)) self->pressed_index_=-1;
  return DefWindowProcW(hwnd,msg,w,l);
}
}  // namespace superassist::recovery
#endif
