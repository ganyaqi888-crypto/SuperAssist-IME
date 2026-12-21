#include "tsf_native_processor.h"
#include "pilot_tsf_clsid.h"
#include <new>
using superassist::recovery::NativeProcessor;
namespace {
class Factory final:public IClassFactory {
 public:
  STDMETHODIMP QueryInterface(REFIID iid,void** out) override{if(!out)return E_POINTER;*out=nullptr;if(iid==IID_IUnknown||iid==IID_IClassFactory){*out=static_cast<IClassFactory*>(this);AddRef();return S_OK;}return E_NOINTERFACE;}
  STDMETHODIMP_(ULONG) AddRef() override{return ++refs_;}
  STDMETHODIMP_(ULONG) Release() override{ULONG n=--refs_;if(!n)delete this;return n;}
  STDMETHODIMP CreateInstance(IUnknown* outer,REFIID iid,void** out) override{if(!out)return E_POINTER;*out=nullptr;if(outer)return CLASS_E_NOAGGREGATION;auto* service=new(std::nothrow) NativeProcessor;if(!service)return E_OUTOFMEMORY;HRESULT hr=service->QueryInterface(iid,out);service->Release();return hr;}
  STDMETHODIMP LockServer(BOOL) override{return S_OK;}
 private:std::atomic<ULONG> refs_{1};
};
}
#if defined(_MSC_VER)
// windows.h already declares these with C linkage; MSVC takes exports from the .def file.
#define SUPERASSIST_TSF_EXPORT
#else
#define SUPERASSIST_TSF_EXPORT __declspec(dllexport)
#endif
extern "C" SUPERASSIST_TSF_EXPORT HRESULT __stdcall DllGetClassObject(REFCLSID clsid,REFIID iid,void** out){
  if(!out)return E_POINTER;
  *out=nullptr;
  if(!IsEqualCLSID(clsid,superassist::recovery::kPilotTextServiceClsid))return CLASS_E_CLASSNOTAVAILABLE;
  auto* factory=new(std::nothrow) Factory;if(!factory)return E_OUTOFMEMORY;HRESULT hr=factory->QueryInterface(iid,out);factory->Release();return hr;
}
extern "C" SUPERASSIST_TSF_EXPORT HRESULT __stdcall DllCanUnloadNow(){return S_FALSE;}
