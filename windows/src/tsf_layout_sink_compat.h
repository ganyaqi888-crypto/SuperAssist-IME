#pragma once
#include <msctf.h>
#if !defined(_MSC_VER)
// mingw-w64 omits the Windows SDK ITfTextLayoutSink declaration.
enum TfLayoutCode { TF_LC_CREATE=0, TF_LC_CHANGE=1, TF_LC_DESTROY=2 };
struct ITfTextLayoutSink: IUnknown { virtual HRESULT STDMETHODCALLTYPE OnLayoutChange(ITfContext*,TfLayoutCode,ITfContextView*)=0; };
inline constexpr GUID kTextLayoutSinkIid={0x2af2d06a,0xdd5b,0x4927,{0xa0,0xb4,0x54,0xf1,0x9c,0x91,0xfa,0xde}};
#endif
