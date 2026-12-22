#pragma once
#ifdef _WIN32
#include <windows.h>
#include <functional>
#include <string>
#include <vector>
#include "candidate_theme.h"
#include "desktop_options.h"

namespace superassist::recovery {
struct CandidateCell {
  // Client coordinates, shared by painting and mouse selection.
  RECT hit{}, number{}, word{}, note{};
};
struct CandidateGeometry {
  RECT bounds{};
  int row_height=0;
  std::vector<CandidateCell> cells;
  RECT spelling{}; // Client coordinates, outside the numbered hit targets.
  RECT previousPage{},currentPage{},nextPage{};
  static CandidateGeometry Place(RECT caret,RECT work_area,UINT dpi,size_t count);
  int HitTest(POINT screen_point,size_t count) const;
};
class CandidateWindow {
 public:
  CandidateWindow()=default;
  ~CandidateWindow();
  CandidateWindow(const CandidateWindow&)=delete;
  CandidateWindow& operator=(const CandidateWindow&)=delete;
  bool Create(HINSTANCE instance,std::function<void(unsigned)> select);
  void Update(std::vector<std::wstring> candidates,unsigned highlighted,RECT caret,RECT work_area,UINT dpi,
              std::wstring spelling={},unsigned page=0,bool hasMore=false);
  void UpdateWithOptions(std::vector<std::wstring> candidates,unsigned highlighted,RECT caret,RECT work_area,
                         UINT dpi,const DesktopOptions& options,std::wstring spelling={},unsigned page=0,bool hasMore=false);
  void Hide();
  void SetSelectionCallback(std::function<void(unsigned)> select){select_=std::move(select);}
  void SetPageCallback(std::function<void(bool)> callback){page_callback_=std::move(callback);}
  bool WheelAt(POINT screen_point,int delta);
  bool ActivateAt(POINT screen_point);
  bool PressAt(POINT screen_point);
  bool ReleaseAt(POINT screen_point);
  void PaintTo(HDC dc) const;
  HWND handle()const{return hwnd_;}
  const CandidateGeometry& geometry()const{return geometry_;}
  bool shown()const{return shown_;}
 private:
  static LRESULT CALLBACK WindowProc(HWND,UINT,WPARAM,LPARAM);
  HWND hwnd_=nullptr;
  CandidateGeometry geometry_{};
  std::vector<std::wstring> candidates_,notes_;
  std::wstring spelling_;
  unsigned page_=0;
  bool has_more_=false;
  int wheel_delta_=0;
  unsigned highlighted_=0;
  UINT dpi_=96;
  int font_=18;
  DesktopOptions options_;
  candidate_theme::State theme_;
  RECT caret_{},work_{};
  ULONGLONG refresh_due_=0;
  int hover_=-1;
  bool tracking_=false,refresh_pending_=false;
  void ScheduleAppearance();
  void RefreshAppearance();
  void Reposition(UINT dpi);
  int TargetAt(POINT screen_point) const;
  void InvalidateTarget(int index);
  void Pointer(int index);
  std::function<void(unsigned)> select_;
  std::function<void(bool)> page_callback_;
  bool shown_=false;
  unsigned long long revision_=0,pressed_revision_=0;
  int pressed_index_=-1;
};
}
#endif
