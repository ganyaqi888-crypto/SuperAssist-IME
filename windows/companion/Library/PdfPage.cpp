// Single-page PNG rendering through the Windows PDF API. No shell associations.
#include <windows.h>
#include <winrt/Windows.Foundation.h>
#include <winrt/Windows.Storage.h>
#include <winrt/Windows.Storage.Streams.h>
#include <winrt/Windows.Data.Pdf.h>
#include <winrt/Windows.Graphics.Imaging.h>
#include <algorithm>
#include <cmath>
#include <cstdio>
#include <vector>
#include "MediaFrame.h"

int wmain(int argc, wchar_t** argv) try {
    if (argc != 4) return 1;
    SetDefaultDllDirectories(LOAD_LIBRARY_SEARCH_SYSTEM32);
    winrt::init_apartment(winrt::apartment_type::multi_threaded);
    if (wcscmp(argv[3],L"-")==0 && (wcscmp(argv[2],L"video")==0 || wcscmp(argv[2],L"audio")==0)) {
        // Media Foundation is optional on Windows N. Preserve PDF rendering there.
        if (!LoadLibraryExW(L"mfplat.dll",nullptr,LOAD_LIBRARY_SEARCH_SYSTEM32) ||
            !LoadLibraryExW(L"mfreadwrite.dll",nullptr,LOAD_LIBRARY_SEARCH_SYSTEM32)) return 3;
        int result=preview::decode(argv[1],wcscmp(argv[2],L"audio")==0);
        MFShutdown();
        return result;
    }
    using namespace winrt::Windows;
    wchar_t* end{};
    unsigned long number = std::wcstoul(argv[2], &end, 10);
    if (!number || *end) return 2;
    auto file = Storage::StorageFile::GetFileFromPathAsync(argv[1]).get();
    auto doc = Data::Pdf::PdfDocument::LoadFromFileAsync(file).get();
    if (number > doc.PageCount()) return 2;
    auto page = doc.GetPage(number - 1);
    auto size = page.Size();
    if (!std::isfinite(size.Width) || !std::isfinite(size.Height) || size.Width<=0 || size.Height<=0) return 3;
    bool thumbnail=wcscmp(argv[3],L"-")==0;
    auto scale = std::min(2.f, (thumbnail?448.f:2600.f)/std::max(size.Width, size.Height));
    Data::Pdf::PdfPageRenderOptions options;
    options.DestinationWidth(std::max(1u, static_cast<unsigned>(size.Width*scale)));
    options.DestinationHeight(std::max(1u, static_cast<unsigned>(size.Height*scale)));
    options.BitmapEncoderId(Graphics::Imaging::BitmapEncoder::PngEncoderId());
    Storage::Streams::InMemoryRandomAccessStream memory;
    page.RenderToStreamAsync(memory, options).get();
    if (!memory.Size() || memory.Size()>32ull*1024*1024) return 4;
    Storage::Streams::DataReader reader(memory.GetInputStreamAt(0));
    std::vector<uint8_t> bytes(static_cast<size_t>(memory.Size()));
    if (reader.LoadAsync(static_cast<unsigned>(bytes.size())).get()!=bytes.size()) return 4;
    reader.ReadBytes(bytes);
    if (thumbnail) return preview::write(bytes.data(),bytes.size());
    winrt::handle output{CreateFileW(argv[3], GENERIC_WRITE, 0, nullptr, CREATE_NEW, FILE_ATTRIBUTE_NORMAL, nullptr)};
    DWORD written{};
    if (!output || !WriteFile(output.get(),bytes.data(),static_cast<DWORD>(bytes.size()),&written,nullptr) || written!=bytes.size()) return 5;
    std::printf("%u\n", doc.PageCount());
    return 0;
} catch (...) { return 6; }
