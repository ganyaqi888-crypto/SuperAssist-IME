#include "candidate_window.h"
#ifdef _WIN32
#include "desktop_options.h"
#include "candidate_notes.h"
#include <windowsx.h>
#include <algorithm>
#include <cstdint>

namespace superassist::recovery {
namespace {
constexpr UINT_PTR appearanceTimer=7;
constexpr UINT reflow=WM_APP+0x34a;
// Numbered choices keep their original zero-based indices. -1 is no hit.
constexpr int previousTarget=-2,nextTarget=-3;
constexpr auto previousLabel=L"- 上页",nextLabel=L"= 下页";
std::wstring PageLabel(unsigned page){return L"第 "+std::to_wstring(uint64_t(page)+1)+L" 页";}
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
  static HFONT Make(int px,int weight=FW_NORMAL,const wchar_t* face=L"Microsoft YaHei UI") {
    return CreateFontW(-px,0,0,0,weight,FALSE,FALSE,FALSE,DEFAULT_CHARSET,
        OUT_DEFAULT_PRECIS,CLIP_DEFAULT_PRECIS,CLEARTYPE_QUALITY,DEFAULT_PITCH,face);
  }
  static int Note(int font){return std::max(12,(font*2+2)/3);}
  HFONT word,note,number;
  Fonts(int font,UINT dpi):word(Make(Scale(font,dpi))),note(Make(Scale(Note(font),dpi))),
      number(Make(Scale(std::max(Note(font),13),dpi),FW_SEMIBOLD,L"Segoe UI")){}
  ~Fonts() { for(auto f:{word,note,number})if(f)DeleteObject(f); }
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
                         const std::vector<std::wstring>& words,std::vector<std::wstring>& notes,
                         const std::wstring& spelling,unsigned page,bool hasMore) {
  CandidateGeometry result;
  if ((words.empty()&&spelling.empty())||work.right<=work.left||work.bottom<=work.top) return result;
  const auto dp=[dpi](int px){return Scale(px,dpi);};
  const bool wrap=opt.layout=="wrap",vertical=!wrap&&opt.layout!="horizontal";
  const bool below=opt.below&&opt.follow&&!vertical;
  const int limit=(vertical||wrap)?std::min(dp(std::clamp(opt.width,200,800)),Width(work)):Width(work);
  const int pad=std::min(dp(candidate_theme::gutter),limit/6),inset=dp(12),gap=dp(candidate_theme::spacing);
  const int maxInner=limit-2*pad;
  std::vector<Metrics> sizes(words.size());
  notes.resize(words.size());
  for (size_t i=0;i<words.size();++i)
    if (opt.comments!="hide") notes[i]=CandidateNote(words[i],opt);
  Fonts fonts(font,dpi);
  HDC dc=CreateCompatibleDC(nullptr);
  const int spellingWidth=Measure(dc,fonts.word,spelling,dp(font));
  const bool paging=!words.empty() && (page>0 || hasMore);
  const int button=paging?std::max(Measure(dc,fonts.note,previousLabel,dp(12)),
                                   Measure(dc,fonts.note,nextLabel,dp(12)))+dp(20):0;
  const int pagerWidth=paging?2*button+Measure(dc,fonts.note,PageLabel(page),dp(12))+2*(gap+pad):0;
  for (size_t i=0;i<words.size();++i) {
    auto& m=sizes[i];
    m.prefix=Measure(dc,fonts.number,std::to_wstring(i+1),dp(12))+gap;
    m.word=Measure(dc,fonts.word,words[i],dp(font));
    m.note=Measure(dc,fonts.note,notes[i],dp(12));
  }
  if (dc) DeleteDC(dc);

  auto measureWidth=[&]() {
    int inner=0;
    for (auto& m:sizes) {
      int text=below?std::max(m.word,m.note):m.word+(m.note?gap+m.note:0);
      m.width=std::min(maxInner,m.prefix+text+2*inset);
      inner=vertical?std::max(inner,m.width):std::min(maxInner,inner+m.width);
    }
    return std::min(limit,std::max(dp(vertical?192:96),inner+2*pad));
  };
  int width=measureWidth();
  // Match the settings preview's logical-pixel threshold for automatic comments.
  if (opt.comments=="auto"&&width*19<dp(480)*std::max(19,font)) {
    for (auto& m:sizes) m.note=0;
    notes.assign(words.size(),{});
    width=measureWidth();
  }
  if(!spelling.empty())width=std::max(width,std::min(limit,spellingWidth+2*(pad+inset)));
  if(paging)width=std::max(width,std::min(Width(work),pagerWidth));
  bool secondLine=below&&std::any_of(sizes.begin(),sizes.end(),[](const Metrics& m){return m.note>0;});
  int inner=width-2*pad;
  if (!vertical&&!wrap) FitSingleLine(sizes,inner);
  const int yPad=std::min(dp(4),Height(work)/6);
  const int single=dp(std::max(32,font+16));
  const int maxLine=(Height(work)-2*yPad)/(int(!words.empty())+int(!spelling.empty())+int(paging));
  const int header=spelling.empty()?0:std::min(dp(font+12),maxLine);
  const int footer=paging?std::min(dp(std::max(24,Fonts::Note(font)+10)),maxLine):0;
  int row=secondLine?dp(font+Fonts::Note(font)+18):single;
  // A compact work area or text scaling can leave too little space above
  // and below the caret. Flow the same ordered list into columns before
  // resorting to clipping, keeping all hit boxes in the visible work area.
  int rows=1,used=0;
  for(const auto& m:sizes){
    if(used && (vertical || (wrap && used+m.width>inner))){++rows;used=0;}
    used+=m.width;
  }
  int room=Height(work);
  if(opt.follow && caret.top>=work.top && caret.bottom<=work.bottom)
    room=std::max<int>(caret.top-work.top,work.bottom-caret.bottom)-dp(4);
  if(room<header+footer+single+2*yPad)room=Height(work);
  room-=header+footer;
  int columns=0;
  if(rows*row+2*yPad>room){
    secondLine=false;
    row=single;
    int capacity=std::max(1,(room-2*yPad)/row);
    if(rows>capacity){
      const int count=static_cast<int>(words.size());
      columns=(count+capacity-1)/capacity;
      width=std::min(Width(work),columns*std::max(width,dp(144)));
      inner=width-2*pad;
    }
    row=std::min(row,std::max(1,room-2*yPad));
  }
  int x=pad,y=yPad+header;
  result.row_height=row;
  if(header){
    const int margin=pad+std::min(inset,inner/8);
    result.spelling={margin,yPad,width-margin,y};
  }
  result.cells.reserve(words.size());
  for (const auto& m:sizes) {
    const int span=columns?inner/columns:(vertical?inner:m.width);
    const bool next=columns?result.cells.size()%columns==0:vertical||(wrap&&x+span>width-pad);
    if (x>pad && next) { x=pad; y+=row; }
    CandidateCell c;
    c.hit={x,y,x+span,y+row};
    const int margin=std::min(inset,span/8);
    const int right=x+span-margin;
    const int wordX=std::min(right,x+margin+m.prefix);
    const int baselineEnd=secondLine?y+dp(font+10):y+row;
    c.number={x+margin,y,wordX,baselineEnd};
    c.word={wordX,y,right,baselineEnd};
    if (m.note&&secondLine) {
      c.note={wordX,baselineEnd-dp(2),right,y+row-dp(4)};
    } else if (m.note) {
      const int space=right-wordX;
      const int annotationGap=std::min(gap,space/8);
      // Reserve room for the actual word, but keep short glosses visible when clipped.
      if(space>=m.word+annotationGap+std::min(m.note,dp(24))){
        const int noteWidth=std::min(m.note,space-m.word-annotationGap);
        c.word.right=right-noteWidth-annotationGap;
        c.note={right-noteWidth,y,right,y+row};
      }
    }
    result.cells.push_back(c);
    x+=span;
  }
  if(!words.empty())y+=row;
  if(footer){
    const int side=std::min(button,inner/3);
    result.previousPage={pad,y,pad+side,y+footer};
    result.currentPage={pad+side,y,width-pad-side,y+footer};
    result.nextPage={width-pad-side,y,width-pad,y+footer};
    y+=footer;
  }
  result.bounds=PlacePopup(caret,work,dpi,width,y+yPad,opt.follow);
  return result;
}

void Rounded(HDC dc,RECT r,COLORREF fill,COLORREF line,int diameter) {
  if (IsRectEmpty(&r)) return;
  SelectObject(dc,GetStockObject(DC_BRUSH));
  SelectObject(dc,GetStockObject(DC_PEN));
  SetDCBrushColor(dc,fill);
  SetDCPenColor(dc,line);
  RoundRect(dc,r.left,r.top,r.right,r.bottom,diameter,diameter);
}
void Text(HDC dc,RECT r,HFONT font,COLORREF color,const std::wstring& text,UINT align=DT_LEFT) {
  if (text.empty()||IsRectEmpty(&r)) return;
  if (font) SelectObject(dc,font);
  SetTextColor(dc,color);
  DrawTextW(dc,text.c_str(),static_cast<int>(text.size()),&r,
            align|DT_VCENTER|DT_SINGLELINE|DT_NOPREFIX|DT_END_ELLIPSIS);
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
  if(PtInRect(&spelling,point))return -1;
  if (!cells.empty()) {
    for (size_t i=0;i<std::min(count,cells.size());++i)
      if (PtInRect(&cells[i].hit,point)) return static_cast<int>(i);
    return -1;
  }
  const int row=point.y/row_height;
  return static_cast<size_t>(row)<count?row:-1;
}

CandidateWindow::~CandidateWindow() { if(hwnd_) DestroyWindow(hwnd_); }
void CandidateWindow::ScheduleAppearance(){
  if(!hwnd_ || refresh_pending_)return;
  const auto now=GetTickCount64();
  const UINT wait=refresh_due_>now?static_cast<UINT>(refresh_due_-now):USER_TIMER_MINIMUM;
  refresh_pending_=SetTimer(hwnd_,appearanceTimer,wait,nullptr)!=0;
}
void CandidateWindow::RefreshAppearance(){
  if(!hwnd_)return;
  KillTimer(hwnd_,appearanceTimer);
  refresh_pending_=false;
  const auto previous=theme_;
  if(GetTickCount64()>=refresh_due_){
    refresh_due_=GetTickCount64()+5000;
    theme_.Refresh();
  }
  if(!shown_)return;
  if(previous.local!=theme_.local || previous.global.mode!=theme_.global.mode ||
     previous.global.useAccent!=theme_.global.useAccent)
    InvalidateRect(hwnd_,nullptr,FALSE);
  ScheduleAppearance();
}
void CandidateWindow::Reposition(UINT dpi){
  if(!shown_ || !hwnd_)return;
  MONITORINFO m{};m.cbSize=sizeof(m);
  auto monitor=MonitorFromRect(&caret_,MONITOR_DEFAULTTONEAREST);
  if(!monitor || !GetMonitorInfoW(monitor,&m)){Hide();return;}
  UpdateWithOptions(candidates_,highlighted_,caret_,m.rcWork,dpi?dpi:dpi_,options_,spelling_,page_,has_more_);
}
bool CandidateWindow::Create(HINSTANCE instance,std::function<void(unsigned)> select) {
  if (hwnd_) return false;
  select_=std::move(select);
  WNDCLASSW klass{};
  klass.lpfnWndProc=WindowProc;
  klass.hInstance=instance;
  // Hosts can retain the previous TIP until their next process start.
  // Never bind the new object layout to an old in-process window procedure.
  klass.lpszClassName=L"SuperAssist.SuperAssist.Candidate.1127.Fluent";
  klass.hCursor=LoadCursorW(nullptr,MAKEINTRESOURCEW(32512));
  if(!RegisterClassW(&klass)){
    WNDCLASSW current{};
    if(GetLastError()!=ERROR_CLASS_ALREADY_EXISTS||
       !GetClassInfoW(instance,klass.lpszClassName,&current)||current.lpfnWndProc!=WindowProc)
      return false;
  }
  hwnd_=CreateWindowExW(WS_EX_NOACTIVATE|WS_EX_TOOLWINDOW|WS_EX_TOPMOST,klass.lpszClassName,
                        L"",WS_POPUP,0,0,1,1,nullptr,nullptr,instance,this);
  if(hwnd_){theme_.SystemColors();ScheduleAppearance();}
  return hwnd_!=nullptr;
}
void CandidateWindow::Update(std::vector<std::wstring> candidates,unsigned highlighted,RECT caret,RECT work,UINT dpi,
                             std::wstring spelling,unsigned page,bool hasMore) {
  UpdateWithOptions(std::move(candidates),highlighted,caret,work,dpi,ReadDesktopOptions(),std::move(spelling),page,hasMore);
}
void CandidateWindow::UpdateWithOptions(std::vector<std::wstring> candidates,unsigned highlighted,RECT caret,
                                        RECT work,UINT dpi,const DesktopOptions& options,std::wstring spelling,
                                        unsigned page,bool hasMore) {
  if ((candidates.empty()&&spelling.empty())||work.right<=work.left||work.bottom<=work.top) { Hide();return; }
  ++revision_;
  pressed_index_=-1;
  const auto old=geometry_.bounds;
  dpi=dpi?std::clamp(dpi,48u,768u):96;
  const bool dpiChanged=dpi_!=dpi;
  const int font=MulDiv(std::clamp(options.font,12,24),theme_.textScale,100);
  const bool samePage=page==page_ && hasMore==has_more_ && candidates==candidates_ && spelling==spelling_;
  const bool reuse=shown_ && !dpiChanged && font_==font && samePage &&
      EqualRect(&work_,&work) && EqualRect(&caret_,&caret) && options.width==options_.width &&
      options.layout==options_.layout && options.comments==options_.comments && options.content==options_.content &&
      options.below==options_.below && options.follow==options_.follow;
  dpi_=dpi;
  font_=font;
  options_=options;
  caret_=caret;work_=work;
  highlighted_=highlighted;
  if(!samePage)wheel_delta_=0;
  page_=page;
  has_more_=hasMore;
  if(!reuse){
    hover_=-1;
    std::vector<std::wstring> notes;
    geometry_=Layout(caret,work,dpi,options,font_,candidates,notes,spelling,page,hasMore);
    spelling_=std::move(spelling);
    candidates_=std::move(candidates);
    notes_=std::move(notes);
  }
  shown_=true;
  if (!hwnd_) return;
  ScheduleAppearance();
  const auto box=geometry_.bounds;
  if (dpiChanged||Width(box)!=Width(old)||Height(box)!=Height(old)) {
    int d=Scale(2*candidate_theme::surfaceRadius,dpi);
    HRGN region=CreateRoundRectRgn(0,0,Width(box)+1,Height(box)+1,d,d);
    if (region&&!SetWindowRgn(hwnd_,region,FALSE)) DeleteObject(region);
  }
  if(!reuse)SetWindowPos(hwnd_,HWND_TOPMOST,box.left,box.top,Width(box),Height(box),SWP_NOACTIVATE|SWP_SHOWWINDOW);
  InvalidateRect(hwnd_,nullptr,FALSE);
}
void CandidateWindow::Hide() {
  ++revision_;
  pressed_index_=hover_=-1;
  shown_=false;
  candidates_.clear();
  notes_.clear();
  spelling_.clear();
  wheel_delta_=0;
  if (hwnd_) ShowWindow(hwnd_,SW_HIDE);
}
int CandidateWindow::TargetAt(POINT point) const {
  if(!shown_ || !PtInRect(&geometry_.bounds,point))return -1;
  if(page_callback_){
    const POINT local{point.x-geometry_.bounds.left,point.y-geometry_.bounds.top};
    if(page_ && PtInRect(&geometry_.previousPage,local))return previousTarget;
    if(has_more_ && PtInRect(&geometry_.nextPage,local))return nextTarget;
  }
  return geometry_.HitTest(point,candidates_.size());
}
void CandidateWindow::InvalidateTarget(int index){
  if(!hwnd_ || index==-1)return;
  if(index==previousTarget)InvalidateRect(hwnd_,&geometry_.previousPage,FALSE);
  else if(index==nextTarget)InvalidateRect(hwnd_,&geometry_.nextPage,FALSE);
  else if(index>=0 && size_t(index)<geometry_.cells.size())InvalidateRect(hwnd_,&geometry_.cells[index].hit,FALSE);
}
void CandidateWindow::Pointer(int index){
  if(index==hover_)return;
  InvalidateTarget(hover_);
  InvalidateTarget(index);
  hover_=index;
}
bool CandidateWindow::PressAt(POINT point) {
  pressed_index_=-1;
  const int index=TargetAt(point);
  if (index==-1 || (index>=0 && !select_)) return false;
  pressed_index_=index;
  pressed_revision_=revision_;
  InvalidateTarget(index);
  return true;
}
bool CandidateWindow::ReleaseAt(POINT point) {
  const int pressed=pressed_index_;
  pressed_index_=-1;
  if (pressed==-1 || !shown_ || revision_!=pressed_revision_) return false;
  InvalidateTarget(pressed);
  if (TargetAt(point)!=pressed) return false;
  if(pressed==previousTarget || pressed==nextTarget){
    auto turn=page_callback_;
    turn(pressed==nextTarget);
    return true;
  }
  if(!select_)return false;
  auto select=select_;  // Selection can dismiss the window and clear the stored callback.
  select(static_cast<unsigned>(pressed));
  return true;
}
bool CandidateWindow::ActivateAt(POINT point) { return PressAt(point)&&ReleaseAt(point); }
bool CandidateWindow::WheelAt(POINT point,int delta){
  if(!shown_ || candidates_.empty() || !page_callback_ || !PtInRect(&geometry_.bounds,point) ||
     !delta || (delta<0?!has_more_:!page_)){
    wheel_delta_=0;
    return false;
  }
  // Precision wheels can split a detent into smaller messages. A page
  // callback can replace the entire list or close this window synchronously.
  if((delta<0)!=(wheel_delta_<0))wheel_delta_=0;
  wheel_delta_+=std::clamp(delta,-WHEEL_DELTA,WHEEL_DELTA);
  if(wheel_delta_>-WHEEL_DELTA && wheel_delta_<WHEEL_DELTA)return true;
  wheel_delta_=0;
  InvalidateTarget(pressed_index_);
  pressed_index_=-1;
  auto turn=page_callback_;
  turn(delta<0);
  return true;
}
void CandidateWindow::PaintTo(HDC dc) const {
  if (!dc||!shown_||geometry_.row_height<=0) return;
  const int saved=SaveDC(dc);
  if (!saved) return;
  const auto dp=[this](int px){return Scale(px,dpi_);};
  const auto palette=theme_.Resolve(options_.dark,options_.accent);
  RECT box{0,0,Width(geometry_.bounds),Height(geometry_.bounds)};
  IntersectClipRect(dc,0,0,box.right,box.bottom);
  SetBkMode(dc,TRANSPARENT);
  Rounded(dc,box,palette.surface,palette.line,dp(2*candidate_theme::surfaceRadius));
  Fonts fonts(font_,dpi_);
  Text(dc,geometry_.spelling,fonts.word,palette.text,spelling_);
  for (size_t i=0;i<candidates_.size();++i) {
    const auto& c=geometry_.cells[i];
    if (c.hit.top>=box.bottom) break;
    if(!RectVisible(dc,&c.hit))continue;
    const bool selected=i==highlighted_,pressed=int(i)==pressed_index_,hover=int(i)==hover_;
    if (selected || hover || pressed) {
      auto area=c.hit;
      InflateRect(&area,-dp(1),-dp(1));
      const auto fill=selected?palette.highlight:pressed?palette.pressed:palette.hover;
      const auto edge=pressed || (theme_.contrast && hover)?(selected?palette.selected:palette.muted):fill;
      Rounded(dc,area,fill,edge,dp(2*candidate_theme::fieldRadius));
      if(selected){
        const int bar=std::min(dp(18),Height(area)/2);
        const int y=area.top+(Height(area)-bar)/2;
        RECT marker{area.left+dp(1),y,area.left+dp(4),y+bar};
        Rounded(dc,marker,palette.accent,palette.accent,dp(3));
      }
    }
    const auto color=selected?palette.selected:palette.text;
    Text(dc,c.number,fonts.number,selected?palette.selected:palette.muted,std::to_wstring(i+1));
    Text(dc,c.word,fonts.word,color,candidates_[i]);
    Text(dc,c.note,fonts.note,selected?palette.selectedNote:palette.muted,notes_[i]);
  }
  if(!IsRectEmpty(&geometry_.currentPage)){
    auto button=[&](RECT r,int target,bool enabled,const wchar_t* label){
      const bool pressed=pressed_index_==target;
      if(enabled){
        auto area=r;
        InflateRect(&area,-dp(1),-dp(1));
        const auto fill=pressed?palette.pressed:hover_==target?palette.highlight:palette.hover;
        Rounded(dc,area,fill,theme_.contrast?palette.text:fill,dp(2*candidate_theme::fieldRadius));
      }
      const auto disabled=theme_.contrast?GetSysColor(COLOR_GRAYTEXT):candidate_theme::Mix(palette.surface,palette.text,45);
      Text(dc,r,fonts.note,enabled?palette.text:disabled,label,DT_CENTER);
    };
    button(geometry_.previousPage,previousTarget,page_>0,previousLabel);
    Text(dc,geometry_.currentPage,fonts.note,palette.muted,PageLabel(page_),DT_CENTER);
    button(geometry_.nextPage,nextTarget,has_more_,nextLabel);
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
  if(self && msg==WM_NCDESTROY){
    self->hwnd_=nullptr;
    SetWindowLongPtrW(hwnd,GWLP_USERDATA,0);
  }
  if(self && msg==WM_TIMER && w==appearanceTimer){
    try{self->RefreshAppearance();}catch(...){}
    return 0;
  }
  if(self && (msg==WM_SETTINGCHANGE || msg==WM_THEMECHANGED || msg==WM_SYSCOLORCHANGE ||
              msg==WM_DWMCOLORIZATIONCOLORCHANGED || msg==WM_DISPLAYCHANGE)){
    self->theme_.SystemColors();
    self->refresh_due_=0;
    if(self->refresh_pending_){KillTimer(hwnd,appearanceTimer);self->refresh_pending_=false;}
    self->ScheduleAppearance();
    if(self->shown_)PostMessageW(hwnd,reflow,0,0);
    return 0;
  }
  if(self && msg==WM_DPICHANGED){
    // The host can deliver this synchronously from SetWindowPos.
    if(self->shown_ && LOWORD(w)!=self->dpi_)PostMessageW(hwnd,reflow,LOWORD(w),0);
    return 0;
  }
  if(self && msg==reflow){
    try{self->Reposition(UINT(w));}catch(...){self->Hide();}
    return 0;
  }
  if (self&&msg==WM_PAINT) {
    PAINTSTRUCT ps{};
    HDC dc=BeginPaint(hwnd,&ps);
    self->PaintTo(dc);
    EndPaint(hwnd,&ps);
    return 0;
  }
  if(self && (msg==WM_MOUSELEAVE || msg==WM_CANCELMODE || msg==WM_CAPTURECHANGED)){
    self->tracking_=false;
    self->wheel_delta_=0;
    self->InvalidateTarget(self->pressed_index_);
    self->pressed_index_=-1;self->Pointer(-1);
  }
  if(self && msg==WM_MOUSEWHEEL && !(GET_KEYSTATE_WPARAM(w)&(MK_CONTROL|MK_SHIFT))){
    // Unlike button messages WM_MOUSEWHEEL already supplies screen coordinates.
    if(self->WheelAt({GET_X_LPARAM(l),GET_Y_LPARAM(l)},GET_WHEEL_DELTA_WPARAM(w)))return 0;
  }
  if (self&&(msg==WM_LBUTTONDOWN||msg==WM_LBUTTONUP||msg==WM_MOUSEMOVE)) {
    POINT p{GET_X_LPARAM(l)+self->geometry_.bounds.left,GET_Y_LPARAM(l)+self->geometry_.bounds.top};
    if(msg==WM_MOUSEMOVE){
      if(!self->tracking_){
        TRACKMOUSEEVENT track{sizeof(track),TME_LEAVE,hwnd,0};
        self->tracking_=TrackMouseEvent(&track)!=FALSE;
      }
      self->Pointer(self->TargetAt(p));
    }
    else if (msg==WM_LBUTTONDOWN) self->PressAt(p);
    else self->ReleaseAt(p);
    return 0;
  }
  return DefWindowProcW(hwnd,msg,w,l);
}
}  // namespace superassist::recovery
#endif
