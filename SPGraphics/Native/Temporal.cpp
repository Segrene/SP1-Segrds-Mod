// Unity 2022.3 DX12 render event. Unity owns ordering, barriers and resource lifetime.
// Each submitted list and its context live until Unity's frame fence passes.
#define NOMINMAX
#include <windows.h>
#include <d3d12.h>
#include <dxgi1_6.h>
#include <wrl/client.h>
#include <algorithm>
#include <atomic>
#include <cstdio>
#include <memory>
#include <mutex>
#include <string>
#include <vector>
#include "IUnityInterface.h"
#include "IUnityGraphics.h"
#include "IUnityGraphicsD3D12.h"
#include "ffx_api_loader.h"
#include "ffx_upscale.h"
#include "dx12/ffx_api_dx12.h"

using Microsoft::WRL::ComPtr;
#define EXPORT extern "C" __declspec(dllexport)
namespace {
using Texture=ID3D12Resource*;
constexpr int SR=1, RR=3, FSR=4, Capacity=32;
struct Frame {
    int owner,method,quality,reset,w,h,ow,oh;
    float jitterX,jitterY,nearClip,farClip,fov,ms;
    float view[16],projection[16];
    // Shared first four slots. RR adds diffuse/specular/normal/distance/pre-alpha.
    // FSR uses slots 4 and 5 for reactive and composition masks.
    Texture textures[9];
};
static_assert(sizeof(Frame)==256,"SPG temporal ABI");
struct Token { uint64_t key=0; Frame frame{},right{}; };
Token tokens[Capacity];
uint64_t sequence;
std::mutex lock;
IUnityGraphicsD3D12v7* dx;
IUnityGraphics* graphics;
int eventId;
HMODULE amd;
ffxFunctions ffx{};
std::wstring folder,gameFolder;
std::atomic<bool> pending{false};
char provider[128]{};
// Opt-in lifecycle diagnostics. Never append to an existing file or use a
// caller-supplied filename. Write each boundary before entering a vendor API.
HANDLE traceFile=INVALID_HANDLE_VALUE;
void openTrace(){
    wchar_t enabled[2]{},temp[MAX_PATH+1]{},name[MAX_PATH+80]{};
    if(GetEnvironmentVariableW(L"SPG_TEMPORAL_TRACE",enabled,2)!=1 || enabled[0]!=L'1')return;
    auto count=GetTempPathW(MAX_PATH,temp);
    FILETIME start{},exit{},kernel{},user{};
    if(!count || count>=MAX_PATH || !GetProcessTimes(GetCurrentProcess(),&start,&exit,&kernel,&user))return;
    swprintf_s(name,L"%lsSPGTemporal-%lu-%08lX%08lX.log",temp,GetCurrentProcessId(),
        start.dwHighDateTime,start.dwLowDateTime);
    traceFile=CreateFileW(name,GENERIC_WRITE,FILE_SHARE_READ,nullptr,CREATE_NEW,FILE_ATTRIBUTE_NORMAL,nullptr);
}
void writeTrace(HANDLE file,const char* stage,UINT64 a=0,UINT64 b=0){
    if(file==INVALID_HANDLE_VALUE)return;
    char line[192]{};
    int length=sprintf_s(line,"%llu tid=%lu %s %llu %llu\r\n",GetTickCount64(),GetCurrentThreadId(),stage,a,b);
    DWORD written=0;
    if(length>0)WriteFile(file,line,DWORD(length),&written,nullptr);
}
void trace(const char* stage,UINT64 a=0,UINT64 b=0){
    writeTrace(traceFile,stage,a,b);
}
struct Status { int owner,draws,resets,error; };
// Slot 0 keeps the desktop ABI. Left and right must never exchange history.
Status statuses[3]{};
void publish(int slot,int owner,int error=0,int reset=0){
    std::lock_guard<std::mutex> guard(lock);
    auto& status=statuses[slot];
    if(status.owner!=owner)status={owner};
    if(error)status.error=error;
    else {++status.draws;status.resets+=reset;}
}
void require(bool result,int error){if(!result)throw error;}
void ok(HRESULT r){require(SUCCEEDED(r),int(r));}
void fx(ffxReturnCode_t r){require(r==0,int(0xf3000000u|r));}

// Opt-in lab timing. Resolve only when the allocator's existing frame fence
// has completed. Never wait for the render thread or for an unfinished query.
struct Timing { UINT64 count=0; double ms=0; };
Timing timings[3]{};
std::atomic<bool> profileEyes{false};
struct EyeTimer {
    ComPtr<ID3D12QueryHeap> queries;
    ComPtr<ID3D12Resource> readback;
    UINT64 hz=0;
    bool pendingRead=false;
    void start(int slot,ID3D12Device* device,ID3D12GraphicsCommandList* cmd){
        if(!queries){
            auto queue=dx->GetCommandQueue();
            if(!queue || FAILED(queue->GetTimestampFrequency(&hz)) || !hz)return;
            D3D12_QUERY_HEAP_DESC q{D3D12_QUERY_HEAP_TYPE_TIMESTAMP,2,0};
            D3D12_HEAP_PROPERTIES heap{};heap.Type=D3D12_HEAP_TYPE_READBACK;
            heap.CreationNodeMask=heap.VisibleNodeMask=1;
            D3D12_RESOURCE_DESC r{};r.Dimension=D3D12_RESOURCE_DIMENSION_BUFFER;r.Width=16;
            r.Height=r.DepthOrArraySize=r.MipLevels=r.SampleDesc.Count=1;r.Layout=D3D12_TEXTURE_LAYOUT_ROW_MAJOR;
            if(FAILED(device->CreateQueryHeap(&q,IID_PPV_ARGS(&queries))))return;
            if(FAILED(device->CreateCommittedResource(&heap,D3D12_HEAP_FLAG_NONE,&r,
                D3D12_RESOURCE_STATE_COPY_DEST,nullptr,IID_PPV_ARGS(&readback)))){queries.Reset();return;}
        }
        if(pendingRead){
            D3D12_RANGE range{0,16},none{0,0};
            void* ptr=nullptr;
            if(SUCCEEDED(readback->Map(0,&range,&ptr))){
                auto ticks=static_cast<const UINT64*>(ptr);
                if(ticks[1]>=ticks[0]){
                    std::lock_guard<std::mutex> guard(lock);
                    timings[slot].count++;
                    timings[slot].ms+=double(ticks[1]-ticks[0])*1000./hz;
                }
                readback->Unmap(0,&none);
            }
        }
        cmd->EndQuery(queries.Get(),D3D12_QUERY_TYPE_TIMESTAMP,0);
    }
    void finish(ID3D12GraphicsCommandList* cmd){
        if(!queries)return;
        cmd->EndQuery(queries.Get(),D3D12_QUERY_TYPE_TIMESTAMP,1);
        cmd->ResolveQueryData(queries.Get(),D3D12_QUERY_TYPE_TIMESTAMP,0,2,readback.Get(),0);
        pendingRead=true;
    }
};
struct Batch {
    EyeTimer timer,partnerTimer;
    ComPtr<ID3D12CommandAllocator> allocator;
    ComPtr<ID3D12GraphicsCommandList> commands;
    UINT64 fence=0;
    void begin(ID3D12Device* device){
        if(!commands){
            ok(device->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE_DIRECT,IID_PPV_ARGS(&allocator)));
            ok(device->CreateCommandList(0,D3D12_COMMAND_LIST_TYPE_DIRECT,allocator.Get(),nullptr,IID_PPV_ARGS(&commands)));
        }else{
            ok(allocator->Reset());ok(commands->Reset(allocator.Get(),nullptr));
        }
    }
};
struct Context {
    int owner=0;
    bool failed=false;
    ffxContext fsr=nullptr;
    std::vector<Batch> batches;
    UINT64 last=0;
    ~Context(){
        if(fsr){
            trace("DestroyContext.begin",owner,last);
            auto result=ffx.DestroyContext(&fsr,nullptr);
            trace("DestroyContext.end",owner,unsigned(result));
        }
    }
    void runFSR(const Frame& f, ID3D12GraphicsCommandList* list){
        if(!fsr){
            if(!amd){
                amd=LoadLibraryExW((folder+L"\\amd_fidelityfx_dx12.dll").c_str(),nullptr,
                    LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR|LOAD_LIBRARY_SEARCH_SYSTEM32);
                require(amd!=nullptr,-101);
                ffxLoadFunctions(&ffx,amd);
            }
            require(ffx.CreateContext && ffx.Dispatch && ffx.DestroyContext,-102);
            ffxCreateBackendDX12Desc backend{};
            backend.header.type=FFX_API_CREATE_CONTEXT_DESC_TYPE_BACKEND_DX12;
            backend.device=dx->GetDevice();
            ffxCreateContextDescUpscale c{};
            c.header={FFX_API_CREATE_CONTEXT_DESC_TYPE_UPSCALE,&backend.header};
            c.maxRenderSize={UINT(f.w),UINT(f.h)};c.maxUpscaleSize={UINT(f.ow),UINT(f.oh)};
            c.flags=FFX_UPSCALE_ENABLE_HIGH_DYNAMIC_RANGE|FFX_UPSCALE_ENABLE_DEPTH_INVERTED|
                FFX_UPSCALE_ENABLE_AUTO_EXPOSURE;
            fx(ffx.CreateContext(&fsr,&c.header,nullptr));
            if(ffx.Query){
                ffxQueryGetProviderVersion info{};
                info.header.type=FFX_API_QUERY_DESC_TYPE_GET_PROVIDER_VERSION;
                if(ffx.Query(&fsr,&info.header)==0 && info.versionName){
                    std::lock_guard<std::mutex> guard(lock);
                    strncpy_s(provider,info.versionName,_TRUNCATE);
                }
            }
        }
        ffxDispatchDescUpscale d{};
        d.header.type=FFX_API_DISPATCH_DESC_TYPE_UPSCALE;d.commandList=list;
        d.color=ffxApiGetResourceDX12(f.textures[0]);
        d.depth=ffxApiGetResourceDX12(f.textures[1]);
        d.motionVectors=ffxApiGetResourceDX12(f.textures[2]);
        d.reactive=ffxApiGetResourceDX12(f.textures[4]);
        d.transparencyAndComposition=ffxApiGetResourceDX12(f.textures[5]);
        d.output=ffxApiGetResourceDX12(f.textures[3],FFX_API_RESOURCE_STATE_UNORDERED_ACCESS,FFX_API_RESOURCE_USAGE_UAV);
        d.renderSize={UINT(f.w),UINT(f.h)};d.upscaleSize={UINT(f.ow),UINT(f.oh)};
        // Rows are in Unity texture order throughout. FSR wants the sample offset.
        d.jitterOffset={-f.jitterX,-f.jitterY};
        d.motionVectorScale={-float(f.w),-float(f.h)};
        d.cameraNear=f.farClip;d.cameraFar=f.nearClip;
        d.cameraFovAngleVertical=f.fov;d.viewSpaceToMetersFactor=1;
        d.preExposure=1;d.frameTimeDelta=f.ms;d.reset=f.reset!=0;
        d.enableSharpening=true;d.sharpness=.18f;
        fx(ffx.Dispatch(&fsr,&d.header));
    }
    static int validate(const Frame& f,UnityGraphicsD3D12ResourceState* states){
        const int count=f.method==RR?9:f.method==FSR?6:4;
        for(int i=0;i<count;i++){
            auto tex=f.textures[i];require(tex!=nullptr,-110-i);
            auto desc=tex->GetDesc();
            require(desc.Width==UINT(i==3?f.ow:f.w) && desc.Height==UINT(i==3?f.oh:f.h) &&
                desc.SampleDesc.Count==1,-120-i);
            auto state=i==3?D3D12_RESOURCE_STATE_UNORDERED_ACCESS:D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE;
            states[i]={tex,state,state};
        }
        return count;
    }
    void submit(Frame& f,UINT64 complete,int slot,Context* partner=nullptr,Frame* right=nullptr){
        UnityGraphicsD3D12ResourceState states[9]{};
        int count=validate(f,states);
        if(partner)count+=validate(*right,states+count); // Two SR views use 4 + 4 resources.
        auto it=std::find_if(batches.begin(),batches.end(),[complete](const Batch& b){return b.fence<=complete;});
        require(it!=batches.end() || batches.size()<12,-131);
        auto& b=it==batches.end()?batches.emplace_back():*it;
        b.begin(dx->GetDevice());
        runFSR(f,b.commands.Get());
        D3D12_RESOURCE_BARRIER barriers[2]{};
        barriers[0].Type=D3D12_RESOURCE_BARRIER_TYPE_UAV;
        barriers[0].UAV.pResource=f.textures[3];
        if(partner){barriers[1]=barriers[0];barriers[1].UAV.pResource=right->textures[3];}
        b.commands->ResourceBarrier(partner?2:1,barriers);
        ok(b.commands->Close());
        b.fence=last=dx->ExecuteCommandList(b.commands.Get(),count,states);
        if(partner)partner->last=last;
    }
};
std::unique_ptr<Context> contexts[3];
std::vector<std::unique_ptr<Context>> retired;
void retire(int slot){
    auto& active=contexts[slot];
    if(active){
        trace("Retire.owner.fence",active->owner,active->last);
        retired.emplace_back(std::move(active));
        pending=true;
    }
}

Context* acquire(int slot,Frame& f){
    auto& active=contexts[slot];
    if(!active || active->owner!=f.owner){
        retire(slot);active=std::make_unique<Context>();active->owner=f.owner;f.reset=1;
    }
    return active.get();
}
void UNITY_INTERFACE_API render(int id,void* data){
    if(!dx||id!=eventId)return;
    Frame f{},right{};
    int slot=0;
    try{
        auto fence=dx->GetFrameFence();
        require(fence!=nullptr,-130);
        const auto complete=fence->GetCompletedValue();
        retired.erase(std::remove_if(retired.begin(),retired.end(),
            [complete](auto& ctx){return ctx->last<=complete;}),retired.end());
        pending=!retired.empty();
        const auto key=reinterpret_cast<uintptr_t>(data);
        if(key==UINTPTR_MAX)return;
        if(!key){retire(0);return;}
        if(key==UINTPTR_MAX-1 || key==UINTPTR_MAX-2){retire(int(UINTPTR_MAX-key));return;}
        {
            std::lock_guard<std::mutex> guard(lock);
            auto& entry=tokens[key%Capacity];
            if(entry.key!=key)return;
            f=entry.frame;right=entry.right;entry.key=0;
        }
        slot=f.method>>8;
        f.method&=255;
        auto active=acquire(slot,f);
        auto partner=right.method?acquire(2,right):nullptr;
        if(active->failed || (partner && partner->failed))return;
        active->submit(f,complete,slot,partner,&right);
        publish(slot,f.owner,0,f.reset);
        if(partner)publish(2,right.owner,0,right.reset);
    }catch(int code){
        if(right.method)publish(2,right.owner,code);
        if(contexts[slot])contexts[slot]->failed=true;
        publish(slot,f.owner,code);
    }catch(...){
        if(right.method)publish(2,right.owner,-999);
        if(contexts[slot])contexts[slot]->failed=true;
        publish(slot,f.owner,-999);
    }
}
void UNITY_INTERFACE_API deviceEvent(UnityGfxDeviceEventType event){
    if(event==kUnityGfxDeviceEventInitialize && graphics->GetRenderer()==kUnityGfxRendererD3D12 && dx){
        UnityD3D12PluginEventConfig config{};
        config.graphicsQueueAccess=kUnityD3D12GraphicsQueueAccess_DontCare;
        // Submit the current Unity camera's writes before our independent
        // DX12 list. A resource barrier alone does not submit a pending list.
        config.flags=kUnityD3D12EventConfigFlag_FlushCommandBuffers |
            kUnityD3D12EventConfigFlag_ModifiesCommandBuffersState;
        dx->ConfigureEvent(eventId,&config);
    }
    if(event==kUnityGfxDeviceEventShutdown){
        // All provider features must be gone before handing off the SDK.
        trace("DeviceShutdown.begin",retired.size());
        for(auto& context:contexts)context.reset();
        retired.clear();
        pending=false;
        if(amd){trace("UnloadProvider.begin");FreeLibrary(amd);amd=nullptr;}
        trace("DeviceShutdown.end");
    }
}
}
extern "C" void UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API UnityPluginLoad(IUnityInterfaces* unity){
    graphics=unity->Get<IUnityGraphics>();
    dx=unity->Get<IUnityGraphicsD3D12v7>();
    if(!graphics)return;
    HMODULE self=nullptr;
    if(!GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS|GET_MODULE_HANDLE_EX_FLAG_UNCHANGED_REFCOUNT,
        reinterpret_cast<LPCWSTR>(&UnityPluginLoad),&self))return;
    wchar_t path[2048]{};
    auto dir=[&](HMODULE mod){
        DWORD chars=GetModuleFileNameW(mod,path,2048);
        if(!chars || chars>=2048)return std::wstring{};
        std::wstring name(path,chars);
        return name.substr(0,name.find_last_of(L"\\/"));
    };
    gameFolder=dir(nullptr);folder=dir(self);
    if(gameFolder.empty() || folder.empty())return;
    openTrace();
    trace("PluginLoad");
    eventId=graphics->ReserveEventIDRange(1);
    graphics->RegisterDeviceEventCallback(deviceEvent);
    deviceEvent(kUnityGfxDeviceEventInitialize);
}
extern "C" void UNITY_INTERFACE_EXPORT UNITY_INTERFACE_API UnityPluginUnload(){
    if(graphics)graphics->UnregisterDeviceEventCallback(deviceEvent);
    trace("PluginUnload");
    if(traceFile!=INVALID_HANDLE_VALUE){CloseHandle(traceFile);traceFile=INVALID_HANDLE_VALUE;}
}
// The build script supplies the first 64 bits of its input digest.
#ifndef SPG_NATIVE_REVISION
#define SPG_NATIVE_REVISION 0ULL
#endif
EXPORT unsigned long long SPGRevision(){return SPG_NATIVE_REVISION;}
// Version 1. Declare usable routes, not GPU support. The provider still
// validates the actual device on the render thread when a context is created.
EXPORT unsigned SPGCapabilities(){
    if(folder.empty() || gameFolder.empty())return 0;
    auto present=[](const std::wstring& path){
        auto attrs=GetFileAttributesW(path.c_str());
        return attrs!=INVALID_FILE_ATTRIBUTES && !(attrs&FILE_ATTRIBUTE_DIRECTORY);
    };
    unsigned flags=1u<<16;
    if(present(folder+L"\\amd_fidelityfx_dx12.dll"))flags|=1u;
    return flags;
}
EXPORT UnityRenderingEventAndData SPGConnect(int size,int* id){
    if(!id||!dx||!graphics||graphics->GetRenderer()!=kUnityGfxRendererD3D12||size!=sizeof(Frame)||folder.empty()||gameFolder.empty())return nullptr;
    // A bridge without its provider must leave the Unity desktop path available.
    auto attrs=GetFileAttributesW((folder+L"\\amd_fidelityfx_dx12.dll").c_str());
    if(attrs==INVALID_FILE_ATTRIBUTES || (attrs&FILE_ATTRIBUTE_DIRECTORY))return nullptr;
    *id=eventId;return render;
}
EXPORT void* SPGQueue(const Frame* f){
    if(!f || f->method!=FSR)return nullptr;
    std::lock_guard<std::mutex> guard(lock);
    auto key=++sequence;
    tokens[key%Capacity]={key,*f};
    return reinterpret_cast<void*>(key);
}
EXPORT void SPGRead(Status* out){
    std::lock_guard<std::mutex> guard(lock);
    *out=statuses[0];
}
EXPORT int SPGReadEye(int slot,Status* out){
    return 0;
}
EXPORT int SPGPending(){return pending?1:0;}
EXPORT void SPGProvider(char* name,int size){
    std::lock_guard<std::mutex> guard(lock);
    if(name && size>0)strncpy_s(name,size,provider,_TRUNCATE);
}
