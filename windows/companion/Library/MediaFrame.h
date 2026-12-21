// Process isolated, read-only Media Foundation decoding. Never resolve file associations or URLs.
#include <mfapi.h>
#include <mfidl.h>
#include <mfreadwrite.h>
#include <io.h>
#include <fcntl.h>
#include <cstdint>
#pragma comment(lib,"mfplat.lib")
#pragma comment(lib,"mfreadwrite.lib")
#pragma comment(lib,"mfuuid.lib")

namespace preview {
using namespace winrt;
inline int write(const void* data, size_t size) {
    _setmode(_fileno(stdout),_O_BINARY);
    return fwrite(data,1,size,stdout)==size ? 0 : 5;
}
inline int decode(const wchar_t* path, bool audio) {
    check_hresult(MFStartup(MF_VERSION, MFSTARTUP_LITE));
    com_ptr<IMFByteStream> input;
    check_hresult(MFCreateFile(MF_ACCESSMODE_READ,MF_OPENMODE_FAIL_IF_NOT_EXIST,MF_FILEFLAGS_NONE,path,input.put()));
    com_ptr<IMFAttributes> config;
    check_hresult(MFCreateAttributes(config.put(),2));
    check_hresult(config->SetUINT32(MF_SOURCE_READER_ENABLE_VIDEO_PROCESSING,TRUE));
    com_ptr<IMFSourceReader> reader;
    check_hresult(MFCreateSourceReaderFromByteStream(input.get(),config.get(),reader.put()));
    DWORD stream=audio?MF_SOURCE_READER_FIRST_AUDIO_STREAM:MF_SOURCE_READER_FIRST_VIDEO_STREAM;
    check_hresult(reader->SetStreamSelection(MF_SOURCE_READER_ALL_STREAMS,FALSE));
    check_hresult(reader->SetStreamSelection(stream,TRUE));
    com_ptr<IMFMediaType> format;
    check_hresult(MFCreateMediaType(format.put()));
    check_hresult(format->SetGUID(MF_MT_MAJOR_TYPE,audio?MFMediaType_Audio:MFMediaType_Video));
    check_hresult(format->SetGUID(MF_MT_SUBTYPE,audio?MFAudioFormat_PCM:MFVideoFormat_RGB32));
    if(audio)check_hresult(format->SetUINT32(MF_MT_AUDIO_BITS_PER_SAMPLE,16));
    check_hresult(reader->SetCurrentMediaType(stream,nullptr,format.get()));
    com_ptr<IMFMediaType> current;
    check_hresult(reader->GetCurrentMediaType(stream,current.put()));
    UINT32 w=0,h=0,rate=0,channels=0;
    if(audio){
        rate=MFGetAttributeUINT32(current.get(),MF_MT_AUDIO_SAMPLES_PER_SECOND,0);
        channels=MFGetAttributeUINT32(current.get(),MF_MT_AUDIO_NUM_CHANNELS,0);
        if(rate<1000||rate>384000||channels<1||channels>8||
            MFGetAttributeUINT32(current.get(),MF_MT_AUDIO_BITS_PER_SAMPLE,0)!=16)return 3;
    }else{
        check_hresult(MFGetAttributeSize(current.get(),MF_MT_FRAME_SIZE,&w,&h));
        if(!w||!h||w>8192||h>8192||uint64_t(w)*h>32000000)return 3;
    }
    // Sample up to 12 seconds; derive the displayed envelope from actual PCM peaks.
    std::vector<unsigned char> peaks;
    UINT32 n=0, step=rate/100;
    for(int i=0;i<1600;i++){
        DWORD flags=0;
        com_ptr<IMFSample> sample;
        check_hresult(reader->ReadSample(stream,0,nullptr,&flags,nullptr,sample.put()));
        if(flags&(MF_SOURCE_READERF_ERROR|MF_SOURCE_READERF_CURRENTMEDIATYPECHANGED))return 3;
        if(flags&MF_SOURCE_READERF_ENDOFSTREAM)break;
        if(!sample)continue;
        com_ptr<IMFMediaBuffer> buffer;
        check_hresult(sample->ConvertToContiguousBuffer(buffer.put()));
        BYTE* p=nullptr;
        DWORD size=0;
        check_hresult(buffer->Lock(&p,nullptr,&size));
        struct unlock { IMFMediaBuffer* b; ~unlock(){ b->Unlock(); } } guard{buffer.get()};
        if(!audio){
            LONG stride=static_cast<LONG>(MFGetAttributeUINT32(current.get(),MF_MT_DEFAULT_STRIDE,w*4));
            auto pitch=std::abs(static_cast<int64_t>(stride));
            if(pitch<w*4||pitch*h>size)return 3;
            double scale=std::min(1.,448./std::max(w,h));
            UINT32 xSize=std::max(1u,UINT32(scale*w)),ySize=std::max(1u,UINT32(scale*h));
            std::vector<UINT32> pixels(2+xSize*ySize);
            pixels[0]=xSize; pixels[1]=ySize;
            for(UINT32 y=0;y<ySize;y++){
                UINT32 row=y*h/ySize;
                auto src=reinterpret_cast<const UINT32*>(p+(stride<0?h-row-1:row)*pitch);
                for(UINT32 x=0;x<xSize;x++)pixels[2+y*xSize+x]=src[x*w/xSize];
            }
            return write(pixels.data(),pixels.size()*4);
        }
        auto pcm=reinterpret_cast<const int16_t*>(p);
        for(DWORD j=0;j+channels<=size/2&&n<rate*12;j+=channels,n++){
            if(n%step==0)peaks.push_back(0);
            for(UINT32 k=0;k<channels;k++)peaks.back()=std::max<int>(peaks.back(),std::abs(int(pcm[j+k]))*255/32768);
        }
        if(n>=rate*12)break;
    }
    if(peaks.empty())return 3;
    return write(peaks.data(),peaks.size());
}
}
