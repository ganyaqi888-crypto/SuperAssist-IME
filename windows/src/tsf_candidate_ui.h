#pragma once
#include <windows.h>
#include <msctf.h>
#include <oleauto.h>
#include <atomic>
#include <string>
#include <vector>
#if !defined(_MSC_VER)
// mingw-w64's msctf.h omits this SDK interface. ABI and IID match the
// Windows SDK 10.0.26100.0 declaration; MSVC uses that declaration directly.
struct ITfCandidateListUIElement : ITfUIElement {
  virtual HRESULT STDMETHODCALLTYPE GetUpdatedFlags(DWORD*)=0;
  virtual HRESULT STDMETHODCALLTYPE GetDocumentMgr(ITfDocumentMgr**)=0;
  virtual HRESULT STDMETHODCALLTYPE GetCount(UINT*)=0;
  virtual HRESULT STDMETHODCALLTYPE GetSelection(UINT*)=0;
  virtual HRESULT STDMETHODCALLTYPE GetString(UINT,BSTR*)=0;
  virtual HRESULT STDMETHODCALLTYPE GetPageIndex(UINT*,UINT,UINT*)=0;
  virtual HRESULT STDMETHODCALLTYPE SetPageIndex(UINT*,UINT)=0;
  virtual HRESULT STDMETHODCALLTYPE GetCurrentPage(UINT*)=0;
};
inline constexpr GUID kCandidateListIid={0xea1ea138,0x19df,0x11d7,{0xa6,0xd2,0x00,0x06,0x5b,0x84,0x43,0x5c}};
#endif
namespace superassist::recovery {
class CandidateUi final:public ITfCandidateListUIElement {
 public:
  STDMETHODIMP QueryInterface(REFIID,void**) override;
  STDMETHODIMP_(ULONG) AddRef() override{return ++refs_;}
  STDMETHODIMP_(ULONG) Release() override{ULONG n=--refs_;if(!n)delete this;return n;}
  STDMETHODIMP GetDescription(BSTR*) override;
  STDMETHODIMP GetGUID(GUID*) override;
  STDMETHODIMP Show(BOOL show) override{shown_=show!=FALSE;return S_OK;}
  STDMETHODIMP IsShown(BOOL* shown) override{if(!shown)return E_POINTER;*shown=shown_;return S_OK;}
  STDMETHODIMP GetUpdatedFlags(DWORD*) override;
  STDMETHODIMP GetDocumentMgr(ITfDocumentMgr**) override;
  STDMETHODIMP GetCount(UINT*) override;
  STDMETHODIMP GetSelection(UINT*) override;
  STDMETHODIMP GetString(UINT,BSTR*) override;
  STDMETHODIMP GetPageIndex(UINT*,UINT,UINT*) override;
  STDMETHODIMP SetPageIndex(UINT*,UINT) override;
  STDMETHODIMP GetCurrentPage(UINT*) override;
  void Update(std::vector<std::wstring> candidates,UINT page,UINT selected);
  void SetDocumentMgr(ITfDocumentMgr* document);
  void Invalidate(){candidates_.clear();valid_=false;}
 private:
  ~CandidateUi(){if(document_)document_->Release();}
  std::atomic<ULONG> refs_{1};std::vector<std::wstring> candidates_;UINT page_=0,selected_=0;bool shown_=true,valid_=true;
  ITfDocumentMgr* document_=nullptr;
};
}
