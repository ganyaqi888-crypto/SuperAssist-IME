// Standalone Windows regression. Compile with candidate_window.cpp, tsf_candidate_ui.cpp,
// the production notes resource and -lwindowscodecs -lole32 -loleaut32 -luuid -lgdi32 -luser32.
// Only the renderer's own in-memory DIB is saved. No HWND, TSF activation or user input.
#include "../candidate_window.h"
#include "../desktop_options.h"
#include "../tsf_candidate_ui.h"
#include <wincodec.h>
#include <cassert>
#include <iostream>

using namespace superassist::recovery;
namespace {
void Ok(HRESULT hr){assert(SUCCEEDED(hr));}
struct Canvas {
  HDC dc=CreateCompatibleDC(nullptr);
  HBITMAP bitmap;
  HGDIOBJ original;
  BYTE* pixels=nullptr;
  int width,height;
  Canvas(int w,int h):width(w),height(h){
    BITMAPINFO info{};
    auto& header=info.bmiHeader;
    header.biSize=sizeof(header);
    header.biWidth=w;header.biHeight=-h;
    header.biPlanes=1;header.biBitCount=32;header.biCompression=BI_RGB;
    bitmap=CreateDIBSection(dc,&info,DIB_RGB_COLORS,reinterpret_cast<void**>(&pixels),nullptr,0);
    assert(dc && bitmap && pixels);
    original=SelectObject(dc,bitmap);
  }
  ~Canvas(){SelectObject(dc,original);DeleteObject(bitmap);DeleteDC(dc);}
  void Save(const std::wstring& filename){
    GdiFlush();
    IWICImagingFactory* factory=nullptr;
    IWICStream* stream=nullptr;
    IWICBitmapEncoder* encoder=nullptr;
    IWICBitmapFrameEncode* frame=nullptr;
    Ok(CoCreateInstance(CLSID_WICImagingFactory,nullptr,CLSCTX_INPROC_SERVER,IID_PPV_ARGS(&factory)));
    Ok(factory->CreateStream(&stream));
    Ok(stream->InitializeFromFilename(filename.c_str(),GENERIC_WRITE));
    Ok(factory->CreateEncoder(GUID_ContainerFormatPng,nullptr,&encoder));
    Ok(encoder->Initialize(stream,WICBitmapEncoderNoCache));
    Ok(encoder->CreateNewFrame(&frame,nullptr));
    Ok(frame->Initialize(nullptr));
    Ok(frame->SetSize(width,height));
    auto fmt=GUID_WICPixelFormat24bppBGR;
    Ok(frame->SetPixelFormat(&fmt));
    assert(fmt==GUID_WICPixelFormat24bppBGR);
    std::vector<BYTE> rgb(width*height*3);
    for(int i=0;i<width*height;++i)std::memcpy(rgb.data()+i*3,pixels+i*4,3);
    Ok(frame->WritePixels(height,width*3,UINT(rgb.size()),rgb.data()));
    Ok(frame->Commit());Ok(encoder->Commit());
    frame->Release();encoder->Release();stream->Release();factory->Release();
  }
};
const std::vector<std::wstring> words={L"输入法",L"输入",L"数据",L"书",L"数"};
const std::vector<std::wstring> phrases={L"今天",L"今天下午",L"今天晚上",L"今天上午",L"今天的"};
POINT Center(const CandidateGeometry& g,size_t i){
  auto r=g.cells[i].hit;
  return {g.bounds.left+(r.left+r.right)/2,g.bounds.top+(r.top+r.bottom)/2};
}
void Samples(const std::wstring& path,UINT dpi){
  const auto dp=[dpi](int v){return MulDiv(v,dpi,96);};
  const int half=dp(420),height=dp(404);
  Canvas canvas(half*2,height);
  for(int side=0;side<2;++side){
    RECT halfBox{side*half,0,(side+1)*half,height};
    auto bg=CreateSolidBrush(side?RGB(32,32,32):RGB(243,243,243));
    FillRect(canvas.dc,&halfBox,bg);DeleteObject(bg);
    int top=dp(20);
    for(int i=0;i<3;++i){
      DesktopOptions o;
      o.dark=side!=0;o.accent="system";o.layout=i==0?"vertical":i==1?"horizontal":"wrap";
      o.comments=i==1?"hide":"show";o.below=i==2;o.width=380;
      CandidateWindow w;
      w.UpdateWithOptions(i==2?phrases:words,i==1?2:0,{0,0,1,1},{0,0,dp(380),dp(600)},dpi,o);
      if(i==2) {
        w.SetSelectionCallback([](unsigned){});
        assert(w.PressAt(Center(w.geometry(),1)));
      }
      auto b=w.geometry().bounds;
      auto saved=SaveDC(canvas.dc);
      SetViewportOrgEx(canvas.dc,side*half+(half-(b.right-b.left))/2,top,nullptr);
      w.PaintTo(canvas.dc);
      RestoreDC(canvas.dc,saved);
      top+=b.bottom-b.top+dp(16);
      assert(top-dp(16)<=height);
    }
  }
  canvas.Save(path);
}
void Check(UINT dpi){
  DesktopOptions o;
  CandidateWindow w;
  int selected=-1;
  w.SetSelectionCallback([&](unsigned idx){selected=int(idx);});
  for(auto layout:{"horizontal","vertical","wrap"})for(auto comments:{"hide","show","auto"})
  for(bool below:{true,false})for(int font:{12,18,24})for(bool follow:{true,false}){
    o.layout=layout;o.comments=comments;o.below=below;o.font=font;o.follow=follow;
    RECT work{-1920,-200,0,840},caret{-10,804,-8,824};
    w.UpdateWithOptions(words,2,caret,work,dpi,o);
    auto g=w.geometry();
    assert(w.shown() && g.cells.size()==words.size());
    assert(g.bounds.left>=work.left && g.bounds.right<=work.right &&
           g.bounds.top>=work.top && g.bounds.bottom<=work.bottom);
    if(follow)assert(g.bounds.bottom<=caret.top);
    for(size_t i=0;i<words.size();++i){
      auto p=Center(g,i);
      assert(g.HitTest(p,words.size())==int(i));
      assert(w.ActivateAt(p) && selected==int(i));
      const auto& c=g.cells[i];
      assert(c.number.right<=c.word.left && c.word.right<=c.hit.right);
      assert(c.hit.bottom<=g.bounds.bottom-g.bounds.top);
    }
    assert(w.PressAt(Center(g,0)));
    assert(!w.ReleaseAt(Center(g,1)));
    assert(w.PressAt(Center(g,1)));
    w.UpdateWithOptions(phrases,1,caret,work,dpi,o);
    assert(!w.ReleaseAt(Center(g,1)));
    w.Hide();assert(!w.shown() && !w.ActivateAt(Center(g,1)));
  }
  // Short monitor positioned above and to the left of the primary screen.
  RECT work{-1280,-480,0,0},caret{-650,-250,-648,-226};
  std::vector<std::wstring> nine={L"页",L"夜",L"业",L"也",L"野",L"叶",L"爷",L"液",L"耶"};
  o.layout="vertical";o.font=24;o.comments="show";o.follow=true;
  w.UpdateWithOptions(nine,8,caret,work,dpi,o);
  auto g=w.geometry();
  assert(g.bounds.top>=work.top && g.bounds.bottom<=work.bottom);
  assert(g.bounds.top>=caret.bottom || g.bounds.bottom<=caret.top);
  for(size_t i=0;i<nine.size();++i){
    assert(g.HitTest(Center(g,i),nine.size())==int(i));
    assert(g.cells[i].word.right>g.cells[i].word.left);
  }
  w.UpdateWithOptions({},0,caret,work,dpi,o);
  assert(!w.shown());
}
}
int wmain(int argc,wchar_t** argv){
  assert(argc==2);
  Ok(CoInitializeEx(nullptr,COINIT_APARTMENTTHREADED));
  using namespace superassist::recovery::candidate_theme;
  State theme;
  theme.global=Parse("mode=system\r\naccent=0\r\n");
  theme.systemDark=true;
  assert(!theme.global.useAccent && theme.Resolve(false,"system").surface==Color(0x282828));
  theme.local=CandidateMode("schema=1\ntheme=light\n");
  assert(theme.Resolve(true,"system").surface==Color(0xffffff));
  theme.local=CandidateMode("schema=1\ntheme=dark\n");
  theme.global=Parse("mode=light\naccent=1\n");
  assert(theme.Resolve(false,"system").surface==Color(0x282828));
  theme.contrast=true;
  assert(theme.Resolve(false,"system").text==GetSysColor(COLOR_WINDOWTEXT));
  for(UINT dpi:{96,120,144,168,192}){
    auto suffix=dpi==96?std::wstring():L"-"+std::to_wstring(dpi*100/96);
    Samples(std::wstring(argv[1])+L"\\candidate"+suffix+L".png",dpi);
    Check(dpi);
  }
  auto* ui=new CandidateUi();
  ui->Update(words,2,1);
  BSTR label=nullptr;Ok(ui->GetDescription(&label));
  assert(label && std::wstring(label).find(L"3")!=std::wstring::npos);SysFreeString(label);
  UINT selected=0;Ok(ui->GetSelection(&selected));assert(selected==1);
  for(UINT i=0;i<words.size();++i){
    BSTR item=nullptr;Ok(ui->GetString(i,&item));assert(item==words[i]);SysFreeString(item);
  }
  ui->Release();
  CoUninitialize();
  std::cout<<"PASS 5 DPI levels, 540 layouts, 2700 selections, stale press rejection, TSF page and ordering\n";
  return 0;
}
