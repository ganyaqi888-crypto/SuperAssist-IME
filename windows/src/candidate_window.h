#pragma once
#ifdef _WIN32
#include <windows.h>
#include <functional>
#include <string>
#include <vector>

namespace superassist::recovery {
struct DesktopOptions;
struct CandidateCell {
  // Client coordinates, shared by painting and mouse selection.
  RECT hit{}, number{}, word{}, note{};
};
struct CandidateGeometry {
  RECT bounds{};
  int row_height=0;
  std::vector<CandidateCell> cells;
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
  void Update(std::vector<std::wstring> candidates,unsigned highlighted,RECT caret,RECT work_area,UINT dpi);
  void UpdateWithOptions(std::vector<std::wstring> candidates,unsigned highlighted,RECT caret,RECT work_area,
                         UINT dpi,const DesktopOptions& options);
  void Hide();
  void SetSelectionCallback(std::function<void(unsigned)> select){select_=std::move(select);}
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
  unsigned highlighted_=0;
  UINT dpi_=96;
  int font_=18;
  bool dark_=true;
  std::string accent_;
  std::function<void(unsigned)> select_;
  bool shown_=false;
  unsigned long long revision_=0,pressed_revision_=0;
  int pressed_index_=-1;
};
}
#endif
