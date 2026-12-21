#include "tsf_candidate_ui.h"
namespace superassist::recovery {
STDMETHODIMP CandidateUi::QueryInterface(REFIID iid,void** out){if(!out)return E_POINTER;*out=nullptr;
#if defined(_MSC_VER)
  const bool candidate=IsEqualIID(iid,IID_ITfCandidateListUIElement);
#else
  const bool candidate=IsEqualIID(iid,kCandidateListIid);
#endif
  if(iid==IID_IUnknown||iid==IID_ITfUIElement||candidate){*out=static_cast<ITfCandidateListUIElement*>(this);AddRef();return S_OK;}return E_NOINTERFACE;}
STDMETHODIMP CandidateUi::GetDescription(BSTR* out){
  if(!out)return E_POINTER;
  const auto label=std::wstring(L"\u8d85\u7ea7\u52a9\u624b\u8f93\u5165\u6cd5\u5019\u9009\u8bcd\uff0c\u7b2c ")+
                   std::to_wstring(page_+1)+L" \u9875";
  *out=SysAllocStringLen(label.data(),static_cast<UINT>(label.size()));
  return *out?S_OK:E_OUTOFMEMORY;
}
STDMETHODIMP CandidateUi::GetGUID(GUID* out){if(!out)return E_POINTER;*out=GUID{};return S_OK;}
STDMETHODIMP CandidateUi::GetUpdatedFlags(DWORD* out){if(!out)return E_POINTER;*out=0x3e;return S_OK;}
STDMETHODIMP CandidateUi::GetDocumentMgr(ITfDocumentMgr** out){if(!out)return E_POINTER;*out=document_;if(document_)document_->AddRef();return document_?S_OK:E_FAIL;}
STDMETHODIMP CandidateUi::GetCount(UINT* out){if(!out)return E_POINTER;*out=valid_?static_cast<UINT>(candidates_.size()):0;return S_OK;}
STDMETHODIMP CandidateUi::GetSelection(UINT* out){if(!out)return E_POINTER;*out=selected_;return valid_?S_OK:E_FAIL;}
STDMETHODIMP CandidateUi::GetString(UINT index,BSTR* out){if(!out)return E_POINTER;*out=nullptr;if(!valid_||index>=candidates_.size())return E_INVALIDARG;*out=SysAllocStringLen(candidates_[index].data(),static_cast<UINT>(candidates_[index].size()));return *out?S_OK:E_OUTOFMEMORY;}
STDMETHODIMP CandidateUi::GetPageIndex(UINT* pages,UINT capacity,UINT* count){if(!count)return E_POINTER;*count=valid_?1:0;if(!valid_)return S_OK;if(!pages||capacity<1)return E_INVALIDARG;pages[0]=0;return S_OK;}
STDMETHODIMP CandidateUi::SetPageIndex(UINT* pages,UINT count){return valid_&&pages&&count==1&&pages[0]==0?S_OK:E_INVALIDARG;}
STDMETHODIMP CandidateUi::GetCurrentPage(UINT* out){if(!out)return E_POINTER;*out=0;return valid_?S_OK:E_FAIL;}
void CandidateUi::Update(std::vector<std::wstring> c,UINT page,UINT selected){candidates_=std::move(c);page_=page;selected_=selected;valid_=true;}
void CandidateUi::SetDocumentMgr(ITfDocumentMgr* document){if(document_)document_->Release();document_=document;if(document_)document_->AddRef();}
}
